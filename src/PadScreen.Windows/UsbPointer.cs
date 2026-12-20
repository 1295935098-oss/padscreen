using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace PadScreen;

// Type 4: style followed by x, y and width, each as a fraction of the
// source extent in network byte order. Coordinates include negative
// virtual desktop origins; the iPad maps them into the fitted picture.
internal readonly record struct UsbPointer(byte Style, ushort X, ushort Y, ushort Width)
{
    public byte[] Pack()
    {
        var data = new byte[7];
        data[0] = Style;
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(1), X);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(3), Y);
        BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(5), Width);
        return data;
    }

    public static UsbPointer Position(Rectangle area, int x, int y, int width, byte style)
    {
        if (!area.Contains(x, y) || style == 0) return default;
        static ushort Unit(int pos, int extent) => (ushort)Math.Clamp(Math.Round(65535.0 * pos / extent), 0, 65535);
        return new(style, Unit(x - area.Left, area.Width), Unit(y - area.Top, area.Height), Unit(width, area.Width));
    }

    public static UsbPointer Read(CaptureEngine capture)
    {
        if (!capture.OverlayCursor || capture.Monitor is not { } m) return default;
        var ci = new Native.CURSORINFO { cbSize = Marshal.SizeOf<Native.CURSORINFO>() };
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
            return default;
        return Position(m.Bounds, ci.ptScreenPos.X, ci.ptScreenPos.Y,
                        Native.GetSystemMetrics(Native.SM_CXCURSOR), Shape(ci.hCursor));
    }

    private static byte Shape(IntPtr handle)
    {
        if (handle == Cursors.IBeam.Handle) return 2;
        if (handle == Cursors.Hand.Handle) return 3;
        if (handle == Cursors.Cross.Handle) return 4;
        if (handle == Cursors.SizeWE.Handle) return 5;
        if (handle == Cursors.SizeNS.Handle) return 6;
        if (handle == Cursors.SizeNWSE.Handle) return 7;
        if (handle == Cursors.SizeNESW.Handle) return 8;
        if (handle == Cursors.SizeAll.Handle) return 9;
        if (handle == Cursors.WaitCursor.Handle) return 10;
        return 1;
    }
}
