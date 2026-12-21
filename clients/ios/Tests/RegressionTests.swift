import XCTest
import UIKit
import Network
import Combine
import Darwin
@testable import PadScreen

// Keep framing and all test state on the same actor as the simulated app.
@MainActor
final class TestPeerReader {
    let peer: NWConnection
    let decoder = USBPacketReader()
    let onMessage: ([String: Any]) -> Void
    init(_ peer: NWConnection, onMessage: @escaping ([String: Any]) -> Void) {
        self.peer = peer
        self.onMessage = onMessage
    }
    func read() {
        peer.receive(minimumIncompleteLength: 1, maximumLength: 131072) { [weak self] data, _, end, error in
            guard let data, error == nil else { return }
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                self.decoder.consume(data) { _, body in
                    guard let d = (try? JSONSerialization.jsonObject(with:body)) as? [String:Any] else { return }
                    self.onMessage(d)
                }
                if !end { self.read() }
            }
        }
    }
}

final class RegressionTests: XCTestCase {
    private let displays: [[String: Any]] = [
        ["name":"main", "w":2240,"h":1400,"primary":true],
        ["name":"other", "w":1920,"h":1080,"primary":false],
        ["name":"vdd","w":1920,"h":1080,"primary":false,"virtual":true,"hz":60,
         "modes":[["w":1920,"h":1080],["w":2560,"h":1440],["w":2560,"h":1600]]]
    ]

    func testFraming() {
        let decoder = USBPacketReader()
        let combined = Data([1,0,0,0,2,123,125,2,0,0,0,4,255,216,255,217])
        for split in 0...combined.count {
            var parsed = [Data]()
            for part in [combined.prefix(split),combined.dropFirst(split)] {
                XCTAssertTrue(decoder.consume(part) { _, payload in parsed.append(payload) })
            }
            XCTAssertEqual(parsed,[Data([123,125]),Data([255,216,255,217])])
            XCTAssertEqual(decoder.bufferedBytes,0)
        }
        for invalid in [[2,0,64,0,1],[1,0,5,0,0],[2,0,0,0,0],[99,0,0,0,1]] as [[UInt8]] {
            XCTAssertFalse(decoder.consume(Data(invalid)) { _, _ in XCTFail("bad frame accepted") })
            XCTAssertEqual(decoder.bufferedBytes,0)
        }
        for b in combined { XCTAssertTrue(decoder.consume(Data([b])) { _, _ in }) }
        XCTAssertEqual(decoder.bufferedBytes,0)
    }

    func testUSBPresetPreservesMirrorAndRequiresSupportedVirtualMode() throws {
        let list = StreamWire.monitors(displays)
        let settings = StreamWire.settings(["display":"main","fps":30,"maxw":1280,"quality":44],
                                           base: CaptureSettings(), monitors: list)
        var draft = DisplayDraft(settings, monitors: list)
        draft.lowLatencyPreset(monitors: list)
        XCTAssertEqual(draft.settings.fps, 60)
        XCTAssertEqual(draft.settings.quality, 60)
        XCTAssertEqual(draft.settings.maxw, 2560)
        XCTAssertEqual(draft.projectedSize(in: list), PixelSize(2240,1400))
        XCTAssertNil(draft.request(monitors: list, rid: 1)?["virtualMode"])
        draft.changeMode(.extend, monitors: list)
        draft.lowLatencyPreset(monitors: list)
        XCTAssertEqual(draft.settings.display, "vdd")
        XCTAssertEqual(draft.virtualSize, PixelSize(2560,1600))
        let body = try XCTUnwrap(draft.request(monitors: list, rid: 2))
        XCTAssertEqual(body["quality"] as? Int, 60)
        XCTAssertEqual((body["virtualMode"] as? [String:Int])?["h"], 1600)
        draft.choose(list[1])
        draft.lowLatencyPreset(monitors: list)
        XCTAssertNil(draft.virtualSize)
        XCTAssertNil(draft.request(monitors: list, rid: 3)?["virtualMode"])
        XCTAssertEqual(draft.projectedSize(in: list), PixelSize(1920,1080))
    }

