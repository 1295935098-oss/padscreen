import Foundation
import XCTest
import CoreVideo
import Metal
import Network
import Combine
import UIKit
@testable import PadScreen

final class AVCTests: XCTestCase {
    // Six real AMD access units from rendered synthetic patterns, never a
    // desktop screenshot. Frame 5 requests a new IDR with repeated SPS/PPS.
    private func frames() throws -> [Data] {
        let url = try XCTUnwrap(Bundle(for: AVCTests.self).url(forResource: "AMF-2560x1600", withExtension: "bin"))
        let input = try Data(contentsOf: url)
        var result = [Data]()
        var i = 0
        while i < input.count {
            guard i + 4 <= input.count else { throw CocoaError(.fileReadCorruptFile) }
            let n = input[i..<i+4].reduce(0) { $0 * 256 + Int($1) }
            i += 4
            guard n > 0, i + n <= input.count else { throw CocoaError(.fileReadCorruptFile) }
            result.append(input.subdata(in: i..<i+n))
            i += n
        }
        XCTAssertEqual(result.count, 6)
        return result
    }

    func testNegotiatedFramingAndCursorBounds() {
        let reader = USBPacketReader()
        var kinds: [UInt8] = []
        for byte: UInt8 in [3,0,0,0,2,7,8, 4,0,0,0,7,1,128,0,128,0,3,0, 2,0,0,0,1,55] {
            XCTAssertTrue(reader.consume(Data([byte])) { kind, _ in kinds.append(kind) })
        }
        XCTAssertEqual(kinds, [3,4,2])
        XCTAssertEqual(reader.bufferedBytes, 0)
        XCTAssertTrue(reader.consume(Data([5,0,0,0,9,1,2,3,4,5,6,7,8,9])) { kind, bytes in
            XCTAssertEqual(kind, 5)
            XCTAssertEqual(bytes.count, 9)
        })
        for bad in [[3,0,64,0,1], [3,0,0,0,0], [4,0,0,0,6], [4,0,0,0,8],
                    [5,0,0,0,8], [5,0,1,0,1]] as [[UInt8]] {
            XCTAssertFalse(reader.consume(Data(bad)) { _,_ in XCTFail("bad header") })
        }
        XCTAssertNil(RemotePointer(Data([1,2,3])))
        XCTAssertNil(RemotePointer(Data([255,0,0,0,0,0,0])))
        let cursor = RemotePointer(Data([1,128,0,128,0,3,0]))
        XCTAssertEqual(cursor?.x ?? 0, 0.5, accuracy: 0.001)
        XCTAssertEqual(cursor?.y ?? 0, 0.5, accuracy: 0.001)
    }

    func testWindowsPatchRoundTripAndBounds() throws {
        let file = try XCTUnwrap(Bundle(for: AVCTests.self).url(forResource: "Region", withExtension: "bin"))
        let bytes = try Data(contentsOf: file)
        let rect = try XCTUnwrap(DesktopPatch(bytes, width: 2560, height: 1600))
        XCTAssertEqual(rect.x, 0)
        XCTAssertEqual(rect.y, 64)
        XCTAssertEqual(rect.width, 640)
        XCTAssertEqual(rect.height, 176)
        XCTAssertEqual(rect.pixels.count, 640 * 176 * 4)
        XCTAssertEqual(Array(rect.pixels[(310*4)..<(310*4+3)]), [255,0,0])
        XCTAssertNil(DesktopPatch(bytes, width: 639, height: 1600))
        XCTAssertNil(DesktopPatch(bytes, width: 640, height: 239))
        XCTAssertNil(DesktopPatch(bytes.prefix(20), width: 2560, height: 1600))
        var smaller = bytes
        smaller[7] = 150
        XCTAssertNil(DesktopPatch(smaller, width: 2560, height: 1600))
        var huge = bytes
        huge[4] = 0xff
        XCTAssertNil(DesktopPatch(huge, width: 2560, height: 1600))
        let decoder = AVCDecoder()
        XCTAssertThrowsError(try decoder.picture(bytes, patch: true))
        let input = try frames()
        _ = try decoder.picture(input[0], patch: false)
        XCTAssertNotNil(try decoder.picture(bytes, patch: true).patch)
        XCTAssertNil(try decoder.picture(input[1], patch: false).patch)
        decoder.reset()
        XCTAssertThrowsError(try decoder.picture(bytes, patch: true))
    }

