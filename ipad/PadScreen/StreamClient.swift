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
final class FrameStore {
    let images = PassthroughSubject<UIImage, Never>()

    func push(_ image: UIImage) {
        images.send(image)
    }
}

// MARK: - WebSocket 客户端

final class StreamClient: NSObject, ObservableObject {
    // MARK: 对外状态

    @Published private(set) var state: ConnectionState = .idle
    @Published private(set) var serverName: String = ""
    @Published private(set) var monitorName: String = ""
    @Published private(set) var videoSize: CGSize = .zero
    @Published private(set) var stats = StreamStats()
    @Published private(set) var reconnectReason: String = ""
    @Published private(set) var address: ServerAddress?

    let frames = FrameStore()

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
    }

    deinit {
        pingTimer?.invalidate()
        monitorTimer?.invalidate()
        reconnectWork?.cancel()
        connectTimeoutWork?.cancel()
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
        self.stats = StreamStats()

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
        cancelPendingReconnect()
        stopTimers()
        teardownSocket()
        reconnectReason = ""
        state = .idle
    }

    func suspendForBackground() {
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
        guard resumeAfterForeground, !manualDisconnect else { return }

        resumeAfterForeground = false
        suspended = false
        reconnectAttempt = 0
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
        lastFrameAt = Date()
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
            self.handleLoss("连接超时：请确认 iPad 与电脑在同一局域网，且 Windows 端已打开 PadScreen。")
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

        guard !state.isConnected else { return }

        hasConnectedOnce = true
        reconnectAttempt = 0
        reconnectReason = ""
        lastFrameAt = Date()
        state = .connected
        startPingTimer()
        startMonitorTimer()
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

        stopTimers()
        connectTimeoutWork?.cancel()
        connectTimeoutWork = nil
        teardownSocket()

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

        monitorTimer = Timer.scheduledTimer(withTimeInterval: 1.0, repeats: true) { [weak self] _ in
            guard let self, self.state.isConnected else { return }

            if Date().timeIntervalSince(self.lastFrameAt) > 30 {
                self.handleLoss("超过 30 秒没有收到画面，连接可能已断开。")
            }
        }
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

                self.lastFrameAt = Date()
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
            let monitor = monitorRaw.replacingOccurrences(of: "\\\\.\\", with: "")

            DispatchQueue.main.async { [weak self] in
                guard let self, self.task === task else { return }

                self.serverName = name
                self.monitorName = monitor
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
                self.stats = newStats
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

    // MARK: JPEG 解码（只保留最新帧）

    private func enqueueFrame(_ data: Data) {
        frameLock.lock()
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

            guard let image = UIImage(data: data) else { continue }

            // 在后台队列完成解码，主线程只负责替换 UIImageView.image。
            let displayImage = image.preparingForDisplay() ?? image

            DispatchQueue.main.async { [weak self] in
                self?.frames.push(displayImage)
            }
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
        guard state.isConnected, let task = task else { return }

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
                return "无法连接：请确认端口 8765 已开放，且 iPad 与电脑在同一局域网（Wi-Fi 或有线）。"
            case .networkConnectionLost:
                return "网络连接已断开，请检查 Wi-Fi 或 USB-C 以太网连接。"
            case .notConnectedToInternet:
                return "iPad 当前没有连接网络。"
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