    func testSettingsAndHotplug() throws {
        let list = StreamWire.monitors(displays + [displays[2]])
        XCTAssertEqual(list.count,3)
        let current = StreamWire.settings(["display":"main","fps":120,"maxw":4096],base: CaptureSettings(),monitors:list)
        XCTAssertEqual(current.fps,120)
        var edit = DisplayDraft(current,monitors:list)
        edit.changeMode(.extend,monitors:list)
        XCTAssertEqual(edit.settings.display,"vdd")
        edit.changeQuality(87)
        edit.chooseModeSize(PixelSize(2560,1600), monitors:list)
        let message = try XCTUnwrap(edit.request(monitors:list,rid:15))
        let mode = try XCTUnwrap(message["virtualMode"] as? [String:Int])
        XCTAssertEqual(mode,["w":2560,"h":1600,"fromW":1920,"fromH":1080])
        XCTAssertEqual(message["maxw"] as? Int,2560)
        edit.synchronize(current,monitors:list)
        XCTAssertEqual(edit.settings.quality,87)
        XCTAssertEqual(edit.settings.fps,120)
        edit.changeMode(.mirror,monitors:list)
        XCTAssertEqual(edit.settings.display,"main")
        XCTAssertNil(edit.request(monitors:list,rid:16)?["virtualMode"])
        edit.choose(list[1])
        XCTAssertEqual(edit.settings.mode,.extend)
        edit.changeMode(.mirror,monitors:list)
        edit.changeMode(.extend,monitors:list)
        XCTAssertEqual(edit.settings.display,"other")
        edit.choose(list[2])
        edit.synchronize(current,monitors:[list[0]])
        XCTAssertNil(edit.request(monitors:[list[0]],rid:17))
        var single = DisplayDraft(current,monitors:[list[0]])
        single.changeMode(.extend,monitors:[list[0]])
        XCTAssertNil(single.request(monitors:[list[0]],rid:18))
        single.synchronize(current,monitors:list)
        XCTAssertEqual(single.settings.display,"vdd")
        XCTAssertNil(StreamWire.integer("NaN"))
        XCTAssertNil(StreamWire.integer("1e300"))
        XCTAssertEqual(CaptureSettings.nearestMaxw(Int.min),1280)
        XCTAssertEqual(CaptureSettings.nearestFps(Int.max),120)
    }

    func testPreviewDistinguishesWidthLimitAndVirtualMode() {
        let list = StreamWire.monitors(displays)
        var edit = DisplayDraft(CaptureSettings(maxw: 2560, mode: .extend, display: "vdd"), monitors: list)
        XCTAssertEqual(edit.projectedSize(in: list), PixelSize(1920, 1080))
        edit.chooseModeSize(PixelSize(2560,1600), monitors: list)
        XCTAssertEqual(edit.projectedSize(in: list), PixelSize(2560, 1600))
        var wide = list
        wide[2] = MonitorOption(name: "vdd", label: "", width: 2560, height: 1600,
                                isPrimary: false, isVirtual: true, hz: 60, modes: list[2].modes)
        edit.changeLimit(1920)
        XCTAssertEqual(edit.projectedSize(in: wide), PixelSize(1920, 1200))
        edit.changeLimit(2560)
        XCTAssertEqual(edit.projectedSize(in: wide), PixelSize(2560, 1600))
        XCTAssertNil(edit.request(monitors: wide, rid: 9)?["virtualMode"])
        edit.changeMode(.mirror, monitors: wide)
        XCTAssertEqual(edit.projectedSize(in: wide), PixelSize(2240, 1400))
        XCTAssertNil(edit.projectedSize(in: []))
    }

    func testStallDetection() {
        var m = FrameStore.Metrics()
        m.receivedAge = 0.1
        m.displayAge = 4
        XCTAssertEqual(StreamHealth.evaluate(m,recoveredOnce:false,changingDisplay:false),.resetFrames)
        XCTAssertEqual(StreamHealth.evaluate(m,recoveredOnce:true,changingDisplay:false),.reconnect)
        XCTAssertEqual(StreamHealth.evaluate(m,recoveredOnce:true,changingDisplay:true),.healthy)
        m.receivedAge = 7
        XCTAssertEqual(StreamHealth.evaluate(m,recoveredOnce:false,changingDisplay:false),.reconnect)
        m.receivedAge = 0.3
        m.displayAge = 0.3
        XCTAssertEqual(StreamHealth.evaluate(m,recoveredOnce:true,changingDisplay:false),.healthy)
    }

    @MainActor private func jpeg(width: Int, height: Int) -> Data {
        let format = UIGraphicsImageRendererFormat()
        format.scale = 1
        format.opaque = true
        let size = CGSize(width:CGFloat(width),height:CGFloat(height))
        return UIGraphicsImageRenderer(size:size,format:format).jpegData(withCompressionQuality:0.76) { c in
            UIColor.systemIndigo.setFill()
            c.fill(CGRect(origin:.zero,size:size))
        }
    }

