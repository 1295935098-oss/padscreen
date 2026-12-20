import Combine
import Foundation
import ImageIO
import CoreVideo
import UIKit

struct VideoPicture {
    let pixels: CVPixelBuffer
    let patch: DesktopPatch?
    let generation: UInt64
    let received: TimeInterval
    let wireID: UInt64
    let decoded: TimeInterval
    var size: CGSize {
        CGSize(width: CVPixelBufferGetWidth(pixels), height: CVPixelBufferGetHeight(pixels))
    }
}

// One active decode, one replaceable compressed frame and the presented image.
// A stalled decoder may be isolated once, never one per timeout or connection.
final class FrameStore {
    struct Metrics {
        var receivedAge: Double = 0
        var displayAge: Double = 0
        var gapP95: Double = 0
        var gapMax: Double = 0
        var decodeMs: Double = 0
        var presentMs: Double = 0
        var dropped = 0
        var invalid = 0
        var shown = 0
        var restarts = 0
        var video = false
        var receiveToPresentMs: Double = 0
        var render = RenderCounters()
    }

    let images = PassthroughSubject<UIImage?, Never>()
    let videos = PassthroughSubject<VideoPicture?, Never>()
    let pointers = PassthroughSubject<RemotePointer?, Never>()
    private(set) var currentVideo: VideoPicture?
    private(set) var currentPointer: RemotePointer?
    var onVideoTiming: ((UUID, UInt64, Int) -> Void)?
    var onAVCControl: ((UUID, String) -> Void)?
    private(set) var current: UIImage?
    var onPresented: ((CGSize) -> Void)?
    private var queue = FrameStore.makeQueue()
    private let decoder: (Data) -> UIImage?
    private let stallDelay: TimeInterval
    private let lock = NSLock()
    private var worker: UInt64 = 0
    private var stalledWorker: UInt64?
    private var decodingSince: TimeInterval?
    private var token: UUID?
    private var epoch: UInt64 = 0
    private var pending: Data?
    private var pendingID: UInt64 = 0
    private var pendingAt: TimeInterval = 0
    private var pendingPatch = false
    private var videoDecoder: AVCDecoder?
    private var awaitingDisplay: VideoPicture?
    private var deliveryQueued = false
    private var pendingPointer: RemotePointer?
    private var pointerQueued = false
    private var videoDisabled = false
    private var lastRequest: TimeInterval = -.infinity
    private var videoErrors = 0
    private var lastPresentedDecode: TimeInterval = 0
    private var timing = VideoPresentation()
    private var busy = false
    private var stats = Metrics()
    private var lastReceived = ProcessInfo.processInfo.systemUptime
    private var lastShown = ProcessInfo.processInfo.systemUptime
    private var gaps: [Double] = []
    private var gapIndex = 0

    static var clock: TimeInterval { ProcessInfo.processInfo.systemUptime }

    init(decoder: @escaping (Data) -> UIImage? = FrameStore.decode, stallDelay: TimeInterval = 2.5) {
        self.decoder = decoder
        self.stallDelay = stallDelay
    }

    private static func makeQueue() -> DispatchQueue {
        DispatchQueue(label: "com.padscreen.decode", qos: .userInitiated, autoreleaseFrequency: .workItem)
    }

    // An in-flight ImageIO call cannot be cancelled. Ignore its result and use
    // a fresh serial queue only when the call itself has stopped progressing.
    // All worker transitions, including scheduling, happen with lock held.
    private func recoverLocked() {
        guard let start = decodingSince, Self.clock - start >= stallDelay, stalledWorker == nil else { return }
        stalledWorker = worker
        worker &+= 1
        queue = Self.makeQueue()
        decodingSince = nil
        busy = false
        stats.restarts &+= 1
    }

    // New connection or background. An already running decode can finish but can
    // no longer publish its result or change counters in the next connection.
    func activate(_ connection: UUID?) {
        dispatchPrecondition(condition: .onQueue(.main))
        lock.lock()
        token = connection
        epoch &+= 1
        pending = nil
        clearVideoLocked()
        videoDisabled = false
        pendingPointer = nil
        stats = Metrics()
        if connection != nil { recoverLocked() }
        gaps.removeAll(keepingCapacity: true)
        gapIndex = 0
        lastReceived = Self.clock
        lastShown = lastReceived
        lock.unlock()
        current = nil
        clearPresentation()
        images.send(nil)
    }

