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

struct StreamStats: Equatable {
    var fps: Double = 0
    var mbps: Double = 0
    var quality: Int = 0
    var latencyMs: Int = 0
    var clients: Int = 0
}

/// 独立的 ObservableObject：stats 每 1 秒变一次，单独观察它，
/// 避免 StreamView 整棵视图树跟着 1Hz 重绘，造成每几秒一次的卡顿。
final class StatsStore: ObservableObject {
    @Published var value = StreamStats()
}

final class DiagStore: ObservableObject {
    @Published var value = "解码 — ms · 掉帧 0 · 重连 0"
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
    /// 服务端协议允许的取值；Windows 端 UI 也是这四档。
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
        fpsOptions.min(by: { abs($0 - value) < abs($1 - value) }) ?? 30
    }

    static func nearestMaxw(_ value: Int) -> Int {
        maxwOptions.min(by: { abs($0 - value) < abs($1 - value) }) ?? 1920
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

/// 只把最新一帧交给 UIView，避免 SwiftUI 在 30fps 下反复刷新整棵视图树。
/// push 可在解码队列调用；主线程最多排队一个更新，防止主线程卡顿时堆积整屏 UIImage。
final class FrameStore {
    let images = PassthroughSubject<UIImage, Never>()
    private let lock = NSLock()
    private var latest: UIImage?
    private var scheduled = false
    private var scheduledAt = 0.0
    /// 解码完成到主线程真正执行的排队延迟（ms）；用于定位主线程卡顿。
    private(set) var lastPresentDelayMs = 0.0

    var current: UIImage? {
        lock.lock(); defer { lock.unlock() }
        return latest
    }

    func push(_ image: UIImage) {
        lock.lock()
        latest = image
        if scheduled {
            lock.unlock()
            return
        }
        scheduled = true
        scheduledAt = CFAbsoluteTimeGetCurrent()
        lock.unlock()

        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.lock.lock()
            let image = self.latest
            self.scheduled = false
            let delay = (CFAbsoluteTimeGetCurrent() - self.scheduledAt) * 1000.0
            self.lock.unlock()
            self.lastPresentDelayMs = delay
            if let image { self.images.send(image) }
        }
    }
}

// MARK: - WebSocket 客户端

final class StreamClient: NSObject, ObservableObject {
    // MARK: 对外状态

    @Published private(set) var state: ConnectionState = .idle
    @Published private(set) var serverName: String = ""
    @Published private(set) var monitorName: String = ""
    @Published private(set) var videoSize: CGSize = .zero
    let statsStore = StatsStore()
    /// 内部读取用；视图不要直接观察这个属性（观察 statsStore）。
    var stats: StreamStats { statsStore.value }
    @Published private(set) var reconnectReason: String = ""
    @Published private(set) var address: ServerAddress?

    // 推流设置：来自 hello 的 settings/monitors，以及 settings/settings_ack 广播。
    @Published private(set) var captureSettings = CaptureSettings()
    @Published private(set) var monitors: [MonitorOption] = []
    @Published private(set) var settingsApplyState: SettingsApplyState = .idle
    @Published private(set) var usbStatus: String = "USB 未启动"
    @Published private(set) var linkLabel: String = ""
    // 默认关闭：自动改分辨率会触发服务端重配，反而可能造成“每隔几秒顿一下”。
    // 需要时在设置-诊断里手动打开。
    @Published var autoAdaptive = false
    @Published var autoHideToolbar = false
    let diagStore = DiagStore()

    let frames = FrameStore()

    // USB 数据线直连：iPad 作为 TCP 服务端，Windows 通过 iproxy 连接。
    private let usbServer = USBStreamServer()
    private var usbEnabled = false
    private var usbConnected = false
    private var transport = "wifi"
    private var usbLossWork: DispatchWorkItem?
    private var settingsAckWork: DispatchWorkItem?
    private var lastUsbRecovery = Date.distantPast
    private let perfLock = NSLock()
    private var decodeMsLast: Double = 0
    private var droppedFrames = 0
    private var usbReconnects = 0
    private var autoMax = 0
    private var decodeSlowStreak = 0
    private var decodeFastStreak = 0
    private var lastAdaptAt = Date.distantPast
    private var lastDiagSent = Date.distantPast

    // MARK: 私有状态（全部在主线程读写）

    private var pin: String = ""
    private var task: URLSessionWebSocketTask?
    private var session: URLSession!

