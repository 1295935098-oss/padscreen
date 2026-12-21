import Combine
import Foundation
import UIKit

// MARK: - 基础模型

struct ServerAddress: Equatable {
    let host: String
    let port: Int

    var display: String {
        if host.contains(":") {
            return "[\(host)]:\(port)"
        }
        return port == 8765 ? host : "\(host):\(port)"
    }
}

struct PresentationMeter {
    private var previous: (Int, TimeInterval)?
    mutating func sample(shown: Int, at now: TimeInterval) -> Double? {
        defer { previous = (shown, now) }
        guard let (count, time) = previous, now > time, shown >= count else { return nil }
        return Double(shown - count) / (now - time)
    }
}

struct StreamStats: Equatable {
    var fps: Double = 0
    var mbps: Double = 0
    var quality: Int = 0
    var latencyMs: Int = 0
    var avc = false
    var presentedFPS: Double?
    var clients: Int = 0
}

/// 独立的 ObservableObject：stats 每 1 秒变一次，单独观察它，
/// 避免 StreamView 整棵视图树跟着 1Hz 重绘，造成每几秒一次的卡顿。
final class StatsStore: ObservableObject {
    @Published var value = StreamStats()
}

final class DiagStore: ObservableObject {
    @Published var value: (PadLanguage) -> String = { $0.text("解码 — ms · 掉帧 0 · 重连 0") }
}

// MARK: - 推流设置模型（与 Windows 端 settings 协议一一对应）

enum CaptureMode: String, CaseIterable, Identifiable {
    case mirror
    case extend

    var id: String { rawValue }

    var title: String {
        switch self {
        case .mirror:
            return "镜像"
        case .extend:
            return "扩展"
        }
    }

    var hint: String {
        switch self {
        case .mirror:
            return "把 Windows 主屏画面完整镜像到平板。"
        case .extend:
            return "把平板当作 Windows 的第二块屏，需要先创建虚拟显示器。"
        }
    }
}

struct CaptureSettings: Equatable {
    /// 服务端协议允许的取值；与电脑端的预设档位一致。
    static let fpsOptions = [24, 30, 45, 60, 90, 120]
    static let maxwOptions = [1280, 1600, 1920, 2560, 4096]
    static let qualityRange = 35...90

    var fps: Int = 60
    var maxw: Int = 1280
    var quality: Int = 60
    var mode: CaptureMode = .mirror
    var display: String = ""

    /// 服务端返回的数值可能不在选项里（例如旧版本自定义值），选最接近的一档，
    /// 避免 SwiftUI Picker 没有匹配项而显示成空白。
    static func nearestFps(_ value: Int) -> Int {
        let value = min(120, max(5, value))
        return fpsOptions.min(by: { abs($0 - value) < abs($1 - value) }) ?? 30
    }

    static func nearestMaxw(_ value: Int) -> Int {
        let value = min(4096, max(640, value))
        return maxwOptions.min(by: { abs($0 - value) < abs($1 - value) }) ?? 1920
    }

    static func clampQuality(_ value: Int) -> Int {
        min(max(value, qualityRange.lowerBound), qualityRange.upperBound)
    }
}

struct MonitorOption: Identifiable, Equatable {
    let name: String
    let label: String
    let width: Int
    let height: Int
    let isPrimary: Bool
    let isVirtual: Bool
    var hz: Int = 0
    var modes: [PixelSize] = []

    var id: String { name }

    /// Windows 的 DeviceName 形如 `\\.\DISPLAY1`，界面里只显示 DISPLAY1。
    var shortName: String {
        name.replacingOccurrences(of: "\\\\.\\", with: "")
    }

    /// label 由 Windows 端生成（适配器名 + 分辨率 + 主屏/虚拟标记），优先直接使用。
    var title: String {
        if !label.isEmpty {
            return label
        }

        var parts = [shortName]
        if width > 0, height > 0 {
            parts.append("\(width)×\(height)")
        }
        if isPrimary {
            parts.append("主屏")
        }
        if isVirtual {
            parts.append("虚拟")
        }
        return parts.joined(separator: " · ")
    }
}

enum SettingsApplyState: Equatable {
    case idle
    case applying
    case succeeded
    case failed(String)
}

enum ConnectionState: Equatable {
    case idle
    case connecting
    case connected
    case reconnecting(attempt: Int, delay: TimeInterval)
    case failed(String)

    var isConnected: Bool {
        if case .connected = self { return true }
        return false
    }

    var isBusy: Bool {
        switch self {
        case .connecting, .reconnecting(_, _):
            return true
        default:
            return false
        }
    }

    var shortLabel: String {
        switch self {
        case .idle:
            return "未连接"
        case .connecting:
            return "正在连接"
        case .connected:
            return "已连接"
        case .reconnecting(let attempt, _):
            return "正在重连（第 \(attempt) 次）"
        case .failed:
            return "连接失败"
        }
    }
}

