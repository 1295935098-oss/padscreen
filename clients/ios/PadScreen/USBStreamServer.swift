import Foundation
import Network
import Metal
import VideoToolbox

/// One serial owner for listener, sockets, framing and per-connection acknowledgements.
final class USBStreamServer {
    var onFrame: ((UUID, Data) -> Void)?
    var onVideo: ((UUID, Data, Bool, UInt64, TimeInterval) -> Void)?
    var onPointer: ((UUID, Data) -> Void)?
    var onText: ((UUID, String) -> Void)?
    var onStateChange: ((UUID?, String) -> Void)?

    private let port: UInt16
    private var panelHz = 0
    private let queue = DispatchQueue(label: "com.padscreen.usb.server", qos: .userInitiated, autoreleaseFrequency: .workItem)
    private var listener: NWListener?
    private var connection: NWConnection?
    private var pending: NWConnection?
    private var session: UUID?
    private var received: UInt64 = 0
    private let reader = USBPacketReader()
    private var enabled = false
    private var retryWork: DispatchWorkItem?

    init(port: UInt16 = 8765) { self.port = port }

    func start(panelHz: Int = 0, renewIfIdle: Bool = false) {
        queue.async { [weak self] in
            guard let self else { return }
            self.panelHz = (24...240).contains(panelHz) ? panelHz : 0
            let firstStart = !self.enabled
            self.enabled = true
            if renewIfIdle { self.renewIdleListener() }
            self.listen()
            // Some system sheets do not generate a scene transition. Allow one
            // bounded retry during initial pairing, only for this idle listener.
            if firstStart, let initial = self.listener {
                self.queue.asyncAfter(deadline: .now() + 8) { [weak self, weak initial] in
                    guard let self, let initial, self.listener === initial else { return }
                    self.renewIdleListener()
                }
            }
        }
    }

    private func renewIdleListener() {
        guard enabled, session == nil, pending == nil else { return }
        listener?.stateUpdateHandler = nil
        listener?.newConnectionHandler = nil
        listener?.cancel()
        listener = nil
        listen()
    }

    private func listen() {
        guard enabled, listener == nil, let endpoint = NWEndpoint.Port(rawValue: port) else { return }
        retryWork?.cancel()
        retryWork = nil
        do {
            let tcp = NWProtocolTCP.Options()
            tcp.noDelay = true
            tcp.connectionTimeout = 5
            let parameters = NWParameters(tls: nil, tcp: tcp)
            parameters.allowLocalEndpointReuse = true
            // iproxy tunnels the USB session to the device's loopback interface.
            let newListener = try NWListener(using: parameters, on: endpoint)
            listener = newListener
            newListener.stateUpdateHandler = { [weak self, weak newListener] state in
                guard let self, let newListener, self.listener === newListener, self.enabled else { return }
                switch state {
                case .ready:
                    self.retryWork?.cancel()
                    self.retryWork = nil
                    if self.session == nil { self.onStateChange?(nil, "USB 已就绪，插上数据线后电脑会自动连接") }
                case .waiting:
                    self.retryWork?.cancel()
                    let work = DispatchWorkItem { [weak self, weak newListener] in
                        guard let self, let newListener, self.listener === newListener else { return }
                        self.renewIdleListener()
                    }
                    self.retryWork = work
                    self.queue.asyncAfter(deadline: .now() + 3, execute: work)
                case .failed, .cancelled:
                    self.listener = nil
                    newListener.cancel()
                    self.retryListener()
                default: break
                }
            }
            newListener.newConnectionHandler = { [weak self, weak newListener] candidate in
                guard let self, let newListener, self.listener === newListener, self.enabled else {
                    candidate.cancel()
                    return
                }
                self.accept(candidate)
            }
            newListener.start(queue: queue)
        } catch {
            retryListener()
        }
    }

    private func retryListener() {
        guard enabled else { return }
        if session == nil { onStateChange?(nil, "正在恢复 USB 监听…") }
        retryWork?.cancel()
        let work = DispatchWorkItem { [weak self] in self?.listen() }
        retryWork = work
        queue.asyncAfter(deadline: .now() + 1.5, execute: work)
    }

