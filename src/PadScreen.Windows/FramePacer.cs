using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PadScreen;

// Deadline-based pacing. Sleep handles the fallback on older Windows builds.
internal sealed class FramePacer : IDisposable
{
    private const uint HighResolution = 2;
    private const uint TimerModifyStateAndSynchronize = 0x100002;
    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern SafeWaitHandle CreateWaitableTimerExW(IntPtr attrs, IntPtr name, uint flags, uint access);
    [DllImport("kernel32.dll")]
    private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long due, int period, IntPtr fn, IntPtr state, bool resume);
    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(SafeWaitHandle handle, uint timeout);
    private readonly SafeWaitHandle _timer;
    private bool _reliable;
    public FramePacer()
    {
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 17134))
        {
            _timer = CreateWaitableTimerExW(IntPtr.Zero, IntPtr.Zero, HighResolution, TimerModifyStateAndSynchronize);
            _reliable = !_timer.IsInvalid;
        }
    }

    public void WaitUntil(long deadline)
    {
        long left = deadline - Stopwatch.GetTimestamp();
        if (left <= 0) return;
        double ms = left * 1000.0 / Stopwatch.Frequency;
        if (_reliable && ms > 0.55)
        {
            long due = -(long)((ms - 0.35) * 10000);
            if (!SetWaitableTimer(_timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)
                || WaitForSingleObject(_timer, (uint)Math.Ceiling(ms) + 5) != 0)
                _reliable = false;
        }
        if (!_reliable)
        {
            ms = (deadline - Stopwatch.GetTimestamp()) * 1000.0 / Stopwatch.Frequency;
            if (ms >= 2) Thread.Sleep((int)ms - 1);
        }
        while (Stopwatch.GetTimestamp() < deadline) Thread.SpinWait(60);
    }

    public void Dispose() => _timer?.Dispose();
}