final class StreamClient: NSObject, ObservableObject {
    @Published private(set) var state: ConnectionState = .idle
    @Published private(set) var serverName = ""
    @Published private(set) var monitorName = ""
    @Published private(set) var videoSize: CGSize = .zero
    @Published private(set) var reconnectReason = ""
    @Published private(set) var address: ServerAddress?
    @Published private(set) var captureSettings = CaptureSettings()
    @Published private(set) var monitors: [MonitorOption] = []
    @Published private(set) var settingsApplyState: SettingsApplyState = .idle
    @Published private(set) var waitingForPicture = false
    @Published private(set) var usbStatus = "USB 未启动"
    @Published private(set) var linkLabel = ""
    @Published var autoHideToolbar = false
    let statsStore = StatsStore()
    let diagStore = DiagStore()
    let frames = FrameStore()
    private let usbServer: USBStreamServer
    private var usbEnabled = false
    private var usbSession: UUID?
    private var transport = "wifi"
    private var usbLossWork: DispatchWorkItem?
    private var settingsAckWork: DispatchWorkItem?
    private var usbReconnects = 0
    private var lastDiagSent: TimeInterval = 0
    private var warningCount = 0
    private var receivedWarnings = 0
    private var retriedFrame = false
    private var meter = PresentationMeter()
    private var renderMeter = RenderMeter()
    private var pin = ""
    private var task: URLSessionWebSocketTask?
    private var session: URLSession?
    private var pingTimer: Timer?
    private var monitorTimer: Timer?
    private var reconnectWork: DispatchWorkItem?
    private var connectTimeoutWork: DispatchWorkItem?
    private var reconnectAttempt = 0
    private var hasConnectedOnce = false
    private var manualDisconnect = false
    private var suspended = false
    private var resumeAfterForeground = false
    private var pendingSettings: PendingSettings?
    private var nextRequestID = Int.random(in: 1...800_000_000)
    private var lastTrialRequest: Int?
    private var supportsDisplayModes = false
    private let sendQueue = DispatchQueue(label: "com.padscreen.ws.send", qos: .userInitiated)
    private let receiveQueue = DispatchQueue(label: "com.padscreen.ws.receive", qos: .userInitiated)
    var isWired: Bool { transport == "usb" && usbSession != nil }
    var canAutoConnect: Bool { !manualDisconnect && !suspended && state == .idle }
    var canApply: Bool { state.isConnected && !suspended && (transport == "usb" ? usbSession != nil : task != nil) }

    private struct PendingSettings {
        let rid: Int
        let requested: CaptureSettings
        let requestedMode: PixelSize?
        var expected: PixelSize?
        var confirmation: String?
        var sentConfirmation = false
    }

    override convenience init() {
        self.init(usbServer: USBStreamServer())
    }

    init(usbServer: USBStreamServer) {
        self.usbServer = usbServer
        super.init()
        frames.onPresented = { [weak self] size in self?.presented(size) }
        let inbox = frames
        frames.onAVCControl = { [weak usbServer] token, command in
            usbServer?.sendText("{\"t\":\"\(command)\"}", session: token)
        }
        frames.onVideoTiming = { [weak usbServer] token, n, delay in
            usbServer?.sendText("{\"t\":\"presented\",\"n\":\(n),\"us\":\(delay)}", session: token)
        }
        usbServer.onVideo = { token, frame, patch, n, arrival in
            inbox.enqueueVideo(frame, from: token, patch: patch, wireID: n, arrival: arrival)
        }
        usbServer.onPointer = { token, pointer in inbox.enqueuePointer(pointer, from: token) }
        usbServer.onFrame = { token, frame in
            inbox.enqueue(frame, from: token)
        }
        usbServer.onText = { [weak self] token, text in
            DispatchQueue.main.async { [weak self] in
                guard let self, self.usbSession == token, !self.suspended, self.transport == "usb" else { return }
                self.handleText(text)
            }
        }
        usbServer.onStateChange = { [weak self] token, status in
            DispatchQueue.main.async { [weak self] in self?.usbState(token, status: status) }
        }
    }

    deinit {
        pingTimer?.invalidate()
        monitorTimer?.invalidate()
        reconnectWork?.cancel()
        connectTimeoutWork?.cancel()
        settingsAckWork?.cancel()
        usbLossWork?.cancel()
        usbServer.stop()
        session?.invalidateAndCancel()
    }

    func startUSB(automatic: Bool = false) {
        guard !suspended, !automatic || !manualDisconnect else { return }
        manualDisconnect = false
        if !usbEnabled { usbStatus = "USB 启动中…" }
        usbEnabled = true
        usbServer.start(panelHz: UIScreen.main.maximumFramesPerSecond, renewIfIdle: !automatic)
    }

