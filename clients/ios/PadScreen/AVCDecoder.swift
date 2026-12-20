import Foundation
import CoreMedia
import CoreVideo
import VideoToolbox

/// A single complete, non-reordered Annex B picture from the USB stream.
/// Only parameter sets and coded slices enter VideoToolbox. Never consult
/// H.264 dimensions without first validating them via CoreMedia.
struct AVCAccessUnit {
    let sps: Data?
    let pps: Data?
    let isIDR: Bool
    let sample: Data

    init?(_ bytes: Data) {
        guard bytes.count >= 5, bytes.count <= USBPacketReader.maxJPEG else { return nil }
        var sequence: Data?
        var picture: Data?
        var key: Bool?
        var output = Data(capacity: bytes.count)
        let valid = bytes.withUnsafeBytes { (raw: UnsafeRawBufferPointer) -> Bool in
            guard let p = raw.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return false }
            let n = raw.count
            var start = 0
            var i = 0
            var zeros = 0
            var units = 0
            func append(_ end: Int) -> Bool {
                guard end - start >= 2, p[start] & 0x80 == 0 else { return false }
                let type = p[start] & 31
                let size = end - start
                let ptr = p.advanced(by: start)
                switch type {
                case 7:
                    guard sequence == nil, size >= 4, size <= 4096, key == nil else { return false }
                    sequence = Data(bytes: ptr, count: size)
                case 8:
                    guard picture == nil, size <= 4096, key == nil else { return false }
                    picture = Data(bytes: ptr, count: size)
                case 1, 5:
                    let intra = type == 5
                    if let key, key != intra { return false }
                    key = intra
                    var len = UInt32(size).bigEndian
                    withUnsafeBytes(of: &len) { output.append(contentsOf: $0) }
                    output.append(ptr, count: size)
                case 6, 9, 12: break  // SEI, AUD, filler
                default: return false
                }
                return true
            }
            while i < n {
                let b = p[i]
                if b == 0 { zeros += 1 }
                else {
                    if b == 1 && zeros >= 2 {
                        if units == 0 {
                            guard i == zeros else { return false }
                        } else if !append(i - zeros) { return false }
                        units += 1
                        guard units <= 128 else { return false }
                        start = i + 1
                    }
                    zeros = 0
                }
                i += 1
            }
            return units > 0 && append(n - zeros)
        }
        guard valid, let intra = key, !output.isEmpty,
              (sequence == nil) == (picture == nil),
              (intra || sequence == nil) else { return nil }
        sps = sequence
        pps = picture
        isIDR = intra
        sample = output
    }
}

/// Owned by exactly one serial worker. Decode without enabling either
/// temporal processing or asynchronous reordering. Encoded references are
/// retained by VT, decoded output buffers are passed directly to Metal.
final class AVCDecoder {
    enum Failure: Error {
        case needIDR, unsupported, malformed
        case decoder(OSStatus)
    }

    private var format: CMVideoFormatDescription?
    private var session: VTDecompressionSession?
    private var lastSPS: Data?
    private var lastPPS: Data?
    private var base: CVPixelBuffer?
    struct Picture {
        let pixels: CVPixelBuffer
        let patch: DesktopPatch?
    }

    func picture(_ data: Data, patch: Bool) throws -> Picture {
        if patch {
            guard let base else { throw Failure.needIDR }
            guard let overlay = DesktopPatch(data, width: CVPixelBufferGetWidth(base),
                                            height: CVPixelBufferGetHeight(base)) else { throw Failure.malformed }
            return Picture(pixels: base, patch: overlay)
        }
        let image = try decode(data)
        base = image
        return Picture(pixels: image, patch: nil)
    }
    private final class Output {
        var image: CVPixelBuffer?
        var status: OSStatus = noErr
    }

    deinit { reset() }

    func reset() {
        base = nil
        if let session { VTDecompressionSessionInvalidate(session) }
        session = nil
        format = nil
        lastSPS = nil
        lastPPS = nil
    }

