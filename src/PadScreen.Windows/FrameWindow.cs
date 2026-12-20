using System.Diagnostics;
namespace PadScreen;

// Each connection owns a separate sample window. Never wait for an ACK on the
// capture thread. The measurement ends at packet receipt, before client decode.
internal sealed class FrameWindow
{
    private readonly object gate = new();
    private long sent, acked, lastProgress;
    private volatile bool active;
    private readonly long[] submitted = new long[2];
    private readonly double[] durations = new double[256];
    private struct Trace
    {
        internal long Sequence, Source, Send, Receipt;
    }
    private readonly Trace[] _traces = new Trace[128];
    private readonly double[] _low = new double[64], _high = new double[64], _device = new double[64];
    private int _videoCount;
    private double _displayRate = -1, _linkRate, _renderWait;
    private long _displayAt;
    private int _renderSkipped, _late;
    private double _toCommit, _toPresent;
    private string _mode;
    private VideoFeedback _feedback;
    internal VideoFeedback TakeFeedback() => Interlocked.Exchange(ref _feedback, null);
    private bool _newDisplaySample;
    private int count;
    public bool Negotiated { get; }
    private readonly bool _lowLatency;
    public FrameWindow(bool enabled = true, bool lowLatency = false)
    {
        Negotiated = active = enabled;
        _lowLatency = enabled && lowLatency;
    }
    public bool TimedOut
    {
        get { lock (gate) return _lowLatency && sent != acked && Environment.TickCount64 - lastProgress >= 2000; }
    }
    public bool Active => active;
    public long Sent(long sourceTick = 0)
    {
        lock (gate)
        {
            if (sent == acked) lastProgress = Environment.TickCount64;
            ++sent;
            submitted[sent & 1] = Stopwatch.GetTimestamp();
            _traces[sent & 127] = new Trace { Sequence = sent, Source = sourceTick, Send = submitted[sent & 1] };
            return sent;
        }
    }
    // Index by the actual wire sequence. An encoder or sender may have
    // replaced an older, unsent JPEG without advancing that sequence.
    internal long SourceTime(long n)
    {
        lock (gate)
        {
            ref Trace record = ref _traces[n & 127];
            return record.Sequence == n ? record.Source : 0;
        }
    }
    public void Ack(long n)
    {
        lock (gate)
        {
            if (n <= acked || n > sent) return;
            acked = n;
            if (_lowLatency && _traces[n & 127].Sequence == n)
                _traces[n & 127].Receipt = Stopwatch.GetTimestamp();
            // A long display reconfiguration may temporarily time out the
            // negotiated USB window. Resume once the client has caught up.
            if (Negotiated && sent - n < 2) active = true;
            lastProgress = Environment.TickCount64;
            if (sent - n < 2 && count < durations.Length)
                durations[count++] = Stopwatch.GetElapsedTime(submitted[n & 1]).TotalMilliseconds;
        }
    }
    // No clock sync required. Packet arrival at the iPad falls between the
    // Windows send and the corresponding receipt ACK. Add only the device's
    // measured local interval. This brackets DXGI -> Metal, NOT panel latency.
    public void Presented(long n, double deviceMs)
    {
        if (!_lowLatency || n <= 0 || !double.IsFinite(deviceMs) || deviceMs < 0 || deviceMs > 2000) return;
        lock (gate)
        {
            ref Trace trace = ref _traces[n & 127];
            if (trace.Sequence != n || trace.Source <= 0 || trace.Send < trace.Source ||
                trace.Receipt < trace.Send || _videoCount == _low.Length) return;
            var lower = Stopwatch.GetElapsedTime(trace.Source, trace.Send).TotalMilliseconds;
            var upper = Stopwatch.GetElapsedTime(trace.Source, trace.Receipt).TotalMilliseconds;
            trace.Sequence = 0;
            if (upper > 2000) return;
            _low[_videoCount] = lower + deviceMs;
            _high[_videoCount] = upper + deviceMs;
            _device[_videoCount++] = deviceMs;
        }
    }