    private var pingTimer: Timer?
    private var monitorTimer: Timer?
    private var reconnectWork: DispatchWorkItem?
    private var connectTimeoutWork: DispatchWorkItem?

    private var reconnectAttempt = 0
    private var hasConnectedOnce = false
    private var manualDisconnect = false
    private var suspended = false
    private var resumeAfterForeground = false
    private var lastFrameAt = Date()
    private let frameTimeLock = NSLock()
    private var gapRing: [Double] = []
    private var gapP95: Double = 0
    private var gapMax: Double = 0

    private let receiveQueue = DispatchQueue(label: "com.padscreen.ws.receive")
    private let sendQueue = DispatchQueue(label: "com.padscreen.ws.send")
    private let decodeQueue = DispatchQueue(label: "com.padscreen.jpeg.decode", qos: .userInitiated)

    // 只保留最新帧：pendingFrame 被新帧覆盖，解码循环自然丢旧帧。
    private let frameLock = NSLock()
    private var pendingFrame: Data?
    private var isDecoding = false

    // MARK: 生命周期

    override init() {
        super.init()

        let configuration = URLSessionConfiguration.default
        configuration.timeoutIntervalForRequest = 12
        configuration.waitsForConnectivity = false
        configuration.requestCachePolicy = .reloadIgnoringLocalCacheData

        let queue = OperationQueue()
        queue.name = "com.padscreen.urlsession"
        queue.maxConcurrentOperationCount = 1
        queue.qualityOfService = .userInitiated

        session = URLSession(configuration: configuration, delegate: self, delegateQueue: queue)

        usbServer.onFrame = { [weak self] data in
            guard let self else { return }
            // 解码入队不经过主线程；否则 60fps 下 SwiftUI 主线程会被一帧一帧拖慢。
            self.markFrameReceived()
            self.enqueueFrame(data)
            DispatchQueue.main.async { [weak self] in
                guard let self else { return }
                if !self.state.isConnected { self.handleUSBOpen() }
            }
        }
        usbServer.onText = { [weak self] text in
            DispatchQueue.main.async { self?.handleUSBText(text) }
        }
        usbServer.onStateChange = { [weak self] connected, status in
            DispatchQueue.main.async {
                guard let self else { return }
                self.usbStatus = status
                self.usbConnected = connected
                if connected {
                    self.usbLossWork?.cancel()
                    self.usbLossWork = nil
                    self.handleUSBOpen()
                } else if self.transport == "usb", self.state.isConnected {
                    // 瞬时断线很常见（iproxy 重连、USB 电源抖动）。先等 3 秒，
                    // 期间恢复就不要弹“已断开”，避免画面闪一下又回来。
                    self.usbLossWork?.cancel()
                    let work = DispatchWorkItem { [weak self] in
                        guard let self, !self.usbConnected, self.transport == "usb", self.state.isConnected else { return }
                        self.state = .failed("USB 已断开，请重新插上数据线")
                    }
                    self.usbLossWork = work
                    DispatchQueue.main.asyncAfter(deadline: .now() + 3.0, execute: work)
                }
            }
        }
    }

    /// 启动 USB 监听；RootView 出现时调用一次。插线后 Windows 端会自动连接。
    func startUSB() {
        // 返回连接页后允许 USB 重新自动连接；manualDisconnect 只用于停止 Wi-Fi 重连。
        manualDisconnect = false
        suspended = false
        if usbEnabled {
            usbServer.start()
            return
        }
        usbEnabled = true
        usbStatus = "USB 启动中…"
        usbServer.start()
    }

    func stopUSB() {
        usbEnabled = false
        usbServer.stop()
        usbConnected = false
        usbStatus = "USB 已停止"
    }

