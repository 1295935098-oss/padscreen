import CoreVideo
import Foundation
import Metal
import QuartzCore

/// Owns the NV12 texture cache and shader pipeline. The display layer can
/// block on drawable availability, so only its dedicated worker calls it.
final class VideoRenderer {
    private let queue = DispatchQueue(label: "com.padscreen.metal", qos: .userInteractive,
                                      autoreleaseFrequency: .workItem)
    private let lock = NSLock()
    private let layer: CAMetalLayer
    private let device: MTLDevice
    private let commands: MTLCommandQueue
    private var cache: CVMetalTextureCache?
    private var pipeline: MTLRenderPipelineState?
    private var patchPipeline: MTLRenderPipelineState?
    private var frames = VideoFrameGate<VideoPicture>()
    // Clock state lives on the main run loop. Only the gate is shared.
    private var clock: VideoRefreshClock?
    private var policy = VideoRefreshPolicy()
    private var refreshRate = 0
    private let preferDirect: Bool
    private var delivery: VideoDelivery?
    private var useStandardLink = false
    private weak var store: FrameStore?

    init?(layer: CAMetalLayer, store: FrameStore, preferDirect: Bool) {
        guard let device = MTLCreateSystemDefaultDevice(),
              let commands = device.makeCommandQueue() else { return nil }
        self.preferDirect = preferDirect
        self.device = device
        self.commands = commands
        self.layer = layer
        self.store = store
        layer.device = device
        layer.pixelFormat = .bgra8Unorm
        layer.framebufferOnly = true
        layer.presentsWithTransaction = false
        // Keep one spare while the compositor retires a displayed surface.
        // The refresh gate, not the pool size, limits submissions.
        layer.maximumDrawableCount = 3
        layer.allowsNextDrawableTimeout = true
        layer.isOpaque = true
        layer.colorspace = CGColorSpace(name: CGColorSpace.sRGB)
    }

    func configure(target: Int, screenHz: Int?) {
        dispatchPrecondition(condition: .onQueue(.main))
        let rate = screenHz.map { VideoRefreshPolicy.rate(target: target, screen: $0) } ?? 0
        guard rate != refreshRate else { return }
        startClock(rate: rate)
    }

    private func setMode(_ mode: VideoDelivery?) {
        delivery = mode
        lock.lock()
        frames.mode = mode
        let ready = frames.beginRefresh(on: .ready)
        lock.unlock()
        if ready { enqueueDraw(nil) }
    }

