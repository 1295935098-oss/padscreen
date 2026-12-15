using System.Drawing.Imaging;
using System.Runtime.InteropServices;
namespace PadScreen;

// Single owner. CPU reads the top-down BGRX pixels only after GdiFlush.
internal sealed class DibSurface : IDisposable
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Header
    {
        public int Size, Width, Height;
        public ushort Planes, Depth;
        public uint Compression, Bytes, Xppm, Yppm, Used, Important;
    }
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc, ref Header header, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll")] public static extern bool GdiFlush();
    [DllImport("kernel32.dll", EntryPoint = "RtlMoveMemory")] static extern void Copy(IntPtr dest, IntPtr src, nuint bytes);
    public IntPtr DC { get; private set; }
    public IntPtr Pixels { get; private set; }
    public Bitmap Image { get; private set; }
    private IntPtr bitmap, previous;
    public DibSurface(int w, int h)
    {
        try
        {
            DC = CreateCompatibleDC(IntPtr.Zero);
            if (DC == IntPtr.Zero) throw new InvalidOperationException("CreateCompatibleDC");
            var header = new Header { Size = 40, Width = w, Height = -h, Planes = 1, Depth = 32 };
            bitmap = CreateDIBSection(DC, ref header, 0, out var ptr, IntPtr.Zero, 0);
            if (bitmap == IntPtr.Zero || ptr == IntPtr.Zero) throw new InvalidOperationException("CreateDIBSection");
            previous = SelectObject(DC, bitmap);
            if (previous == IntPtr.Zero) throw new InvalidOperationException("SelectObject");
            Pixels = ptr;
            Image = new Bitmap(w, h, w * 4, PixelFormat.Format32bppRgb, ptr);
        }
        catch { Dispose(); throw; }
    }
    public void CopyFrom(IntPtr src, int pitch)
    {
        int row = Image.Width * 4, h = Image.Height;
        if (src == IntPtr.Zero || pitch < row) throw new ArgumentException("Invalid BGRA frame");
        if (pitch == row) Copy(Pixels, src, (nuint)(row * h));
        else for (int y = 0; y < h; y++) Copy(Pixels + y * row, src + y * pitch, (nuint)row);
    }
    public void Dispose()
    {
        Image?.Dispose(); Image = null;
        if (previous != IntPtr.Zero) SelectObject(DC, previous);
        if (bitmap != IntPtr.Zero) Native.DeleteObject(bitmap);
        if (DC != IntPtr.Zero) DeleteDC(DC);
        previous = bitmap = Pixels = DC = IntPtr.Zero;
    }
}