    func flush(clearImage: Bool = true, recoverDecoder: Bool = false) {
        dispatchPrecondition(condition: .onQueue(.main))
        lock.lock()
        epoch &+= 1
        pending = nil
        let wasVideo = videoDecoder != nil
        clearVideoLocked()
        if wasVideo {
            if recoverDecoder { videoDisabled = true }
            requestLocked(recoverDecoder ? "avcOff" : "avcSync")
        }
        if recoverDecoder { recoverLocked() }
        lastShown = Self.clock
        lock.unlock()
        if clearImage {
            current = nil
            clearPresentation()
            images.send(nil)
        }
    }

    func enqueue(_ data: Data, from connection: UUID) {
        receive(data, from: connection, video: false)
    }

    func enqueueVideo(_ data: Data, from connection: UUID, patch: Bool = false, wireID: UInt64 = 0,
                      arrival: TimeInterval = FrameStore.clock) {
        receive(data, from: connection, video: true, patch: patch, wireID: wireID, arrival: arrival)
    }

    private func receive(_ data: Data, from connection: UUID, video: Bool, patch: Bool = false,
                         wireID: UInt64 = 0, arrival: TimeInterval = FrameStore.clock) {
        lock.lock()
        guard connection == token else { lock.unlock(); return }
        if video && videoDisabled { lock.unlock(); return }
        let now = Self.clock
        let gap = (now - lastReceived) * 1000
        if gap > 0 && gap < 5000 {
            if gaps.count < 90 { gaps.append(gap) }
            else { gaps[gapIndex] = gap; gapIndex = (gapIndex + 1) % 90 }
        }
        lastReceived = now
        guard !data.isEmpty && data.count <= USBPacketReader.maxJPEG else {
            stats.invalid &+= 1
            lock.unlock()
            return
        }
        if video != (videoDecoder != nil) {
            epoch &+= 1
            pending = nil
            clearVideoLocked()
            if video { videoDecoder = AVCDecoder() }
            stats.video = video
        }
        if pending != nil {
            stats.dropped &+= 1
            // JPEG is independent. AVC pictures may reference a lost picture:
            // invalidate the chain before accepting another compressed frame.
            if video && !pendingPatch && patch {
                // Keep the compressed reference picture. The next cumulative
                // patch (or the idle refresh) covers this skipped update.
                lock.unlock()
                return
            }
            if video && !pendingPatch {
                epoch &+= 1
                videoDecoder = AVCDecoder()
                awaitingDisplay = nil
                requestLocked("avcSync")
            }
        }
        pendingPatch = patch
        pendingID = wireID
        pendingAt = arrival
        pending = data
        if !busy { scheduleLocked() }
        lock.unlock()
    }

    private func scheduleLocked() {
        busy = true
        let id = worker
        queue.async { [weak self] in self?.decodeNext(id) }
    }

