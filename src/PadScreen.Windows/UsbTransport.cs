using System.Buffers;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PadScreen;

/// <summary>
/// USB 数据线直连：Windows 启动 iproxy（libimobiledevice），把本机 18765 转发到
/// iPad 应用的 8765 TCP 端口。iPad 端是 TCP 服务端，Windows 主动连接后发送
/// 带长度前缀的 JSON/JPEG 消息；iPad 通过同一连接回传输入 JSON。
/// 这样不依赖“USB 网络共享”，也不需要同一 Wi-Fi。
/// </summary>
public sealed class UsbTransport : IDisposable
{
    private const int LocalPort = 18765;
    private const int DevicePort = 8765;
    private const byte TypeJson = 1;
    private const byte TypeJpeg = 2;

    private readonly WebServer _server;
    private readonly CaptureEngine _capture;
    private readonly InputController _input;
    private readonly object _lifecycle = new object();
    private readonly object _outbox = new object();
    private readonly object _writeGate = new object();

    private Thread _connectThread;
    private Thread _senderThread;
    private Thread _readerThread;
    private volatile bool _running;
    private volatile bool _connected;
    private TcpClient _client;
    private NetworkStream _stream;
    private Process _iproxy;
    private int _generation;
    private System.Threading.Timer _statsTimer;
    private readonly Queue<OutMessage> _queue = new Queue<OutMessage>();
    private readonly AutoResetEvent _queueSignal = new AutoResetEvent(false);
    private string _status = "USB 未连接";
    private long _bytesSent;
    private long _bytesSentLast;
    private long _statsLastTicks;
    private long _writtenFrames;
    private long _oversize;
    private readonly object _statsGate = new();
    private readonly double[] _sendIntervals = new double[256];
    private long _lastWritten;
    private int _intervalCount;
    private double _sentFps;
    public double SentFps => Volatile.Read(ref _sentFps);
    private double _maxWriteMs;
    private volatile FrameWindow _flow = new(false);
    private long _droppedFrames;
    public long DroppedFrames { get { return Interlocked.Read(ref _droppedFrames); } }
    public double MaxWriteMs { get { return _maxWriteMs; } }

    private sealed class OutMessage
    {
        public byte Type;
        public byte[] Data;
        public int Length;
        public bool Pooled;
    }

    public bool IsConnected { get { return _connected; } }
    public string Status { get { return _status; } }

    /// <summary>给 iPad 侧发送一条 JSON（设置广播/状态用）。</summary>
    public void SendJson(string json)
    {
        if (_connected) EnqueueJson(json);
    }

    public event Action<string> StatusChanged;
    public event Action<bool> ConnectedChanged;

    public UsbTransport(WebServer server, CaptureEngine capture, InputController input)
    {
        _server = server;
        _capture = capture;
        _input = input;
        _capture.FrameReady += OnFrame;
    }