    @MainActor func testFrameMemoryAndStaleConnections() {
        let store = FrameStore()
        let old = UUID(), current = UUID()
        let full = jpeg(width:2560,height:1600)
        let tiny = jpeg(width:320,height:200)
        XCTAssertNil(FrameStore.decode(Data([0xff,0xd8,0xff,0xd9])))
        XCTAssertNil(FrameStore.decode(Data(full.dropLast())))
        store.activate(old)
        store.enqueue(full,from:old)
        store.activate(current)
        store.enqueue(full,from:old)
        let shown = expectation(description:"accepted latest frame")
        var final = false
        store.onPresented = { size in
            XCTAssertEqual(size,CGSize(width:320,height:200))
            if !final { final = true; shown.fulfill() }
        }
        for _ in 0..<1000 { store.enqueue(tiny,from:current) }
        wait(for:[shown],timeout:8)
        XCTAssertGreaterThan(store.metrics().dropped, 990)
        store.activate(nil)
        XCTAssertNil(store.current)
        for _ in 0..<24 {
            autoreleasepool {
                XCTAssertEqual(FrameStore.decode(full)?.size,CGSize(width:2560,height:1600))
            }
        }
    }

    @MainActor func testSustainedUSBAndFullSizeDecode() {
        let reader = USBPacketReader()
        let full = jpeg(width: 2560, height: 1600)
        var jpegPacket = Data([2])
        var length = UInt32(full.count).bigEndian
        withUnsafeBytes(of: &length) { jpegPacket.append(contentsOf: $0) }
        jpegPacket.append(full)
        var payload = Data([2, 0, 2, 0, 0])
        payload.append(Data(repeating: 23, count: 128 * 1024))
        let first = payload.prefix(5177), second = payload.dropFirst(5177)
        var bytes: UInt64 = 0
        var decoded = 0
        func peak() -> Int {
            var usage = rusage()
            XCTAssertEqual(getrusage(RUSAGE_SELF, &usage), 0)
            return Int(usage.ru_maxrss) / 1048576
        }
        func feed(_ data: Data) {
            let ok = reader.consume(data) { kind, body in
                if kind != 2 { XCTFail("Expected binary packet") }
                if body.first == 23 {
                    bytes += UInt64(body.count)
                } else if FrameStore.decode(body)?.size == CGSize(width: 2560, height: 1600) {
                    decoded += 1
                }
            }
            if !ok { XCTFail("Framing failed") }
        }
        for _ in 0..<8 { autoreleasepool { feed(jpegPacket) } }
        decoded = 0
        let before = peak()
        for i in 0..<49152 {
            autoreleasepool {
                feed(first)
                feed(second)
                if i % 128 == 0 { feed(jpegPacket) }
            }
        }
        let increase = peak() - before
        XCTAssertEqual(bytes, 6 * 1024 * 1024 * 1024)
        XCTAssertEqual(decoded, 384)
        XCTAssertEqual(reader.bufferedBytes, 0)
        XCTAssertLessThan(increase, 128)
        print("iPad simulator USB soak: 6 GiB, \(decoded) real 2560x1600 JPEGs, peak growth \(increase) MiB")
    }

    @MainActor func testStalledDecoderRecoveryIsBounded() {
        let holdFirst = DispatchSemaphore(value: 0)
        let holdSecond = DispatchSemaphore(value: 0)
        defer { holdFirst.signal(); holdSecond.signal() }
        let blocked = expectation(description: "first decoder blocked")
        let spare = expectation(description: "replacement decoder running")
        let recovered = expectation(description: "only newest frame presented")
        let released = expectation(description: "old decoder released")
        let old = jpeg(width: 320, height: 200)
        let newest = jpeg(width: 640, height: 480)
        let store = FrameStore(decoder: { data in
            if data.first == 1 {
                blocked.fulfill()
                _ = holdFirst.wait(timeout: .now() + 10)
                released.fulfill()
                return FrameStore.decode(old)
            }
            if data.first == 2 {
                spare.fulfill()
                _ = holdSecond.wait(timeout: .now() + 10)
                return FrameStore.decode(old)
            }
            return FrameStore.decode(newest)
        }, stallDelay: 0)
        let token = UUID()
        store.activate(token)
        store.onPresented = { size in
            XCTAssertEqual(size, CGSize(width: 640, height: 480))
            recovered.fulfill()
        }
        store.enqueue(Data([1]), from: token)
        wait(for: [blocked], timeout: 3)
        store.flush(clearImage: false, recoverDecoder: true)
        store.enqueue(Data([2]), from: token)
        wait(for: [spare], timeout: 3)
        for _ in 0..<20 { store.flush(clearImage: false, recoverDecoder: true) }
        XCTAssertEqual(store.metrics().restarts, 1)
        store.enqueue(Data([3]), from: token)
        holdSecond.signal()
        wait(for: [recovered], timeout: 3)
        holdFirst.signal()
        wait(for: [released], timeout: 3)
        XCTAssertEqual(store.metrics().shown, 1)
        XCTAssertEqual(store.current?.size, CGSize(width: 640, height: 480))
    }

