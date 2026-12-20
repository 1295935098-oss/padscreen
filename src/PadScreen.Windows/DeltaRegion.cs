using System.Buffers.Binary;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace PadScreen;

// A short burst of GPU readback latency should not remove the faster
// path for seconds. Probe early, double the interval only on repeated
// stalls, and forget a bad run after a second of healthy frames.
internal struct PatchPacer
{
    private int _pressure, _healthy, _delay;
    private long _resume, _lastSample;

    internal readonly bool Ready(long now) => now >= _resume;
    internal void TooLarge(long now)
    {
        _resume = now + 1500;
        _healthy = _pressure = 0;
    }

    internal void Observe(long now, double elapsed, int fps, double fullFrameMs = 0)
    {
        if (now - Math.Max(_resume, _lastSample) > 2000)
            _delay = _healthy = _pressure = 0;
        _lastSample = now;
        // Avoid switching to slower full frames when the GPU is busy.
        // Retain headroom for the sender even if full encoding is very late.
        double budget = Math.Max(Math.Min(8.0, 600.0 / fps), Math.Min(fullFrameMs, 750.0 / fps));
        if (elapsed <= budget)
        {
            if (_pressure > 0) --_pressure;
            if (++_healthy >= fps) { _delay = 0; _healthy = 0; }
            return;
        }

        _pressure += 3;
        if (_pressure < 6) return;
        // Isolated spikes do not erase the healthy frames accumulated
        // since the last pause. Only an actual new pause resets the tally.
        _healthy = _pressure = 0;
        _delay = _delay == 0 ? 160 : Math.Min(5000, _delay * 2);
        _resume = now + _delay;
    }
}

/// <summary>
/// One lossless BGRA rectangle covering *every* change since the most recent
/// AVC picture. Each patch is independently composited onto that same picture.
/// Missing damage metadata, moves, scaling or a large union force a full frame.
/// </summary>
internal sealed class DeltaRegion
{
    private const int MaxPixels = 262144;
    public const int MaxBytes = 65536;
    private readonly int _width, _height;
    private byte[] _tight;
    private readonly MemoryStream _encoded = new(8192);
    public Rectangle Area { get; private set; }
    public byte[] Bytes => _encoded.GetBuffer();
    public int Length => (int)_encoded.Length;

    public DeltaRegion(int width, int height) => (_width, _height) = (width, height);
    public void Clear()
    {
        Area = Rectangle.Empty;
        _encoded.SetLength(0);
    }

    public bool Include(Rectangle change)
    {
        if (change.Width <= 0 || change.Height <= 0 || change.X < 0 || change.Y < 0 ||
            change.Width > _width - change.X || change.Height > _height - change.Y) return false;
        var next = Area.IsEmpty ? change : Rectangle.Union(Area, change);
        if (next.Width * next.Height > Math.Min(MaxPixels, _width * _height / 8)) return false;
        Area = next;
        return true;
    }

    public void ReadPixels(IntPtr source, int pitch)
    {
        int stride = Area.Width * 4;
        if (source == IntPtr.Zero || pitch < stride || Area.IsEmpty) throw new ArgumentException("BGRA staging");
        _tight ??= new byte[MaxPixels * 4];
        if (pitch == stride) Marshal.Copy(source, _tight, 0, stride * Area.Height);
        else for (int y = 0; y < Area.Height; y++)
            Marshal.Copy(source + y * pitch, _tight, y * stride, stride);
    }

    public bool Compress()
    {
        if (Area.IsEmpty || _tight == null) return false;
        _encoded.SetLength(8);
        _encoded.Position = 8;
        var header = _encoded.GetBuffer();
        BinaryPrimitives.WriteUInt16BigEndian(header, (ushort)Area.X);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), (ushort)Area.Y);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)Area.Width);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)Area.Height);
        using (var stream = new DeflateStream(_encoded, CompressionLevel.Fastest, leaveOpen:true))
        {
            // Never finish a full megabyte of noisy BGRA once the patch is
            // already too large to send. The caller uses the retained GPU
            // texture to send one regular AVC frame instead.
            const int chunk = 32768;
            int length = Area.Width * Area.Height * 4;
            for (int offset = 0; offset < length; offset += chunk)
            {
                stream.Write(_tight, offset, Math.Min(chunk, length - offset));
                if (_encoded.Length > MaxBytes) break;
            }
        }
        return Length > 8 && Length <= MaxBytes;
    }
}
