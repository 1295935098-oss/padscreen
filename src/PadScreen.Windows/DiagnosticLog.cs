namespace PadScreen;

// The USB reader also handles receipt ACKs. Never stall it on a filesystem
// operation, even if the app folder is slow, full or read-only. Keep one
// in-flight append and only the newest report waiting behind it.
internal sealed class DiagnosticLog
{
    private readonly object _gate = new();
    private readonly Action<string> _append;
    private string _latest = "{}";
    private bool _busy, _pending;

    internal DiagnosticLog(Action<string> append) => _append = append;
    internal string Latest { get { lock (_gate) return _latest; } }

    internal void Post(string value)
    {
        lock (_gate)
        {
            _latest = value;
            _pending = true;
            if (_busy) return;
            _busy = ThreadPool.QueueUserWorkItem(static self => self.Drain(), this, preferLocal: false);
        }
    }

    private void Drain()
    {
        while (true)
        {
            string line;
            lock (_gate)
            {
                if (!_pending) { _busy = false; return; }
                _pending = false;
                line = _latest;
            }
            try { _append(line); }
            catch { /* Diagnostics are optional. A write must not stop streaming. */ }
        }
    }
}
