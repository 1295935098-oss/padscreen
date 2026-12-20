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
    internal long SourceTick;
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
    public int RefreshHz;
    internal string VirtualAdapterKey;

    public bool IsVirtual
    {
        get
        {
            string s = ((AdapterName ?? "") + " " + (DeviceName ?? "") + " " + (DeviceId ?? "")).ToLowerInvariant();
            return VirtualAdapterKey != null || s.Contains("parsec") || s.Contains("psccdd") || s.Contains("virtual")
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
            string rate = RefreshHz > 0 ? $" · {RefreshHz} Hz" : "";
            return $"{name}  {Bounds.Width}×{Bounds.Height}{rate}{primary}{virt}";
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
                    RefreshHz = Native.ReadRefreshHz(device),
                    VirtualAdapterKey = (info.dwFlags & Native.MONITORINFOF_PRIMARY) == 0 ? DisplayModes.AdapterKey(device) : null,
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
                RefreshHz = Native.ReadRefreshHz(System.Windows.Forms.Screen.PrimaryScreen.DeviceName),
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

public sealed partial class CaptureEngine : IDisposable
{
    private readonly object _lifecycle = new object();
    private Thread _thread;
    private volatile bool _running;
    private volatile MonitorInfo _monitor;
    private int _clients;
    internal volatile UsbVideoPeer VideoPeer;
    internal volatile bool VideoActive;
    private long _sequence;
    private ImageCodecInfo _jpegCodec;
    private EncoderParameters _encoderParams;
    private EncoderParameter _encoderParam;
    private int _encoderQuality = -1;
    private readonly FastJpeg _fast = new();
    public string EncoderName { get; private set; } = "GDI+";
    private readonly MemoryStream _encodeStream = new MemoryStream(512 * 1024);
    private sealed class Slot : IDisposable
    {
        public DibSurface Surface;
        public long Ready, Epoch, SourceTick;
        public double Copy, Cursor;
        public string Device;
        public void Ensure(int w, int h)
        {
            if (Surface != null && Surface.Image.Width == w && Surface.Image.Height == h) return;
            var next = new DibSurface(w, h);
            Surface?.Dispose();
            Surface = next;
        }
        public void Dispose() => Surface?.Dispose();
    }
    // Only the capture thread draws. Only the encoder reads its reserved slot.
    private readonly object _gate = new();
    private Slot _pending, _reading;
    private bool _finished;
    private long _replaced;
    private long _noUpdate, _merged;
    private volatile bool _needRefresh;
    private long _sourceEpoch;
    private int _lastFps;
    private (string device, Rectangle bounds, int width, int height, int hz)? _sourceKey;
    private long _lastChange;
    public string Timing { get; private set; } = "";
    public bool StaticDesktop => Backend == "DXGI" && CurrentFps > 0 &&
        Environment.TickCount64 - Interlocked.Read(ref _lastChange) > 400;
    private readonly DxgiCapture _dxgi;
    private FramePacket _lastPacket;
    private IntPtr _cursorHandle;
    private int _cursorHostX;
    private int _cursorHostY;
    private int _dxgiFailures;
    private bool _hadDxgi;
    private long _retryDxgiAt;
    private bool _forceGdi;
    private string _lastCursorSig = "";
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
        _dxgi = new DxgiCapture();
        _jpegCodec = GetJpegCodec();
        _encoderParams = new EncoderParameters(1);
    }

    public void SetMonitor(MonitorInfo monitor)
    {
        _monitor = monitor;
    }

    public void AddClient()
    {
        _needRefresh = true;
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
                try { _thread.Join(); } catch { }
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
        using var pacer = new FramePacer();
        using var first = new Slot();
        using var second = new Slot();
        using var third = new Slot();
        var slots = new[] { first, second, third };
        _finished = false;
        _pending = _reading = null;
        Timing = "";
        _needRefresh = true;
        _lastPacket = null;
        _sourceKey = null;
        var encoder = new Thread(EncodeLoop) { IsBackground = true, Name = "PadScreen JPEG", Priority = ThreadPriority.AboveNormal };
        encoder.Start();
        long next = Stopwatch.GetTimestamp();
        try
        {
            while (_running)
            {
                var m = _monitor;
                if ((PauseWhenIdle && Volatile.Read(ref _clients) == 0) || m == null ||
                    m.Bounds.Width <= 0 || m.Bounds.Height <= 0)
                {
                    EndVideo();
                    _needRefresh = true;
                    Thread.Sleep(60);
                    next = Stopwatch.GetTimestamp();
                    continue;
                }
                int fps = Math.Clamp(TargetFps, 5, 120);
                if (_lastFps != fps) { next = Stopwatch.GetTimestamp(); _lastFps = fps; }
                long interval = Stopwatch.Frequency / fps;
                try
                {
                    if (StreamVideo(m, fps, pacer, out bool eventPaced))
                    {
                        if (eventPaced)
                        {
                            next = Stopwatch.GetTimestamp();
                            continue;
                        }
                    }
                    else
                    {
                        Slot slot;
                        lock (_gate)
                        {
                            slot = slots[0];
                            if (slot == _reading || slot == _pending) slot = slots[1];
                            if (slot == _reading || slot == _pending) slot = slots[2];
                        }
                        if (Grab(m, slot, fps))
                        {
                            slot.Epoch = Interlocked.Read(ref _sourceEpoch);
                            slot.Device = m.DeviceName;
                            slot.Ready = Stopwatch.GetTimestamp();
                            Interlocked.Exchange(ref _lastChange, Environment.TickCount64);
                            lock (_gate)
                            {
                                if (_pending != null) Interlocked.Increment(ref _replaced);
                                _pending = slot;
                                System.Threading.Monitor.Pulse(_gate);
                            }
                        }
                    }
                }
                catch (Exception ex) { Error?.Invoke(ex.Message); Thread.Sleep(100); }
                next += interval;
                long now = Stopwatch.GetTimestamp();
                if (now > next) next = now;
                pacer.WaitUntil(next);
            }
        }
        finally
        {
            lock (_gate) { _finished = true; System.Threading.Monitor.PulseAll(_gate); }
            EndVideo();
            encoder.Join();
            _fast.Dispose();
            try { TimeEndPeriod(1); } catch { }
        }
    }

    private void EncodeLoop()
    {
        var watch = Stopwatch.StartNew();
        int fresh = 0, repeats = 0, slow = 0;
        long sent = 0;
        double copy = 0, cursor = 0, wait = 0, jpeg = 0, maxWork = 0;
        string lastDevice = null;
        long lastEpoch = 0;
        while (true)
        {
            Slot item;
            lock (_gate)
            {
                _reading = null;
                if (!_finished && _pending == null) System.Threading.Monitor.Wait(_gate, 50);
                if (_finished) return;
                item = _reading = _pending;
                _pending = null;
            }
            if (VideoActive)
            {
                _lastPacket = null;
                fresh = repeats = slow = 0;
                copy = cursor = wait = jpeg = maxWork = 0;
                watch.Restart();
                continue;
            }
            if (PauseWhenIdle && Volatile.Read(ref _clients) == 0)
            {
                _lastPacket = null; CurrentFps = 0; CurrentEncodeMs = 0; Timing = "";
                fresh = repeats = slow = 0;
                copy = cursor = wait = jpeg = maxWork = 0;
                watch.Restart();
                continue;
            }
            try
            {
                if (item != null && item.Device == _monitor?.DeviceName && item.Epoch == Interlocked.Read(ref _sourceEpoch))
                {
                    double queued = Stopwatch.GetElapsedTime(item.Ready).TotalMilliseconds;
                    _lastPacket = null;
                    var packet = EncodeBitmap(item.Surface.Image, item.Copy, item.Cursor);
                    if (item.Device != _monitor?.DeviceName || item.Epoch != Interlocked.Read(ref _sourceEpoch)) continue;
                    lastEpoch = item.Epoch;
                    packet.SourceTick = item.SourceTick;
                    _lastPacket = packet;
                    lastDevice = item.Device;
                    _sequence++;
                    CurrentEncodeMs = packet.EncodeMs;
                    CurrentWidth = packet.Width;
                    CurrentHeight = packet.Height;
                    long begin = Stopwatch.GetTimestamp();
                    FrameReady?.Invoke(packet);
                    sent = Environment.TickCount64;
                    LogFrameIfRequested(packet, (long)Stopwatch.GetElapsedTime(begin).TotalMilliseconds);
                    fresh++;
                    copy += item.Copy; cursor += item.Cursor; wait += queued; jpeg += packet.EncodeMs;
                    maxWork = Math.Max(maxWork, Math.Max(item.Copy + item.Cursor, packet.EncodeMs));
                    // A temporary switch to JPEG must not renegotiate the AVC
                    // quality or bypass its retry delay by changing config.
                    if (AdaptiveQuality && !_temporaryJpeg && packet.EncodeMs > 1350.0 / Math.Clamp(TargetFps, 5, 120))
                    {
                        if (++slow >= 12 && Quality > 42) { Quality = Math.Max(42, Quality - 4); slow = 0; }
                    }
                    else slow = 0;
                }
                else if (_lastPacket != null && lastDevice == _monitor?.DeviceName && lastEpoch == Interlocked.Read(ref _sourceEpoch) &&
                    Environment.TickCount64 - sent >= 200)
                {
                    _lastPacket.SourceTick = 0;
                    FrameReady?.Invoke(_lastPacket);
                    sent = Environment.TickCount64;
                    repeats++;
                }
            }
            catch (Exception ex) { _needRefresh = true; Error?.Invoke(ex.Message); }
            if (!VideoActive && watch.ElapsedMilliseconds >= 1000)
            {
                double seconds = watch.Elapsed.TotalSeconds;
                CurrentFps = (fresh + repeats) / seconds;
                int n = Math.Max(1, fresh);
                Timing = FormattableString.Invariant($"backend={Backend} target={TargetFps} screenHz={_monitor?.RefreshHz ?? 0} freshFps={fresh / seconds:F1} repeats={repeats} copyAvg={copy / n:F2} cursorAvg={cursor / n:F2} waitAvg={wait / n:F2} jpegAvg={jpeg / n:F2} stageMax={maxWork:F2} replaced={Interlocked.Read(ref _replaced)} idlePoll={Interlocked.Read(ref _noUpdate)} merged={Interlocked.Read(ref _merged)} quality={Quality}");
                fresh = repeats = 0; copy = cursor = wait = jpeg = maxWork = 0;
                watch.Restart();
            }
        }
    }

    private static readonly bool PerfLogEnabled = Environment.GetEnvironmentVariable("PADSCREEN_PERF") == "1";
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

    private bool Grab(MonitorInfo monitor, Slot slot, int fps)
    {
        var bounds = monitor.Bounds;
        int w = Math.Min(Math.Max(320, MaxWidth), bounds.Width);
        int h = Math.Max(1, (int)Math.Round(w * (double)bounds.Height / bounds.Width));
        var key = (monitor.DeviceName, bounds, w, h, monitor.RefreshHz);
        if (key != _sourceKey)
        {
            Interlocked.Increment(ref _sourceEpoch);
            // Changing only the requested width does not require a new D3D device.
            bool displayChanged = !_sourceKey.HasValue || _sourceKey.Value.device != monitor.DeviceName ||
                _sourceKey.Value.bounds != bounds || _sourceKey.Value.hz != monitor.RefreshHz;
            _sourceKey = key;
            if (displayChanged) _hadDxgi = false;
            if (displayChanged || _forceGdi)
            {
                _dxgi.Reset();
                _forceGdi = false;
                _retryDxgiAt = 0;
                _dxgiFailures = 0;
            }
            _lastCursorSig = null;
        }
        slot.Ensure(w, h);
        var dst = slot.Surface;
        long start = Stopwatch.GetTimestamp();
        bool got = false;
        if (_forceGdi && _retryDxgiAt > 0 && Environment.TickCount64 >= _retryDxgiAt)
        {
            _forceGdi = false;
            _retryDxgiAt = 0;
        }
        if (!_forceGdi)
        {
            var sig = CursorSignature() + "|" + Quality;
            // Do not wait for a desktop update when only the pointer moved.
            int waitMs = sig != _lastCursorSig && _dxgi.HasBase(w, h)
                ? 0 : Math.Clamp(750 / fps, 1, 12);
            got = _dxgi.TryGrabFrame(monitor, w, h, dst, waitMs, out _);
            if (!got && _dxgi.IsAvailable && _dxgi.HasBase(w, h))
            {
                // No GPU readback until content, settings or pointer actually change.
                if (_lastCursorSig == sig && !_needRefresh)
                {
                    Interlocked.Increment(ref _noUpdate);
                    return false;
                }
                got = _dxgi.TryRenderLastFrame(dst);
            }
            if (got)
            {
                if (_dxgi.Accumulated > 1) Interlocked.Add(ref _merged, _dxgi.Accumulated - 1);
                _lastCursorSig = sig;
                _needRefresh = false;
                _dxgiFailures = 0;
                _hadDxgi = true;
            }
            else if (!_dxgi.IsAvailable)
            {
                // Do not repeatedly recreate a D3D device every frame. A display
                // that worked before suspend gets a bounded set of recovery tries.
                _forceGdi = true;
                ++_dxgiFailures;
                int delay = _dxgiFailures switch { 1 => 1000, 2 => 5000, 3 => 20000, _ => 0 };
                if (_hadDxgi && delay > 0) _retryDxgiAt = Environment.TickCount64 + delay;
            }
        }
        Backend = got ? "DXGI" : "GDI";
        if (!got)
        {
            if (!CaptureScreen(bounds, dst)) return false;
            DibSurface.GdiFlush();
        }
        long copied = Stopwatch.GetTimestamp();
        if (DrawCursor)
        {
            DrawCursorOn(dst.DC, bounds, w, h);
            DibSurface.GdiFlush();
        }
        slot.SourceTick = got ? _dxgi.SourceTick : start;
        slot.Copy = Stopwatch.GetElapsedTime(start, copied).TotalMilliseconds;
        slot.Cursor = Stopwatch.GetElapsedTime(copied).TotalMilliseconds;
        return true;
    }

    private FramePacket EncodeBitmap(Bitmap frame, double copyMs, double cursorMs)
    {
        const double scaleMs = 0;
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
        if (_fast.Encode(frame, q, _encodeStream)) EncoderName = "TurboJPEG";
        else
        {
            EncoderName = "GDI+";
            frame.Save(_encodeStream, _jpegCodec, _encoderParams);
        }
        sw.Stop();
        // 复用 MemoryStream 内部缓冲，消费方（Web/USB）在本回调内同步复制，
        // 不再每帧 ToArray 产生 100KB+ 的 LOH 垃圾，避免周期性 GC 顿挫。
        var packet = new FramePacket(_encodeStream.GetBuffer(), (int)_encodeStream.Length,
            frame.Width, frame.Height, _sequence + 1, sw.Elapsed.TotalMilliseconds);
        if (PerfLogEnabled && (_sequence % 20) == 0)
        {
            try
            {
                System.IO.File.AppendAllText(System.IO.Path.Combine(AppContext.BaseDirectory, "perf.log"),
                    DateTime.Now.ToString("HH:mm:ss.fff") + " backend=" + Backend
                    + " copy=" + copyMs.ToString("0.0") + " scale=" + scaleMs.ToString("0.0")
                    + " cursor=" + cursorMs.ToString("0.0")
                    + " jpeg=" + sw.Elapsed.TotalMilliseconds.ToString("0.0")
                    + " size=" + frame.Width + "x" + frame.Height
                    + " fps=" + CurrentFps.ToString("0.0") + "\r\n");
            }
            catch { }
        }
        packet.CopyMs = copyMs;
        packet.ScaleMs = scaleMs;
        packet.CursorMs = cursorMs;
        return packet;
    }

    private static bool CaptureScreen(Rectangle src, DibSurface surface)
    {
        var dest = surface.Image;
        IntPtr destDc = surface.DC;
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
        }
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

    private void DrawCursorOn(IntPtr hdc, Rectangle bounds, int outW, int outH)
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
        Native.DrawIconEx(hdc, x, y, ci.hCursor, cx, cy, 0, IntPtr.Zero, Native.DI_NORMAL);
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
        try { _dxgi?.Dispose(); } catch { }
        try { _encodeStream.Dispose(); } catch { }
        try { _encoderParam?.Dispose(); } catch { }
        if (_encoderParams != null) _encoderParams.Dispose();
    }
}
