namespace PadScreen;

// Hold this state per USB peer and encoder configuration. A temporary
// timeout must not disable hardware for the rest of a session, nor should
// one successful keyframe create a tight retry loop on a failing GPU.
internal struct VideoRecovery
{
    private int _failures;
    private long _notBefore, _healthySince;

    internal readonly bool Active => _failures != 0;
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