    @MainActor func testTouchLayoutRotatesAndClears() {
        let touch = TouchSurfaceView(frame:CGRect(x:0,y:0,width:1024,height:768))
        touch.videoSize = CGSize(width:1920,height:1080)
        XCTAssertEqual(touch.videoRect,CGRect(x:0,y:96,width:1024,height:576))
        touch.videoSize = CGSize(width:2560,height:1600)
        XCTAssertEqual(touch.videoRect,CGRect(x:0,y:64,width:1024,height:640))
        touch.bounds = CGRect(x:0,y:0,width:768,height:1024)
        XCTAssertEqual(touch.videoRect,CGRect(x:0,y:272,width:768,height:480))
        touch.videoSize = .zero
        XCTAssertFalse(touch.point(inside:CGPoint(x:20,y:30),with:nil))
    }

    // Run the real USB server, client, JPEG decoding, frame delivery and
    // confirmation exchange against a mock Windows peer on simulator loopback.
    // A system trust prompt can interrupt the foreground scene without taking
    // it to the background. Model a listener lost during that interruption.
    @MainActor func testUSBRecoversAfterForegroundTrustWithoutRelaunch() throws {
        let port = UInt16.random(in: 25000...42000)
        let server = USBStreamServer(port: port)
        let client = StreamClient(usbServer: server)
        var subs = Set<AnyCancellable>()
        defer { client.disconnect(); subs.removeAll() }
        let ready = expectation(description: "listening before pairing")
        client.$usbStatus.filter { $0.contains("已就绪") }.prefix(1)
            .sink { _ in ready.fulfill() }.store(in: &subs)
        client.startUSB(automatic: true)
        wait(for: [ready], timeout: 5)
        let lost = expectation(description: "listener interrupted")
        client.$usbStatus.filter { $0 == "USB 已停止" }.prefix(1)
            .sink { _ in lost.fulfill() }.store(in: &subs)
        server.stop()
        wait(for: [lost], timeout: 3)
        XCTAssertFalse(client.state.isConnected)

        let again = expectation(description: "ready after trust without entering background")
        client.$usbStatus.filter { $0.contains("已就绪") }.prefix(1)
            .sink { _ in again.fulfill() }.store(in: &subs)
        client.resumeAfterBackground()
        wait(for: [again], timeout: 5)
        guard client.usbStatus.contains("已就绪") else { return }
        let peer = NWConnection(host: "127.0.0.1", port: try XCTUnwrap(NWEndpoint.Port(rawValue: port)), using: .tcp)
        defer { peer.cancel() }
        let paired = expectation(description: "paired through a real loopback connection")
        client.$state.filter { $0.isConnected }.prefix(1)
            .sink { _ in paired.fulfill() }.store(in: &subs)
        peer.start(queue: .main)
        wait(for: [paired], timeout: 5)
        let lostStream = expectation(description: "foregrounding must leave a connected stream alone")
        lostStream.isInverted = true
        let watch = client.$state.filter { !$0.isConnected }.sink { _ in lostStream.fulfill() }
        client.resumeAfterBackground()
        wait(for: [lostStream], timeout: 0.6)
        watch.cancel()
        client.disconnect()
        let noRestart = expectation(description: "respect manual disconnection")
        noRestart.isInverted = true
        client.$usbStatus.filter { $0.contains("已就绪") }.sink { _ in noRestart.fulfill() }.store(in: &subs)
        client.resumeAfterBackground()
        wait(for: [noRestart], timeout: 0.6)
    }

