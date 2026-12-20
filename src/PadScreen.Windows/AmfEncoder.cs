using System.Runtime.InteropServices;
using SharpDX.Direct3D11;

namespace PadScreen;

/// <summary>One encoder per capture thread. Source textures stay on the D3D11 device.</summary>
internal sealed class AmfEncoder : IDisposable
{
    private const string Library = "PadScreen.Amf.dll";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int PsOpen(IntPtr device, int w, int h, int fps, int bps, out IntPtr encoder);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int PsEncode(IntPtr encoder, IntPtr bgra, int refresh, [Out] byte[] dst, int capacity);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern void PsClose(IntPtr encoder);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    private static extern int PsSetBitrate(IntPtr encoder, int bits);

    private IntPtr _handle;
    private const int MaxFrameBytes = 4 * 1024 * 1024;
    public byte[] Bytes { get; } = new byte[MaxFrameBytes];
    public int Bitrate { get; private set; }
    public int RequestedBitrate { get; }
    private bool _fixedRate;
    public void TryAdjust(int bits)
    {
        if (_fixedRate || bits == Bitrate || bits < 4_000_000 || bits > RequestedBitrate || _handle == IntPtr.Zero) return;
        try
        {
            if (PsSetBitrate(_handle, bits) == 0) Bitrate = bits;
            else _fixedRate = true;
        }
        catch (EntryPointNotFoundException) { _fixedRate = true; }
    }

    public AmfEncoder(Device device, int width, int height, int fps, int quality)
    {
        if (!Supported(width, height, fps)) throw new NotSupportedException("AVC dimensions");
        RequestedBitrate = Bitrate = TargetBits(width, height, fps, quality);
        int result = PsOpen(device.NativePointer, width, height, fps, Bitrate, out _handle);
        GC.KeepAlive(device);
        if (result != 0 || _handle == IntPtr.Zero) throw new InvalidOperationException("AMF init " + result);
    }

    // High Profile level 5.2. Reject odd sizes rather than silently stretching
    // or cropping a display. The existing JPEG transport accepts those sizes.
    public static bool Supported(int w, int h, int fps)
    {
        if (w is < 320 or > 4096 || h is < 128 or > 4096 || ((w | h) & 1) != 0 ||
            fps is < 5 or > 120) return false;
        int blocks = ((w + 15) / 16) * ((h + 15) / 16);
        return blocks <= 36864 && blocks * fps <= 2073600;
    }

    public static int TargetBits(int w, int h, int fps, int q)
    {
        double bpp = 0.16 * Math.Pow(2, (Math.Clamp(q, 30, 95) - 66) / 28.0);
        return (int)Math.Clamp((double)w * h * Math.Max(30, fps) * bpp, 4_000_000, 90_000_000);
    }

    public int Encode(Texture2D bgra, bool refresh)
    {
        if (_handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(AmfEncoder));
        int size = PsEncode(_handle, bgra.NativePointer, refresh ? 1 : 0, Bytes, Bytes.Length);
        GC.KeepAlive(bgra);
        return CheckOutput(size);
    }

    internal static int CheckOutput(int size)
    {
        // The native bridge returns -999 when its bounded output poll expires.
        if (size == -999) throw new TimeoutException("AMF frame -999");
        if (size <= 0 || size > MaxFrameBytes) throw new InvalidOperationException("AMF frame " + size);
        return size;
    }

    public void Dispose()
    {
        if (_handle != IntPtr.Zero) PsClose(_handle);
        _handle = IntPtr.Zero;
    }
}
