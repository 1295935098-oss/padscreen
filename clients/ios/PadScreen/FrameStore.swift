import Combine
import Foundation
import ImageIO
import UIKit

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
    }

    let images = PassthroughSubject<UIImage?, Never>()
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
        stats = Metrics()
        if connection != nil { recoverLocked() }
        gaps.removeAll(keepingCapacity: true)
        gapIndex = 0
        lastReceived = Self.clock
        lastShown = lastReceived
        lock.unlock()
        current = nil
        images.send(nil)
    }

    func flush(clearImage: Bool = true, recoverDecoder: Bool = false) {
        dispatchPrecondition(condition: .onQueue(.main))
        lock.lock()
        epoch &+= 1
        pending = nil
        if recoverDecoder { recoverLocked() }
        lastShown = Self.clock
        lock.unlock()
        if clearImage {
            current = nil
            images.send(nil)
        }
    }

    func enqueue(_ data: Data, from connection: UUID) {
        lock.lock()
        guard connection == token else { lock.unlock(); return }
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
        if pending != nil { stats.dropped &+= 1 }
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
        let start = Self.clock
        decodingSince = start
        lock.unlock()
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
                self.current = image
                self.images.send(image)
                self.onPresented?(image.size)
            }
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
