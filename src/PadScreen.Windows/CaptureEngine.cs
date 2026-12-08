using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace PadScreen;

public sealed class FramePacket
{
    public byte[] Jpeg;
    public int Length;
    public int Width;
    public int Height;
    public long Sequence;
    public double EncodeMs;
    public double CopyMs;
    public double ScaleMs;
    public double CursorMs;
    public DateTime TimestampUtc;

    public FramePacket(byte[] jpeg, int length, int width, int height, long sequence, double encodeMs)
    {
        Jpeg = jpeg;
        Length = length;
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
    public string DeviceId;
    public Rectangle Bounds;
    public bool IsPrimary;

    public bool IsVirtual
    {
        get
        {
            string s = ((AdapterName ?? "") + " " + (DeviceName ?? "") + " " + (DeviceId ?? "")).ToLowerInvariant();
            return s.Contains("parsec") || s.Contains("psccdd") || s.Contains("virtual")
                || s.Contains("vdd") || s.Contains("idd") || s.Contains("root\\");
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
                string deviceId = "";
                try
                {
                    var dd = new Native.DISPLAY_DEVICE();
                    dd.cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.DISPLAY_DEVICE));
                    if (Native.EnumDisplayDevices(device, 0, ref dd, 0))
                    {
                        adapter = dd.DeviceString;
                        deviceId = dd.DeviceID;
                    }
                }
                catch { }
                list.Add(new MonitorInfo
                {
                    DeviceName = device,
                    AdapterName = adapter,
                    DeviceId = deviceId,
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
    private EncoderParameter _encoderParam;
    private int _encoderQuality = -1;
    private readonly MemoryStream _encodeStream = new MemoryStream(512 * 1024);
    private int _quality;
    private Bitmap _frameBitmap;
    private Graphics _frameGraphics;
    private int _bufferW;
    private int _bufferH;
    private readonly DxgiCapture _dxgi;
    private FramePacket _lastPacket;
    private long _lastSentTicks;
    private IntPtr _cursorHandle;
    private int _cursorHostX;
    private int _cursorHostY;
    private int _dxgiFailures;
    private bool _forceGdi;
    private string _lastCursorSig = "";
    private bool _staticFrame;
    public string Backend { get; private set; } = "GDI";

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
        _dxgi = new DxgiCapture();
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

    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint ms);
    [System.Runtime.InteropServices.DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint ms);

    private void Loop()
    {
        // 抓屏线程自己也申请 1ms 精度，避免其它进程把系统定时器改回 15.6ms，
        // 导致 60 FPS 实际只有 35–40 FPS、并且每隔几秒抖一下。
        try { TimeBeginPeriod(1); } catch { }
        var fpsWatch = Stopwatch.StartNew();
        long fpsFrames = 0;
        var lastFrame = Stopwatch.StartNew();
        int slowStreak = 0;
        int fastStreak = 0;
        long startedAt = Environment.TickCount64;
        long nextTick = Stopwatch.GetTimestamp();
        long intervalTicks = 0;
        int lastInterval = 0;

        while (_running)
        {
            int clients = Interlocked.CompareExchange(ref _clients, 0, 0);
            if (PauseWhenIdle && clients == 0)
            {
                CurrentFps = 0;
                CurrentEncodeMs = 0;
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

            int targetFps = Math.Max(5, Math.Min(120, TargetFps));
            int interval = 1000 / targetFps;
            if (interval != lastInterval)
            {
                lastInterval = interval;
                // 用 Stopwatch 频率/targetFps 得到 16.666ms，而不是 1000/60=16ms 的整数截断。
                intervalTicks = Math.Max(1, Stopwatch.Frequency / targetFps);
                nextTick = Stopwatch.GetTimestamp();
            }
            long started = lastFrame.ElapsedMilliseconds;

            try
            {
                var packet = CaptureFast(monitor, startedAt);
                if (packet != null)
                {
                    _lastPacket = packet;
                    _lastSentTicks = Environment.TickCount64;
                    Interlocked.Increment(ref _sequence);
                    CurrentEncodeMs = packet.EncodeMs;
                    CurrentWidth = packet.Width;
                    CurrentHeight = packet.Height;
                    long handlerStart = Stopwatch.GetTimestamp();
                    var handler = FrameReady;
                    if (handler != null) handler(packet);
                    long handlerMs = (Stopwatch.GetTimestamp() - handlerStart) * 1000 / Stopwatch.Frequency;
                    LogFrameIfRequested(packet, handlerMs);
                    fpsFrames++;
                }
                else if (_lastPacket != null)
                {
                    // 静态桌面不再 60 FPS 重复编码/发送；5 FPS 保活足够，且避免 USB 上
                    // “静止时不卡、一动就恢复”之外的周期性编码尖峰。
                    long staticInterval = _staticFrame ? 200 : 2000;
                    if (Environment.TickCount64 - _lastSentTicks > staticInterval)
                    {
                        var handler = FrameReady;
                        if (handler != null) handler(_lastPacket);
                        _lastSentTicks = Environment.TickCount64;
                        fpsFrames++;
                    }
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
                // 先计数再计算，且重置窗口后保留上一次值，避免每秒闪一次 0.0 FPS。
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
                // 不自动提高画质：提高会突然增加带宽/编码耗时，在 USB 上正好造成周期性卡顿。
                // 自适应只做“变慢时降质”，用户手动设置的画质作为上限。
                fastStreak = 0;
            }

            // 精确节拍：Windows 的 Thread.Sleep 在定时器精度被其它进程改回 15.6ms 时，
            // 会把 60 FPS 拖成 35–40 FPS，并产生“每隔几秒顿一下”。这里用
            // Stopwatch 绝对节拍 + 最后 2ms 自旋，不依赖系统 Sleep 粒度。
            long nowTick = Stopwatch.GetTimestamp();
            long remainTicks = nextTick - nowTick;
            if (remainTicks > 0)
            {
                double remainMs = remainTicks * 1000.0 / Stopwatch.Frequency;
                if (remainMs > 1.2) Thread.Sleep(Math.Max(1, (int)(remainMs - 1.0)));
                while (Stopwatch.GetTimestamp() < nextTick)
                    Thread.SpinWait(200);
            }
            nextTick += intervalTicks;
            if (nextTick < Stopwatch.GetTimestamp())
                nextTick = Stopwatch.GetTimestamp() + intervalTicks;
        }
        try { TimeEndPeriod(1); } catch { }
    }

    private static readonly bool FrameLogEnabled =
        Environment.GetEnvironmentVariable("PADSCREEN_FRAME_LOG") == "1";
    private static long _lastFrameLogTick;

    private static void LogFrameIfRequested(FramePacket packet, long handlerMs)
    {
        if (!FrameLogEnabled) return;
        long now = Stopwatch.GetTimestamp();
        double gap = _lastFrameLogTick == 0 ? 0 : (now - _lastFrameLogTick) * 1000.0 / Stopwatch.Frequency;
        _lastFrameLogTick = now;
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "frames.log"),
                $"{DateTime.Now:HH:mm:ss.fff} gap={gap:0.0} copy={packet.CopyMs:0.0} scale={packet.ScaleMs:0.0} cursor={packet.CursorMs:0.0} jpeg={packet.EncodeMs:0.0} handler={handlerMs} size={packet.Width}x{packet.Height}\r\n");
        }
        catch { }
    }

    private FramePacket CaptureFast(MonitorInfo monitor, long startedAt)
    {
        int targetW = Math.Min(MaxWidth, monitor.Bounds.Width);
        if (targetW < 320) targetW = Math.Min(monitor.Bounds.Width, 320);
        int targetH = (int)Math.Round(targetW * (double)monitor.Bounds.Height / monitor.Bounds.Width);
        if (targetH < 1) targetH = 1;

        if (!_forceGdi && _dxgi != null)
        {
            Bitmap frame;
            Action release;
            if (_dxgi.TryGrabFrame(monitor, targetW, targetH, out frame, out release, out double copyMs))
            {
                try
                {
                    Backend = "DXGI";
                    _dxgiFailures = 0;
                    _lastCursorSig = CursorSignature();
                    _staticFrame = false;
                    return EncodeBitmap(frame, monitor, copyMs, 0);
                }
                finally
                {
                    release?.Invoke();
                }
            }
            if (_dxgi.IsAvailable && _dxgi.TryRenderLastFrame(out frame, out release))
            {
                try
                {
                    Backend = "DXGI";
                    _dxgiFailures = 0;
                    // 静态桌面：如果鼠标指针也完全没动，不要每帧重复 GPU 拷贝 + JPEG 编码。
                    // 直接用 _lastPacket 以 5 FPS 保活；手指/鼠标一动，签名变化会立刻重新编码。
                    string sig = CursorSignature();
                    if (_lastPacket != null && sig == _lastCursorSig)
                    {
                        _staticFrame = true;
                        return null;
                    }
                    _staticFrame = false;
                    var packet = EncodeBitmap(frame, monitor, 0, 0);
                    _lastCursorSig = sig;
                    return packet;
                }
                finally
                {
                    release?.Invoke();
                }
            }
            if (_dxgi.InitFailed)
            {
                _forceGdi = true;
            }
            else if (!_dxgi.IsAvailable)
            {
                _dxgiFailures++;
                if (_dxgiFailures > 8) _forceGdi = true;
            }
            else if (_lastPacket == null && Environment.TickCount64 - startedAt < 700)
            {
                // 刚启动、桌面完全静态时 DXGI 可能暂时没有帧；短暂等待后再退回 GDI。
                return null;
            }
        }

        Backend = "GDI";
        EnsureBuffers(targetW, targetH);
        return CaptureOnceGdi(monitor, targetW, targetH);
    }

    private FramePacket CaptureOnceGdi(MonitorInfo monitor, int targetW, int targetH)
    {
        var bounds = monitor.Bounds;
        var copyWatch = Stopwatch.StartNew();
        if (!CaptureScreen(bounds, _frameBitmap, _frameGraphics))
        {
            copyWatch.Stop();
            return null;
        }
        copyWatch.Stop();
        return EncodeBitmap(_frameBitmap, monitor, copyWatch.Elapsed.TotalMilliseconds, 0);
    }

    private FramePacket EncodeBitmap(Bitmap frame, MonitorInfo monitor, double copyMs, double scaleMs)
    {
        var cursorWatch = Stopwatch.StartNew();
        if (DrawCursor)
        {
            using (var graphics = Graphics.FromImage(frame))
            {
                DrawCursorOn(graphics, monitor.Bounds, frame.Width, frame.Height);
            }
        }
        cursorWatch.Stop();

        var sw = Stopwatch.StartNew();
        int q = Math.Max(30, Math.Min(95, Quality));
        if (_encoderQuality != q)
        {
            try { _encoderParam?.Dispose(); } catch { }
            _encoderParam = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, (long)q);
            _encoderParams.Param[0] = _encoderParam;
            _encoderQuality = q;
        }
        _encodeStream.SetLength(0);
        frame.Save(_encodeStream, _jpegCodec, _encoderParams);
        sw.Stop();
        // 复用 MemoryStream 内部缓冲，消费方（Web/USB）在本回调内同步复制，
        // 不再每帧 ToArray 产生 100KB+ 的 LOH 垃圾，避免周期性 GC 顿挫。
        var packet = new FramePacket(_encodeStream.GetBuffer(), (int)_encodeStream.Length,
            frame.Width, frame.Height, _sequence + 1, sw.Elapsed.TotalMilliseconds);
        if (Environment.GetEnvironmentVariable("PADSCREEN_PERF") == "1" && (_sequence % 20) == 0)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "perf.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " backend=" + Backend
                    + " copy=" + copyMs.ToString("0.0") + " scale=" + scaleMs.ToString("0.0")
                    + " cursor=" + cursorWatch.Elapsed.TotalMilliseconds.ToString("0.0")
                    + " jpeg=" + sw.Elapsed.TotalMilliseconds.ToString("0.0")
                    + " size=" + frame.Width + "x" + frame.Height
                    + " fps=" + CurrentFps.ToString("0.0") + "\r\n");
            }
            catch { }
        }
        packet.CopyMs = copyMs;
        packet.ScaleMs = scaleMs;
        packet.CursorMs = cursorWatch.Elapsed.TotalMilliseconds;
        return packet;
    }

    private static bool CaptureScreen(Rectangle src, Bitmap dest, Graphics destGraphics)
    {
        IntPtr destDc = destGraphics.GetHdc();
        IntPtr srcDc = Native.GetDC(IntPtr.Zero);
        try
        {
            if (dest.Width == src.Width && dest.Height == src.Height)
            {
                return Native.BitBlt(destDc, 0, 0, dest.Width, dest.Height, srcDc, src.Left, src.Top, Native.SRCCOPY);
            }
            Native.SetStretchBltMode(destDc, Native.COLORONCOLOR);
            Native.SetBrushOrgEx(destDc, 0, 0, IntPtr.Zero);
            return Native.StretchBlt(destDc, 0, 0, dest.Width, dest.Height, srcDc, src.Left, src.Top, src.Width, src.Height, Native.SRCCOPY);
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

    private string CursorSignature()
    {
        if (!DrawCursor) return "";
        var ci = new Native.CURSORINFO();
        ci.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.CURSORINFO));
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0)
            return "hidden";
        return ci.flags + "|" + ci.ptScreenPos.X + "|" + ci.ptScreenPos.Y + "|" + ci.hCursor.ToInt64();
    }

    private void DrawCursorOn(Graphics g, Rectangle bounds, int outW, int outH)
    {
        var ci = new Native.CURSORINFO();
        ci.cbSize = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.CURSORINFO));
        if (!Native.GetCursorInfo(ref ci) || (ci.flags & Native.CURSOR_SHOWING) == 0 || ci.hCursor == IntPtr.Zero)
        {
            _cursorHandle = IntPtr.Zero;
            return;
        }
        if (!bounds.Contains(ci.ptScreenPos.X, ci.ptScreenPos.Y)) return;

        // 光标热点只随光标句柄变化；原实现每帧 GetIconInfo + DeleteObject，
        // 在 60fps 下是明显的 GDI 开销。缓存热点即可。
        if (ci.hCursor != _cursorHandle)
        {
            var ii = new Native.ICONINFO();
            if (Native.GetIconInfo(ci.hCursor, ref ii))
            {
                _cursorHostX = ii.xHotspot;
                _cursorHostY = ii.yHotspot;
                if (ii.hbmColor != IntPtr.Zero) Native.DeleteObject(ii.hbmColor);
                if (ii.hbmMask != IntPtr.Zero) Native.DeleteObject(ii.hbmMask);
            }
            _cursorHandle = ci.hCursor;
        }

        double sx = outW / (double)bounds.Width;
        double sy = outH / (double)bounds.Height;
        int baseCx = Native.GetSystemMetrics(Native.SM_CXCURSOR);
        int baseCy = Native.GetSystemMetrics(Native.SM_CYCURSOR);
        int cx = Math.Max(12, (int)Math.Round(baseCx * sx));
        int cy = Math.Max(12, (int)Math.Round(baseCy * sy));
        int x = (int)Math.Round((ci.ptScreenPos.X - bounds.Left) * sx) - (int)Math.Round(_cursorHostX * sx);
        int y = (int)Math.Round((ci.ptScreenPos.Y - bounds.Top) * sy) - (int)Math.Round(_cursorHostY * sy);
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
        try { _dxgi?.Dispose(); } catch { }
        try { _encodeStream.Dispose(); } catch { }
        try { _encoderParam?.Dispose(); } catch { }
        if (_encoderParams != null) _encoderParams.Dispose();
    }
}
