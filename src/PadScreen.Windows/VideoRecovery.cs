namespace PadScreen;

// Preserve the original HRESULT without parsing driver-dependent error text.
internal sealed class DesktopCaptureException : InvalidOperationException
{
    internal DesktopCaptureException(string stage, int code, Exception inner = null)
        : base($"DXGI {stage} {code}", inner) => HResult = code;
}

// Hold this state per USB peer and encoder configuration. A temporary
// timeout must not disable hardware for the rest of a session, nor should
// one successful keyframe create a tight retry loop on a failing GPU.
internal struct VideoRecovery
{
    private int _failures;
    private long _notBefore, _healthySince;

    internal readonly bool Active => _failures != 0;
    internal static bool CanRetry(Exception error)
    {
        if (error is TimeoutException) return true;
        int code = error switch
        {
            DesktopCaptureException capture => capture.HResult,
            SharpDX.SharpDXException dx => dx.ResultCode.Code,
            _ => 0
        };
        return unchecked((uint)code) is 0x887A0026u // ACCESS_LOST
            or 0x887A0022u // NOT_CURRENTLY_AVAILABLE
            or 0x887A0028u // SESSION_DISCONNECTED
            or 0x887A0005u or 0x887A0007u // DEVICE_REMOVED / RESET
            or 0x80070005u; // secure desktop: wait until normal desktop returns
    }
    internal readonly bool Ready(long now) => now >= _notBefore;

    internal void Failed(long now, bool transient)
    {
        _healthySince = 0;
        _failures = Math.Min(4, _failures + 1);
        long backoff = _failures switch { 1 => 1500, 2 => 5000, 3 => 15000, _ => 60000 };
        _notBefore = transient ? now + backoff : long.MaxValue;
    }

    internal void Succeeded(long now)
    {
        if (_failures == 0) return;
        if (_healthySince == 0) _healthySince = now;
        else if (now - _healthySince >= 10000) this = default;
    }
}
