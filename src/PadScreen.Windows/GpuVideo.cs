using System;

namespace PadScreen;

// Route by the adapter that owns the captured output. The hardware transform
// is then selected by adapter LUID, not by vendor order or guessed VRAM size.
internal static class GpuRoute
{
    internal static bool PreferAmf(int vendor) => vendor == 0x1002;
    internal static string MediaName(int vendor) => vendor switch
    {
        0x1002 => "AMD-MF-H264",
        0x8086 => "Intel-MF-H264",
        0x10de => "NVIDIA-MF-H264",
        _ => null
    };
}

// Media Foundation encoders may put the sequence header only in their
// output type. Supply it on each IDR, as required by the iPad decoder.
// Never share parameter sets across encoders, resizes or peer changes.
internal sealed class AvcHeaders
{
    private byte[] _sets;
    private static readonly byte[] Prefix = {0, 0, 1};

    internal void Seed(byte[] data)
    {
        if (data is { Length: > 0 and <= 8200 }) Inspect(data, true, out _, out _, out _);
    }

    internal int Prepare(byte[] data, int length, bool forceKey)
    {
        if (length < 5 || length > data.Length) throw new InvalidOperationException("MF frame size");
        if (!Inspect(data.AsSpan(0, length), false, out bool sets, out bool key, out bool picture)
            || !picture || (forceKey && !key) || (sets && !key))
            throw new InvalidOperationException("MF H264 access unit");
        if (!key || sets) return length;
        if (_sets == null || _sets.Length > data.Length - length)
            throw new InvalidOperationException("MF missing sequence header");
        Buffer.BlockCopy(data, 0, data, _sets.Length, length);
        _sets.CopyTo(data, 0);
        return _sets.Length + length;
    }

    private bool Inspect(ReadOnlySpan<byte> bytes, bool metadata, out bool sets, out bool key, out bool picture)
    {
        sets = key = picture = false;
        int count = 0, first = bytes.IndexOf(Prefix);
        if (first < 0 || first > 1 || (first == 1 && bytes[0] != 0)) return false;
        int start = first + 3, sps = -1, pps = -1, spsEnd = -1, ppsEnd = -1;
        while (start < bytes.Length)
        {
            int offset = bytes[start..].IndexOf(Prefix);
            int end = offset < 0 ? bytes.Length : start + offset;
            while (end > start && bytes[end-1] == 0) end--;
            if (++count > 128 || end - start < 2 || (bytes[start] & 128) != 0) return false;
            switch (bytes[start] & 31)
            {
                case 7:
                    if (picture || sps >= 0 || end-start < 4 || end-start > 4096) return false;
                    sps = start; spsEnd = end;
                    break;
                case 8:
                    if (picture || pps >= 0 || end-start > 4096) return false;
                    pps = start; ppsEnd = end;
                    break;
                case 1: case 5:
                    bool idr = (bytes[start] & 31) == 5;
                    if (metadata || (picture && key != idr)) return false;
                    picture = true; key = idr;
                    break;
                case 6: case 9: case 12: break;
                default: return false;
            }
            if (offset < 0) break;
            start += offset + 3;
            if (start >= bytes.Length) return false;
        }
        if ((sps >= 0) != (pps >= 0)) return false;
        sets = sps >= 0;
        if (sets && (metadata || key))
        {
            int a = spsEnd - sps, b = ppsEnd - pps;
            _sets = new byte[a + b + 7];
            Prefix.CopyTo(_sets, 1);
            bytes.Slice(sps, a).CopyTo(_sets.AsSpan(4));
            Prefix.CopyTo(_sets, 4 + a);
            bytes.Slice(pps, b).CopyTo(_sets.AsSpan(7 + a));
        }
        return true;
    }
}
