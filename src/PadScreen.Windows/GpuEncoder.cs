using System.Runtime.InteropServices;
using SharpDX.Direct3D11;

namespace PadScreen;

/// <summary>One encoder per capture thread. Source textures stay on the D3D11 device.</summary>
internal sealed class GpuEncoder : IDisposable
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

    private const string Media = "PadScreen.Mf.dll";
    private const DllImportSearchPath Local = DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32;
    [DllImport(Media, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Local)]
    private static extern int PsMfOpen(IntPtr device, int w, int h, int fps, int bps, out IntPtr encoder);
    [DllImport(Media, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Local)]
    private static extern int PsMfEncode(IntPtr encoder, IntPtr bgra, int key, [Out] byte[] dst, int capacity);
    [DllImport(Media, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Local)]
    private static extern int PsMfHeader(IntPtr encoder, [Out] byte[] dst, int capacity);
    [DllImport(Media, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Local)]
    private static extern int PsMfBitrate(IntPtr encoder, int bits);
    [DllImport(Media, CallingConvention = CallingConvention.Cdecl), DefaultDllImportSearchPaths(Local)]
    private static extern void PsMfClose(IntPtr encoder);
    private readonly AvcHeaders _avc;
    private bool _first = true;
    public string Name { get; }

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
            if ((_avc == null ? PsSetBitrate(_handle, bits) : PsMfBitrate(_handle, bits)) == 0) Bitrate = bits;
            else _fixedRate = true;
        }
        catch (EntryPointNotFoundException) { _fixedRate = true; }
    }

    public GpuEncoder(Device device, int width, int height, int fps, int quality)
    {
        if (!Supported(width, height, fps)) throw new NotSupportedException("AVC dimensions");
        RequestedBitrate = Bitrate = TargetBits(width, height, fps, quality);
        using var dxgi = device.QueryInterface<SharpDX.DXGI.Device>();
        using var adapter = dxgi.Adapter;
        int vendor = adapter.Description.VendorId;
        var name = GpuRoute.MediaName(vendor);
        if (name == null) throw new NotSupportedException("No compatible hardware encoder");
        if (GpuRoute.PreferAmf(vendor))
        {
            try
            {
                int amf = PsOpen(device.NativePointer, width, height, fps, Bitrate, out _handle);
                if (amf == 0 && _handle != IntPtr.Zero) { Name = "AMF-H264"; return; }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
            {
                // The driver may expose an encoder through Media Foundation instead.
            }
        }
        Name = name;
        _avc = new AvcHeaders();
        int result = PsMfOpen(device.NativePointer, width, height, fps, Bitrate, out _handle);
        GC.KeepAlive(device);
        if (result != 0 || _handle == IntPtr.Zero) throw new InvalidOperationException(Name + " init " + result.ToString("X8"));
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
        if (_handle == IntPtr.Zero) throw new ObjectDisposedException(nameof(GpuEncoder));
        bool key = _first || refresh;
        int size = _avc == null
            ? PsEncode(_handle, bgra.NativePointer, key ? 1 : 0, Bytes, Bytes.Length)
            : PsMfEncode(_handle, bgra.NativePointer, key ? 1 : 0, Bytes, Bytes.Length);
        GC.KeepAlive(bgra);
        CheckOutput(size, Name);
        if (_avc != null && _first)
        {
            var header = new byte[8200];
            int count = PsMfHeader(_handle, header, header.Length);
            if (count > 0 && count <= header.Length) _avc.Seed(header[..count]);
        }
        _first = false;
        return _avc == null ? size : _avc.Prepare(Bytes, size, key);
    }

    internal static int CheckOutput(int size, string name = "AMF")
    {
        // The native bridge returns -999 when its bounded output poll expires.
        if (size == -999) throw new TimeoutException(name + " frame -999");
        if (size <= 0 || size > MaxFrameBytes) throw new InvalidOperationException(name + " frame " + size);
        return size;
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        if (_avc == null) PsClose(_handle);
        else PsMfClose(_handle);
        _handle = IntPtr.Zero;
    }
}
