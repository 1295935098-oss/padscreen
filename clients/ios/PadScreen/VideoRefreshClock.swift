import Foundation
import QuartzCore
import Metal

// Owned by the renderer. Run loops retain their links, so leave no strong
// path back to the stream, and invalidate on detach, JPEG or disconnect.
protocol VideoRefreshClock: AnyObject {
    func invalidate()
}

final class StandardVideoClock: NSObject, VideoRefreshClock {
    private weak var renderer: VideoRenderer?
    private var link: CADisplayLink?

    init(renderer: VideoRenderer, range: CAFrameRateRange) {
        self.renderer = renderer
        super.init()
        let timer = CADisplayLink(target: self, selector: #selector(refresh(_:)))
        timer.preferredFrameRateRange = range
        link = timer
        timer.add(to: .main, forMode: .common)
    }

    @objc private func refresh(_ sender: CADisplayLink) {
        guard let renderer else { invalidate(); return }
        renderer.refresh(drawable: nil)
    }

    func invalidate() {
        link?.invalidate()
        link = nil
        renderer = nil
    }
}

#if !targetEnvironment(simulator)
@available(iOS 17.0, *)
final class MetalVideoClock: NSObject, VideoRefreshClock, CAMetalDisplayLinkDelegate {
    private weak var renderer: VideoRenderer?
    private var link: CAMetalDisplayLink?

    init(renderer: VideoRenderer, layer: CAMetalLayer, range: CAFrameRateRange) {
        self.renderer = renderer
        super.init()
        let timer = CAMetalDisplayLink(metalLayer: layer)
        timer.preferredFrameLatency = 1
        timer.preferredFrameRateRange = range
        timer.delegate = self
        link = timer
        timer.add(to: .main, forMode: .common)
    }

    func metalDisplayLink(_ link: CAMetalDisplayLink, needsUpdate update: CAMetalDisplayLink.Update) {
        guard let renderer else { invalidate(); return }
        renderer.refresh(drawable: update.drawable)
    }

    func invalidate() {
        link?.invalidate()
        link = nil
        renderer = nil
    }
}
#endif
