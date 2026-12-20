import Foundation

/// Fixed-size header plus one payload. Never retain a slice into the lifetime
/// byte stream. A completed frame owns only its own bytes, even after hours.
final class USBPacketReader {
    static let maxJPEG = 4 * 1024 * 1024
    static let maxJSON = 256 * 1024
    private var headerBytes = 0
    private var type: UInt8 = 0
    private var length = 0
    private var body = Data()
    var bufferedBytes: Int { headerBytes + body.count }

    func reset() {
        headerBytes = 0
        length = 0
        body = Data()
    }

    @discardableResult
    func consume(_ data: Data, deliver: (UInt8, Data) -> Void) -> Bool {
        data.withUnsafeBytes { (bytes: UnsafeRawBufferPointer) -> Bool in
            guard let start = bytes.baseAddress?.assumingMemoryBound(to: UInt8.self) else { return true }
            var cursor = 0
            while cursor < bytes.count {
                while headerBytes < 5 && cursor < bytes.count {
                    if headerBytes == 0 {
                        type = bytes[cursor]
                        guard (1...5).contains(type) else { reset(); return false }
                    } else {
                        length = (length << 8) | Int(bytes[cursor])
                    }
                    cursor += 1
                    headerBytes += 1
                    if headerBytes == 5 {
                        let limit = type == 1 ? Self.maxJSON : Self.maxJPEG
                        guard length > 0 && length <= limit && (type != 4 || length == 7)
                                && (type != 5 || (9...65536).contains(length))
                        else { reset(); return false }
                        body = Data(capacity: length)
                    }
                }
                guard headerBytes == 5 else { break }
                let count = min(length - body.count, bytes.count - cursor)
                if count > 0 {
                    body.append(start.advanced(by: cursor), count: count)
                    cursor += count
                }
                if body.count == length {
                    let result = body
                    reset()
                    deliver(type, result)
                }
            }
            return true
        }
    }
}
