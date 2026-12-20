namespace PadScreen;

/// <summary>
/// One opt-in USB connection, never shared by reconnects. Once submitted to
/// AVC, a frame may be referenced by the next frame. Only skip work BEFORE
/// encoding, never apply the JPEG latest-wins queue to those references.
/// </summary>
internal sealed class UsbVideoPeer
{
    private readonly Func<UsbVideoPeer, byte[], int, bool> _offer;
    private readonly Func<UsbVideoPeer, bool> _space;
    private int _enabled = 1, _refresh = 1;
    public UsbVideoPeer(Func<UsbVideoPeer, byte[], int, bool> offer, Func<UsbVideoPeer, bool> space)
    {
        _offer = offer;
        _space = space;
    }
    public bool Enabled => Volatile.Read(ref _enabled) == 1;
    public bool CanEncode => Enabled && _space(this);
    public bool Post(byte[] frame, int length) => Enabled && _offer(this, frame, length);
    public void RequestKey() => Interlocked.Exchange(ref _refresh, 1);
    public bool TakeKeyRequest() => Interlocked.Exchange(ref _refresh, 0) != 0;
    public void Disable() => Interlocked.Exchange(ref _enabled, 0);
}
