import SwiftUI
import UIKit

// MARK: - 输入模式

enum TouchMode: String, CaseIterable, Identifiable {
    case direct
    case trackpad

    var id: String { rawValue }

    var title: String {
        switch self {
        case .direct:
            return "直接触控"
        case .trackpad:
            return "触控板"
        }
    }

    var iconName: String {
        switch self {
        case .direct:
            return "hand.tap"
        case .trackpad:
            return "computermouse"
        }
    }

    var hint: String {
        switch self {
        case .direct:
            return "轻点 = 左键 · 拖动 = 拖拽 · 长按 0.6 秒 = 右键"
        case .trackpad:
            return "单指滑动 = 移动光标 · 轻点 = 左键 · 双指滑动 = 滚动 · 双指轻点 = 右键"
        }
    }
}

enum PointerEvent {
    case move(CGPoint)
    case down(CGPoint)
    case up(CGPoint)
    case click(CGPoint, button: String)
    case clickCurrent(button: String)
    case remoteMove(dx: CGFloat, dy: CGFloat)
    case scroll(dy: CGFloat)
}

protocol TouchSurfaceDelegate: AnyObject {
    func touchSurface(_ surface: TouchSurfaceView, didEmit event: PointerEvent)
}

// MARK: - UIKit 触摸层

final class TouchSurfaceView: UIView {
    weak var delegate: TouchSurfaceDelegate?

