using System.Diagnostics;

namespace PadScreen;

// DXGI can notify more often than the nominal display refresh (especially
// on virtual outputs). Limit acquisition, never discard an encoded reference.
// Timestamp just after acquisition so copy/encode time consumes this budget.
internal struct VideoCadence
{
    private long _next;
    internal long Deadline { get; private set; }

    internal static int Limit(int requested, int screenHz, int panelHz)
    {
        // Windows may report 59 for 59.94 and 119 for 119.88 Hz.
        int source = screenHz switch { 59 => 60, 119 => 120, >= 24 => screenHz, _ => 120 };
        int panel = panelHz is >= 24 and <= 240 ? panelHz : 120;
        return Math.Min(Math.Clamp(requested, 5, 120), Math.Min(source, panel));
    }

    internal void Acquired(long now, int requested, int screenHz)
    {
        int limit = Limit(requested, screenHz, 0);
        long period = Stopwatch.Frequency / limit;
        if (_next == 0 || now - _next >= period) _next = now;
        // Preserve fractional timing and tolerate late wakes without bursts.
        _next = Math.Max(_next, now - period / 6) + period;
        // Wake a little early for the normal case. DXGI still has to signal a
        // real change. A constant offset from the timeline cannot build drift.
        Deadline = _next - Stopwatch.Frequency / 1250;
    }
}