    @MainActor func testUSBEndToEnd() throws {
        let port = UInt16.random(in: 25000...42000)
        let server = USBStreamServer(port:port)
        let client = StreamClient(usbServer:server)
        let ready = expectation(description:"listener")
        let hello = expectation(description:"hello")
        let finished = expectation(description:"confirmed after correct picture")
        var subs = Set<AnyCancellable>()
        client.$usbStatus.filter { $0.contains("已就绪") }.prefix(1).sink { _ in ready.fulfill() }.store(in:&subs)
        client.$monitors.filter { $0.count == 3 }.prefix(1).sink { _ in hello.fulfill() }.store(in:&subs)
        client.$settingsApplyState.filter { $0 == .succeeded }.prefix(1).sink { _ in finished.fulfill() }.store(in:&subs)
        client.startUSB()
        defer { client.disconnect(); subs.removeAll() }
        wait(for:[ready],timeout:8)
        let peer = NWConnection(host:"127.0.0.1",port:try XCTUnwrap(NWEndpoint.Port(rawValue:port)),using:.tcp)
        defer { peer.cancel() }
        let jpeg = self.jpeg(width:2560,height:1440)
        let small = self.jpeg(width:1920,height:1080)
        let list = displays
        var confirmed = false
        func send(_ t: UInt8, _ data: Data) {
            var message = Data([t])
            var n = UInt32(data.count).bigEndian
            withUnsafeBytes(of:&n) { message.append(contentsOf:$0) }
            message.append(data)
            peer.send(content:message,completion:.contentProcessed { _ in })
        }
        func json(_ message: [String:Any]) {
            if let data = try? JSONSerialization.data(withJSONObject:message) { send(1,data) }
        }
        let reader = TestPeerReader(peer) { d in
            switch d["t"] as? String {
            case "usb_ready":
                json(["t":"hello","features":["displayModes":true],"monitors":list,"monitor":"main",
                      "settings":["fps":120,"maxw":4096,"quality":80,"mode":"mirror"]])
            case "settings":
                guard let rid = d["rid"] as? Int else { XCTFail(); return }
                XCTAssertEqual(d["display"] as? String,"vdd")
                XCTAssertEqual(d["fps"] as? Int,120)
                if confirmed {
                    XCTAssertNil(d["virtualMode"])
                    XCTAssertEqual(d["maxw"] as? Int,1920)
                    json(["t":"settings_ack","rid":rid,"ok":true,"display":"vdd","mode":"extend","fps":120,
                          "quality":80,"maxw":1920,"sw":2560,"sh":1440,"w":1920,"h":1080,"confirm":""])
                    send(2,jpeg)
                    DispatchQueue.main.asyncAfter(deadline:.now()+0.3) {
                        XCTAssertTrue(client.waitingForPicture)
                        XCTAssertEqual(client.settingsApplyState,.applying)
                        send(2,small)
                    }
                    return
                }
                XCTAssertEqual(d["maxw"] as? Int,2560)
                json(["t":"settings_ack","rid":rid-1,"ok":false])
                json(["t":"settings_ack","rid":rid,"ok":true,"display":"vdd","mode":"extend","fps":120,
                      "quality":80,"maxw":2560,"sw":2560,"sh":1440,"confirm":"trial"])
                send(2,small)
                DispatchQueue.main.asyncAfter(deadline:.now()+0.35) {
                    XCTAssertFalse(confirmed)
                    send(2,jpeg)
                }
            case "confirm_display":
                XCTAssertEqual(d["w"] as? Int,2560)
                XCTAssertEqual(d["h"] as? Int,1440)
                XCTAssertEqual(d["confirm"] as? String,"trial")
                confirmed = true
                json(["t":"display_confirmed","rid":d["rid"] as? Int ?? -1,"ok":true])
            default: break
            }
        }
        defer { withExtendedLifetime(reader) {} }
        peer.start(queue:.main)
        reader.read()
        wait(for:[hello],timeout:10)
        var draft = DisplayDraft(client.captureSettings,monitors:client.monitors)
        draft.changeMode(.extend,monitors:client.monitors)
        draft.chooseModeSize(PixelSize(2560,1440),monitors:client.monitors)
        client.applySettings(draft)
        wait(for:[finished],timeout:12)
        XCTAssertTrue(confirmed)
        XCTAssertEqual(client.videoSize,CGSize(width:2560,height:1440))
        let capped = expectation(description:"fresh downscaled JPEG required after width change")
        client.$settingsApplyState.dropFirst().filter { $0 == .succeeded }.prefix(1).sink { _ in capped.fulfill() }.store(in:&subs)
        var limited = DisplayDraft(client.captureSettings,monitors:client.monitors)
        limited.changeLimit(1920)
        client.applySettings(limited)
        wait(for:[capped],timeout:8)
        XCTAssertEqual(client.videoSize,CGSize(width:1920,height:1080))
        client.memoryWarning()
        XCTAssertNil(client.frames.current)
        client.suspendForBackground()
        XCTAssertEqual(client.state,.idle)
        client.resumeAfterBackground()
        XCTAssertTrue(client.state.isBusy)
        client.disconnect()
        XCTAssertFalse(client.canAutoConnect)
    }
}