    func testAnnexBIsBoundedAndRequiresValidPictures() throws {
        let data = try frames()
        let first = try XCTUnwrap(AVCAccessUnit(data[0]))
        XCTAssertTrue(first.isIDR)
        XCTAssertNotNil(first.pps)
        XCTAssertNotNil(first.sps)
        let p = try XCTUnwrap(AVCAccessUnit(data[1]))
        XCTAssertFalse(p.isIDR)
        XCTAssertNil(p.sps)
        XCTAssertTrue(AVCAccessUnit(Data([0,0,1,0x41,11]))?.sample == Data([0,0,0,2,0x41,11]))
        for bytes in [[], [0,0,1], [0,0,1,0x65], [0,0,1,0x81,1], [0,0,1,9,0], [9,0,0,1,0x41,9],
                      [0,0,1,0x41,9,0,0,1], [0,0,1,0x67,6,0,0,1,0x41,6]] as [[UInt8]] {
            XCTAssertNil(AVCAccessUnit(Data(bytes)))
        }
        XCTAssertNil(AVCAccessUnit(Data(repeating: 0, count: USBPacketReader.maxJPEG + 1)))
        XCTAssertNil(AVCAccessUnit(Data(Array(repeating: [0,0,1,0x41,8] as [UInt8], count: 512).joined())))
    }

    func testAMDStreamDecodesAtNativeSizeAndReacquiresIDR() throws {
        let data = try frames()
        let decoder = AVCDecoder()
        XCTAssertThrowsError(try decoder.decode(data[1]))
        for (i, packet) in data.enumerated() {
            let pixels = try decoder.decode(packet)
            XCTAssertEqual(CVPixelBufferGetWidth(pixels), 2560)
            XCTAssertEqual(CVPixelBufferGetHeight(pixels), 1600)
            XCTAssertEqual(CVPixelBufferGetPlaneCount(pixels), 2)
            XCTAssertEqual(CVPixelBufferLockBaseAddress(pixels, .readOnly), kCVReturnSuccess)
            defer { CVPixelBufferUnlockBaseAddress(pixels, .readOnly) }
            let uv = try XCTUnwrap(CVPixelBufferGetBaseAddressOfPlane(pixels, 1)).assumingMemoryBound(to: UInt8.self)
            let p = 24 * CVPixelBufferGetBytesPerRowOfPlane(pixels, 1) + 48
            if i.isMultiple(of: 2) { XCTAssertGreaterThan(Int(uv[p+1]) - Int(uv[p]), 60) }
            else { XCTAssertGreaterThan(Int(uv[p]) - Int(uv[p+1]), 60) }
            if i == 4 {
                decoder.reset()
                XCTAssertThrowsError(try decoder.decode(data[3]))
            }
        }
    }

    @MainActor func testVideoRecoveryDoesNotLeakAcrossConnections() throws {
        let data = try frames()
        let store = FrameStore()
        let old = UUID()
        let current = UUID()
        store.activate(old)
        let request = expectation(description: "lost reference requests a keyframe")
        let video = expectation(description: "clean IDR delivered")
        var samples: [UInt64] = []
        store.onVideoTiming = { token, n, us in
            XCTAssertEqual(token, current)
            XCTAssertGreaterThanOrEqual(us, 0)
            samples.append(n)
        }
        store.activate(current)
        store.onAVCControl = { token, command in
            XCTAssertEqual(token, current)
            XCTAssertEqual(command, "avcSync")
            request.fulfill()
        }
        let subscription = store.videos.sink { frame in
            if let frame {
                XCTAssertEqual(frame.size, CGSize(width:2560,height:1600))
                store.videoRefresh(driver: "standard")
                XCTAssertTrue(store.beginRendering(frame))
                store.videoPresented(frame, at: FrameStore.clock)
                store.videoPresented(frame, at: FrameStore.clock)
                video.fulfill()
            }
        }
        defer { subscription.cancel() }
        store.enqueueVideo(data[0], from: old)
        store.enqueueVideo(data[1], from: current)
        wait(for: [request], timeout: 5)
        store.enqueueVideo(data[5], from: current, wireID: 6)
        wait(for: [video], timeout: 8)
        XCTAssertEqual(store.metrics().shown, 1)
        let stale = try XCTUnwrap(store.currentVideo)
        XCTAssertEqual(store.metrics().render.submitted, 1)
        XCTAssertEqual(store.metrics().render.ticks, 1)
        XCTAssertEqual(store.metrics().render.driver, "standard")
        store.activate(nil)
        store.videoPresented(stale, at: FrameStore.clock)
        store.videoSkipped(stale)
        XCTAssertFalse(store.beginRendering(stale))
        XCTAssertEqual(store.metrics().render.ticks, 0)
        XCTAssertEqual(store.metrics().render.skipped, 0)
        XCTAssertEqual(store.metrics().render.submitted, 0)
        XCTAssertEqual(store.metrics().shown, 0)
        XCTAssertEqual(samples, [6])
        XCTAssertNil(store.currentVideo)
    }