    /// 服务端 hello 里的推流尺寸；用于计算 aspect-fit 后的实际矩形。
    var videoSize: CGSize = .zero {
        willSet {
            if videoSize != newValue { resetAllTouches() }
        }
    }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        if window == nil { resetAllTouches() }
    }

    var mode: TouchMode = .direct {
        didSet {
            guard oldValue != mode else { return }
            resetAllTouches()
        }
    }

    // 直接触控
    private var directTouch: UITouch?
    private var directStartPoint: CGPoint = .zero
    private var directLastPoint: CGPoint = .zero
    private var directMoved = false
    private var longPressFired = false
    private var longPressWork: DispatchWorkItem?

    // 触控板
    private var activeTouches: [UITouch] = []
    private var gestureStartTime = Date()
    private var twoFingerStartTime = Date()
    private var lastCentroid: CGPoint = .zero
    private var movedDistance: CGFloat = 0
    private var twoFinger = false
    private var suppressSingleMove = false
    private var scrollAccumulator: CGFloat = 0

    override init(frame: CGRect) {
        super.init(frame: frame)
        configure()
    }

    required init?(coder: NSCoder) {
        super.init(coder: coder)
        configure()
    }

    private func configure() {
        backgroundColor = .clear
        isOpaque = false
        isUserInteractionEnabled = true
        isMultipleTouchEnabled = true
        isExclusiveTouch = false
        contentMode = .scaleToFill
    }

    // 只让视频实际显示区域接收触摸，letterbox 区域不产生任何坐标。
    override func point(inside point: CGPoint, with event: UIEvent?) -> Bool {
        guard bounds.contains(point) else { return false }
        guard videoSize.width > 0, videoSize.height > 0 else { return false }
        return videoRect.contains(point)
    }

    // MARK: 几何

    var videoRect: CGRect {
        guard bounds.width > 0, bounds.height > 0 else { return .zero }
        guard videoSize.width > 0, videoSize.height > 0 else { return bounds }

        let scale = min(bounds.width / videoSize.width, bounds.height / videoSize.height)
        let size = CGSize(width: videoSize.width * scale, height: videoSize.height * scale)
        return CGRect(
            x: (bounds.width - size.width) / 2,
            y: (bounds.height - size.height) / 2,
            width: size.width,
            height: size.height
        )
    }

    private func normalizedPoint(_ point: CGPoint) -> CGPoint {
        guard point.x.isFinite, point.y.isFinite else { return CGPoint(x: 0.5, y: 0.5) }
        let rect = videoRect
        guard rect.width > 0, rect.height > 0 else {
            return CGPoint(x: 0.5, y: 0.5)
        }

        let x = (point.x - rect.minX) / rect.width
        let y = (point.y - rect.minY) / rect.height
        return CGPoint(x: min(max(x, 0), 1), y: min(max(y, 0), 1))
    }

    // MARK: 触摸入口

    override func touchesBegan(_ touches: Set<UITouch>, with event: UIEvent?) {
        switch mode {
        case .direct:
            for touch in touches {
                guard directTouch == nil else { break }
                let point = touch.location(in: self)
                guard videoRect.contains(point) else { continue }
                beginDirect(with: touch, at: point)
            }

        case .trackpad:
            for touch in touches {
                let point = touch.location(in: self)
                guard videoRect.contains(point) else { continue }
                beginTrackpadTouch(touch, at: point)
            }
        }
    }

    override func touchesMoved(_ touches: Set<UITouch>, with event: UIEvent?) {
        switch mode {
        case .direct:
            guard let touch = directTouch, touches.contains(touch) else { return }
            let location = touch.location(in: self)
            directLastPoint = location

            if !directMoved {
                let dx = location.x - directStartPoint.x
                let dy = location.y - directStartPoint.y
                if (dx * dx + dy * dy) > 64 { // 超过 8pt 视为拖动
                    directMoved = true
                    longPressWork?.cancel()
                    longPressWork = nil
                }
            }
            delegate?.touchSurface(self, didEmit: .move(normalizedPoint(location)))

        case .trackpad:
            trackpadMoved()
        }
    }

    override func touchesEnded(_ touches: Set<UITouch>, with event: UIEvent?) {
        switch mode {
        case .direct:
            guard let touch = directTouch, touches.contains(touch) else { return }
            finishDirect()
        case .trackpad:
            trackpadEnded(touches, cancelled: false)
        }
    }

    override func touchesCancelled(_ touches: Set<UITouch>, with event: UIEvent?) {
        switch mode {
        case .direct:
            guard let touch = directTouch, touches.contains(touch) else { return }
            finishDirect()
        case .trackpad:
            trackpadEnded(touches, cancelled: true)
        }
    }

    // MARK: 直接触控

    private func beginDirect(with touch: UITouch, at point: CGPoint) {
        directTouch = touch
        directStartPoint = point
        directLastPoint = point
        directMoved = false
        longPressFired = false

        let normalized = normalizedPoint(point)
        // 先 move 再 down：Windows 端才能把光标定位到手指位置后再按下。
        delegate?.touchSurface(self, didEmit: .move(normalized))
        delegate?.touchSurface(self, didEmit: .down(normalized))

        longPressWork?.cancel()
        let work = DispatchWorkItem { [weak self, weak touch] in
            guard let self,
                  let touch = touch,
                  self.mode == .direct,
                  self.directTouch === touch,
                  !self.directMoved,
                  !self.longPressFired else {
                return
            }

            self.longPressFired = true
            let location = touch.location(in: self)
            self.directLastPoint = location
            // 先释放左键，再发右键；否则 Windows 会一直停在左键按下状态。
            self.delegate?.touchSurface(self, didEmit: .up(self.normalizedPoint(location)))
            self.delegate?.touchSurface(self, didEmit: .click(self.normalizedPoint(location), button: "right"))
            UIImpactFeedbackGenerator(style: .medium).impactOccurred()
        }
        longPressWork = work
        DispatchQueue.main.asyncAfter(deadline: .now() + 0.6, execute: work)
    }

    private func finishDirect() {
        guard let touch = directTouch else { return }

        longPressWork?.cancel()
        longPressWork = nil

        let location = touch.location(in: self)
        directLastPoint = location

        // 长按触发时已经释放左键并发过右键；抬起时不再重复发送 up。
        if !longPressFired {
            delegate?.touchSurface(self, didEmit: .up(normalizedPoint(location)))
        }

        directTouch = nil
        directMoved = false
        longPressFired = false
    }

    // MARK: 触控板

    private func beginTrackpadTouch(_ touch: UITouch, at point: CGPoint) {
        guard activeTouches.count < 3 else { return }

        if activeTouches.isEmpty {
            gestureStartTime = Date()
            lastCentroid = point
            movedDistance = 0
            twoFinger = false
            suppressSingleMove = false
            scrollAccumulator = 0
        }

        activeTouches.append(touch)

        if activeTouches.count == 2 {
            twoFinger = true
            twoFingerStartTime = Date()
            movedDistance = 0
            lastCentroid = centroid(of: activeTouches)
            suppressSingleMove = true
            scrollAccumulator = 0
        }
    }

    private func centroid(of touches: [UITouch]) -> CGPoint {
        guard !touches.isEmpty else { return .zero }

        var x: CGFloat = 0
        var y: CGFloat = 0
        for touch in touches {
            let location = touch.location(in: self)
            x += location.x
            y += location.y
        }
        return CGPoint(x: x / CGFloat(touches.count), y: y / CGFloat(touches.count))
    }

    private func trackpadMoved() {
        guard !activeTouches.isEmpty else { return }

        let current = centroid(of: activeTouches)
        let previous = lastCentroid
        let delta = CGPoint(x: current.x - previous.x, y: current.y - previous.y)
        lastCentroid = current

        let distance = (delta.x * delta.x + delta.y * delta.y).squareRoot()
        movedDistance += distance

        if twoFinger && activeTouches.count >= 2 {
            // 双指滑动 = 滚轮。手指向下拖 => dy 为负（向下滚动）。
            guard movedDistance > 8 else { return }

            scrollAccumulator += -delta.y * 0.04
            guard abs(scrollAccumulator) >= 1 else { return }

            let steps = scrollAccumulator.rounded()
            scrollAccumulator -= steps
            delegate?.touchSurface(self, didEmit: .scroll(dy: steps))
        } else if activeTouches.count == 1 {
            guard !suppressSingleMove else { return }

            let dx = delta.x / max(bounds.width, 1)
            let dy = delta.y / max(bounds.height, 1)
            guard abs(dx) > 0.00005 || abs(dy) > 0.00005 else { return }

            delegate?.touchSurface(self, didEmit: .remoteMove(dx: dx, dy: dy))
        }
    }

    private func trackpadEnded(_ touches: Set<UITouch>, cancelled: Bool) {
        let endingTouches = touches.filter { activeTouches.contains($0) }
        guard !endingTouches.isEmpty else { return }

        let wasTwoFinger = twoFinger
        let startTime = wasTwoFinger ? twoFingerStartTime : gestureStartTime
        let duration = Date().timeIntervalSince(startTime)
        let slop: CGFloat = wasTwoFinger ? 12 : 5
        let wasTap = movedDistance <= slop && duration < (wasTwoFinger ? 0.5 : 0.4)

        // 双指中先抬起一根时，剩余手指只用于结束手势，不再移动光标。
        if activeTouches.count == 2 && endingTouches.count == 1 {
            suppressSingleMove = true
        }

        activeTouches.removeAll { endingTouches.contains($0) }

        if activeTouches.isEmpty {
            if !cancelled && wasTap {
                // 触控板模式点击“当前 Windows 光标”，不传坐标，避免光标跳回中心。
                delegate?.touchSurface(self, didEmit: .clickCurrent(button: wasTwoFinger ? "right" : "left"))
                UIImpactFeedbackGenerator(style: .light).impactOccurred()
            }
            resetTrackpadState()
        }
    }

    private func resetTrackpadState() {
        activeTouches.removeAll()
        twoFinger = false
        suppressSingleMove = false
        movedDistance = 0
        scrollAccumulator = 0
        lastCentroid = .zero
        gestureStartTime = Date()
        twoFingerStartTime = Date()
    }

    // MARK: 模式切换 / 清理

    private func resetAllTouches() {
        longPressWork?.cancel()
        longPressWork = nil

        if directTouch != nil, !longPressFired {
            delegate?.touchSurface(self, didEmit: .up(normalizedPoint(directLastPoint)))
        }
        directTouch = nil
        directMoved = false
        longPressFired = false

        resetTrackpadState()
    }
}