    func memoryWarning() {
        warningCount &+= 1
        frames.flush()
        videoSize = .zero
    }

    private func usbState(_ token: UUID?, status: String) {
        guard usbEnabled, !manualDisconnect, !suspended else { return }
        usbStatus = status
        if let token {
            guard token != usbSession else { return }
            if transport == "usb" && hasConnectedOnce { usbReconnects &+= 1 }
            cancelPendingReconnect()
            usbLossWork?.cancel()
            usbLossWork = nil
            stopTimers()
            teardownSocket()
            abortSettings("连接已更新，请重新确认设置。")
            resetVideo(token)
            usbSession = token
            transport = "usb"
            hasConnectedOnce = true
            reconnectAttempt = 0
            reconnectReason = ""
            linkLabel = "USB 数据线"
            state = .connected
            startMonitorTimer()
        } else if usbSession != nil && transport == "usb" {
            usbSession = nil
            stopTimers()
            abortSettings("USB 连接已中断，请在恢复后确认。")
            waitForUSB()
        }
    }

    private func resetVideo(_ token: UUID?) {
        frames.activate(token)
        meter = PresentationMeter()
        renderMeter = RenderMeter()
        videoSize = .zero
        retriedFrame = false
        lastDiagSent = 0
        supportsDisplayModes = false
        lastTrialRequest = nil
        statsStore.value = StreamStats()
        if token != nil {
            monitors = []
            monitorName = ""
        }
    }

    private func waitForUSB() {
        usbLossWork?.cancel()
        resetVideo(nil)
        usbStatus = "正在等待 Windows 重新连接…"
        state = .reconnecting(attempt: 1, delay: 0)
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.usbSession == nil, self.transport == "usb",
                  !self.suspended, !self.manualDisconnect else { return }
            self.state = .failed("USB 暂未恢复，请检查数据线及电脑端。连接恢复后会自动继续。")
        }
        usbLossWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 12, execute: work)
    }

    func retryStream() {
        guard !suspended else { return }
        if transport == "usb" {
            if let token = usbSession { usbServer.reconnect(session: token) }
            else { startUSB(); waitForUSB() }
        } else if let address {
            connect(address: address, pin: pin)
        }
    }

    // MARK: 地址解析

    /// 接受 `192.168.1.8`、`192.168.1.8:8765`、`http://192.168.1.8:8765`、
    /// `ws://192.168.1.8:8765/ws?pin=1234` 等写法，提取 host 与端口。
    static func parseAddress(_ raw: String) -> ServerAddress? {
        var text = raw.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !text.isEmpty else { return nil }

        if !text.contains("://") {
            text = "http://" + text
        }

        guard let components = URLComponents(string: text),
              let rawHost = components.host else {
            return nil
        }

        let host = rawHost.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !host.isEmpty else { return nil }

        let port = components.port ?? 8765
        guard port > 0, port <= 65535 else { return nil }

        let path = components.path
        if !path.isEmpty, path != "/", path != "/ws" {
            return nil
        }

        if !host.contains(":") {
            let pattern = "^[A-Za-z0-9](?:[A-Za-z0-9._-]{0,251}[A-Za-z0-9])?$"
            guard host.range(of: pattern, options: .regularExpression) != nil else {
                return nil
            }
        }

        return ServerAddress(host: host, port: port)
    }

    private func makeURL() -> URL? {
        guard let address = address else { return nil }

        var components = URLComponents()
        components.scheme = "ws"
        components.host = address.host
        components.port = address.port
        components.path = "/ws"
        components.queryItems = [
            URLQueryItem(name: "pin", value: pin),
            URLQueryItem(name: "client", value: "ios")
        ]
        return components.url
    }