    deinit {
        pingTimer?.invalidate()
        monitorTimer?.invalidate()
        reconnectWork?.cancel()
        connectTimeoutWork?.cancel()
        usbServer.stop()
        session?.invalidateAndCancel()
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
            URLQueryItem(name: "maxw", value: "2048"),
            URLQueryItem(name: "client", value: "ios")
        ]
        return components.url
    }

    // MARK: 连接控制

    func connect(address: ServerAddress, pin: String) {
        guard pin.count == 4, pin.allSatisfy({ $0.isNumber }) else {
            state = .failed("PIN 需要是 4 位数字。")
            return
        }

        self.address = address
        self.pin = pin
        self.manualDisconnect = false
        self.suspended = false
        self.resumeAfterForeground = false
        self.hasConnectedOnce = false
        self.reconnectAttempt = 0
        self.reconnectReason = ""
        self.serverName = ""
        self.monitorName = ""
        self.videoSize = .zero
        self.statsStore.value = StreamStats()
        self.captureSettings = CaptureSettings()
        self.monitors = []
        self.settingsApplyState = .idle

        cancelPendingReconnect()
        stopTimers()
        teardownSocket()
        state = .connecting
        startConnection()
    }

    func disconnect() {
        manualDisconnect = true
        suspended = false
        resumeAfterForeground = false
        usbEnabled = false
        usbServer.stop()
        usbConnected = false
        linkLabel = ""
        cancelPendingReconnect()
        stopTimers()
        teardownSocket()
        reconnectReason = ""
        state = .idle
    }

    func suspendForBackground() {
        usbServer.stop()
        guard !manualDisconnect else { return }
        guard state.isConnected || state.isBusy else { return }

        resumeAfterForeground = true
        suspended = true
        reconnectReason = ""
        cancelPendingReconnect()
        stopTimers()
        teardownSocket()
        state = .idle
    }

    func resumeAfterBackground() {
        if usbEnabled { usbServer.start() }
        guard resumeAfterForeground, !manualDisconnect else { return }

        resumeAfterForeground = false
        suspended = false
        reconnectAttempt = 0
        if transport == "usb" {
            // 上次是 USB：先恢复 USB，不要同时发起 Wi-Fi 连接把 transport 抢回去。
            usbStatus = "USB 正在恢复…"
            state = .reconnecting(attempt: 1, delay: 0)
            return
        }
        state = .reconnecting(attempt: 1, delay: 0)
        startConnection()
    }

    private func startConnection() {
        guard let url = makeURL() else {
            handleLoss("地址无效：无法生成 WebSocket 地址。")
            return
        }

        teardownSocket()

        let newTask = session.webSocketTask(with: url)
        task = newTask
        markFrameReceived()
        scheduleConnectTimeout(for: newTask)
        newTask.resume()
        receiveNext(on: newTask)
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
    }

    private func cancelPendingReconnect() {
        reconnectWork?.cancel()
        reconnectWork = nil
    }

    private func handleOpen(_ task: URLSessionWebSocketTask) {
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
        markFrameReceived()
        state = .connected
        transport = "wifi"
        linkLabel = "Wi‑Fi"
        startPingTimer()
        startMonitorTimer()
    }

    private func handleUSBOpen() {
        guard !manualDisconnect else { return }
        usbLossWork?.cancel()
        usbLossWork = nil
        guard !state.isConnected || transport != "usb" else {
            usbConnected = true
            usbReconnects += 1
            return
        }

        // 单通道原则：USB 一旦建立，立即关闭 Wi-Fi WebSocket 和重连定时器，
        // 否则两路同时推流会双倍解码、抢 transport，表现为周期性卡顿。
        connectTimeoutWork?.cancel()
        connectTimeoutWork = nil
        cancelPendingReconnect()
        pingTimer?.invalidate()
        pingTimer = nil
        teardownSocket();

        usbConnected = true
        hasConnectedOnce = true
        reconnectAttempt = 0
        reconnectReason = ""
        markFrameReceived()
        transport = "usb"
        linkLabel = "USB 数据线"
        state = .connected
        startMonitorTimer()
    }

    /// USB 通道的文本消息（Windows 端发来的 hello/stats/settings/ack）。
    /// 这里不复用 parseText，因为它绑定 URLSessionWebSocketTask，USB 没有 task。
    private func handleUSBText(_ text: String) {
        guard let data = text.data(using: .utf8),
              let object = try? JSONSerialization.jsonObject(with: data),
              let dict = object as? [String: Any],
              let type = dict["t"] as? String else {
            return
        }

        switch type {
        case "hello":
            let width = Self.number(dict["w"])
            let height = Self.number(dict["h"])
            let name = (dict["name"] as? String) ?? "Windows (USB)"
            let monitorRaw = (dict["monitor"] as? String) ?? ""
            let monitor = Self.shortMonitorName(monitorRaw)
            let monitorOptions = Self.parseMonitors(dict["monitors"])
            var patch = Self.SettingsPatch.parse(dict["settings"])
            if patch.display == nil, !monitorRaw.isEmpty {
                patch.display = monitorRaw
            }
            serverName = name
            monitorName = monitor
            monitors = monitorOptions
            patch.apply(to: &captureSettings)
            if width > 0, height > 0 {
                videoSize = CGSize(width: CGFloat(width), height: CGFloat(height))
            }
            if !state.isConnected { handleUSBOpen() }

        case "stats":
            var newStats = StreamStats()
            newStats.fps = Self.number(dict["fps"])
            newStats.mbps = Self.number(dict["mbps"])
            newStats.quality = Int(Self.number(dict["quality"]))
            newStats.latencyMs = Int(Self.number(dict["ms"]))
            newStats.clients = Int(Self.number(dict["clients"]))
            statsStore.value = newStats

        case "settings":
            let patch = Self.SettingsPatch.parse(dict)
            patch.apply(to: &captureSettings)
            if let display = patch.display, !display.isEmpty {
                monitorName = Self.shortMonitorName(display)
            }

        case "settings_ack":
            let ok = Self.flag(dict["ok"])
            let message = (dict["error"] as? String) ?? "Windows 端拒绝了这次设置。"
            if ok {
                if let fps = Self.optionalInt(dict["fps"]) { captureSettings.fps = fps }
                if let maxw = Self.optionalInt(dict["maxw"]) { captureSettings.maxw = maxw }
                if let quality = Self.optionalInt(dict["quality"]) {
                    captureSettings.quality = CaptureSettings.clampQuality(quality)
                }
                // USB 没有 settings 广播，ack 就是唯一回执；必须把 mode/display 也应用回去，
                // 否则扩展成功后面板仍停在“镜像”。
                if let modeRaw = dict["mode"] as? String, let mode = CaptureMode(rawValue: modeRaw) {
                    captureSettings.mode = mode
                }
                if let display = dict["display"] as? String, !display.isEmpty {
                    captureSettings.display = display
                    monitorName = Self.shortMonitorName(display)
                }
                settingsAckWork?.cancel()
                settingsAckWork = nil
                settingsApplyState = .succeeded
            } else {
                settingsAckWork?.cancel()
                settingsAckWork = nil
                settingsApplyState = .failed(message)
            }

        default:
            break
        }
    }

    private func handleClose(_ task: URLSessionWebSocketTask,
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

        // 设置请求还没等到 ack 就断线时，让设置面板显示明确的结果，而不是一直转圈。
        if case .applying = settingsApplyState {
            settingsAckWork?.cancel()
            settingsAckWork = nil
            settingsApplyState = .failed("连接已断开，设置可能未生效。")
        }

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

    private func markFrameReceived() {
        frameTimeLock.lock()
        let now = Date()
        let gap = now.timeIntervalSince(lastFrameAt) * 1000.0
        if gap > 0, gap < 5000 {
            gapRing.append(gap)
            if gapRing.count > 90 { gapRing.removeFirst(gapRing.count - 90) }
        }
        lastFrameAt = now
        frameTimeLock.unlock()
    }

    private func frameAge() -> TimeInterval {
        frameTimeLock.lock()
        let age = Date().timeIntervalSince(lastFrameAt)
        frameTimeLock.unlock()
        return age
    }

    private func startMonitorTimer() {
        monitorTimer?.invalidate()

        monitorTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            guard let self, self.state.isConnected else { return }

            self.adaptiveTick()
            self.perfLock.lock()
            let decode = self.decodeMsLast
            let dropped = self.droppedFrames
            let reconn = self.usbReconnects
            self.perfLock.unlock()
            self.frameTimeLock.lock()
            // 1Hz 才排序一次；不能在每帧 markFrameReceived 里排序。
            let sortedGaps = self.gapRing.sorted()
            let p95 = sortedGaps.isEmpty ? 0 : sortedGaps[min(sortedGaps.count - 1, Int(Double(sortedGaps.count) * 0.95))]
            let gmax = sortedGaps.last ?? 0
            self.frameTimeLock.unlock()
            self.diagStore.value = String(
                format: "接收间隔 p95 %.0fms / max %.0fms · 解码 %.0fms · 掉帧 %d · 重连 %d",
                p95, gmax, decode, dropped, reconn
            )

            // 每 2 秒把接收/解码/主线程延迟上报 Windows，写入 diag.log，
            // 这样卡顿发生时可以直接判断是 USB 传输、解码还是主线程。
            if self.lastDiagSent.timeIntervalSinceNow < -2 {
                self.lastDiagSent = Date()
                self.send([
                    "t": "diag",
                    "gapP95": p95,
                    "gapMax": gmax,
                    "decode": decode,
                    "present": self.frames.lastPresentDelayMs,
                    "dropped": dropped,
                    "reconnects": reconn
                ])
            }

            if self.transport == "usb" {
                let age = self.frameAge()
                if age > 8, self.usbConnected {
                    // 只在真正停滞 8 秒后才恢复；3 秒太激进，USB 抖动时会自己
                    // 反复断开/重连，反而形成周期性卡顿。
                    if self.lastUsbRecovery.timeIntervalSinceNow < -10 {
                        self.lastUsbRecovery = Date()
                        self.usbStatus = "USB 正在恢复…"
                        self.usbServer.reconnect()
                    }
                }
                if age > 10 {
                    self.state = .failed("USB 画面停滞超过 10 秒，请重新插拔数据线。")
                }
                return
            }
            if self.frameAge() > 30 {
                self.handleLoss("超过 30 秒没有收到画面，连接可能已断开。")
            }
        }
    }

    /// 解码时间持续超标时自动降一档分辨率（最低 1280），空闲时再升回来。
    /// 这是针对 USB 上“每隔几秒顿一下”的解码侧自适应：Windows 侧已实测 30 FPS 稳定。
    private func adaptiveTick() {
        // 已停用：此前自动降分辨率本身会在 USB 上造成新的重配/卡顿，
        // 也让用户看到分辨率“自己变低”。保留空实现避免误触发。
        return
        /*
        guard autoAdaptive, transport == "usb", state.isConnected else { return }
        if case .applying = settingsApplyState { return }

        perfLock.lock()
        let decode = decodeMsLast
        perfLock.unlock()

        if decode > 30 {
            decodeSlowStreak += 1
            decodeFastStreak = 0
            if decodeSlowStreak >= 3, Date().timeIntervalSince(lastAdaptAt) > 5,
               captureSettings.maxw > 1280 {
                if autoMax == 0 { autoMax = captureSettings.maxw }
                let lower = CaptureSettings.maxwOptions
                    .filter { $0 < captureSettings.maxw }.last ?? 1280
                captureSettings.maxw = lower
                decodeSlowStreak = 0
                lastAdaptAt = Date()
                applySettings(fps: captureSettings.fps, maxw: lower,
                              quality: captureSettings.quality,
                              mode: captureSettings.mode, display: captureSettings.display)
            }
        } else if decode < 12 {
            decodeSlowStreak = 0
            decodeFastStreak += 1
            if decodeFastStreak >= 20, autoMax > 0,
               captureSettings.maxw < autoMax,
               Date().timeIntervalSince(lastAdaptAt) > 10 {
                let higher = CaptureSettings.maxwOptions
                    .filter { $0 > captureSettings.maxw && $0 <= autoMax }.first ?? captureSettings.maxw
                captureSettings.maxw = higher
                decodeFastStreak = 0
                lastAdaptAt = Date()
                applySettings(fps: captureSettings.fps, maxw: higher,
                              quality: captureSettings.quality,
                              mode: captureSettings.mode, display: captureSettings.display)
            }
        } else {
            decodeSlowStreak = 0
            decodeFastStreak = 0
        }
        */
    }

    private func stopTimers() {
        pingTimer?.invalidate()
        pingTimer = nil
        monitorTimer?.invalidate()
        monitorTimer = nil
    }

    // MARK: 接收

    private func receiveNext(on task: URLSessionWebSocketTask) {
        receiveQueue.async { [weak self] in
            guard let self else { return }

            task.receive { [weak self] result in
                guard let self else { return }

                switch result {
                case .success(let message):
                    self.handle(message, from: task)
                    // 异步投递下一次 receive，避免回调递归导致栈增长。
                    self.receiveQueue.async { [weak self] in
                        guard let self else { return }
                        self.receiveNext(on: task)
                    }
                case .failure(let error):
                    DispatchQueue.main.async { [weak self] in
                        guard let self, self.task === task else { return }

                        if let http = task.response as? HTTPURLResponse,
                           http.statusCode == 401 {
                            self.handleLoss("PIN 不正确，请核对 Windows 窗口里显示的 4 位 PIN。")
                        } else if let http = task.response as? HTTPURLResponse,
                                  http.statusCode == 403 {
                            self.handleLoss("Windows 端拒绝了连接，请确认 PadScreen 仍在运行。")
                        } else if !self.hasConnectedOnce, Self.isHandshakeRejection(error) {
                            // 部分服务端在 PIN 错误时直接断开而不发 401；这里给出可读提示。
                            self.handleLoss("PIN 不正确，或 Windows 端拒绝了连接。请核对 4 位 PIN，并确认防火墙/本地网络权限已放行。")
                        } else {
                            self.handleLoss(Self.readableMessage(for: error))
                        }
                    }
                }
            }
        }
    }

    private func handle(_ message: URLSessionWebSocketTask.Message,
                        from task: URLSessionWebSocketTask) {
        switch message {
        case .data(let data):
            guard !data.isEmpty else { return }

            DispatchQueue.main.async { [weak self] in
                guard let self, self.task === task else { return }

                self.markFrameReceived()
                self.enqueueFrame(data)

                if !self.state.isConnected {
                    self.handleOpen(task)
                }
            }

        case .string(let text):
            parseText(text, from: task)

        default:
            break
        }
    }

    private func parseText(_ text: String, from task: URLSessionWebSocketTask) {
        guard let data = text.data(using: .utf8),
              let object = try? JSONSerialization.jsonObject(with: data),
              let dict = object as? [String: Any],
              let type = dict["t"] as? String else {
            return
        }

        switch type {
        case "hello":
            let width = Self.number(dict["w"])
            let height = Self.number(dict["h"])
            let name = (dict["name"] as? String) ?? "Windows"
            let monitorRaw = (dict["monitor"] as? String) ?? ""
            // Windows 的 DeviceName 常带 "\\.\" 前缀，工具栏里只显示 DISPLAY1。
            let monitor = Self.shortMonitorName(monitorRaw)
            let monitors = Self.parseMonitors(dict["monitors"])
            var patch = Self.SettingsPatch.parse(dict["settings"])
            if patch.display == nil, !monitorRaw.isEmpty {
                // hello.settings 不带 display，用当前推流的 monitor 字段补上，
                // 这样设置面板第一次打开就能选中正确的显示器。
                patch.display = monitorRaw
            }
            let settingsPatch = patch

            DispatchQueue.main.async { [weak self] in
                guard let self, self.task === task else { return }

                self.serverName = name
                self.monitorName = monitor
                self.monitors = monitors
                settingsPatch.apply(to: &self.captureSettings)
                if width > 0, height > 0 {
                    self.videoSize = CGSize(width: CGFloat(width), height: CGFloat(height))
                }
                if !self.state.isConnected {
                    self.handleOpen(task)
                }
            }

        case "stats":
            var newStats = StreamStats()
            newStats.fps = Self.number(dict["fps"])
            newStats.mbps = Self.number(dict["mbps"])
            newStats.quality = Int(Self.number(dict["quality"]))
            newStats.latencyMs = Int(Self.number(dict["ms"]))
            newStats.clients = Int(Self.number(dict["clients"]))

            DispatchQueue.main.async { [weak self] in
                guard let self, self.task === task else { return }
                self.statsStore.value = newStats
            }

        case "settings":
            // Windows 端在设置变化时广播的权威值（例如 Windows UI 里改了 FPS）。
            let patch = Self.SettingsPatch.parse(dict)

            DispatchQueue.main.async { [weak self] in
                guard let self, self.task === task else { return }
                patch.apply(to: &self.captureSettings)
                if let display = patch.display, !display.isEmpty {
                    self.monitorName = Self.shortMonitorName(display)
                }
            }

        case "settings_ack":
            let ok = Self.flag(dict["ok"])
            let message = (dict["error"] as? String) ?? "Windows 端拒绝了这次设置。"
            let fps = Self.optionalInt(dict["fps"])
            let maxw = Self.optionalInt(dict["maxw"])
            let quality = Self.optionalInt(dict["quality"])
            let modeRaw = dict["mode"] as? String
            let display = dict["display"] as? String

            DispatchQueue.main.async { [weak self] in
                guard let self, self.task === task else { return }

                if ok {
                    // ack 里是服务端 clamp 之后的真实值，以它为准。
                    if let fps = fps {
                        self.captureSettings.fps = fps
                    }
                    if let maxw = maxw {
                        self.captureSettings.maxw = maxw
                    }
                    if let quality = quality {
                        self.captureSettings.quality = CaptureSettings.clampQuality(quality)
                    }
                    if let modeRaw = modeRaw, let mode = CaptureMode(rawValue: modeRaw) {
                        self.captureSettings.mode = mode
                    }
                    if let display = display, !display.isEmpty {
                        self.captureSettings.display = display
                        self.monitorName = Self.shortMonitorName(display)
                    }
                    self.settingsAckWork?.cancel()
                    self.settingsAckWork = nil
                    self.settingsApplyState = .succeeded
                } else {
                    self.settingsAckWork?.cancel()
                    self.settingsAckWork = nil
                    self.settingsApplyState = .failed(message)
                }
            }

        default:
            break
        }
    }

    private static func number(_ value: Any?) -> Double {
        if let number = value as? NSNumber {
            return number.doubleValue
        }
        if let double = value as? Double {
            return double
        }
        if let string = value as? String {
            return Double(string) ?? 0
        }
        return 0
    }

    fileprivate static func optionalInt(_ value: Any?) -> Int? {
        guard let value = value else { return nil }
        if let number = value as? NSNumber {
            return number.intValue
        }
        if let string = value as? String {
            return Int(string)
        }
        return nil
    }

    fileprivate static func flag(_ value: Any?) -> Bool {
        if let bool = value as? Bool {
            return bool
        }
        if let number = value as? NSNumber {
            return number.boolValue
        }
        return false
    }

    private static func shortMonitorName(_ raw: String) -> String {
        raw.replacingOccurrences(of: "\\\\.\\", with: "")
    }

    /// hello.monitors：`[{"name":"\\\\.\\DISPLAY1","label":"...","w":2240,"h":1400,"primary":true,"virtual":false}]`
    private static func parseMonitors(_ value: Any?) -> [MonitorOption] {
        guard let list = value as? [Any] else { return [] }

        return list.compactMap { item in
            guard let dict = item as? [String: Any],
                  let name = dict["name"] as? String,
                  !name.isEmpty else {
                return nil
            }

            return MonitorOption(
                name: name,
                label: (dict["label"] as? String) ?? "",
                width: optionalInt(dict["w"]) ?? 0,
                height: optionalInt(dict["h"]) ?? 0,
                isPrimary: flag(dict["primary"]),
                isVirtual: flag(dict["virtual"])
            )
        }
    }

    /// settings / hello.settings 的增量补丁：只覆盖消息里出现过的字段，
    /// 避免旧服务端省略字段时把已有设置重置成默认值。
    private struct SettingsPatch {
        var fps: Int?
        var maxw: Int?
        var quality: Int?
        var mode: CaptureMode?
        var display: String?

        static func parse(_ value: Any?) -> SettingsPatch {
            guard let dict = value as? [String: Any] else { return SettingsPatch() }

            var patch = SettingsPatch()
            patch.fps = StreamClient.optionalInt(dict["fps"])
            patch.maxw = StreamClient.optionalInt(dict["maxw"])
            patch.quality = StreamClient.optionalInt(dict["quality"])
            if let rawMode = dict["mode"] as? String {
                patch.mode = CaptureMode(rawValue: rawMode)
            }
            if let display = dict["display"] as? String, !display.isEmpty {
                patch.display = display
            }
            return patch
        }

        func apply(to settings: inout CaptureSettings) {
            if let fps = fps {
                settings.fps = max(5, min(60, fps))
            }
            if let maxw = maxw {
                settings.maxw = max(640, min(4096, maxw))
            }
            if let quality = quality {
                settings.quality = CaptureSettings.clampQuality(quality)
            }
            if let mode = mode {
                settings.mode = mode
            }
            if let display = display {
                settings.display = display
            }
        }
    }

    // MARK: JPEG 解码（只保留最新帧）

    private func enqueueFrame(_ data: Data) {
        frameLock.lock()
        if pendingFrame != nil { droppedFrames += 1 }
        pendingFrame = data
        let shouldStart = !isDecoding
        if shouldStart {
            isDecoding = true
        }
        frameLock.unlock()

        if shouldStart {
            decodeQueue.async { [weak self] in
                self?.decodeFrames()
            }
        }
    }

    private func decodeFrames() {
        while true {
            frameLock.lock()
            guard let data = pendingFrame else {
                isDecoding = false
                frameLock.unlock()
                return
            }
            pendingFrame = nil
            frameLock.unlock()

            // 每个 autoreleasepool 及时释放 UIImage/CGImage，避免 USB 高帧率下
            // 解码对象堆积触发内存压力，表现为突然卡顿、闪屏或 App 被系统回收。
            autoreleasepool {
                let decodeStart = CFAbsoluteTimeGetCurrent()
                guard let image = UIImage(data: data) else { return }

                // 在后台队列完成解码，主线程只负责替换 UIImageView.image。
                let displayImage = image.preparingForDisplay() ?? image
                let decodedSize = image.size

                // 服务端可能因为 maxw / 显示器 / 模式变化而改分辨率；
                // 用真实帧尺寸纠正 videoSize，触摸坐标与 letterbox 才能跟上新比例。
                if decodedSize.width > 0, decodedSize.height > 0 {
                    DispatchQueue.main.async { [weak self] in
                        guard let self else { return }
                        let changed = abs(self.videoSize.width - decodedSize.width) > 0.5
                            || abs(self.videoSize.height - decodedSize.height) > 0.5
                        if changed { self.videoSize = decodedSize }
                    }
                }
                perfLock.lock()
                decodeMsLast = (CFAbsoluteTimeGetCurrent() - decodeStart) * 1000.0
                perfLock.unlock()

                // FrameStore 自己在主线程只保留最新一张，不随解码帧数堆积。
                self.frames.push(displayImage)
            }
        }
    }

    // MARK: 推流设置

    /// 发送 settings 给 Windows 端。JSON 序列化与 socket 写入都在 sendQueue 上完成，
    /// 主线程只负责校验参数和更新 UI 状态，不会被网络写入阻塞。
    func applySettings(fps: Int, maxw: Int, quality: Int, mode: CaptureMode, display: String) {
        guard state.isConnected else {
            settingsApplyState = .failed("尚未连接 Windows，无法应用设置。")
            return
        }

        let settings = CaptureSettings(
            fps: CaptureSettings.nearestFps(fps),
            maxw: CaptureSettings.nearestMaxw(maxw),
            quality: CaptureSettings.clampQuality(quality),
            mode: mode,
            display: display
        )

        settingsAckWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self else { return }
            if case .applying = self.settingsApplyState {
                self.settingsApplyState = .failed("Windows 端 5 秒内没有确认，设置可能未生效。")
            }
        }
        settingsAckWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 5, execute: work)

        settingsApplyState = .applying
        send([
            "t": "settings",
            "fps": settings.fps,
            "maxw": settings.maxw,
            "quality": settings.quality,
            "mode": settings.mode.rawValue,
            "display": settings.display
        ])
    }

    /// 设置面板关闭后清掉上一次 ack 的结果，避免下次打开时显示过期错误/成功提示。
    func clearSettingsFeedback() {
        switch settingsApplyState {
        case .succeeded, .failed:
            settingsApplyState = .idle
        case .idle, .applying:
            break
        }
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
        guard state.isConnected else { return }

        if transport == "usb" {
            guard usbConnected,
                  let data = try? JSONSerialization.data(withJSONObject: payload),
                  let text = String(data: data, encoding: .utf8) else {
                return
            }
            usbServer.sendText(text)
            return
        }

        guard let task = task else { return }
        sendQueue.async {
            guard let data = try? JSONSerialization.data(withJSONObject: payload),
                  let text = String(data: data, encoding: .utf8) else {
                return
            }
            task.send(.string(text)) { _ in }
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

// MARK: - URLSessionWebSocketDelegate

extension StreamClient: URLSessionWebSocketDelegate {
    func urlSession(_ session: URLSession,
                    webSocketTask: URLSessionWebSocketTask,
                    didOpenWithProtocol protocolName: String?) {
        DispatchQueue.main.async { [weak self] in
            self?.handleOpen(webSocketTask)
        }
    }

    func urlSession(_ session: URLSession,
                    webSocketTask: URLSessionWebSocketTask,
                    didCloseWith closeCode: URLSessionWebSocketTask.CloseCode,
                    reason: Data?) {
        DispatchQueue.main.async { [weak self] in
            guard let self else { return }
            self.handleClose(webSocketTask, code: closeCode)
        }
    }
}
