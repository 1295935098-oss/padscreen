using System.Runtime.InteropServices;

namespace PadScreen;

internal readonly record struct ScreenSize(int Width, int Height)
{
    public static ScreenSize Of(MonitorInfo m) => new(m.Bounds.Width, m.Bounds.Height);
    public bool Valid => Width is >= 640 and <= 4096 && Height is >= 480 and <= 4096
        && (long)Width * Height <= 4096L * 2304;
    public override string ToString() => $"{Width}×{Height}";
}

// The displayed monitor label is not a permission check. Only identified, attached
// Parsec adapters may change modes, and never the primary display.
internal interface IDisplayModes
{
    List<MonitorInfo> Monitors();
    ScreenSize[] Available(MonitorInfo monitor);
    bool Apply(MonitorInfo monitor, ScreenSize size, bool testOnly);
}

internal sealed class DisplayModes : IDisplayModes
{
    private const uint Attached = 1, Primary = 4, Test = 2;
    private const uint SizeAndRate = 0x00040000 | 0x00080000 | 0x00100000 | 0x00400000;
    private static readonly object modeGate = new();

    // DEVMODEW. Keep the complete native structure when passing a mode back.
    [StructLayout(LayoutKind.Explicit, Size = 220)]
    private struct Mode
    {
        [FieldOffset(68)] public ushort Size;
        [FieldOffset(70)] public ushort Extra;
        [FieldOffset(72)] public uint Fields;
        [FieldOffset(84)] public uint Orientation;
        [FieldOffset(168)] public int Bits;
        [FieldOffset(172)] public int Width;
        [FieldOffset(176)] public int Height;
        [FieldOffset(180)] public uint Flags;
        [FieldOffset(184)] public int Hz;
        public ScreenSize Dimensions => new(Width, Height);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool EnumDisplaySettingsW(string name, int index, ref Mode mode);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int ChangeDisplaySettingsExW(string name, ref Mode mode, IntPtr hwnd, uint flags, IntPtr options);

    internal static string AdapterKey(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        for (uint n = 0; n < 128; ++n)
        {
            var adapter = new Native.DISPLAY_DEVICE { cb = Marshal.SizeOf<Native.DISPLAY_DEVICE>() };
            if (!Native.EnumDisplayDevices(null, n, ref adapter, 0)) break;
            if (!string.Equals(adapter.DeviceName, name, StringComparison.OrdinalIgnoreCase)) continue;
            if ((adapter.StateFlags & (Attached | Primary)) != Attached ||
                !string.Equals(adapter.DeviceString?.Trim(), "Parsec Virtual Display Adapter", StringComparison.OrdinalIgnoreCase) ||
                string.IsNullOrEmpty(adapter.DeviceKey)) return null;
            return adapter.DeviceKey;
        }
        return null;
    }

    public List<MonitorInfo> Monitors() => MonitorService.GetMonitors();

    private static bool Safe(MonitorInfo monitor) =>
        monitor != null && !monitor.IsPrimary && !string.IsNullOrEmpty(monitor.VirtualAdapterKey)
        && monitor.VirtualAdapterKey == AdapterKey(monitor.DeviceName);

    private static bool Read(string device, int index, out Mode mode)
    {
        mode = new Mode { Size = 220 };
        return EnumDisplaySettingsW(device, index, ref mode);
    }

    private static List<Mode> Candidates(MonitorInfo monitor)
    {
        var modes = new List<Mode>();
        if (!Safe(monitor) || !Read(monitor.DeviceName, -1, out var current) ||
            current.Dimensions != ScreenSize.Of(monitor) || !current.Dimensions.Valid ||
            current.Hz <= 1 || current.Bits != 32 || current.Orientation != 0) return modes;
        for (int n = 0; n < 2048 && Read(monitor.DeviceName, n, out var mode); n++)
        {
            if (mode.Bits == current.Bits && mode.Hz == current.Hz && mode.Orientation == current.Orientation &&
                mode.Dimensions.Valid && (mode.Flags & 2) == 0)
                modes.Add(mode);
        }
        // Keep the original mode available for rollback.
        if (!modes.Any(m => m.Dimensions == current.Dimensions)) modes.Clear();
        return modes;
    }

    public ScreenSize[] Available(MonitorInfo monitor)
    {
        lock (modeGate)
            return Candidates(monitor).Select(m => m.Dimensions).Distinct()
                .OrderBy(s => s.Width).ThenBy(s => s.Height).Take(96).ToArray();
    }

    public bool Apply(MonitorInfo monitor, ScreenSize size, bool testOnly)
    {
        lock (modeGate)
        {
            if (!size.Valid || !Safe(monitor)) return false;
            var mode = Candidates(monitor).FirstOrDefault(m => m.Dimensions == size);
            if (mode.Size == 0) return false;
            mode.Extra = 0;
            mode.Fields = SizeAndRate;
            var probe = mode;
            if (ChangeDisplaySettingsExW(monitor.DeviceName, ref probe, IntPtr.Zero, Test, IntPtr.Zero) != 0) return false;
            if (testOnly) return true;
            if (!Safe(monitor) || !Read(monitor.DeviceName, -1, out var live) ||
                live.Dimensions != ScreenSize.Of(monitor) || live.Hz != mode.Hz) return false;
            // Dynamic mode switch only. Do not modify the registry or other monitors.
            return ChangeDisplaySettingsExW(monitor.DeviceName, ref mode, IntPtr.Zero, 0, IntPtr.Zero) == 0;
        }
    }
}