// MARK: - SwiftUI 包装

struct TouchSurface: UIViewRepresentable {
    let client: StreamClient
    let videoSize: CGSize
    @Binding var mode: TouchMode

    func makeUIView(context: Context) -> TouchSurfaceView {
        let view = TouchSurfaceView(frame: .zero)
        view.delegate = context.coordinator
        view.videoSize = videoSize
        view.mode = mode
        return view
    }

    func updateUIView(_ uiView: TouchSurfaceView, context: Context) {
        uiView.videoSize = videoSize
        uiView.mode = mode
    }

    func makeCoordinator() -> Coordinator {
        Coordinator(client: client)
    }

    final class Coordinator: NSObject, TouchSurfaceDelegate {
        private let client: StreamClient

        init(client: StreamClient) {
            self.client = client
        }

        func touchSurface(_ surface: TouchSurfaceView, didEmit event: PointerEvent) {
            switch event {
            case .move(let point):
                client.sendMove(x: Double(point.x), y: Double(point.y))
            case .down(let point):
                client.sendDown(x: Double(point.x), y: Double(point.y))
            case .up(let point):
                client.sendUp(x: Double(point.x), y: Double(point.y))
            case .click(let point, let button):
                client.sendClick(x: Double(point.x), y: Double(point.y), button: button)
            case .clickCurrent(let button):
                client.sendClickCurrent(button: button)
            case .remoteMove(let dx, let dy):
                client.sendRemoteMove(dx: Double(dx), dy: Double(dy))
            case .scroll(let dy):
                client.sendScroll(dy: Double(dy))
            }
        }
    }
}
