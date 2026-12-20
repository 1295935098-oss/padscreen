import Foundation

enum VideoDelivery: String {
    case direct, metal, standard
    static let preferenceKey = "preferImmediateUSBVideo"
}

enum RenderEvent { case ready, tick }

// Protected by VideoRenderer's lock. Only decoded pictures enter here.
// The entire compressed H.264 reference chain still goes to VideoToolbox.
struct VideoFrameGate<Frame> {
    var mode: VideoDelivery? = .standard
    private var pending: Frame?
    private var busy = false
    private(set) var stopped = false

    // Return true when a newer frame replaces an unsubmitted picture.
    mutating func offer(_ frame: Frame) -> Bool {
        guard !stopped else { return false }
        let replaced = pending != nil
        pending = frame
        return replaced
    }

    mutating func beginRefresh(on event: RenderEvent = .tick) -> Bool {
        guard !stopped, let mode, !busy, pending != nil else { return false }
        guard (mode == .direct) == (event == .ready) else { return false }
        busy = true
        return true
    }

    // Call only once the drawable is available. Never reserve a picture
    // before blocking on the compositor or warming up the shaders.
    mutating func takeLatest() -> Frame? {
        guard busy, !stopped, mode != nil else { return nil }
        defer { pending = nil }
        return pending
    }

    mutating func finish() { busy = false }
    mutating func stop() { pending = nil; mode = nil; stopped = true }
}

// Fall back to standard refresh pacing once if continuous input is
// consistently under-presented. A quiet desktop is not a failure.
struct VideoRefreshPolicy {
    private var start: TimeInterval?
    private var ticks = 0, arrivals = 0, presented = 0, slowWindows = 0

    static func rate(target: Int, screen: Int) -> Int {
        min(max(1, screen), target > 60 ? 120 : 60)
    }

    static func limit(target: Int, source: Int, screen: Int) -> Int {
        let hz = source == 59 || source == 119 ? source + 1 : source
        return min(target, hz >= 24 ? hz : 120, screen >= 24 ? screen : 120)
    }

    mutating func tick() { ticks += 1 }
    mutating func didPresent() { presented += 1 }

    mutating func received(at now: TimeInterval, target: Int, direct: Bool = false) -> Bool {
        guard let start else { self.start = now; return false }
        arrivals += 1
        let elapsed = now - start
        guard elapsed >= 1 else { return false }
        defer { self.start = now; ticks = 0; arrivals = 0; presented = 0 }
        if !direct && ticks == 0 { return true }
        let expected = Double(min(target, 60)) * elapsed
        let visible = direct ? presented : min(ticks, presented)
        if Double(arrivals) >= expected * 0.80 && Double(visible) < expected * 0.68 {
            slowWindows += 1
        } else {
            slowWindows = 0
        }
        return slowWindows >= 2
    }
}

struct RenderCounters {
    var ticks = 0
    var skipped = 0
    var submitted = 0
    var waitMs = 0.0
    var driver = ""
    private(set) var measured = 0
    private(set) var decodeCommit = 0.0
    private(set) var commitDisplay = 0.0
    private(set) var displayOver25 = 0
    private var previous: TimeInterval?

    mutating func visible(decoded: TimeInterval, committed: TimeInterval, displayed: TimeInterval) {
        guard decoded.isFinite, decoded <= committed, committed <= displayed, displayed.isFinite,
              displayed > 0, displayed > (previous ?? 0) else { return }
        measured += 1
        decodeCommit += (committed - decoded) * 1000
        commitDisplay += (displayed - committed) * 1000
        if let previous, displayed - previous > 0.025 { displayOver25 += 1 }
        previous = displayed
    }
}

struct RenderMeter {
    struct Sample {
        let linkFPS: Double
        let skipped: Int
        let waitMs: Double
        let decodeCommit: Double
        let commitDisplay: Double
        let displayOver25: Int
    }

    private var previous: (RenderCounters, TimeInterval)?
    mutating func sample(_ current: RenderCounters, at now: TimeInterval) -> Sample? {
        defer { previous = (current, now) }
        guard let (last, time) = previous, time < now, current.ticks >= last.ticks,
              current.skipped >= last.skipped, current.submitted >= last.submitted,
              current.measured >= last.measured, current.displayOver25 >= last.displayOver25 else { return nil }
        let drawn = current.submitted - last.submitted
        let count = Double(current.measured - last.measured)
        return Sample(linkFPS: Double(current.ticks - last.ticks) / (now - time),
                      skipped: current.skipped - last.skipped,
                      waitMs: drawn == 0 ? -1 : (current.waitMs - last.waitMs) / Double(drawn),
                      decodeCommit: count == 0 ? -1 : (current.decodeCommit - last.decodeCommit) / count,
                      commitDisplay: count == 0 ? -1 : (current.commitDisplay - last.commitDisplay) / count,
                      displayOver25: current.displayOver25 - last.displayOver25)
    }
}

struct VideoPresentation {
    private var lastID: UInt64 = 0

    static func time(_ stamp: TimeInterval, decoded: TimeInterval) -> TimeInterval? {
        stamp.isFinite && stamp > 0 && stamp >= decoded ? stamp : nil
    }

    // Sample the first displayed picture after each six wire frames. A
    // fixed n % 6 filter starves if only odd wire IDs reach the panel.
    mutating func shouldReport(_ id: UInt64) -> Bool {
        guard id > lastID, id - lastID >= 6 else { return false }
        lastID = id
        return true
    }
}
