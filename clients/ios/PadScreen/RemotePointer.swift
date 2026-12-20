import Foundation
import CoreGraphics

struct RemotePointer: Equatable {
    let style: UInt8
    let x: CGFloat
    let y: CGFloat
    let width: CGFloat

    init?(_ data: Data) {
        guard data.count == 7 else { return nil }
        let b = [UInt8](data)
        guard b[0] <= 10 else { return nil }
        func normalized(_ i: Int) -> CGFloat {
            CGFloat((Int(b[i]) << 8) | Int(b[i+1])) / 65535
        }
        style = b[0]
        x = normalized(1)
        y = normalized(3)
        width = min(0.15, normalized(5))
    }
}