    @MainActor func testFallbackToJPEGOnRendererFailure() throws {
        let data = try frames()
        let store = FrameStore()
        let connection = UUID()
        store.activate(connection)
        let off = expectation(description: "one disable request")
        store.onAVCControl = { token, command in
            XCTAssertEqual(token, connection)
            XCTAssertEqual(command, "avcOff")
            off.fulfill()
        }
        let sub = store.videos.sink { frame in
            guard let frame else { return }
            store.videoFailed(frame)
            store.videoFailed(frame)
        }
        defer { sub.cancel() }
        store.enqueueVideo(data[0], from: connection)
        wait(for: [off], timeout: 8)
        store.enqueueVideo(data[1], from: connection)
        let shown = expectation(description: "JPEG presented")
        store.onPresented = { _ in shown.fulfill() }
        let jpeg = UIGraphicsImageRenderer(size: CGSize(width: 160, height: 90)).jpegData(withCompressionQuality: 0.75) { c in
            UIColor.green.setFill()
            c.fill(CGRect(x: 0, y: 0, width: 160, height: 90))
        }
        store.enqueue(jpeg, from: connection)
        wait(for: [shown], timeout: 5)
        XCTAssertFalse(store.metrics().video)
        XCTAssertNotNil(store.current)
        XCTAssertNil(store.currentVideo)
    }

    @MainActor func testDisplayedRateUsesThePresentationClock() {
        var meter = PresentationMeter()
        XCTAssertNil(meter.sample(shown: 0, at: 1))
        XCTAssertEqual(meter.sample(shown: 60, at: 2), 60)
        XCTAssertEqual(meter.sample(shown: 90, at: 3.5), 20)
        XCTAssertEqual(meter.sample(shown: 90, at: 4.5), 0)
        XCTAssertNil(meter.sample(shown: 1, at: 5))
    }

