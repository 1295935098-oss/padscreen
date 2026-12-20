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
    public long Sent()
    {
        lock (gate)
        {
            if (sent == acked) lastProgress = Environment.TickCount64;
            ++sent;
            submitted[sent & 1] = Stopwatch.GetTimestamp();
            return sent;
        }
    }
    public void Ack(long n)
    {
        lock (gate)
        {
            if (n <= acked || n > sent) return;
            acked = n;
            // A long display reconfiguration may temporarily time out the
            // negotiated USB window. Resume once the client has caught up.
            if (Negotiated && sent - n < 2) active = true;
            lastProgress = Environment.TickCount64;
            if (sent - n < 2 && count < durations.Length)
                durations[count++] = Stopwatch.GetElapsedTime(submitted[n & 1]).TotalMilliseconds;
        }
    }
    public string TakeTiming()
    {
        lock (gate)
        {
            if (count == 0) return "ackSamples=0";
            Array.Sort(durations, 0, count);
            string text = FormattableString.Invariant($"ackSamples={count} ackP95={durations[(count * 95 - 1) / 100]:F2} ackMax={durations[count - 1]:F2}");
            count = 0;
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
