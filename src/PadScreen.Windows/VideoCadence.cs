using System.Diagnostics;

namespace PadScreen;

// DXGI can notify more often than the nominal display refresh (especially
// on virtual outputs). Limit acquisition, never discard an encoded reference.
// Timestamp just after acquisition so copy/encode time consumes this budget.
internal struct VideoCadence
{
    private long _next;
    internal long Deadline { get; private set; }

    internal void Acquired(long now, int requested, int screenHz)
    {
        // Windows can report 59 for a 59.94 Hz display.
        int limit = screenHz >= 24 && screenHz < requested - 1 ? screenHz : requested;
        long period = Stopwatch.Frequency / limit;
        if (_next == 0 || now - _next >= period) _next = now;
        // Preserve fractional timing and tolerate late wakes without bursts.
        _next = Math.Max(_next, now - period / 6) + period;
        // Wake a little early for the normal case. DXGI still has to signal a
        // real change. A constant offset from the timeline cannot build drift.
        Deadline = _next - Stopwatch.Frequency / 1250;
    }
}