    // Exercise the actual socket, parser, client and decoder with a Windows
    // bitstream. Inject the stream even on a headless simulator that cannot
    // advertise a GPU. Only the final panel callback is simulated here.
    @MainActor func testUSBVideoPatchAndDisplayFeedback() throws {
        let port = UInt16.random(in: 25000...42000)
        let client = StreamClient(usbServer: USBStreamServer(port: port))
        let ready = expectation(description: "USB listener")
        let connected = expectation(description: "desktop metadata")
        let feedback = expectation(description: "sample after six visible pictures")
        let jpegShown = expectation(description: "compatibility path")
        let acknowledged = expectation(description: "seven receipt ACKs")
        let cursor = expectation(description: "cursor does not advance wire sequence")
        var subscriptions = Set<AnyCancellable>()
        client.$usbStatus.filter { $0.contains("已就绪") }.prefix(1)
            .sink { _ in ready.fulfill() }.store(in: &subscriptions)
        client.$monitors.filter { $0.count == 1 }.prefix(1)
            .sink { _ in connected.fulfill() }.store(in: &subscriptions)
        client.startUSB()
        defer { subscriptions.removeAll(); client.disconnect() }
        wait(for: [ready], timeout: 8)
        let endpoint = try XCTUnwrap(NWEndpoint.Port(rawValue: port))
        let peer = NWConnection(host: "127.0.0.1", port: endpoint, using: .tcp)
        defer { peer.cancel() }

        func send(_ kind: UInt8, _ payload: Data) {
            var packet = Data([kind])
            var length = UInt32(payload.count).bigEndian
            withUnsafeBytes(of: &length) { packet.append(contentsOf: $0) }
            packet.append(payload)
            peer.send(content: packet, completion: .contentProcessed { _ in })
        }
        let hello = Data(#"{"t":"hello","monitor":"main","monitors":[{"name":"main","w":2560,"h":1600,"primary":true}],"settings":{"mode":"mirror","fps":60,"quality":66,"maxw":2560}}"#.utf8)
        let input = try frames()
        let url = try XCTUnwrap(Bundle(for: AVCTests.self).url(forResource: "Region", withExtension: "bin"))
        let patch = try Data(contentsOf: url)
        let video: [(UInt8,Data)] = [(3,input[0]),(3,input[1]),(5,patch),(3,input[2]),(3,input[3]),(3,input[4])]
        var receipts = [Int]()
        var shown = 0
        let reader = TestPeerReader(peer) { result in
            switch result["t"] as? String {
            case "usb_ready":
                XCTAssertEqual(result["frameAck"] as? Bool, true)
                XCTAssertEqual(result["panelHz"] as? Int, UIScreen.main.maximumFramesPerSecond)
                XCTAssertEqual(result["avc"] as? Int, result["patch"] as? Int)
                send(1, hello)
            case "frameAck":
                receipts.append(result["n"] as? Int ?? -1)
                if receipts.count == 7 { acknowledged.fulfill() }
            case "presented":
                XCTAssertEqual(result["n"] as? Int, 6)
                XCTAssertGreaterThanOrEqual(result["us"] as? Int ?? -1, 0)
                XCTAssertEqual(shown, 6)
                feedback.fulfill()
            case "avcSync", "avcOff": XCTFail("unexpected decoder recovery")
            default: break
            }
        }
        defer { withExtendedLifetime(reader) {} }
        client.frames.videos.sink { frame in
            guard let frame else { return }
            shown += 1
            XCTAssertEqual(frame.wireID, UInt64(shown))
            XCTAssertEqual(frame.patch != nil, shown == 3)
            XCTAssertEqual(frame.size, CGSize(width: 2560, height: 1600))
            client.frames.videoPresented(frame, at: FrameStore.clock)
            if shown < video.count { send(video[shown].0, video[shown].1) }
        }.store(in: &subscriptions)
        client.frames.pointers.compactMap { $0 }.prefix(1).sink { point in
            XCTAssertEqual(point.style, 1)
            cursor.fulfill()
        }.store(in: &subscriptions)
        client.frames.images.compactMap { $0 }.prefix(1).sink { _ in
            jpegShown.fulfill()
        }.store(in: &subscriptions)
        peer.start(queue: .main)
        reader.read()
        wait(for: [connected], timeout: 10)
        send(4, Data([1,128,0,128,0,3,0]))
        send(video[0].0, video[0].1)
        wait(for: [feedback, cursor], timeout: 15)
        XCTAssertEqual(client.videoSize, CGSize(width: 2560,height: 1600))
        let jpeg = UIGraphicsImageRenderer(size: CGSize(width: 160,height: 90)).jpegData(withCompressionQuality: 0.8) { c in
            UIColor.blue.setFill()
            c.fill(CGRect(x: 0,y: 0,width: 160,height: 90))
        }
        send(2, jpeg)
        wait(for: [jpegShown, acknowledged], timeout: 8)
        XCTAssertEqual(receipts, Array(1...7))
        XCTAssertEqual(client.frames.metrics().shown, 7)
        XCTAssertNil(client.frames.currentVideo)
        XCTAssertNil(client.frames.currentPointer)
    }

    func testRepeatedAVCBurstsAndDecoderReset() throws {
        let frames = try self.frames()
        let decoder = AVCDecoder()
        for round in 0..<20 {
            for data in frames {
                let output = try autoreleasepool { try decoder.picture(data, patch: false) }
                XCTAssertEqual(CVPixelBufferGetHeight(output.pixels), 1600)
            }
            if round.isMultiple(of: 5) { decoder.reset() }
        }
    }
}
