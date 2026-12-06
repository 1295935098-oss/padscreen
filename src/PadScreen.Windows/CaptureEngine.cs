using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PadScreen;

public sealed class FramePacket
{
    public byte[] Jpeg;
    public int Width;
    public int Height;
    public long Sequence;
    public double EncodeMs;
    public double CopyMs;
    public double ScaleMs;
    public double CursorMs;
    public DateTime TimestampUtc;

    public FramePacket(byte[] jpeg, int width, int height, long sequence, double encodeMs)
    {
        Jpeg = jpeg;
        Width = width;
        Height = height;
        Sequence = sequence;
        EncodeMs = encodeMs;
        TimestampUtc = DateTime.UtcNow;
    }
}

public sealed class MonitorInfo
{
    public string DeviceName;
    public string AdapterName;
    public Rectangle Bounds;
    public bool IsPrimary;

    public bool IsVirtual
    {
        get
        {
            string s = ((AdapterName ?? "") + " " + (DeviceName ?? "")).ToLowerInvariant();
            return s.Contains("parsec") || s.Contains("virtual") || s.Contains("vdd") || s.Contains("idd");
        }
    }

    public string Label
    {
        get
        {
            string name = string.IsNullOrWhiteSpace(AdapterName) ? DeviceName : AdapterName;
            string primary = IsPrimary ? " · 主屏" : "";
            string virt = IsVirtual ? " · 虚拟" : "";
            return $"{name}  {Bounds.Width}×{Bounds.Height}{primary}{virt}";
        }
    }

    public override string ToString() => Label;
}

