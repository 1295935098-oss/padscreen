import Foundation
import Compression

/// A raw RFC 1951 BGRA patch. The sender always includes the union of the
/// dirty regions since the last AVC image, so no prior patch is required.
struct DesktopPatch {
    let x: Int
    let y: Int
    let width: Int
    let height: Int
    let pixels: Data

    init?(_ data: Data, width canvasWidth: Int, height canvasHeight: Int) {
        guard (9...65536).contains(data.count) else { return nil }
        let b = Array(data.prefix(8))
        func number(_ offset: Int) -> Int { Int(b[offset]) * 256 + Int(b[offset + 1]) }
        x = number(0)
        y = number(2)
        width = number(4)
        height = number(6)
        guard width > 0, height > 0, x + width <= canvasWidth, y + height <= canvasHeight,
              width * height <= 262144 else { return nil }
        let exact = width * height * 4
        // Reserve one extra byte so a stream that expands past the claimed
        // dimensions cannot be mistaken for a correct, just-full buffer.
        var raw = Data(count: exact + 1)
        let n = data.withUnsafeBytes { (source: UnsafeRawBufferPointer) -> Int in
            raw.withUnsafeMutableBytes { (target: UnsafeMutableRawBufferPointer) -> Int in
                guard let input = source.baseAddress?.assumingMemoryBound(to: UInt8.self),
                      let output = target.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return 0 }
                return compression_decode_buffer(output, exact + 1, input.advanced(by: 8),
                                                 source.count - 8, nil, COMPRESSION_ZLIB)
            }
        }
        guard n == exact else { return nil }
        raw.removeLast()
        pixels = raw
    }
}
