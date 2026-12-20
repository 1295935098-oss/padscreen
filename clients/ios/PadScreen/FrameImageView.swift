import Combine
import SwiftUI
import UIKit
import Metal
import QuartzCore

/// Video and pointer updates do not invalidate the SwiftUI hierarchy.
struct FrameImageView: UIViewRepresentable {
    let store: FrameStore
    let targetFPS: Int
    let preferDirect: Bool
    func makeUIView(context: Context) -> DisplaySurface { DisplaySurface(store, preferDirect: preferDirect) }
    func updateUIView(_ uiView: DisplaySurface, context: Context) {
        uiView.targetFPS = targetFPS
        uiView.updatePreference(preferDirect)
    }
    static func dismantleUIView(_ uiView: DisplaySurface, coordinator: ()) { uiView.stop() }
}

final class DisplaySurface: UIView {
    private weak var store: FrameStore?
    private var subscriptions = Set<AnyCancellable>()
    private let jpeg = UIImageView()
    private var screen: CAMetalLayer?
    private var renderer: VideoRenderer?
    var targetFPS: Int = 60 {
        didSet { if oldValue != targetFPS { configureRefresh() } }
    }
    private var preferDirect: Bool
    private var size = CGSize.zero
    private let cursor = UIImageView()
    private var pointer: RemotePointer?
    private var style: UInt8 = 0

    init(_ store: FrameStore, preferDirect: Bool) {
        self.preferDirect = preferDirect
        super.init(frame: .zero)
        self.store = store
        isUserInteractionEnabled = false
        clipsToBounds = true
        backgroundColor = .black
        jpeg.contentMode = .scaleAspectFit
        addSubview(jpeg)
        cursor.isHidden = true
        cursor.contentMode = .scaleAspectFit
        cursor.tintColor = .white
        cursor.layer.shadowOffset = .zero
        cursor.layer.shadowColor = UIColor.black.cgColor
        cursor.layer.shadowOpacity = 1
        cursor.layer.shadowRadius = 1.5
        addSubview(cursor)

        store.images.sink { [weak self] in self?.showJPEG($0) }.store(in: &subscriptions)
        store.videos.sink { [weak self] in self?.showVideo($0) }.store(in: &subscriptions)
        store.pointers.sink { [weak self] in
            self?.pointer = $0
            self?.placeCursor()
        }.store(in: &subscriptions)
        pointer = store.currentPointer
        if let frame = store.currentVideo { showVideo(frame) }
        else { showJPEG(store.current) }
    }

    required init?(coder: NSCoder) { fatalError("Use init(_:)") }

    func updatePreference(_ immediate: Bool) {
        guard preferDirect != immediate else { return }
        preferDirect = immediate
        // A display link owns its own drawable pool. Use a fresh layer on
        // this explicit switch instead of racing nextDrawable on the old one.
        if renderer != nil, let frame = store?.currentVideo {
            removeVideo()
            showVideo(frame)
        }
    }

    func stop() {
        subscriptions.removeAll()
        removeVideo()
        jpeg.image = nil
    }

    private func removeVideo() {
        renderer?.stop()
        renderer = nil
        screen?.removeFromSuperlayer()
        screen = nil
        size = .zero
        cursor.isHidden = true
    }

    private func showJPEG(_ image: UIImage?) {
        if screen != nil { removeVideo() }
        jpeg.image = image
        jpeg.isHidden = false
    }

    private func showVideo(_ frame: VideoPicture?) {
        guard let frame, let store else { removeVideo(); return }
        if screen == nil {
            let metal = CAMetalLayer()
            guard let next = VideoRenderer(layer: metal, store: store, preferDirect: preferDirect) else { store.videoFailed(frame); return }
            screen = metal
            renderer = next
            layer.insertSublayer(metal, below: cursor.layer)
        }
        jpeg.isHidden = true
        jpeg.image = nil
        if frame.size != size {
            size = frame.size
            updateScreen()
        }
        renderer?.submit(frame)
    }

    override func didMoveToWindow() {
        super.didMoveToWindow()
        configureRefresh()
    }

    private func configureRefresh() {
        let hz = bounds.isEmpty ? nil : window?.screen.maximumFramesPerSecond
        renderer?.configure(target: targetFPS, screenHz: hz)
    }

    override func layoutSubviews() {
        super.layoutSubviews()
        jpeg.frame = bounds
        updateScreen()
    }

    private func updateScreen() {
        guard let screen, size.width > 0, size.height > 0 else { return }
        let scale = min(bounds.width / size.width, bounds.height / size.height)
        let w = size.width * scale, h = size.height * scale
        CATransaction.begin()
        CATransaction.setDisableActions(true)
        screen.frame = CGRect(x: bounds.midX - w / 2, y: bounds.midY - h / 2, width: w, height: h)
        if screen.drawableSize != size { screen.drawableSize = size }
        CATransaction.commit()
        configureRefresh()
        placeCursor()
    }

    private func placeCursor() {
        guard let rect = screen?.frame, let pointer, pointer.style != 0, rect.width > 0 else {
            cursor.isHidden = true
            return
        }
        if pointer.style != style {
            style = pointer.style
            let symbol: String
            switch style {
            case 2: symbol = "text.cursor"
            case 3: symbol = "hand.point.up.left.fill"
            case 4: symbol = "plus"
            case 5: symbol = "arrow.left.and.right"
            case 6: symbol = "arrow.up.and.down"
            case 7: symbol = "arrow.up.left.and.arrow.down.right"
            case 8: symbol = "arrow.up.right.and.arrow.down.left"
            case 9: symbol = "arrow.up.and.down.and.arrow.left.and.right"
            case 10: symbol = "hourglass"
            default: symbol = "cursorarrow"
            }
            cursor.image = UIImage(systemName: symbol) ?? UIImage(systemName: "cursorarrow")
        }
        let side = max(12, min(64, pointer.width * rect.width))
        let hot: CGFloat = style == 1 || style == 3 ? 0.13 : 0.5
        cursor.frame = CGRect(x: rect.minX + pointer.x * rect.width - hot * side,
                              y: rect.minY + pointer.y * rect.height - hot * side,
                              width: side, height: side)
        cursor.isHidden = false
    }
}