public static class MonitorService
{
    public static List<MonitorInfo> GetMonitors()
    {
        var list = new List<MonitorInfo>();
        var proc = new Native.MonitorEnumProc(delegate (IntPtr hMonitor, IntPtr hdc, ref Native.RECT rect, IntPtr data)
        {
            var info = new Native.MONITORINFOEX();
            info.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.MONITORINFOEX));
            if (Native.GetMonitorInfo(hMonitor, ref info))
            {
                string device = info.szDevice ?? "";
                string adapter = "";
                try
                {
                    var dd = new Native.DISPLAY_DEVICE();
                    dd.cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                    if (Native.EnumDisplayDevices(device, 0, ref dd, 0))
                    {
                        adapter = dd.DeviceString;
                    }
                }
                catch { }
                list.Add(new MonitorInfo
                {
                    DeviceName = device,
                    AdapterName = adapter,
                    Bounds = new Rectangle(info.rcMonitor.Left, info.rcMonitor.Top,
                        info.rcMonitor.Right - info.rcMonitor.Left,
                        info.rcMonitor.Bottom - info.rcMonitor.Top),
                    IsPrimary = (info.dwFlags & Native.MONITORINFOF_PRIMARY) != 0
                });
            }
            return true;
        });

        try { Native.EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, proc, IntPtr.Zero); }
        catch { }

        if (list.Count == 0 && System.Windows.Forms.Screen.PrimaryScreen != null)
        {
            var b = System.Windows.Forms.Screen.PrimaryScreen.Bounds;
            list.Add(new MonitorInfo
            {
                DeviceName = System.Windows.Forms.Screen.PrimaryScreen.DeviceName,
                AdapterName = "主显示器",
                Bounds = b,
                IsPrimary = true
            });
        }

        list.Sort((a, b) =>
        {
            int c = a.Bounds.Left.CompareTo(b.Bounds.Left);
            return c != 0 ? c : a.Bounds.Top.CompareTo(b.Bounds.Top);
        });
        return list;
    }

    public static MonitorInfo Find(List<MonitorInfo> monitors, string deviceName)
    {
        if (monitors == null || monitors.Count == 0) return null;
        if (!string.IsNullOrEmpty(deviceName))
        {
            foreach (var m in monitors)
            {
                if (string.Equals(m.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                    return m;
            }
        }
        foreach (var m in monitors) if (m.IsPrimary) return m;
        return monitors[0];
    }
}

public sealed class CaptureEngine : IDisposable
{
    private readonly object _lifecycle = new object();
    private Thread _thread;
    private volatile bool _running;
    private volatile MonitorInfo _monitor;
    private int _clients;
    private long _sequence;
    private ImageCodecInfo _jpegCodec;
    private EncoderParameters _encoderParams;
    private int _quality;
    private Bitmap _frameBitmap;
    private Graphics _frameGraphics;
    private int _bufferW;
    private int _bufferH;

    public event Action<FramePacket> FrameReady;
    public event Action<string> Error;

    public int TargetFps { get; set; } = 30;
    public int MaxWidth { get; set; } = 1920;
    public int Quality { get; set; } = 72;
    public bool DrawCursor { get; set; } = true;
    public bool AdaptiveQuality { get; set; } = true;
    public bool PauseWhenIdle { get; set; } = true;
    public bool IsRunning => _running;
    public MonitorInfo Monitor => _monitor;
    public double CurrentFps { get; private set; }
    public double CurrentEncodeMs { get; private set; }
    public int CurrentWidth { get; private set; }
    public int CurrentHeight { get; private set; }

    public CaptureEngine()
    {
        _quality = Quality;
        _jpegCodec = GetJpegCodec();
        _encoderParams = new EncoderParameters(1);
        _encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)_quality);
    }

    public void SetMonitor(MonitorInfo monitor)
    {
        _monitor = monitor;
    }

    public void AddClient()
    {
        Interlocked.Increment(ref _clients);
    }

    public void RemoveClient()
    {
        int n = Interlocked.Decrement(ref _clients);
        if (n < 0) Interlocked.Exchange(ref _clients, 0);
    }

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_running) return;
            _running = true;
            _thread = new Thread(Loop);
            _thread.IsBackground = true;
            _thread.Name = "PadScreen capture";
            _thread.Priority = ThreadPriority.AboveNormal;
            _thread.Start();
        }
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            _running = false;
            if (_thread != null && _thread.IsAlive)
            {
                try { _thread.Join(1500); } catch { }
            }
            _thread = null;
        }
    }

    private void Loop()
    {
        var fpsWatch = Stopwatch.StartNew();
        long fpsFrames = 0;
        var lastFrame = Stopwatch.StartNew();
        int slowStreak = 0;
        int fastStreak = 0;

        while (_running)
        {
            int clients = Interlocked.CompareExchange(ref _clients, 0, 0);
            if (PauseWhenIdle && clients == 0)
            {
                Thread.Sleep(120);
                fpsFrames = 0;
                fpsWatch.Restart();
                continue;
            }

            var monitor = _monitor;
            if (monitor == null || monitor.Bounds.Width <= 0 || monitor.Bounds.Height <= 0)
            {
                Thread.Sleep(200);
                continue;
            }

            int targetFps = Math.Max(5, Math.Min(60, TargetFps));
            int interval = 1000 / targetFps;
            long started = lastFrame.ElapsedMilliseconds;

            try
            {
                var packet = CaptureOnce(monitor);
                if (packet != null)
                {
                    Interlocked.Increment(ref _sequence);
                    CurrentFps = fpsWatch.Elapsed.TotalSeconds > 0.2 ? fpsFrames / fpsWatch.Elapsed.TotalSeconds : 0;
                    CurrentEncodeMs = packet.EncodeMs;
                    CurrentWidth = packet.Width;
                    CurrentHeight = packet.Height;
                    if (packet.Sequence % 30 == 0)
                    {
                        try
                        {
                            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "perf.log"),
                                DateTime.Now.ToString("HH:mm:ss.fff") + " copy=" + packet.CopyMs.ToString("F1")
                                + " scale=" + packet.ScaleMs.ToString("F1")
                                + " cursor=" + packet.CursorMs.ToString("F1")
                                + " jpeg=" + packet.EncodeMs.ToString("F1")
                                + " size=" + packet.Width + "x" + packet.Height
                                + " fps=" + CurrentFps.ToString("F1") + "\r\n");
                        }
                        catch { }
                    }
                    var handler = FrameReady;
                    if (handler != null) handler(packet);
                    fpsFrames++;
                }
            }
            catch (Exception ex)
            {
                var handler = Error;
                if (handler != null) handler(ex.Message);
                Thread.Sleep(300);
                continue;
            }

            if (fpsWatch.ElapsedMilliseconds > 1000)
            {
                CurrentFps = fpsFrames * 1000.0 / fpsWatch.ElapsedMilliseconds;
                fpsFrames = 0;
                fpsWatch.Restart();
            }

            if (AdaptiveQuality)
            {
                double budget = 1000.0 / targetFps;
                if (CurrentEncodeMs > budget * 1.35) { slowStreak++; fastStreak = 0; }
                else if (CurrentEncodeMs < budget * 0.55) { fastStreak++; slowStreak = 0; }
                else { slowStreak = 0; fastStreak = 0; }

                if (slowStreak >= 12 && Quality > 42)
                {
                    Quality = Math.Max(42, Quality - 4);
                    slowStreak = 0;
                }
                else if (fastStreak >= 60 && Quality < 78)
                {
                    Quality = Math.Min(78, Quality + 2);
                    fastStreak = 0;
                }
            }

            int elapsed = (int)(lastFrame.ElapsedMilliseconds - started);
            int sleep = interval - elapsed;
            if (sleep > 0) Thread.Sleep(sleep);
            else if (sleep < -interval) Thread.Sleep(1);
        }
    }

    private FramePacket CaptureOnce(MonitorInfo monitor)
    {
        var bounds = monitor.Bounds;
        int targetW = Math.Min(MaxWidth, bounds.Width);
        if (targetW < 320) targetW = Math.Min(bounds.Width, 320);
        int targetH = (int)Math.Round(targetW * (double)bounds.Height / bounds.Width);
        if (targetH < 1) targetH = 1;

        EnsureBuffers(targetW, targetH);
        var copyWatch = Stopwatch.StartNew();
        CaptureScreen(bounds, _frameBitmap, _frameGraphics);
        copyWatch.Stop();

        var cursorWatch = Stopwatch.StartNew();
        if (DrawCursor)
        {
            DrawCursorOn(_frameGraphics, bounds, _frameBitmap.Width, _frameBitmap.Height);
        }
        cursorWatch.Stop();

        var sw = Stopwatch.StartNew();
        using (var ms = new MemoryStream(256 * 1024))
        {
            int q = Math.Max(30, Math.Min(95, Quality));
            _encoderParams.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)q);
            _frameBitmap.Save(ms, _jpegCodec, _encoderParams);
            sw.Stop();
            var packet = new FramePacket(ms.ToArray(), _frameBitmap.Width, _frameBitmap.Height, _sequence + 1, sw.Elapsed.TotalMilliseconds);
            packet.CopyMs = copyWatch.Elapsed.TotalMilliseconds;
            packet.ScaleMs = 0;
            packet.CursorMs = cursorWatch.Elapsed.TotalMilliseconds;
            return packet;
        }
    }

    private static void CaptureScreen(Rectangle src, Bitmap dest, Graphics destGraphics)
    {
        IntPtr destDc = destGraphics.GetHdc();
        IntPtr srcDc = Native.GetDC(IntPtr.Zero);
        try
        {
            if (dest.Width == src.Width && dest.Height == src.Height)
            {
                Native.BitBlt(destDc, 0, 0, dest.Width, dest.Height, srcDc, src.Left, src.Top, Native.SRCCOPY);
            }
            else
            {
                Native.SetStretchBltMode(destDc, Native.COLORONCOLOR);
                Native.SetBrushOrgEx(destDc, 0, 0, IntPtr.Zero);
                Native.StretchBlt(destDc, 0, 0, dest.Width, dest.Height, srcDc, src.Left, src.Top, src.Width, src.Height, Native.SRCCOPY);
            }
        }
        finally
        {
            Native.ReleaseDC(IntPtr.Zero, srcDc);
            destGraphics.ReleaseHdc(destDc);
        }
    }

    private void EnsureBuffers(int targetW, int targetH)
    {
        if (_frameBitmap != null && _bufferW == targetW && _bufferH == targetH) return;
        DisposeBuffers();
        _bufferW = targetW;
        _bufferH = targetH;
        _frameBitmap = new Bitmap(targetW, targetH, PixelFormat.Format24bppRgb);
        _frameGraphics = Graphics.FromImage(_frameBitmap);
    }

    private void DisposeBuffers()
    {
        if (_frameGraphics != null) { _frameGraphics.Dispose(); _frameGraphics = null; }
        if (_frameBitmap != null) { _frameBitmap.Dispose(); _frameBitmap = null; }
    }

    private static void DrawCursorOn(Graphics g, Rectangle bounds, int outW, int outH)
    {
        var ci = new Native.CURSORINFO();
        ci.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.CURSORINFO));
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero) return;
        if (!bounds.Contains(ci.ptScreenPos.X, ci.ptScreenPos.Y)) return;

        var ii = new Native.ICONINFO();
        if (!Native.GetIconInfo(ci.hCursor, ref ii)) return;
        try
        {
            double sx = outW / (double)bounds.Width;
            double sy = outH / (double)bounds.Height;
            int baseCx = Native.GetSystemMetrics(Native.SM_CXCURSOR);
            int baseCy = Native.GetSystemMetrics(Native.SM_CYCURSOR);
            int cx = Math.Max(12, (int)Math.Round(baseCx * sx));
            int cy = Math.Max(12, (int)Math.Round(baseCy * sy));
            int x = (int)Math.Round((ci.ptScreenPos.X - bounds.Left) * sx) - (int)Math.Round(ii.xHotspot * sx);
            int y = (int)Math.Round((ci.ptScreenPos.Y - bounds.Top) * sy) - (int)Math.Round(ii.yHotspot * sy);
            IntPtr hdc = g.GetHdc();
            try
            {
                Native.DrawIconEx(hdc, x, y, ci.hCursor, cx, cy, 0, IntPtr.Zero, Native.DI_NORMAL);
            }
            finally
            {
                g.ReleaseHdc(hdc);
            }
        }
        finally
        {
            if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
            if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
        }
    }

    private static ImageCodecInfo GetJpegCodec()
    {
        foreach (var codec in ImageCodecInfo.GetImageEncoders())
        {
            if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
        }
        throw new InvalidOperationException("找不到 JPEG 编码器");
    }

    public void Dispose()
    {
        Stop();
        DisposeBuffers();
        if (_encoderParams != null) _encoderParams.Dispose();
    }
}