func connect(address: ServerAddress, pin: String) {
        guard !suspended, usbSession == nil else { return }
        guard pin.count == 4, pin.allSatisfy({ $0.isNumber }) else {
            state = .failed("PIN 需要是 4 位数字。")
            return
        }
        self.address = address
        self.pin = pin
        manualDisconnect = false
        resumeAfterForeground = false
        hasConnectedOnce = false
        reconnectAttempt = 0
        reconnectReason = ""
        serverName = ""
        captureSettings = CaptureSettings()
        abortSettings(nil)
        usbLossWork?.cancel()
        usbLossWork = nil
        transport = "wifi"
        cancelPendingReconnect()
        stopTimers()
        state = .connecting
        startConnection()
    }

    func disconnect() {
        if canApply { send(["t": "release"]) }
        manualDisconnect = true
        resumeAfterForeground = false
        usbEnabled = false
        usbLossWork?.cancel()
        usbLossWork = nil
        usbSession = nil
        usbServer.stop()
        usbStatus = "USB 已停止，轻点重新监听"
        linkLabel = ""
        cancelPendingReconnect()
        stopTimers()
        teardownSocket()
        abortSettings(nil)
        resetVideo(nil)
        reconnectReason = ""
        state = .idle
    }

    func suspendForBackground() {
        guard !suspended else { return }
        if canApply { send(["t": "release"]) }
        resumeAfterForeground = !manualDisconnect && (state.isConnected || state.isBusy || (transport == "usb" && hasConnectedOnce))
        suspended = true
        usbLossWork?.cancel()
        usbLossWork = nil
        usbSession = nil
        usbServer.stop()
        cancelPendingReconnect()
        stopTimers()
        teardownSocket()
        abortSettings(nil)
        resetVideo(nil)
        if resumeAfterForeground { state = .idle }
    }

    func resumeAfterBackground() {
        // The system pairing sheet can go inactive → active without a background event.
        // Repair only the USB listener. Do not restart the current video stream.
        guard suspended else {
            if usbEnabled && !manualDisconnect && usbSession == nil {
                usbServer.start(panelHz: UIScreen.main.maximumFramesPerSecond, renewIfIdle: true)
            }
            return
        }
        suspended = false
        guard !manualDisconnect else { return }
        if usbEnabled { usbServer.start(panelHz: UIScreen.main.maximumFramesPerSecond) }
        guard resumeAfterForeground else { return }
        resumeAfterForeground = false
        reconnectAttempt = 0
        if transport == "usb" { waitForUSB() }
        else {
            state = .reconnecting(attempt: 1, delay: 0)
            startConnection()
        }
    }

    private func startConnection() {
        guard !suspended, !manualDisconnect, usbSession == nil else { return }
        guard let url = makeURL() else { handleLoss("无法生成 Windows 连接地址。"); return }
        teardownSocket()
        let configuration = URLSessionConfiguration.ephemeral
        configuration.timeoutIntervalForRequest = 12
        configuration.waitsForConnectivity = false
        configuration.urlCache = nil
        let queue = OperationQueue()
        queue.maxConcurrentOperationCount = 1
        queue.qualityOfService = .userInitiated
        let bridge = WebSocketBridge()
        bridge.owner = self
        let newSession = URLSession(configuration: configuration, delegate: bridge, delegateQueue: queue)
        session = newSession
        let socket = newSession.webSocketTask(with: url)
        socket.maximumMessageSize = USBPacketReader.maxJPEG
        task = socket
        let token = UUID()
        resetVideo(token)
        scheduleConnectTimeout(for: socket)
        socket.resume()
        receiveNext(on: socket, token: token)
    }

    private func scheduleConnectTimeout(for task: URLSessionWebSocketTask) {
        connectTimeoutWork?.cancel()

        let work = DispatchWorkItem { [weak self] in
            guard let self,
                  self.task === task,
                  !self.state.isConnected else {
                return
            }
            self.handleLoss("连接超时：请确认设备与电脑在同一局域网，且 Windows 端已打开 PadScreen。")
        }
        connectTimeoutWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 12, execute: work)
    }

    private func teardownSocket() {
        connectTimeoutWork?.cancel()
        connectTimeoutWork = nil

        let oldTask = task
        task = nil
        oldTask?.cancel(with: .goingAway, reason: nil)
        session?.invalidateAndCancel()
        session = nil
    }

    private func cancelPendingReconnect() {
        reconnectWork?.cancel()
        reconnectWork = nil
    }

    fileprivate func handleOpen(_ task: URLSessionWebSocketTask) {
        guard self.task === task else { return }

        connectTimeoutWork?.cancel()
        connectTimeoutWork = nil

        // USB 已经建立时，Wi-Fi 的迟到回调不能再把 transport 抢回 wifi。
        if transport == "usb" && state.isConnected {
            self.task = nil
            task.cancel(with: .goingAway, reason: nil)
            return
        }

        guard !state.isConnected else { return }

        hasConnectedOnce = true
        reconnectAttempt = 0
        reconnectReason = ""
        state = .connected
        transport = "wifi"
        linkLabel = "Wi‑Fi"
        startPingTimer()
        startMonitorTimer()
    }

    fileprivate func handleClose(_ task: URLSessionWebSocketTask,
                             code: URLSessionWebSocketTask.CloseCode) {
        guard self.task === task else { return }

        switch code {
        case .normalClosure, .goingAway:
            handleLoss("Windows 端已断开连接。")
        case .policyViolation:
            handleLoss("连接被 Windows 端拒绝（PIN 不正确或连接数已满）。")
        case .internalServerError:
            handleLoss("Windows 端发生内部错误，请重启 PadScreen。")
        default:
            handleLoss("连接已断开（代码 \(code.rawValue)）。")
        }
    }

    private func handleLoss(_ reason: String) {
        guard !manualDisconnect, !suspended else { return }
        // USB 会话中 Wi-Fi 的迟到 close/错误不能打断当前投屏。
        if transport == "usb" && state.isConnected { return }

        abortSettings("连接已断开，请在恢复后确认设置。")
        resetVideo(nil)
        stopTimers()
        connectTimeoutWork?.cancel()
        connectTimeoutWork = nil
        teardownSocket()
        linkLabel = ""

        if !hasConnectedOnce {
            reconnectReason = ""
            state = .failed(reason)
            return
        }

        reconnectReason = reason
        scheduleReconnect()
    }

    private func scheduleReconnect() {
        guard reconnectWork == nil else { return }

        let attempt = reconnectAttempt + 1
        reconnectAttempt = attempt

        let delay = Self.backoffDelay(attempt: attempt)
        state = .reconnecting(attempt: attempt, delay: delay)

        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            self.reconnectWork = nil
            guard !self.manualDisconnect, !self.suspended else { return }
            self.startConnection()
        }
        reconnectWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + delay, execute: work)
    }

    /// 1s、2s、4s、8s，之后最长 15s。
    static func backoffDelay(attempt: Int) -> TimeInterval {
        let table: [TimeInterval] = [1, 2, 4, 8, 15]
        let index = min(max(attempt, 1), table.count) - 1
        return table[index]
    }

    // MARK: 心跳 / 超时

    private func startPingTimer() {
        pingTimer?.invalidate()

        pingTimer = Timer.scheduledTimer(withTimeInterval: 10.0, repeats: true) { [weak self] _ in
            guard let self,
                  self.state.isConnected,
                  let task = self.task else {
                return
            }

            task.sendPing { [weak self] error in
                guard let self, let error = error else { return }
                DispatchQueue.main.async {
                    guard self.task === task else { return }
                    self.handleLoss("网络心跳失败：\(error.localizedDescription)")
                }
            }
        }
    }

    private func startMonitorTimer() {
        monitorTimer?.invalidate()
        let timer = Timer(timeInterval: 1.0, repeats: true) { [weak self] _ in self?.checkVideo() }
        monitorTimer = timer
        RunLoop.main.add(timer, forMode: .common)
    }

    private func checkVideo() {
        guard canApply else { return }
        let m = frames.metrics()
        let now = FrameStore.clock
        if !m.video { meter = PresentationMeter(); renderMeter = RenderMeter() }
        let displayed = m.video ? meter.sample(shown: m.shown, at: now) : nil
        let render = m.video ? renderMeter.sample(m.render, at: now) : nil
        statsStore.value.presentedFPS = displayed
        // Render diagnostics in the viewer's current language, independently of frame delivery.
        diagStore.value = { [usbReconnects] language in
            let stage = m.video ? String(format: language.text("H.264 · 收帧到显示 %.1f ms"), m.receiveToPresentMs) : "JPEG"
            var details = String(format: language.text("%@ · 解码 %.1f ms · 丢弃 %ld · 无效帧 %ld · 重连 %ld"),
                                     stage, m.decodeMs, m.dropped, m.invalid, usbReconnects)
            if m.video, let render, render.commitDisplay >= 0 {
                let mode = m.render.driver == "direct" ? language.text("即时") : language.text("刷新同步")
                details += String(format: language.text("\n%@ · 解码后到提交 %.1f ms · 提交到显示 %.1f ms · 跳过 %ld 帧"),
                                          mode, render.decodeCommit, render.commitDisplay, render.skipped)
            }
            return details
        }
        if m.video || now - lastDiagSent >= 2 || warningCount != receivedWarnings {
            lastDiagSent = now
            receivedWarnings = warningCount
            send(["t": "diag", "displayFPS": displayed ?? -1, "gapP95": m.gapP95, "gapMax": m.gapMax, "decode": m.decodeMs,
                  "linkFPS": render?.linkFPS ?? -1, "renderSkipped": render?.skipped ?? -1,
                  "renderWait": render?.waitMs ?? -1, "driver": m.render.driver,
                  "decodeCommit": render?.decodeCommit ?? -1, "commitDisplay": render?.commitDisplay ?? -1,
                  "displayOver25": render?.displayOver25 ?? -1,
                  "screenHz": UIScreen.main.maximumFramesPerSecond,
                  "lowPower": ProcessInfo.processInfo.isLowPowerModeEnabled,
                  "thermal": ProcessInfo.processInfo.thermalState.rawValue,
                  "present": m.presentMs, "rxToDisplay": m.receiveToPresentMs,
                  "dropped": m.dropped, "reconnects": usbReconnects,
                  "shown": m.shown, "invalid": m.invalid, "displayAgeMs": Int(m.displayAge * 1000),
                  "memoryWarnings": warningCount, "decoderRestarts": m.restarts])
        }
        switch StreamHealth.evaluate(m, recoveredOnce: retriedFrame, changingDisplay: pendingSettings?.requestedMode != nil) {
        case .healthy: break
        case .resetFrames:
            retriedFrame = true
            frames.flush(clearImage: false, recoverDecoder: true)
            diagStore.value = { $0.text("收到数据但画面未更新，正在重新解码…") }
        case .reconnect:
            if let token = usbSession {
                usbStatus = "画面停滞，正在重新连接…"
                usbServer.reconnect(session: token)
            } else {
                handleLoss("投屏画面未更新，正在重新连接。")
            }
        }
    }

    private func stopTimers() {
        pingTimer?.invalidate()
        pingTimer = nil
        monitorTimer?.invalidate()
        monitorTimer = nil
    }

    // Never put a closure retaining each incoming JPEG onto the main queue.
    private func receiveNext(on socket: URLSessionWebSocketTask, token: UUID) {
        receiveQueue.async { [weak self, weak socket] in
            guard let self, let socket else { return }
            socket.receive { [weak self, weak socket] result in
                guard let self, let socket else { return }
                switch result {
                case .success(let message):
                    switch message {
                    case .data(let data): self.frames.enqueue(data, from: token)
                    case .string(let text):
                        if text.utf8.count <= USBPacketReader.maxJSON {
                            DispatchQueue.main.async { [weak self, weak socket] in
                                guard let self, let socket, self.task === socket, !self.suspended else { return }
                                self.handleOpen(socket)
                                self.handleText(text)
                            }
                        }
                    @unknown default: break
                    }
                    self.receiveNext(on: socket, token: token)
                case .failure(let error):
                    DispatchQueue.main.async { [weak self, weak socket] in
                        guard let self, let socket, self.task === socket else { return }
                        let status = (socket.response as? HTTPURLResponse)?.statusCode
                        if status == 401 || status == 403 || (!self.hasConnectedOnce && Self.isHandshakeRejection(error)) {
                            self.handleLoss("Windows 拒绝连接，请核对 PIN 和本地网络权限。")
                        } else {
                            self.handleLoss(Self.readableMessage(for: error))
                        }
                    }
                }
            }
        }
    }

    // One parser for USB and Wi-Fi. All mutable session and UI state is main-thread only.
    func handleText(_ text: String) {
        guard text.utf8.count <= USBPacketReader.maxJSON,
              let object = try? JSONSerialization.jsonObject(with: Data(text.utf8)),
              let dict = object as? [String: Any], let type = dict["t"] as? String else { return }
        switch type {
        case "hello", "displays":
            if type == "hello" {
                serverName = StreamWire.name(dict["name"]) ?? "Windows"
                supportsDisplayModes = StreamWire.flag((dict["features"] as? [String: Any])?["displayModes"])
            }
            var values = (dict["settings"] as? [String: Any]) ?? [:]
            if let monitor = StreamWire.name(dict["monitor"]) { values["display"] = monitor }
            let options = StreamWire.monitors(dict["monitors"])
            if options != monitors { monitors = options }
            updateSettings(values)
        case "stats":
            var value = StreamStats()
            value.fps = StreamWire.number(dict["fps"]) ?? 0
            value.mbps = StreamWire.number(dict["mbps"]) ?? 0
            value.quality = StreamWire.integer(dict["quality"]) ?? 0
            value.latencyMs = StreamWire.integer(dict["ms"]) ?? 0
            value.avc = StreamWire.flag(dict["avc"])
            if value.avc { value.presentedFPS = statsStore.value.presentedFPS }
            value.clients = StreamWire.integer(dict["clients"]) ?? 0
            statsStore.value = value
        case "settings":
            updateSettings(dict)
        case "settings_ack":
            receiveSettingsAck(dict)
        case "display_confirmed":
            guard let pending = pendingSettings, pending.sentConfirmation,
                  StreamWire.integer(dict["rid"]) == pending.rid else { return }
            if StreamWire.flag(dict["ok"]) {
                lastTrialRequest = nil
                succeedSettings()
            } else {
                abortSettings("屏幕状态已改变，未能确认新尺寸，请刷新。")
            }
            refreshDisplays()
        case "display_reverted":
            guard let rid = StreamWire.integer(dict["rid"]), rid == lastTrialRequest else { return }
            lastTrialRequest = nil
            abortSettings(nil)
            settingsApplyState = .failed((dict["error"] as? String) ?? "未能确认新尺寸，已请求恢复。")
            refreshDisplays()
        default: break
        }
    }

    private func updateSettings(_ values: [String: Any]) {
        let next = StreamWire.settings(values, base: captureSettings, monitors: monitors)
        if next.display != captureSettings.display {
            frames.flush()
            videoSize = .zero
        }
        if next != captureSettings { captureSettings = next }
        let short = next.display.replacingOccurrences(of: "\\\\.\\", with: "")
        if short != monitorName { monitorName = short }
        if !next.display.isEmpty, !monitors.contains(where: { $0.name == next.display }),
           !supportsDisplayModes, canApply {
            // An older server supports no live list query. Ask for a fresh
            // handshake explicitly from the refresh button instead.
            diagStore.value = { $0.text("显示器列表已变更，轻点刷新重新连接。") }
        }
    }

    func refreshDisplays(reconnectLegacy: Bool = false) {
        guard canApply, pendingSettings == nil else { return }
        if supportsDisplayModes { send(["t": "get_displays"]) }
        else if reconnectLegacy { retryStream() }
    }

    func applySettings(_ draft: DisplayDraft) {
        guard canApply, pendingSettings == nil else { return }
        nextRequestID = nextRequestID >= 999_999_999 ? 1 : nextRequestID + 1
        let rid = nextRequestID
        guard let body = draft.request(monitors: monitors, rid: rid),
              body["virtualMode"] == nil || supportsDisplayModes else {
            settingsApplyState = .failed("显示器或分辨率不可用，请刷新后重新选择。")
            return
        }
        let resize = body["virtualMode"] != nil
        pendingSettings = PendingSettings(rid: rid, requested: draft.settings, requestedMode: resize ? draft.virtualSize : nil)
        settingsApplyState = .applying
        waitingForPicture = false
        send(["t": "release"])
        send(body)
        scheduleSettingsTimeout(rid, after: resize ? 12 : 6)
    }

    private func receiveSettingsAck(_ values: [String: Any]) {
        guard var pending = pendingSettings, pending.expected == nil else { return }
        let rid = StreamWire.integer(values["rid"])
        if supportsDisplayModes || rid != nil {
            guard rid == pending.rid else { return }
        }
        guard StreamWire.flag(values["ok"]) else {
            abortSettings((values["error"] as? String) ?? "Windows 未能应用设置。")
            refreshDisplays()
            return
        }
        let actual = StreamWire.settings(values, base: captureSettings, monitors: monitors)
        guard actual.display == pending.requested.display, actual.mode == pending.requested.mode,
              actual.fps == pending.requested.fps, actual.maxw == pending.requested.maxw,
              actual.quality == pending.requested.quality else {
            updateSettings(values)
            abortSettings("电脑返回的设置与所选内容不同，请刷新显示器。")
            refreshDisplays()
            return
        }
        updateSettings(values)
        if let size = pending.requestedMode {
            guard let key = StreamWire.name(values["confirm"]),
                  StreamWire.integer(values["sw"]) == size.width, StreamWire.integer(values["sh"]) == size.height else {
                abortSettings("电脑没有确认所选的虚拟屏尺寸。")
                refreshDisplays()
                return
            }
            pending.confirmation = key
            pending.expected = size
            pendingSettings = pending
            lastTrialRequest = pending.rid
            waitingForPicture = true
            frames.flush()
            videoSize = .zero
            scheduleSettingsTimeout(pending.rid, after: 17)
        } else if supportsDisplayModes,
                  let w = StreamWire.integer(values["w"]), (1...4096).contains(w),
                  let h = StreamWire.integer(values["h"]), (1...8192).contains(h) {
            // A width limit alone can also change the encoded picture. Do not
            // report success based on the requested limit or the last JPEG.
            pending.expected = PixelSize(w, h)
            pendingSettings = pending
            waitingForPicture = true
            frames.flush(clearImage: false)
            scheduleSettingsTimeout(pending.rid, after: 8)
        } else {
            succeedSettings()
        }
    }

    private func presented(_ size: CGSize) {
        retriedFrame = false
        if size != videoSize { videoSize = size }
        guard var pending = pendingSettings,
              let expected = pending.expected, !pending.sentConfirmation, canApply,
              expected.size == size, captureSettings.display == pending.requested.display else { return }
        guard let key = pending.confirmation else {
            succeedSettings()
            refreshDisplays()
            return
        }
        pending.sentConfirmation = true
        pendingSettings = pending
        send(["t": "confirm_display", "rid": pending.rid, "confirm": key,
              "w": expected.width, "h": expected.height])
    }

    private func scheduleSettingsTimeout(_ rid: Int, after: TimeInterval) {
        settingsAckWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.pendingSettings?.rid == rid else { return }
            self.abortSettings("尚未确认设置，请检查电脑上的实际画面和显示器列表。")
            self.refreshDisplays()
        }
        settingsAckWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + after, execute: work)
    }

    private func abortSettings(_ message: String?) {
        settingsAckWork?.cancel()
        settingsAckWork = nil
        let wasApplying = pendingSettings != nil
        pendingSettings = nil
        waitingForPicture = false
        if let message, wasApplying { settingsApplyState = .failed(message) }
        else if message == nil || settingsApplyState == .succeeded { settingsApplyState = .idle }
    }

    private func succeedSettings() {
        abortSettings(nil)
        settingsApplyState = .succeeded
    }

    func clearSettingsFeedback() {
        if pendingSettings == nil && settingsApplyState != .idle { settingsApplyState = .idle }
    }

    // MARK: 发送输入事件（不阻塞主线程）

    func sendMove(x: Double, y: Double) {
        send(["t": "move", "x": x, "y": y])
    }

    func sendDown(x: Double, y: Double) {
        send(["t": "down", "x": x, "y": y, "button": "left"])
    }

    func sendUp(x: Double, y: Double) {
        send(["t": "up", "x": x, "y": y, "button": "left"])
    }

    func sendClick(x: Double, y: Double, button: String) {
        send(["t": "click", "x": x, "y": y, "button": button])
    }

    /// 在 Windows 当前光标位置点击（触控板模式用）。
    func sendClickCurrent(button: String) {
        send(["t": "click", "button": button])
    }

    func sendRemoteMove(dx: Double, dy: Double) {
        send(["t": "rmove", "dx": dx, "dy": dy])
    }

    func sendScroll(dy: Double) {
        send(["t": "scroll", "dx": 0, "dy": dy])
    }

    private func send(_ payload: [String: Any]) {
        guard canApply, JSONSerialization.isValidJSONObject(payload),
              let data = try? JSONSerialization.data(withJSONObject: payload),
              let text = String(data: data, encoding: .utf8) else { return }
        if let token = usbSession, transport == "usb" {
            usbServer.sendText(text, session: token)
        } else if let socket = task {
            sendQueue.async { [weak self, weak socket] in
                socket?.send(.string(text)) { [weak self, weak socket] error in
                    guard let error else { return }
                    DispatchQueue.main.async { [weak self, weak socket] in
                        guard let self, let socket, self.task === socket else { return }
                        self.handleLoss(Self.readableMessage(for: error))
                    }
                }
            }
        }
    }

    // MARK: 错误文案

    /// 首次握手阶段，服务端可能不发 401 而是直接断开（例如 PIN 校验失败）。
    private static func isHandshakeRejection(_ error: Error) -> Bool {
        guard let urlError = error as? URLError else { return false }
        switch urlError.code {
        case .networkConnectionLost, .badServerResponse, .cannotParseResponse:
            return true
        default:
            return false
        }
    }

    static func readableMessage(for error: Error) -> String {
        if let urlError = error as? URLError {
            switch urlError.code {
            case .timedOut:
                return "连接超时：请确认 Windows 端 PadScreen 已启动，且地址填写正确。"
            case .cannotFindHost:
                return "找不到这台电脑：请检查 IP 地址是否输入正确。"
            case .cannotConnectToHost:
                return "无法连接：请确认端口 8765 已开放，且设备与电脑在同一局域网（Wi-Fi 或有线）。"
            case .networkConnectionLost:
                return "网络连接已断开，请检查 Wi-Fi 或 USB-C 以太网连接。"
            case .notConnectedToInternet:
                return "设备当前没有连接网络。"
            case .badServerResponse:
                return "PIN 不正确，或 Windows 端拒绝了连接。"
            case .appTransportSecurityRequiresSecureConnection:
                return "系统阻止了局域网明文连接，请检查 Info.plist 中的 ATS 设置。"
            case .secureConnectionFailed, .serverCertificateUntrusted:
                return "安全连接失败。PadScreen 只使用局域网明文连接。"
            case .cancelled:
                return "连接已取消。"
            default:
                return "连接失败（错误 \(urlError.code.rawValue)）：\(urlError.localizedDescription)"
            }
        }

        let nsError = error as NSError
        if nsError.domain == NSURLErrorDomain {
            switch nsError.code {
            case URLError.Code.timedOut.rawValue:
                return "连接超时：请确认 Windows 端 PadScreen 已启动，且地址填写正确。"
            case URLError.Code.badServerResponse.rawValue:
                return "PIN 不正确，或 Windows 端拒绝了连接。"
            case URLError.Code.cannotConnectToHost.rawValue:
                return "无法连接：请确认端口 8765 已开放，且两台设备在同一局域网（Wi-Fi 或有线）。"
            default:
                break
            }
        }

        return "连接失败：\(error.localizedDescription)"
    }
}

// URLSession retains its delegate. Do not keep the client and decoder alive
// after the scene has closed.
private final class WebSocketBridge: NSObject, URLSessionWebSocketDelegate, @unchecked Sendable {
    weak var owner: StreamClient?
    func urlSession(_ session: URLSession, webSocketTask task: URLSessionWebSocketTask,
                    didOpenWithProtocol protocolName: String?) {
        DispatchQueue.main.async { [weak self] in self?.owner?.handleOpen(task) }
    }
    func urlSession(_ session: URLSession, webSocketTask task: URLSessionWebSocketTask,
                    didCloseWith code: URLSessionWebSocketTask.CloseCode, reason: Data?) {
        DispatchQueue.main.async { [weak self] in self?.owner?.handleClose(task, code: code) }
    }
}
