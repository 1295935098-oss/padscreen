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
    private var pending: VideoPicture?
    private var running = false
    private var valid = true
    private weak var store: FrameStore?

    init?(layer: CAMetalLayer, store: FrameStore) {
        guard let device = MTLCreateSystemDefaultDevice(),
              let commands = device.makeCommandQueue() else { return nil }
        self.device = device
        self.commands = commands
        self.layer = layer
        self.store = store
        layer.device = device
        layer.pixelFormat = .bgra8Unorm
        layer.framebufferOnly = true
        layer.presentsWithTransaction = false
        layer.maximumDrawableCount = 2
        layer.allowsNextDrawableTimeout = true
        layer.isOpaque = true
        layer.colorspace = CGColorSpace(name: CGColorSpace.sRGB)
    }

    func submit(_ picture: VideoPicture) {
        lock.lock()
        defer { lock.unlock() }
        guard valid else { return }
        pending = picture
        if !running {
            running = true
            queue.async { [weak self] in self?.drawLatest() }
        }
    }

    func stop() {
        lock.lock()
        pending = nil
        valid = false
        lock.unlock()
    }

    private func drawLatest() {
        lock.lock()
        guard let picture = pending, valid else { running = false; lock.unlock(); return }
        pending = nil
        lock.unlock()
        if !draw(picture) { store?.videoFailed(picture) }
        lock.lock()
        if pending != nil && valid { queue.async { [weak self] in self?.drawLatest() } }
        else { running = false }
        lock.unlock()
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

    private func draw(_ picture: VideoPicture) -> Bool {
        guard prepare(), let pipeline,
              let y = texture(picture.pixels, plane: 0, format: .r8Unorm),
              let uv = texture(picture.pixels, plane: 1, format: .rg8Unorm),
              let luma = CVMetalTextureGetTexture(y),
              let chroma = CVMetalTextureGetTexture(uv),
              let command = commands.makeCommandBuffer(), let drawable = layer.nextDrawable() else { return false }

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
        command.addCompletedHandler { [weak store] buffer in
            withExtendedLifetime((picture.pixels, y, uv)) {}
            if buffer.status == .error { store?.videoFailed(picture) }
        }
        #if targetEnvironment(simulator)
        // The simulator SDK omits MTLDrawable's presentation-timing API.
        // Exercise the rendering lifecycle without claiming optical timing.
        command.addCompletedHandler { [weak store] buffer in
            guard buffer.status == .completed else { return }
            let completed = FrameStore.clock
            DispatchQueue.main.async { [weak store] in store?.videoPresented(picture, at: completed) }
        }
        #else
        drawable.addPresentedHandler { [weak store] output in
            let now = FrameStore.clock
            let stamp = output.presentedTime
            let time = stamp >= picture.decoded && stamp <= now ? stamp : now
            DispatchQueue.main.async { [weak store] in store?.videoPresented(picture, at: time) }
        }
        #endif
        command.present(drawable)
        command.commit()
        return true
    }
}