    public void Start()
    {
        lock (_lifecycle)
        {
            if (_running) return;
            if (FindIproxy() == null)
            {
                SetStatus("USB 组件缺失：tools/usb/iproxy.exe");
                return;
            }

            _iproxy = StartIproxy();
            if (_iproxy == null)
            {
                SetStatus("USB 代理启动失败，请检查 usb/iproxy.exe 与 Apple Mobile Device Service");
                return;
            }

            _running = true;
            _connectThread = new Thread(ConnectLoop) { IsBackground = true, Name = "PadScreen USB connect" };
            _connectThread.Start();
            _senderThread = new Thread(SenderLoop) { IsBackground = true, Name = "PadScreen USB send" };
            _senderThread.Start();
            _statsLastTicks = Environment.TickCount64;
            _statsTimer = new System.Threading.Timer(delegate
            {
                if (!_connected) return;
                double mbps, txFps, maxWrite;
                string cadence;
                lock (_statsGate)
                {
                    if (!_connected) return;
                    long now = Environment.TickCount64;
                    long elapsed = now - _statsLastTicks;
                    if (elapsed < 500) return;
                    long bytes = Interlocked.Read(ref _bytesSent);
                    mbps = (bytes - _bytesSentLast) * 8.0 / 1000 / elapsed;
                    _bytesSentLast = bytes;
                    _statsLastTicks = now;
                    txFps = _writtenFrames * 1000.0 / elapsed;
                    Volatile.Write(ref _sentFps, txFps);
                    _writtenFrames = 0;
                    maxWrite = _maxWriteMs;
                    _maxWriteMs = 0;
                    Array.Sort(_sendIntervals, 0, _intervalCount);
                    cadence = _intervalCount == 0 ? "sendSamples=0" :
                        FormattableString.Invariant($"sendSamples={_intervalCount} sendP95={_sendIntervals[(_intervalCount * 95 - 1) / 100]:F2} sendMax={_sendIntervals[_intervalCount - 1]:F2}");
                    _intervalCount = 0;
                }
                string ackTiming = _flow.TakeTiming();
                try
                {
                    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "usbdiag.log"),
                        DateTime.Now.ToString("HH:mm:ss.fff") + " mbps=" + mbps.ToString("0.0")
                        + " maxWrite=" + maxWrite.ToString("0.0") + "ms dropped=" + Interlocked.Read(ref _droppedFrames)
                        + " size=" + _capture.CurrentWidth + "x" + _capture.CurrentHeight
                        + " fps=" + _capture.CurrentFps.ToString("0.0")
                        + " codec=" + _capture.EncoderName + " encodeMs=" + _capture.CurrentEncodeMs.ToString("0.0")
                        + " sentFps=" + txFps.ToString("0.0") + " " + _capture.Timing
                        + " " + cadence + " " + ackTiming + " oversize=" + Interlocked.Read(ref _oversize)
                        + " ack=" + _flow.Active + " queue=" + _queue.Count + "\r\n");
                }
                catch { }
                string text = "{\"t\":\"stats\",\"fps\":" + txFps.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"mbps\":" + mbps.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"clients\":1,\"quality\":" + _capture.Quality
                    + ",\"ms\":" + _capture.CurrentEncodeMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"w\":" + _capture.CurrentWidth + ",\"h\":" + _capture.CurrentHeight
                    + ",\"capture\":\"" + _capture.Backend + "\"}";
                EnqueueJson(text);
            }, null, 1000, 1000);
            SetStatus("USB 等待设备：请打开 iPad 端并插上数据线");
        }
    }

    /// <summary>手动重试 USB：先停掉旧 iproxy/连接，再重新监听。</summary>
    public void Restart()
    {
        try { Stop(); } catch { }
        Start();
    }

    public void Stop()
    {
        lock (_lifecycle)
        {
            _running = false;
            if (_statsTimer != null) { _statsTimer.Dispose(); _statsTimer = null; }
            Disconnect();
            try { _queueSignal.Set(); } catch { }
            try { if (_iproxy != null && !_iproxy.HasExited) _iproxy.Kill(true); } catch { }
            _iproxy = null;
            try { _connectThread?.Join(1200); } catch { }
            try { _senderThread?.Join(1200); } catch { }
            try { _readerThread?.Join(800); } catch { }
            SetStatus("USB 已停止");
        }
    }

    private void ConnectLoop()
    {
        while (_running)
        {
            if (_connected)
            {
                Thread.Sleep(300);
                continue;
            }
            if (_iproxy == null || _iproxy.HasExited)
            {
                SetStatus("USB 代理已退出，正在重启…");
                _iproxy = StartIproxy();
                if (_iproxy == null)
                {
                    _running = false;
                    SetStatus("USB 代理未运行：请确认已安装 Apple Mobile Device Service（iTunes/Apple Devices）");
                    break;
                }
                Thread.Sleep(1500);
                continue;
            }
            TcpClient client = new TcpClient();
            try
            {
                var ar = client.BeginConnect("127.0.0.1", LocalPort, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(1500) || !client.Connected)
                {
                    try { client.Close(); } catch { }
                    Thread.Sleep(1000);
                    continue;
                }
                client.EndConnect(ar);
                client.NoDelay = true;
                try { client.SendBufferSize = 128 * 1024; } catch { }
                try { client.ReceiveBufferSize = 1024 * 1024; } catch { }
                client.SendTimeout = 10000;
                int generation = Interlocked.Increment(ref _generation);
                _client = client;
                _stream = client.GetStream();
                try { _stream.WriteTimeout = 10000; } catch { }
                if (!WaitForUsbReady())
                {
                    try { client.Close(); } catch { }
                    if (generation == _generation)
                    {
                        _client = null;
                        _stream = null;
                    }
                    Thread.Sleep(800);
                    continue;
                }
                lock (_statsGate)
                {
                    _writtenFrames = _lastWritten = 0;
                    _intervalCount = 0;
                    _maxWriteMs = 0;
                    _bytesSentLast = Interlocked.Read(ref _bytesSent);
                    _statsLastTicks = Environment.TickCount64;
                    Volatile.Write(ref _sentFps, 0);
                    _connected = true;
                }
                _capture.AddClient();
                EnqueueJson(_server.BuildHelloJson("ios", "usb"));
                SetStatus("USB 已连接");
                var h = ConnectedChanged; if (h != null) h(true);
                var stream = _stream;
                _readerThread = new Thread(() => ReadLoop(stream, generation)) { IsBackground = true, Name = "PadScreen USB read" };
                _readerThread.Start();
            }
            catch
            {
                try { client.Close(); } catch { }
                Thread.Sleep(1000);
            }
        }
    }

    private bool WaitForUsbReady()
    {
        try
        {
            if (_stream == null) return false;
            _stream.ReadTimeout = 2500;
            byte[] head = ReadExact(_stream, 5);
            if (head == null) return false;
            int len = (head[1] << 24) | (head[2] << 16) | (head[3] << 8) | head[4];
            if (head[0] != TypeJson || len <= 0 || len > 64 * 1024) return false;
            byte[] payload = ReadExact(_stream, len);
            if (payload == null) return false;
            string text = Encoding.UTF8.GetString(payload);
            using var ready = JsonDocument.Parse(text);
            _flow = new FrameWindow(ready.RootElement.TryGetProperty("frameAck", out var flag) && flag.ValueKind == JsonValueKind.True);
            return text.IndexOf("usb_ready", StringComparison.OrdinalIgnoreCase) >= 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (_stream != null) _stream.ReadTimeout = System.Threading.Timeout.Infinite; } catch (ObjectDisposedException) { }
        }
    }

    private void ReadLoop(NetworkStream stream, int generation)
    {
        try
        {
            while (_running && _connected && generation == _generation)
            {
                byte[] head = ReadExact(stream, 5);
                if (head == null) break;
                int len = (head[1] << 24) | (head[2] << 16) | (head[3] << 8) | head[4];
                if (len < 0 || len > 4 * 1024 * 1024) break;
                byte[] payload = len == 0 ? new byte[0] : ReadExact(stream, len);
                if (payload == null) break;
                if (head[0] == TypeJson)
                {
                    HandleInput(Encoding.UTF8.GetString(payload));
                }
            }
        }
        catch { }
        finally
        {
            Disconnect(generation);
        }
    }

    private void HandleInput(string text)
    {
        try
        {
            using (var doc = JsonDocument.Parse(text))
            {
                var root = doc.RootElement;
                string t = root.TryGetProperty("t", out var tp) ? tp.GetString() : null;
                if (t == null) return;
                switch (t)
                {
                    case "frameAck": _flow.Ack(root.GetProperty("n").GetInt64()); _queueSignal.Set(); break;
                    case "diag": _server.ReportDiag("usb", text); break;
                    case "move": _input.MoveAbsolute(GetDouble(root, "x"), GetDouble(root, "y")); break;
                    case "down":
                        if (HasXY(root)) _input.ButtonAt(GetDouble(root, "x"), GetDouble(root, "y"), GetString(root, "button", "left"), true);
                        else _input.Button(GetString(root, "button", "left"), true);
                        break;
                    case "up":
                        if (HasXY(root)) _input.ButtonAt(GetDouble(root, "x"), GetDouble(root, "y"), GetString(root, "button", "left"), false);
                        else _input.Button(GetString(root, "button", "left"), false);
                        break;
                    case "click":
                        if (HasXY(root)) _input.ClickAt(GetDouble(root, "x"), GetDouble(root, "y"), GetString(root, "button", "left"));
                        else _input.ClickCurrent(GetString(root, "button", "left"));
                        break;
                    case "rmove": _input.RelativeMove(GetDouble(root, "dx"), GetDouble(root, "dy")); break;
                    case "scroll": _input.Scroll(GetDouble(root, "dy")); break;
                    case "release": _input.ReleaseAll(); break;
                    case "get_displays": EnqueueJson(_server.CatalogJson()); break;
                    case "confirm_display": EnqueueJson(_server.ConfirmDisplay(root)); break;
                    case "settings": EnqueueJson(_server.ApplyClientSettings(root)); break;
                }
            }
        }
        catch { }
    }

    private void OnFrame(FramePacket packet)
    {
        if (!_connected) return;
        if (packet.Length > 4194304) { Interlocked.Increment(ref _oversize); return; }
        byte[] copy = ArrayPool<byte>.Shared.Rent(packet.Length);
        Buffer.BlockCopy(packet.Jpeg, 0, copy, 0, packet.Length);
        lock (_outbox)
        {
            if (!_connected)
            {
                ArrayPool<byte>.Shared.Return(copy);
                return;
            }
            for (int i = _queue.Count; i > 0; i--)
            {
                var m = _queue.Dequeue();
                if (m.Type != TypeJpeg) _queue.Enqueue(m);
                else
                {
                    Interlocked.Increment(ref _droppedFrames);
                    if (m.Pooled) ArrayPool<byte>.Shared.Return(m.Data);
                }
            }
            _queue.Enqueue(new OutMessage { Type = TypeJpeg, Data = copy, Length = packet.Length, Pooled = true });
            // This queue already holds at most one JPEG. Control messages have
            // their own bound in EnqueueJson. Never evict an ACK to add a frame.
            _queueSignal.Set();
        }
    }

    private void EnqueueJson(string json)
    {
        lock (_outbox)
        {
            var bytes = Encoding.UTF8.GetBytes(json ?? "");
            _queue.Enqueue(new OutMessage { Type = TypeJson, Data = bytes, Length = bytes.Length });
            while (_queue.Count > 16)
            {
                var drop = _queue.Dequeue();
                if (drop.Pooled) ArrayPool<byte>.Shared.Return(drop.Data);
            }
            _queueSignal.Set();
        }
    }

    private void SenderLoop()
    {
        while (_running)
        {
            _queueSignal.WaitOne(500);
            while (_connected)
            {
                OutMessage msg = null;
                var window = _flow;
                lock (_outbox)
                {
                    if (_queue.Count > 0 && (_queue.Peek().Type != TypeJpeg || !window.Full))
                        msg = _queue.Dequeue();
                }
                if (msg?.Type == TypeJpeg && window.Negotiated) window.Sent();
                if (msg == null) break;
                bool ok = WriteMessage(msg.Type, msg.Data, msg.Length);
                if (msg.Pooled) ArrayPool<byte>.Shared.Return(msg.Data);
                if (!ok)
                {
                    // 写入超时/对端关闭：主动断开，让 ConnectLoop 重新建立连接。
                    Disconnect();
                    break;
                }
            }
        }
    }

    private bool WriteMessage(byte type, byte[] data, int length)
    {
        NetworkStream stream;
        lock (_writeGate)
        {
            stream = _stream;
            if (stream == null || !_connected) return false;
            byte[] frame = null;
            try
            {
                int len = length;
                // 帧头+负载合并成一次 write：之前分两次写会让 5 字节帧头单独成包，
                // 在 usbmuxd/NoDelay 下增加一次调度和延迟。
                frame = ArrayPool<byte>.Shared.Rent(5 + len);
                frame[0] = type;
                frame[1] = (byte)(len >> 24);
                frame[2] = (byte)(len >> 16);
                frame[3] = (byte)(len >> 8);
                frame[4] = (byte)len;
                if (len > 0) Buffer.BlockCopy(data, 0, frame, 5, len);
                long sw = Stopwatch.GetTimestamp();
                stream.Write(frame, 0, 5 + len);
                stream.Flush();
                double writeMs = (Stopwatch.GetTimestamp() - sw) * 1000.0 / Stopwatch.Frequency;
                lock (_statsGate)
                {
                    if (writeMs > _maxWriteMs) _maxWriteMs = writeMs;
                    if (type == TypeJpeg)
                    {
                        ++_writtenFrames;
                        long finish = Stopwatch.GetTimestamp();
                        if (_lastWritten != 0 && _intervalCount < _sendIntervals.Length)
                            _sendIntervals[_intervalCount++] = Stopwatch.GetElapsedTime(_lastWritten, finish).TotalMilliseconds;
                        _lastWritten = finish;
                    }
                }
                Interlocked.Add(ref _bytesSent, len);
                _server.AddBytes(len);
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                if (frame != null) ArrayPool<byte>.Shared.Return(frame);
            }
        }
    }

    private static byte[] ReadExact(NetworkStream stream, int count)
    {
        if (stream == null) return null;
        byte[] buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n;
            try { n = stream.Read(buf, read, count - read); }
            catch { return null; }
            if (n <= 0) return null;
            read += n;
        }
        return buf;
    }

    private void Disconnect(int generation = -1)
    {
        if (generation >= 0 && generation != _generation) return;
        Interlocked.Increment(ref _generation);
        bool was = _connected;
        _connected = false;
        try
        {
            lock (_outbox)
            {
                foreach (var m in _queue) if (m.Pooled) ArrayPool<byte>.Shared.Return(m.Data);
                _queue.Clear();
            }
        }
        catch { }
        try { _client?.Close(); } catch { }
        _client = null;
        _stream = null;
        if (was)
        {
            _capture.RemoveClient();
            _input.ReleaseAll();
            SetStatus("USB 已断开，等待重新插线");
            var h = ConnectedChanged; if (h != null) h(false);
        }
    }

    private void SetStatus(string status)
    {
        _status = status;
        var h = StatusChanged; if (h != null) h(status);
    }

    private static Process StartIproxy()
    {
        string iproxy = FindIproxy();
        if (iproxy == null) return null;
        try
        {
            return Process.Start(new ProcessStartInfo
            {
                FileName = iproxy,
                Arguments = LocalPort + " " + DevicePort,
                WorkingDirectory = Path.GetDirectoryName(iproxy),
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            });
        }
        catch
        {
            return null;
        }
    }

    private static string FindIproxy()
    {
        string baseDir = AppContext.BaseDirectory;
        foreach (var p in new[]
        {
            Path.Combine(baseDir, "usb", "iproxy.exe"),
            Path.Combine(baseDir, "tools", "usb", "iproxy.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "..", "tools", "usb", "iproxy.exe"))
        })
        {
            try { if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    private static bool HasXY(JsonElement e)
    {
        return e.TryGetProperty("x", out var x) && x.ValueKind == JsonValueKind.Number
            && e.TryGetProperty("y", out var y) && y.ValueKind == JsonValueKind.Number;
    }

    private static double GetDouble(JsonElement e, string name)
    {
        if (e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number) return p.GetDouble();
        return 0;
    }

    private static string GetString(JsonElement e, string name, string fallback)
    {
        if (e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String) return p.GetString();
        return fallback;
    }

    public void Dispose()
    {
        Stop();
        _capture.FrameReady -= OnFrame;
        _queueSignal.Dispose();
    }
}