    private func decodeNext(_ id: UInt64) {
        lock.lock()
        guard id == worker else { lock.unlock(); return }
        guard let data = pending else { busy = false; lock.unlock(); return }
        pending = nil
        let sequence = epoch
        let wireID = pendingID
        let received = pendingAt
        let hardware = videoDecoder
        let isPatch = pendingPatch
        let start = Self.clock
        decodingSince = start
        lock.unlock()
        if let hardware {
            let result = autoreleasepool { Result { try hardware.picture(data, patch: isPatch) } }
            finishVideo(result, id: id, sequence: sequence, received: received, started: start, wireID: wireID)
            return
        }
        let image = autoreleasepool { decoder(data) }
        let end = Self.clock
        lock.lock()
        guard id == worker else {
            if stalledWorker == id { stalledWorker = nil }
            lock.unlock()
            return
        }
        decodingSince = nil
        lock.unlock()
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            let now = Self.clock
            self.lock.lock()
            let valid = self.epoch == sequence && self.token != nil
            if valid {
                self.stats.decodeMs = (end - start) * 1000
                if image != nil {
                    self.lastShown = now
                    self.stats.presentMs = (now - end) * 1000
                    self.stats.shown &+= 1
                } else {
                    self.stats.invalid &+= 1
                }
            }
            if self.pending != nil { self.scheduleLocked() }
            else { self.busy = false }
            self.lock.unlock()
            if valid, let image {
                if self.currentVideo != nil || self.currentPointer != nil { self.clearPresentation() }
                self.current = image
                self.images.send(image)
                self.onPresented?(image.size)
            }
        }
    }

    private func clearPresentation() {
        currentVideo = nil
        currentPointer = nil
        videos.send(nil)
        pointers.send(nil)
    }

    // All receiver state is bounded by one active decode, one compressed
    // input, and one replaceable decoded image. A late presentation callback
    // from another mode, USB session or display cannot confirm a resize.
    private func clearVideoLocked() {
        videoDecoder = nil
        awaitingDisplay = nil
        videoErrors = 0
        lastRequest = -.infinity
        lastPresentedDecode = 0
        timing = VideoPresentation()
        stats.render = RenderCounters()
        stats.video = false
        stats.receiveToPresentMs = 0
    }

    private func requestLocked(_ command: String) {
        guard let token else { return }
        if command == "avcSync" {
            let now = Self.clock
            guard now - lastRequest >= 0.35 else { return }
            lastRequest = now
        }
        DispatchQueue.main.async { [weak self] in
            guard let self, self.token == token else { return }
            self.onAVCControl?(token, command)
        }
    }

    private func finishVideo(_ result: Result<AVCDecoder.Picture, Error>, id: UInt64, sequence: UInt64,
                             received: TimeInterval, started: TimeInterval, wireID: UInt64) {
        let end = Self.clock
        lock.lock()
        defer { lock.unlock() }
        guard id == worker else {
            if stalledWorker == id { stalledWorker = nil }
            return
        }
        decodingSince = nil
        if epoch == sequence && token != nil {
            switch result {
            case .success(let picture):
                videoErrors = 0
                stats.decodeMs = (end - started) * 1000
                if awaitingDisplay != nil { stats.dropped &+= 1 }
                awaitingDisplay = VideoPicture(pixels: picture.pixels, patch: picture.patch, generation: sequence,
                                               received: received, wireID: wireID, decoded: end)
                if !deliveryQueued {
                    deliveryQueued = true
                    DispatchQueue.main.async { [weak self] in self?.publishVideo() }
                }
            case .failure(let error):
                if let cause = error as? AVCDecoder.Failure {
                    switch cause {
                    case .needIDR: break
                    case .unsupported: videoErrors = 3
                    default: videoErrors += 1
                    }
                } else { videoErrors += 1 }
                stats.invalid &+= 1
                videoDecoder = AVCDecoder()
                if videoErrors >= 3 {
                    disableVideoLocked()
                } else {
                    requestLocked("avcSync")
                }
            }
        }
        if pending != nil { scheduleLocked() }
        else { busy = false }
    }

    private func disableVideoLocked() {
        guard !videoDisabled else { return }
        videoDisabled = true
        pending = nil
        epoch &+= 1
        clearVideoLocked()
        requestLocked("avcOff")
    }

    private func publishVideo() {
        lock.lock()
        let frame = awaitingDisplay
        awaitingDisplay = nil
        deliveryQueued = false
        let valid = frame?.generation == epoch && token != nil && videoDecoder != nil
        lock.unlock()
        guard valid, let frame else { return }
        current = nil
        currentVideo = frame
        videos.send(frame)
    }

    func videoRefresh(driver: String) {
        lock.lock()
        if videoDecoder != nil, token != nil {
            stats.render.ticks &+= 1
            stats.render.driver = driver
        }
        lock.unlock()
    }

    func videoSkipped(_ picture: VideoPicture) {
        lock.lock()
        if picture.generation == epoch, videoDecoder != nil, token != nil {
            stats.render.skipped &+= 1
        }
        lock.unlock()
    }

    func beginRendering(_ picture: VideoPicture) -> Bool {
        lock.lock()
        defer { lock.unlock() }
        guard picture.generation == epoch, videoDecoder != nil, token != nil else { return false }
        stats.render.submitted &+= 1
        stats.render.waitMs += max(0, Self.clock - picture.decoded) * 1000
        return true
    }

    func videoFailed(_ picture: VideoPicture) {
        lock.lock()
        if picture.generation == epoch && token != nil { disableVideoLocked() }
        lock.unlock()
    }

    func videoPresented(_ picture: VideoPicture, at time: TimeInterval, committedAt: TimeInterval? = nil) {
        dispatchPrecondition(condition: .onQueue(.main))
        lock.lock()
        guard picture.generation == epoch, token != nil, picture.decoded > lastPresentedDecode,
              videoDecoder != nil else { lock.unlock(); return }
        lastPresentedDecode = picture.decoded
        if let committedAt {
            stats.render.visible(decoded: picture.decoded, committed: committedAt, displayed: time)
        }
        lastShown = time
        stats.presentMs = max(0, time - picture.decoded) * 1000
        stats.receiveToPresentMs = max(0, time - picture.received) * 1000
        stats.shown &+= 1
        let duration = stats.receiveToPresentMs
        let report = timing.shouldReport(picture.wireID)
        let connection = token
        lock.unlock()
        if let connection, report,
           duration.isFinite, duration < 2000 {
            onVideoTiming?(connection, picture.wireID, Int((duration * 1000).rounded()))
        }
        onPresented?(picture.size)
    }

    func enqueuePointer(_ data: Data, from connection: UUID) {
        guard let pointer = RemotePointer(data) else { return }
        lock.lock()
        defer { lock.unlock() }
        guard connection == token, !videoDisabled else { return }
        pendingPointer = pointer
        if pointerQueued { return }
        pointerQueued = true
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.lock.lock()
            let latest = self.pendingPointer
            self.pendingPointer = nil
            self.pointerQueued = false
            self.lock.unlock()
            guard let latest else { return }
            self.currentPointer = latest
            self.pointers.send(latest)
        }
    }

    // Check pixel count before allocating a bitmap. A tiny malformed JPEG must
    // not be allowed to ask ImageIO for a huge decoded allocation.
    static func decode(_ data: Data) -> UIImage? {
        guard data.count >= 4, data.count <= USBPacketReader.maxJPEG,
              data.starts(with: [0xff, 0xd8]), data.suffix(2).elementsEqual([0xff, 0xd9]),
              let source = CGImageSourceCreateWithData(data as CFData,
                  [kCGImageSourceShouldCache: false] as CFDictionary),
              CGImageSourceGetCount(source) == 1,
              let meta = CGImageSourceCopyPropertiesAtIndex(source, 0, nil) as? [CFString: Any],
              let width = (meta[kCGImagePropertyPixelWidth] as? NSNumber)?.intValue,
              let height = (meta[kCGImagePropertyPixelHeight] as? NSNumber)?.intValue,
              (1...4096).contains(width), (1...8192).contains(height), width * height <= 12_582_912,
              let bitmap = CGImageSourceCreateImageAtIndex(source, 0, [
                  kCGImageSourceShouldCache: true,
                  kCGImageSourceShouldCacheImmediately: true
              ] as CFDictionary),
              bitmap.width == width, bitmap.height == height,
              CGImageSourceGetStatusAtIndex(source, 0) == .statusComplete else { return nil }
        return UIImage(cgImage: bitmap, scale: 1, orientation: .up)
    }

    func metrics() -> Metrics {
        lock.lock()
        var result = stats
        let recent = gaps
        let now = Self.clock
        result.receivedAge = now - lastReceived
        result.displayAge = now - lastShown
        lock.unlock()
        let ordered = recent.sorted()
        if !ordered.isEmpty {
            result.gapP95 = ordered[(ordered.count * 95 - 1) / 100]
            result.gapMax = ordered.last ?? 0
        }
        return result
    }
}

enum StreamHealth: Equatable {
    case healthy, resetFrames, reconnect

    static func evaluate(_ stats: FrameStore.Metrics, recoveredOnce: Bool, changingDisplay: Bool) -> StreamHealth {
        let limit: TimeInterval = changingDisplay ? 10 : 6
        if stats.receivedAge >= limit { return .reconnect }
        if stats.displayAge >= (changingDisplay ? 7 : 3) && stats.receivedAge < 2 {
            return recoveredOnce ? .reconnect : .resetFrames
        }
        return .healthy
    }
}