    private func startClock(rate: Int) {
        clock?.invalidate()
        clock = nil
        refreshRate = rate
        policy = VideoRefreshPolicy()
        guard rate > 0 else { setMode(nil); return }
        let hz = Float(rate)
        let range = CAFrameRateRange(minimum: hz, maximum: hz, preferred: hz)
        #if !targetEnvironment(simulator)
        if #available(iOS 17.0, *), !preferDirect && !useStandardLink {
            setMode(.metal)
            clock = MetalVideoClock(renderer: self, layer: layer, range: range)
            return
        }
        #endif
        // In direct mode this clock observes the screen, never gates a frame.
        setMode(preferDirect && !useStandardLink ? .direct : .standard)
        clock = StandardVideoClock(renderer: self, range: range)
    }

    func submit(_ picture: VideoPicture) {
        dispatchPrecondition(condition: .onQueue(.main))
        if let delivery, delivery != .standard,
           policy.received(at: FrameStore.clock, target: refreshRate, direct: delivery == .direct) {
            useStandardLink = true
            startClock(rate: refreshRate)
        }
        lock.lock()
        let replaced = frames.offer(picture)
        let ready = frames.beginRefresh(on: .ready)
        lock.unlock()
        if ready { enqueueDraw(nil) }
        if replaced { store?.videoSkipped(picture) }
    }

    func stop() {
        lock.lock()
        frames.stop()
        lock.unlock()
        startClock(rate: 0)
    }

    func refresh(drawable: CAMetalDrawable?) {
        dispatchPrecondition(condition: .onQueue(.main))
        guard let delivery else { return }
        policy.tick()
        store?.videoRefresh(driver: delivery.rawValue)
        guard delivery != .direct else { return }
        lock.lock()
        let draw = frames.beginRefresh()
        lock.unlock()
        if draw { enqueueDraw(drawable) }
    }

    private func enqueueDraw(_ drawable: CAMetalDrawable?) {
        queue.async { [weak self] in self?.drawLatest(supplied: drawable) }
    }

    private func drawLatest(supplied: CAMetalDrawable?) {
        defer {
            // Offer and completion share one gate. If an arrival raced the
            // draw, arrange exactly one more work item, never one per packet.
            lock.lock()
            frames.finish()
            let ready = frames.beginRefresh(on: .ready)
            lock.unlock()
            if ready { enqueueDraw(nil) }
        }
        // Pipeline creation and drawable acquisition can both stall.
        // Keep accepting replacement pictures until those waits are over.
        let ready = prepare()
        let drawable = supplied ?? (ready ? layer.nextDrawable() : nil)
        lock.lock()
        let frame = frames.takeLatest()
        lock.unlock()
        guard let picture = frame, let store, store.beginRendering(picture) else { return }
        guard ready, let drawable, draw(picture, into: drawable, linked: supplied != nil) else {
            reportFailure(picture)
            return
        }
    }

    // A mode change retires the old layer without ending the USB session.
    // Its late driver errors must not disable video on the new layer.
    private func reportFailure(_ picture: VideoPicture) {
        DispatchQueue.main.async { [weak self] in
            guard let self, self.delivery != nil else { return }
            self.store?.videoFailed(picture)
        }
    }

    private func prepare() -> Bool {
        if pipeline != nil && cache != nil { return true }
        guard let library = device.makeDefaultLibrary(),
              let vertex = library.makeFunction(name: "padVideoVertex"),
              let fragment = library.makeFunction(name: "padVideoFragment") else { return false }
        let config = MTLRenderPipelineDescriptor()
        config.vertexFunction = vertex
        config.fragmentFunction = fragment
        config.colorAttachments[0].pixelFormat = .bgra8Unorm
        pipeline = try? device.makeRenderPipelineState(descriptor: config)
        if let overlay = library.makeFunction(name: "padPatchFragment") {
            config.fragmentFunction = overlay
            patchPipeline = try? device.makeRenderPipelineState(descriptor: config)
        }
        return pipeline != nil && CVMetalTextureCacheCreate(kCFAllocatorDefault, nil, device, nil, &cache) == kCVReturnSuccess
    }

    private func texture(_ image: CVPixelBuffer, plane: Int, format: MTLPixelFormat) -> CVMetalTexture? {
        guard let cache else { return nil }
        var result: CVMetalTexture?
        let status = CVMetalTextureCacheCreateTextureFromImage(kCFAllocatorDefault, cache, image,
            nil, format, CVPixelBufferGetWidthOfPlane(image, plane),
            CVPixelBufferGetHeightOfPlane(image, plane), plane, &result)
        return status == kCVReturnSuccess ? result : nil
    }

    private func draw(_ picture: VideoPicture, into drawable: CAMetalDrawable, linked: Bool) -> Bool {
        guard let pipeline,
              let y = texture(picture.pixels, plane: 0, format: .r8Unorm),
              let uv = texture(picture.pixels, plane: 1, format: .rg8Unorm),
              let luma = CVMetalTextureGetTexture(y),
              let chroma = CVMetalTextureGetTexture(uv),
              let command = commands.makeCommandBuffer() else { return false }

        var overlay: MTLTexture?
        if let patch = picture.patch {
            let config = MTLTextureDescriptor.texture2DDescriptor(pixelFormat: .bgra8Unorm,
                width: patch.width, height: patch.height, mipmapped: false)
            config.usage = .shaderRead
            config.storageMode = .shared
            guard patchPipeline != nil, let surface = device.makeTexture(descriptor: config) else { return false }
            patch.pixels.withUnsafeBytes { (ptr: UnsafeRawBufferPointer) in
                if let base = ptr.baseAddress {
                    surface.replace(region: MTLRegionMake2D(0, 0, patch.width, patch.height),
                                    mipmapLevel: 0, withBytes: base, bytesPerRow: 4 * patch.width)
                }
            }
            overlay = surface
        }
        let pass = MTLRenderPassDescriptor()
        pass.colorAttachments[0].texture = drawable.texture
        pass.colorAttachments[0].loadAction = .dontCare
        pass.colorAttachments[0].storeAction = .store
        guard let encoder = command.makeRenderCommandEncoder(descriptor: pass) else { return false }
        encoder.setRenderPipelineState(pipeline)
        encoder.setFragmentTexture(luma, index: 0)
        encoder.setFragmentTexture(chroma, index: 1)
        encoder.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
        if let patch = picture.patch, let overlay, let patchPipeline {
            let scaleX = Double(drawable.texture.width) / Double(CVPixelBufferGetWidth(picture.pixels))
            let scaleY = Double(drawable.texture.height) / Double(CVPixelBufferGetHeight(picture.pixels))
            encoder.setViewport(MTLViewport(originX: Double(patch.x) * scaleX, originY: Double(patch.y) * scaleY,
                                              width: Double(patch.width) * scaleX, height: Double(patch.height) * scaleY,
                                              znear: 0, zfar: 1))
            encoder.setRenderPipelineState(patchPipeline)
            encoder.setFragmentTexture(overlay, index: 0)
            encoder.drawPrimitives(type: .triangle, vertexStart: 0, vertexCount: 3)
        }
        encoder.endEncoding()

        // Keep CoreVideo's wrappers alive until Metal finishes reading both
        // planes. A receipt ACK is never used as a presentation timestamp.
        command.addCompletedHandler { [weak self] buffer in
            withExtendedLifetime((picture.pixels, y, uv)) {}
            if buffer.status == .error { self?.reportFailure(picture) }
        }
        let committedAt = FrameStore.clock
        #if targetEnvironment(simulator)
        // The simulator SDK omits MTLDrawable's presentation-timing API.
        // Exercise the rendering lifecycle without claiming optical timing.
        command.addCompletedHandler { [weak self] buffer in
            guard buffer.status == .completed else { return }
            let completed = FrameStore.clock
            DispatchQueue.main.async { [weak self] in
                guard let self, self.delivery != nil else { return }
                self.policy.didPresent()
                self.store?.videoPresented(picture, at: completed, committedAt: committedAt)
            }
        }
        #else
        drawable.addPresentedHandler { [weak self, weak store] output in
            let stamp = output.presentedTime
            DispatchQueue.main.async { [weak self, weak store] in
                guard let self, self.delivery != nil else { return }
                guard let time = VideoPresentation.time(stamp, decoded: picture.decoded) else {
                    store?.videoSkipped(picture)
                    return
                }
                self.policy.didPresent()
                store?.videoPresented(picture, at: time, committedAt: committedAt)
            }
        }
        #endif
        lock.lock()
        let stopped = frames.stopped || frames.mode == nil
        lock.unlock()
        guard !stopped else { return true }
        if linked {
            // The Metal display link supplies its own drawable and deadline.
            // Submit all commands before requesting its presentation.
            command.commit()
            drawable.present()
        } else {
            command.present(drawable)
            command.commit()
        }
        return true
    }
}
