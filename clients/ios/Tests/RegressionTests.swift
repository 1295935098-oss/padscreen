import XCTest
import UIKit
import Network
import Combine
@testable import PadScreen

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
        let decoder = USBPacketReader()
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
        func read() {
            peer.receive(minimumIncompleteLength:1,maximumLength:131072) { data,_,end,error in
                guard let data, error == nil else { return }
                decoder.consume(data) { _, body in
                    guard let d = (try? JSONSerialization.jsonObject(with:body)) as? [String:Any] else { return }
                    switch d["t"] as? String {
                    case "usb_ready":
                        json(["t":"hello","features":["displayModes":true],"monitors":list,"monitor":"main",
                              "settings":["fps":120,"maxw":4096,"quality":80,"mode":"mirror"]])
                    case "settings":
                        guard let rid = d["rid"] as? Int else { XCTFail(); return }
                        XCTAssertEqual(d["display"] as? String,"vdd")
                        XCTAssertEqual(d["fps"] as? Int,120)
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
                if !end { read() }
            }
        }
        peer.start(queue:.main)
        read()
        wait(for:[hello],timeout:10)
        var draft = DisplayDraft(client.captureSettings,monitors:client.monitors)
        draft.changeMode(.extend,monitors:client.monitors)
        draft.chooseModeSize(PixelSize(2560,1440),monitors:client.monitors)
        client.applySettings(draft)
        wait(for:[finished],timeout:12)
        XCTAssertTrue(confirmed)
        XCTAssertEqual(client.videoSize,CGSize(width:2560,height:1440))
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
