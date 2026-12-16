using System.Drawing.Imaging;
using System.Runtime.InteropServices;
namespace PadScreen;

// Each capture thread owns its compressor and output buffer.
internal sealed class FastJpeg : IDisposable
{
    private IntPtr handle, output;
    private uint capacity;
    private bool disabled;
    private const string Dll = "turbojpeg.dll";
    [DefaultDllImportSearchPaths(DllImportSearchPath.ApplicationDirectory | DllImportSearchPath.System32)]
    [DllImport(Dll)] static extern IntPtr tjInitCompress();
    [DllImport(Dll)] static extern int tjDestroy(IntPtr h);
    [DllImport(Dll)] static extern void tjFree(IntPtr p);
    // Windows LLP64: unsigned long is 32 bits even on x64.
    [DllImport(Dll)] static extern int tjCompress2(IntPtr h, IntPtr pixels, int w, int pitch, int height,
        int format, ref IntPtr target, ref uint size, int sampling, int quality, int flags);
    public bool Encode(Bitmap image, int q, MemoryStream dst)
    {
        if (disabled) return false;
        try
        {
            if (handle == IntPtr.Zero) handle = tjInitCompress();
            if (handle == IntPtr.Zero) { disabled = true; return false; }
            int w = image.Width, h = image.Height;
            int fmt = image.PixelFormat == PixelFormat.Format24bppRgb ? 1 : 3; // BGR or BGRX
            var bits = image.LockBits(new Rectangle(0,0,w,h), ImageLockMode.ReadOnly,
                fmt == 1 ? PixelFormat.Format24bppRgb : PixelFormat.Format32bppRgb);
            try
            {
                if (bits.Stride <= 0) return false;
                // 4:2:0 for motion, 4:4:4 at high quality for coloured text.
                int sampling = q >= 85 ? 0 : 2;
                for (;;)
                {
                    uint size = capacity;
                    if (tjCompress2(handle,bits.Scan0,w,bits.Stride,h,fmt,ref output,ref size,sampling,q,0) != 0)
                    { Dispose(); return false; }
                    capacity = Math.Max(capacity,size);
                    if (size <= 4194304)
                    {
                        dst.SetLength(size);
                        Marshal.Copy(output,dst.GetBuffer(),0,(int)size);
                        return true;
                    }
                    if (q <= 30) return false;
                    sampling = 2;
                    q = Math.Max(30,q-15);
                }
            }
            finally { image.UnlockBits(bits); }
        }
        catch (Exception e) when (e is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        { disabled = true; return false; }
    }
    public void Dispose()
    {
        if (output != IntPtr.Zero) tjFree(output);
        if (handle != IntPtr.Zero) tjDestroy(handle);
        output = handle = IntPtr.Zero;
        capacity = 0;
    }
}
