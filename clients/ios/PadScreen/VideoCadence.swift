import Foundation

// Protected by VideoRenderer's lock. Only decoded pictures enter here.
// The entire compressed H.264 reference chain still goes to VideoToolbox.
struct VideoFrameGate<Frame> {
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

    mutating func beginRefresh() -> Bool {
        guard !stopped, !busy, pending != nil else { return false }
        busy = true
        return true
    }

    // Call only once the drawable is available. Never reserve a picture
    // before blocking on the compositor or warming up the shaders.
    mutating func takeLatest() -> Frame? {
        guard busy, !stopped else { return nil }
        defer { pending = nil }
        return pending
    }

    mutating func finish() { busy = false }
    mutating func stop() { pending = nil; stopped = true }
}

// If the Metal display link itself is starved, fall back to the regular
// display link once. Slow/idle sources alone never trigger the change.
struct VideoRefreshPolicy {
    private var start: TimeInterval?
    private var ticks = 0, arrivals = 0, presented = 0, slowWindows = 0

    static func rate(target: Int, screen: Int) -> Int {
        min(max(1, screen), target > 60 ? 120 : 60)
    }

    mutating func tick() { ticks += 1 }
    mutating func didPresent() { presented += 1 }

    mutating func received(at now: TimeInterval, target: Int) -> Bool {
        guard let start else { self.start = now; return false }
        arrivals += 1
        let elapsed = now - start
        guard elapsed >= 1 else { return false }
        defer { self.start = now; ticks = 0; arrivals = 0; presented = 0 }
        if ticks == 0 { return true }
        let expected = Double(min(target, 60)) * elapsed
        if Double(arrivals) >= expected * 0.80 && Double(min(ticks, presented)) < expected * 0.68 {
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
}

struct RenderMeter {
    struct Sample {
        let linkFPS: Double
        let skipped: Int
        let waitMs: Double
    }

    private var previous: (RenderCounters, TimeInterval)?
    mutating func sample(_ current: RenderCounters, at now: TimeInterval) -> Sample? {
        defer { previous = (current, now) }
        guard let (last, time) = previous, time < now, current.ticks >= last.ticks,
              current.skipped >= last.skipped, current.submitted >= last.submitted else { return nil }
        let drawn = current.submitted - last.submitted
        return Sample(linkFPS: Double(current.ticks - last.ticks) / (now - time),
                      skipped: current.skipped - last.skipped,
                      waitMs: drawn == 0 ? -1 : (current.waitMs - last.waitMs) / Double(drawn))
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
