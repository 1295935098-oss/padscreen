import Foundation
import Darwin

@main
enum PacketSoak {
    static func peakMiB() -> Int {
        var usage = rusage()
        getrusage(RUSAGE_SELF, &usage)
        return Int(usage.ru_maxrss) / 1048576
    }

    static func main() {
        let reader = USBPacketReader()
        let payloadSize = 128 * 1024
        var packet = Data([2, 0, 2, 0, 0])
        packet.append(Data(repeating: 77, count: payloadSize))
        let fragmentA = packet.prefix(3)
        let fragmentB = packet.dropFirst(3)
        let fragmentC = packet.prefix(7193)
        let fragmentD = packet.dropFirst(7193)
        var packets = 0
        var bytes: UInt64 = 0
        func ingest(_ data: Data) {
            let ok = reader.consume(data) { kind, body in
                precondition(kind == 2 && body.count == payloadSize)
                precondition(body.first == 77 && body.last == 77)
                bytes += UInt64(body.count)
                packets += 1
            }
            precondition(ok)
        }
        let before = peakMiB()
        for block in 1...6 {
            for n in 0..<8192 {
                autoreleasepool {
                    if n % 3 == 0 { ingest(fragmentA); ingest(fragmentB) }
                    else if n % 3 == 1 { ingest(fragmentC); ingest(fragmentD) }
                    else { ingest(packet) }
                }
                precondition(reader.bufferedBytes == 0)
            }
            print("USB soak \(block) GiB: \(packets) packets, peak RSS \(peakMiB()) MiB")
        }
        precondition(bytes == 6 * 1024 * 1024 * 1024 && packets == 49152)
        let delta = peakMiB() - before
        precondition(delta < 96, "Unbounded framing storage")
        print("USB soak PASS: 6 GiB, 49152 packets, peak growth \(delta) MiB")
        // A small reproduction of the previous slicing pattern. Cap the input
        // so the baseline test itself cannot allocate a multi-GB buffer.
        let previousPeak = peakMiB()
        var old = Data()
        for _ in 0..<640 {
            autoreleasepool {
                old.append(packet)
                let start = old.startIndex
                let p = old.subdata(in: start+5..<start+packet.count)
                precondition(p.count == payloadSize)
                old.removeFirst(packet.count)
            }
        }
        print("v9 80 MiB probe: end index \(old.startIndex), remaining \(old.count), additional peak \(peakMiB()-previousPeak) MiB")
    }
}
