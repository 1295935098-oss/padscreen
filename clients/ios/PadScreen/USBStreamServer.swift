import Foundation
import Network

/// USB 数据线直连的 iPad 侧 TCP 服务端。
///
/// Windows 端通过 iproxy 把本机 18765 转发到本机 8765；本类监听 8765。
/// 帧格式（大端）：
///   1 byte type (1 = JSON, 2 = JPEG) + 4 byte length + payload
final class USBStreamServer {
    var onFrame: ((Data) -> Void)?
    var onText: ((String) -> Void)?
    var onStateChange: ((Bool, String) -> Void)?

    private let port: UInt16
    private let queue = DispatchQueue(label: "com.padscreen.usb.server")
    private var listener: NWListener?
    private var connection: NWConnection?
    private var received: UInt64 = 0
    private var buffer = Data()
    private var running = false
    private var shouldRun = false
    private var retryWork: DispatchWorkItem?

    init(port: UInt16 = 8765) {
        self.port = port
    }

    func start() {
        queue.async { [weak self] in
            guard let self else { return }
            self.shouldRun = true
            guard !self.running else { return }
            self.retryWork?.cancel()
            self.retryWork = nil
            self.running = true
            do {
                let tcp = NWProtocolTCP.Options()
                tcp.noDelay = true
                tcp.connectionTimeout = 5
                let parameters = NWParameters(tls: nil, tcp: tcp)
                parameters.allowLocalEndpointReuse = true
                let listener = try NWListener(using: parameters, on: NWEndpoint.Port(rawValue: self.port)!)
                listener.stateUpdateHandler = { [weak self] state in
                    guard let self else { return }
                    switch state {
                    case .ready:
                        self.onStateChange?(false, "USB 已就绪，插上数据线后电脑会自动连接")
                    case .failed(let error):
                        self.running = false
                        self.listener?.cancel()
                        self.listener = nil
                        self.onStateChange?(false, "USB 监听失败：\(error.localizedDescription)")
                        self.scheduleRetry()
                    default:
                        break
                    }
                }
                listener.newConnectionHandler = { [weak self] connection in
                    self?.accept(connection)
                }
                self.listener = listener
                listener.start(queue: self.queue)
            } catch {
                self.running = false
                self.onStateChange?(false, "USB 监听启动失败：\(error.localizedDescription)")
                self.scheduleRetry()
            }
        }
    }

    private func scheduleRetry() {
        guard shouldRun else { return }
        retryWork?.cancel()
        let work = DispatchWorkItem { [weak self] in
            guard let self, self.shouldRun, !self.running else { return }
            self.start()
        }
        retryWork = work
        queue.asyncAfter(deadline: .now() + 1.5, execute: work)
    }

    func stop() {
        queue.async { [weak self] in
            guard let self else { return }
            self.shouldRun = false
            self.retryWork?.cancel()
            self.retryWork = nil
            self.running = false
            let old = self.connection
            self.connection = nil
            old?.stateUpdateHandler = nil
            old?.cancel()
            self.listener?.stateUpdateHandler = nil
            self.listener?.cancel()
            self.listener = nil
            self.buffer.removeAll()
            self.onStateChange?(false, "USB 已停止")
        }
    }

    /// 当前 TCP 连接僵死（有连接但无帧）时主动断开，让 Windows 的 ConnectLoop 重连。
    func reconnect() {
        queue.async { [weak self] in
            guard let self else { return }
            guard let old = self.connection else { return }
            self.connection = nil
            self.buffer.removeAll()
            old.stateUpdateHandler = nil
            old.cancel()
            self.onStateChange?(false, "USB 正在恢复…")
        }
    }

    func sendText(_ text: String) {
        guard let data = text.data(using: .utf8) else { return }
        queue.async { [weak self] in
            self?.send(type: 1, payload: data)
        }
    }

    private func accept(_ newConnection: NWConnection) {
        // 旧连接的 cancelled 回调可能在新连接 ready 之后才到；所有回调都必须校验身份，
        // 绝不能无条件把 self.connection 置 nil，否则新连接会“显示已连接但发不出帧/输入”。
        let old = connection
        connection = newConnection
        buffer.removeAll()
        old?.stateUpdateHandler = nil
        old?.cancel()

        newConnection.stateUpdateHandler = { [weak self, weak newConnection] state in
            guard let self, let newConnection, self.connection === newConnection else { return }
            switch state {
            case .ready:
                self.buffer.removeAll()
                self.received = 0
                let ready = "{\"t\":\"usb_ready\",\"frameAck\":true,\"proto\":1,\"name\":\"iPad\"}"
                if let data = ready.data(using: .utf8) {
                    self.send(type: 1, payload: data)
                }
                self.onStateChange?(true, "USB 已连接")
                self.receive(on: newConnection)
            case .failed(let error):
                self.onStateChange?(false, "USB 连接失败：\(error.localizedDescription)")
                self.connection = nil
            case .cancelled:
                self.onStateChange?(false, "USB 已断开，等待重新插线")
                self.connection = nil
            default:
                break
            }
        }
        newConnection.start(queue: queue)
    }

    private func receive(on connection: NWConnection) {
        connection.receive(minimumIncompleteLength: 1, maximumLength: 1024 * 1024) { [weak self, weak connection] data, _, isComplete, error in
            guard let self, let connection, self.connection === connection else { return }
            if let data, !data.isEmpty {
                self.buffer.append(data)
                self.parseBuffer()
            }
            if error != nil || isComplete {
                connection.cancel()
                return
            }
            self.receive(on: connection)
        }
    }

    private func parseBuffer() {
        while buffer.count >= 5 {
            let type = buffer[buffer.startIndex]
            let b1 = UInt32(buffer[buffer.startIndex + 1])
            let b2 = UInt32(buffer[buffer.startIndex + 2])
            let b3 = UInt32(buffer[buffer.startIndex + 3])
            let b4 = UInt32(buffer[buffer.startIndex + 4])
            let length = Int((b1 << 24) | (b2 << 16) | (b3 << 8) | b4)
            guard length >= 0, length <= 4 * 1024 * 1024 else {
                buffer.removeAll()
                connection?.cancel()
                return
            }
            guard buffer.count >= 5 + length else { return }
            let payload = buffer.subdata(in: (buffer.startIndex + 5)..<(buffer.startIndex + 5 + length))
            buffer.removeFirst(5 + length)
            if type == 1, let text = String(data: payload, encoding: .utf8) {
                onText?(text)
            } else if type == 2 {
                received &+= 1
                send(type: 1, payload: Data("{\"t\":\"frameAck\",\"n\":\(received)}".utf8))
                onFrame?(payload)
            }
        }
    }

    private func send(type: UInt8, payload: Data) {
        guard let connection else { return }
        switch connection.state {
        case .ready:
            break
        default:
            return
        }
        var packet = Data()
        packet.append(type)
        let length = UInt32(payload.count)
        packet.append(UInt8((length >> 24) & 0xFF))
        packet.append(UInt8((length >> 16) & 0xFF))
        packet.append(UInt8((length >> 8) & 0xFF))
        packet.append(UInt8(length & 0xFF))
        packet.append(payload)
        connection.send(content: packet, completion: .contentProcessed { _ in })
    }
}
