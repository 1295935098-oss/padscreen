import Foundation
import XCTest
import CoreVideo
import Metal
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
        store.activate(current)
        store.onAVCControl = { token, command in
            XCTAssertEqual(token, current)
            XCTAssertEqual(command, "avcSync")
            request.fulfill()
        }
        let subscription = store.videos.sink { frame in
            if let frame {
                XCTAssertEqual(frame.size, CGSize(width:2560,height:1600))
                store.videoPresented(frame, at: FrameStore.clock)
                video.fulfill()
            }
        }
        defer { subscription.cancel() }
        store.enqueueVideo(data[0], from: old)
        store.enqueueVideo(data[1], from: current)
        wait(for: [request], timeout: 5)
        store.enqueueVideo(data[5], from: current)
        wait(for: [video], timeout: 8)
        XCTAssertEqual(store.metrics().shown, 1)
        let stale = try XCTUnwrap(store.currentVideo)
        store.activate(nil)
        store.videoPresented(stale, at: FrameStore.clock)
        XCTAssertEqual(store.metrics().shown, 0)
        XCTAssertNil(store.currentVideo)
    }
}