    func stop() {
        queue.async { [self] in
            enabled = false
            retryWork?.cancel()
            retryWork = nil
            listener?.stateUpdateHandler = nil
            listener?.newConnectionHandler = nil
            listener?.cancel()
            listener = nil
            pending?.stateUpdateHandler = nil
            pending?.cancel()
            pending = nil
            close("USB 已停止")
        }
    }

    private func close(_ status: String) {
        let old = connection
        connection = nil
        session = nil
        old?.stateUpdateHandler = nil
        old?.cancel()
        reader.reset()
        onStateChange?(nil, status)
    }

    func reconnect(session: UUID) {
        queue.async { [weak self] in
            guard let self, self.session == session else { return }
            self.close("USB 正在恢复…")
        }
    }

    func sendText(_ text: String, session: UUID) {
        let message = Data(text.utf8)
        queue.async { [weak self] in
            guard let self, self.session == session else { return }
            self.send(message)
        }
    }

    private func accept(_ candidate: NWConnection) {
        pending?.stateUpdateHandler = nil
        pending?.cancel()
        pending = candidate
        candidate.stateUpdateHandler = { [weak self, weak candidate] state in
            guard let self, let candidate, self.enabled else { return }
            switch state {
            case .ready:
                guard self.pending === candidate else { return }
                self.pending = nil
                self.connection?.stateUpdateHandler = nil
                self.connection?.cancel()
                self.connection = candidate
                self.reader.reset()
                self.received = 0
                let token = UUID()
                self.session = token
                let video = self.onVideo != nil && MTLCreateSystemDefaultDevice() != nil &&
                    VTIsHardwareDecodeSupported(kCMVideoCodecType_H264)
                let version = video ? 1 : 0
                self.send(Data("{\"t\":\"usb_ready\",\"frameAck\":true,\"proto\":1,\"avc\":\(version),\"patch\":\(version),\"panelHz\":\(self.panelHz),\"name\":\"iPad\"}".utf8))
                self.onStateChange?(token, "USB 已连接")
                self.receive(on: candidate, token: token)
            case .failed, .cancelled:
                if self.pending === candidate { self.pending = nil }
                if self.connection === candidate { self.close("USB 已断开，等待重新连接") }
            default: break
            }
        }
        candidate.start(queue: queue)
        queue.asyncAfter(deadline: .now() + 6) { [weak self, weak candidate] in
            guard let self, let candidate, self.pending === candidate else { return }
            self.pending = nil
            candidate.cancel()
        }
    }

    private func receive(on socket: NWConnection, token: UUID) {
        socket.receive(minimumIncompleteLength: 1, maximumLength: 256 * 1024) { [weak self, weak socket] data, _, done, error in
            guard let self, let socket, self.connection === socket, self.session == token else { return }
            if let data, !data.isEmpty {
                let valid = self.reader.consume(data) { type, payload in
                    if type == 2 || type == 3 || type == 5 {
                        let arrival = FrameStore.clock
                        self.received &+= 1
                        self.send(Data("{\"t\":\"frameAck\",\"n\":\(self.received)}".utf8))
                        if type != 2 { self.onVideo?(token, payload, type == 5, self.received, arrival) }
                        else { self.onFrame?(token, payload) }
                    } else if type == 4 {
                        self.onPointer?(token, payload)
                    } else if let text = String(data: payload, encoding: .utf8) {
                        self.onText?(token, text)
                    }
                }
                if !valid { self.close("USB 帧格式错误，正在恢复…"); return }
            }
            if done || error != nil { self.close("USB 已断开，等待重新连接"); return }
            self.receive(on: socket, token: token)
        }
    }

    private func send(_ payload: Data) {
        guard let socket = connection, payload.count <= USBPacketReader.maxJSON else { return }
        var packet = Data(capacity: 5 + payload.count)
        packet.append(1)
        var length = UInt32(payload.count).bigEndian
        withUnsafeBytes(of: &length) { packet.append(contentsOf: $0) }
        packet.append(payload)
        socket.send(content: packet, completion: .contentProcessed { [weak self, weak socket] error in
            guard error != nil, let self, let socket, self.connection === socket else { return }
            self.close("USB 写入中断，正在恢复…")
        })
    }
}