    private func configure(sps: Data, pps: Data) throws {
        if session != nil && sps == lastSPS && pps == lastPPS { return }
        reset()
        var description: CMFormatDescription?
        let status: OSStatus = sps.withUnsafeBytes { (ss: UnsafeRawBufferPointer) in
            pps.withUnsafeBytes { (pp: UnsafeRawBufferPointer) -> OSStatus in
                guard let a = ss.baseAddress?.assumingMemoryBound(to: UInt8.self),
                      let b = pp.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return -1 }
                return CMVideoFormatDescriptionCreateFromH264ParameterSets(
                    allocator: kCFAllocatorDefault, parameterSetCount: 2,
                    parameterSetPointers: [a, b], parameterSetSizes: [ss.count, pp.count],
                    nalUnitHeaderLength: 4, formatDescriptionOut: &description)
            }
        }
        guard status == noErr, let description else { throw Failure.malformed }
        let dimensions = CMVideoFormatDescriptionGetDimensions(description)
        let w = Int(dimensions.width), h = Int(dimensions.height)
        guard (320...4096).contains(w), (128...4096).contains(h),
              w.isMultiple(of: 2), h.isMultiple(of: 2),
              ((w+15)/16) * ((h+15)/16) <= 36864 else { throw Failure.unsupported }

        let attributes: [CFString: Any] = [
            kCVPixelBufferPixelFormatTypeKey: kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange,
            kCVPixelBufferMetalCompatibilityKey: true,
            kCVPixelBufferIOSurfacePropertiesKey: [:] as [String: Any]
        ]
        var created: VTDecompressionSession?
        let result = VTDecompressionSessionCreate(allocator: kCFAllocatorDefault,
            formatDescription: description, decoderSpecification: nil,
            imageBufferAttributes: attributes as CFDictionary,
            outputCallback: nil, decompressionSessionOut: &created)
        guard result == noErr, let created else { throw Failure.unsupported }
        VTSessionSetProperty(created, key: kVTDecompressionPropertyKey_RealTime, value: kCFBooleanTrue)
        session = created
        format = description
        lastSPS = sps
        lastPPS = pps
    }

    func decode(_ bytes: Data) throws -> CVPixelBuffer {
        guard let unit = AVCAccessUnit(bytes) else { reset(); throw Failure.malformed }
        if unit.isIDR, let sps = unit.sps, let pps = unit.pps { try configure(sps: sps, pps: pps) }
        guard let session, let format else { throw Failure.needIDR }

        var block: CMBlockBuffer?
        let n = unit.sample.count
        let status = CMBlockBufferCreateWithMemoryBlock(allocator: kCFAllocatorDefault, memoryBlock: nil,
            blockLength: n, blockAllocator: kCFAllocatorDefault, customBlockSource: nil,
            offsetToData: 0, dataLength: n, flags: 0, blockBufferOut: &block)
        guard status == noErr, let block else { throw Failure.decoder(status) }
        let copied: OSStatus = unit.sample.withUnsafeBytes { ptr in
            guard let addr = ptr.baseAddress else { return -1 }
            return CMBlockBufferReplaceDataBytes(with: addr, blockBuffer: block,
                                                 offsetIntoDestination: 0, dataLength: n)
        }
        guard copied == noErr else { throw Failure.decoder(copied) }
        var sample: CMSampleBuffer?
        var size = n
        var timing = CMSampleTimingInfo(duration: .invalid,
            presentationTimeStamp: CMClockGetTime(CMClockGetHostTimeClock()), decodeTimeStamp: .invalid)
        let sampleStatus = CMSampleBufferCreateReady(allocator: kCFAllocatorDefault,
            dataBuffer: block, formatDescription: format, sampleCount: 1,
            sampleTimingEntryCount: 1, sampleTimingArray: &timing,
            sampleSizeEntryCount: 1, sampleSizeArray: &size, sampleBufferOut: &sample)
        guard sampleStatus == noErr, let sample else { throw Failure.decoder(sampleStatus) }
        let result = Output()
        let code = VTDecompressionSessionDecodeFrame(session, sampleBuffer: sample, flags: [], infoFlagsOut: nil) {
            status, _, image, _, _ in
            result.status = status
            result.image = image
        }
        guard code == noErr, result.status == noErr, let image = result.image else {
            reset()
            throw Failure.decoder(code == noErr ? result.status : code)
        }
        let dims = CMVideoFormatDescriptionGetDimensions(format)
        guard CVPixelBufferGetWidth(image) == Int(dims.width),
              CVPixelBufferGetHeight(image) == Int(dims.height),
              CVPixelBufferGetPlaneCount(image) == 2,
              CVPixelBufferGetPixelFormatType(image) == kCVPixelFormatType_420YpCbCr8BiPlanarVideoRange else {
            reset()
            throw Failure.unsupported
        }
        return image
    }
}