    // The iPad computes this from Metal presentation callbacks. Only emit
    // new samples, not the last known value after the connection stalls.
    internal void DisplayRate(double rate, long? at = null, double ticks = -1, int skipped = -1, double waitMs = -1,
        string mode = null, double toCommit = -1, double toPresent = -1, int late = -1)
    {
        if (!_lowLatency || !double.IsFinite(rate) || rate < 0 || rate > 240) return;
        lock (gate)
        {
            _displayRate = rate;
            _displayAt = at ?? Environment.TickCount64;
            _linkRate = ticks;
            _renderSkipped = skipped;
            _renderWait = waitMs;
            _mode = mode is "direct" or "metal" or "standard" ? mode : null;
            _toCommit = toCommit;
            _toPresent = toPresent;
            _late = late;
            _newDisplaySample = true;
        }
    }

    // The UI polls independently of the diagnostic logger. v12 reports
    // once every 2–3 seconds. Stop showing a stale value on a stalled link.
    internal double? CurrentDisplayRate(long now)
    {
        lock (gate)
            return _displayRate >= 0 && now - _displayAt is >= 0 and <= 3500 ? _displayRate : null;
    }

    internal void ResetDisplay()
    {
        lock (gate) { _displayRate = -1; _newDisplaySample = false; TakeFeedback(); }
    }

    public string TakeTiming()
    {
        lock (gate)
        {
            string text = "ackSamples=0";
            if (count != 0)
            {
                Array.Sort(durations, 0, count);
                text = FormattableString.Invariant($"ackSamples={count} ackP95={durations[(count * 95 - 1) / 100]:F2} ackMax={durations[count - 1]:F2}");
            }
            if (_videoCount != 0)
            {
                Array.Sort(_low, 0, _videoCount);
                Array.Sort(_high, 0, _videoCount);
                Array.Sort(_device, 0, _videoCount);
                int p = (_videoCount - 1) / 2;
                text += FormattableString.Invariant($" videoSamples={_videoCount} rxMetalP50={_device[p]:F2} sourceMetalLo50={_low[p]:F2} sourceMetalHi50={_high[p]:F2} sourceMetalHi95={_high[(_videoCount*95-1)/100]:F2}");
                _videoCount = 0;
            }
            if (_lowLatency && count > 0)
            {
                var sample = new VideoFeedback(count, durations[(count * 95 - 1) / 100],
                    _newDisplaySample && _renderSkipped is >= 0 and <= 4096 ? _renderSkipped : -1, Environment.TickCount64);
                Interlocked.Exchange(ref _feedback, sample);
            }
            count = 0;
            if (_newDisplaySample)
            {
                text += FormattableString.Invariant($" displayFps={_displayRate:F1}");
                if (_linkRate is >= 0 and <= 240) text += FormattableString.Invariant($" linkFps={_linkRate:F1}");
                if (_renderSkipped is >= 0 and <= 4096) text += $" renderSkipped={_renderSkipped}";
                if (_renderWait is >= 0 and <= 2000) text += FormattableString.Invariant($" renderWait={_renderWait:F2}");
                if (_mode != null) text += " renderMode=" + _mode;
                if (_toCommit is >= 0 and <= 2000) text += FormattableString.Invariant($" decodeCommit={_toCommit:F2}");
                if (_toPresent is >= 0 and <= 2000) text += FormattableString.Invariant($" commitDisplay={_toPresent:F2}");
                if (_late is >= 0 and <= 4096) text += $" displayOver25={_late}";
                _newDisplaySample = false;
            }
            return text;
        }
    }
    public bool Full
    {
        get
        {
            lock (gate)
            {
                // Never roll over to unlimited output on an AVC session.
                // SenderLoop reconnects a dead receipt window instead.
                if (_lowLatency) return sent != acked;
                if (!active || sent - acked < 2) return false;
                if (Environment.TickCount64 - lastProgress < 500) return true;
                active = false;
                return false;
            }
        }
    }
}
