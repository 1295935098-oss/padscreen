using System.Buffers;
using System.Diagnostics;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace PadScreen;

/// <summary>
/// USB 数据线直连：Windows 启动 iproxy（libimobiledevice），把本机 18765 转发到
/// iPad 应用的 8765 TCP 端口。iPad 端是 TCP 服务端，Windows 主动连接后发送
/// 带长度前缀的 JSON、JPEG 或协商后的 H.264 和指针消息；iPad 通过同一连接回传输入 JSON。
/// 这样不依赖“USB 网络共享”，也不需要同一 Wi-Fi。
/// </summary>
public sealed class UsbTransport : IDisposable
{
    private const int LocalPort = 18765;
    private const int DevicePort = 8765;
    private const byte TypeJson = 1;
    private const byte TypeJpeg = 2;
    private const byte TypeAvc = 3;
    private const byte TypePointer = 4;
    private const byte TypePatch = 5;
    private volatile UsbVideoPeer _video;
    internal UsbVideoPeer Video => _video;
    private OutMessage _nextFrame;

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
    private volatile int _runId;
    private System.Threading.Timer _statsTimer;
    private readonly Queue<OutMessage> _queue = new Queue<OutMessage>();
    private readonly AutoResetEvent _queueSignal = new AutoResetEvent(false);
    private string _status = "USB 未连接";
    private long _bytesSent;
    private long _bytesSentLast;
    private long _statsLastTicks;
    private long _writtenFrames, _writtenPatches;
    private long _oversize;
    private readonly object _statsGate = new();
    private readonly double[] _sendIntervals = new double[256];
    private long _lastWritten;
    private int _intervalCount;
    private double _sentFps;
    public double SentFps => Volatile.Read(ref _sentFps);
    public double? DisplayFps => _connected && _capture.VideoActive
        ? _flow.CurrentDisplayRate(Environment.TickCount64) : null;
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
        public long SourceTick;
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
            }

            int run = ++_runId;
            _running = true;
            _connectThread = new Thread(() => ConnectLoop(run)) { IsBackground = true, Name = "PadScreen USB connect" };
            _connectThread.Start();
            _senderThread = new Thread(() => SenderLoop(run)) { IsBackground = true, Name = "PadScreen USB send" };
            _senderThread.Start();
            _statsLastTicks = Environment.TickCount64;
            _statsTimer = new System.Threading.Timer(delegate
            {
                if (run != _runId || !_connected) return;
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
                    cadence = Cadence(_sendIntervals, _intervalCount) + " sentPatches=" + _writtenPatches;
                    _writtenPatches = 0;
                    _intervalCount = 0;
                }
                if (!_capture.VideoActive) _flow.ResetDisplay();
                string ackTiming = _flow.TakeTiming();
                try
                {
                    File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "usbdiag.log"),
                        DateTime.Now.ToString("HH:mm:ss.fff") + " mbps=" + mbps.ToString("0.0")
                        + " maxWrite=" + maxWrite.ToString("0.0") + "ms dropped=" + Interlocked.Read(ref _droppedFrames)
                        + " size=" + _capture.CurrentWidth + "x" + _capture.CurrentHeight
                        + " fps=" + _capture.CurrentFps.ToString("0.0")
                    + " codec=" + _capture.EncoderName + " encodeMs=" + _capture.CurrentEncodeMs.ToString("0.0")
                    + (_capture.VideoError == "" ? "" : " videoFallback=" + _capture.VideoError)
                        + " sentFps=" + txFps.ToString("0.0") + " " + _capture.Timing
                        + " " + cadence + " " + ackTiming + " oversize=" + Interlocked.Read(ref _oversize)
                    + " ack=" + _flow.Active + " queue=" + (_nextFrame == null ? 0 : 1) + "\r\n");
                }
                catch { }
                string text = "{\"t\":\"stats\",\"fps\":" + txFps.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"mbps\":" + mbps.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"clients\":1,\"quality\":" + _capture.Quality
                    + ",\"ms\":" + _capture.CurrentEncodeMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                    + ",\"w\":" + _capture.CurrentWidth + ",\"h\":" + _capture.CurrentHeight
                + ",\"capture\":\"" + _capture.Backend + "\",\"avc\":" + (_capture.VideoActive ? "true" : "false") + "}";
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
            ++_runId;
            if (_statsTimer != null) { _statsTimer.Dispose(); _statsTimer = null; }
            Disconnect();
            try { _queueSignal.Set(); } catch { }
            CloseProxy();
            try { _connectThread?.Join(1200); } catch { }
            try { _senderThread?.Join(1200); } catch { }
            try { _readerThread?.Join(800); } catch { }
            SetStatus("USB 已停止");
        }
    }

    // Called only under _lifecycle. Never stop another application's iproxy.
    private bool CloseProxy()
    {
        if (_iproxy == null) return true;
        try
        {
            if (!_iproxy.HasExited)
            {
                _iproxy.Kill();
                if (!_iproxy.WaitForExit(600)) return false;
            }
            _iproxy.Dispose();
            _iproxy = null;
            return true;
        }
        catch { return false; }
    }

    private void ConnectLoop(int run)
    {
        int attempts = 0, backoff = 4000;
        long nextRenewal = Environment.TickCount64 + backoff;
        while (_running && run == _runId)
        {
            if (_connected)
            {
                Thread.Sleep(300);
                continue;
            }
            // During pairing a proxy can keep accepting localhost sockets
            // without ever forwarding usb_ready. Reopen it after repeated
            // failed handshakes, backing off while no tablet is attached.
            bool replaced = false;
            if (!Monitor.TryEnter(_lifecycle))
            {
                Thread.Sleep(50);
                continue;
            }
            try
            {
                if (!_running || run != _runId) return;
                if (_connected) continue;
                bool stale = attempts >= 3 && Environment.TickCount64 >= nextRenewal;
                if (_iproxy == null || _iproxy.HasExited || stale)
                {
                    if (CloseProxy()) _iproxy = StartIproxy();
                    replaced = true;
                    attempts = 0;
                    backoff = Math.Min(backoff * 2, 60000);
                    nextRenewal = Environment.TickCount64 + backoff;
                }
            }
            finally { Monitor.Exit(_lifecycle); }
            if (replaced)
            {
                if (_iproxy == null && _running && run == _runId)
                    SetStatus("USB 代理未运行：请确认已安装 Apple Mobile Device Service（iTunes/Apple Devices）");
                int wait = _iproxy == null ? backoff : 500;
                for (int ms = 0; ms < wait && _running && run == _runId; ms += 100) Thread.Sleep(100);
                continue;
            }
            ++attempts;
            TcpClient client = new TcpClient();
            int generation = -1;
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
                var stream = client.GetStream();
                stream.WriteTimeout = 2500;
                lock (_outbox)
                {
                    if (!_running || run != _runId) { client.Close(); return; }
                    generation = ++_generation;
                    _client = client;
                    _stream = stream;
                }
                if (!WaitForUsbReady())
                {
                    Disconnect(generation);
                    Thread.Sleep(800);
                    continue;
                }
                attempts = 0;
                backoff = 4000;
                nextRenewal = Environment.TickCount64 + backoff;
                string hello = _server.BuildHelloJson("ios", "usb");
                lock (_statsGate)
                {
                    _writtenPatches = _writtenFrames = _lastWritten = 0;
                    _intervalCount = 0;
                    _maxWriteMs = 0;
                    _bytesSentLast = Interlocked.Read(ref _bytesSent);
                    _statsLastTicks = Environment.TickCount64;
                    Volatile.Write(ref _sentFps, 0);
                }
                lock (_outbox)
                {
                    if (!_running || run != _runId || generation != _generation) { client.Close(); return; }
                    EnqueueJson(hello);
                    _capture.AddClient();
                    _capture.VideoPeer = _video;
                    _connected = true;
                    _queueSignal.Set();
                }
                SetStatus("USB 已连接");
                var h = ConnectedChanged; if (h != null) h(true);
                _readerThread = new Thread(() => ReadLoop(stream, generation)) { IsBackground = true, Name = "PadScreen USB read" };
                _readerThread.Start();
            }
            catch
            {
                if (generation >= 0) Disconnect(generation);
                try { client.Close(); } catch { }
                Thread.Sleep(1000);
            }
        }
    }

    private bool WaitForUsbReady()
    {
        var stream = _stream;
        try
        {
            if (stream == null) return false;
            stream.ReadTimeout = 2500;
            byte[] head = ReadExact(stream, 5);
            if (head == null) return false;
            int len = (head[1] << 24) | (head[2] << 16) | (head[3] << 8) | head[4];
            if (head[0] != TypeJson || len <= 0 || len > 64 * 1024) return false;
            byte[] payload = ReadExact(stream, len);
            if (payload == null) return false;
            string text = Encoding.UTF8.GetString(payload);
            using var ready = JsonDocument.Parse(text);
            var obj = ready.RootElement;
            if (!obj.TryGetProperty("t", out var kind) || kind.GetString() != "usb_ready") return false;
            bool ack = obj.TryGetProperty("frameAck", out var flag) && flag.ValueKind == JsonValueKind.True;
            bool avc = ack && obj.TryGetProperty("avc", out var version) && version.ValueKind == JsonValueKind.Number
                && version.TryGetInt32(out int n) && n == 1;
            bool patches = avc && obj.TryGetProperty("patch", out var region) && region.ValueKind == JsonValueKind.Number
                && region.TryGetInt32(out int patchVersion) && patchVersion == 1;
            int panelHz = obj.TryGetProperty("panelHz", out var panel) && panel.ValueKind == JsonValueKind.Number &&
                panel.TryGetInt32(out int hz) ? hz : 0;
            lock (_outbox)
            {
                if (_stream != stream) return false;
                _flow = new FrameWindow(ack, avc);
                _video = avc ? new UsbVideoPeer(PostAvc, VideoSpace, patches, panelHz, _flow) : null;
                return true;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            try { if (stream != null) stream.ReadTimeout = System.Threading.Timeout.Infinite; } catch (ObjectDisposedException) { }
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
                if (_connected && generation == _generation) HandleInput(Encoding.UTF8.GetString(payload));
                }
            }
        }
        catch { }
        finally
        {
            Disconnect(generation);
        }
    }

    internal static string Cadence(double[] intervals, int count)
    {
        if (count == 0) return "sendSamples=0";
        Array.Sort(intervals, 0, count);
        int late = 0;
        while (late < count && intervals[count - 1 - late] > 25) ++late;
        return FormattableString.Invariant($"sendSamples={count} sendP95={intervals[(count * 95 - 1) / 100]:F2} sendMax={intervals[count - 1]:F2} sendOver25={late}");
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
                    case "presented":
                        _flow.Presented(root.GetProperty("n").GetInt64(), root.GetProperty("us").GetInt32() / 1000.0);
                        break;
                    case "avcSync": _video?.RequestKey(); break;
                    case "avcOff": _video?.Disable(); break;
                    case "diag":
                        if (_capture.VideoActive && root.TryGetProperty("displayFPS", out var rate) &&
                            rate.ValueKind == JsonValueKind.Number && rate.TryGetDouble(out var fps))
                        {
                            static double Reading(JsonElement obj, string name) =>
                                obj.TryGetProperty(name, out var field) && field.ValueKind == JsonValueKind.Number &&
                                field.TryGetDouble(out var value) ? value : -1;
                            string mode = root.TryGetProperty("driver", out var driver) && driver.ValueKind == JsonValueKind.String
                                ? driver.GetString() : null;
                            _flow.DisplayRate(fps, ticks: Reading(root, "linkFPS"),
                                skipped: (int)Reading(root, "renderSkipped"), waitMs: Reading(root, "renderWait"), mode: mode,
                                toCommit: Reading(root, "decodeCommit"), toPresent: Reading(root, "commitDisplay"),
                                late: (int)Reading(root, "displayOver25"));
                        }
                        _server.ReportDiag("usb", text);
                        break;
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

    private bool VideoSpace(UsbVideoPeer peer)
    {
        lock (_outbox) return _connected && peer == _video && _nextFrame == null;
    }

    private bool PostAvc(UsbVideoPeer peer, byte[] data, int length, bool patch, long sourceTick)
    {
        lock (_outbox)
        {
            if (!_connected || peer != _video || !peer.Enabled || _nextFrame != null ||
                length <= 0 || length > 4194304 || length > data.Length) return false;
            if (patch && (!peer.Patches || length <= 8 || length > DeltaRegion.MaxBytes)) return false;
            _nextFrame = PackFrame(patch ? TypePatch : TypeAvc, data, length);
            _nextFrame.SourceTick = sourceTick;
            _queueSignal.Set();
            return true;
        }
    }

    // The encoder reuses its buffer. Copy once, reserving space for the
    // length header, so the sender can write it without another allocation.
    private static OutMessage PackFrame(byte type, byte[] data, int length)
    {
        var copy = ArrayPool<byte>.Shared.Rent(5 + length);
        Buffer.BlockCopy(data, 0, copy, 5, length);
        return new OutMessage { Type = type, Data = copy, Length = length, Pooled = true };
    }

    private void OnFrame(FramePacket packet)
    {
        if (!_connected || _capture.VideoActive) return;
        if (packet.Length > 4194304) { Interlocked.Increment(ref _oversize); return; }
        lock (_outbox)
        {
            if (!_connected || _capture.VideoActive) return;
            if (_nextFrame != null)
            {
                if (_nextFrame.Type != TypeJpeg) _video?.RequestKey();
                Interlocked.Increment(ref _droppedFrames);
                ArrayPool<byte>.Shared.Return(_nextFrame.Data);
            }
            _nextFrame = PackFrame(TypeJpeg, packet.Jpeg, packet.Length);
            _nextFrame.SourceTick = packet.SourceTick;
            _queueSignal.Set();
        }
    }

    private void EnqueueJson(string json)
    {
        lock (_outbox)
        {
            var bytes = Encoding.UTF8.GetBytes(json ?? "");
            _queue.Enqueue(new OutMessage { Type = TypeJson, Data = bytes, Length = bytes.Length });
            while (_queue.Count > 16) _queue.Dequeue();
            _queueSignal.Set();
        }
    }

    private void SenderLoop(int run)
    {
        UsbPointer? previous = null;
        UsbVideoPeer previousPeer = null;
        long nextRefresh = 0;
        while (_running && run == _runId)
        {
            _queueSignal.WaitOne(_connected && _capture.VideoActive ? 5 : 250);
            while (_connected && run == _runId)
            {
                OutMessage msg = null;
                var currentPeer = _video;
                bool cursor = currentPeer?.Enabled == true && _capture.VideoActive;
                if (!cursor || previousPeer != currentPeer) previous = null;
                previousPeer = currentPeer;
                UsbPointer point = default;
                if (cursor)
                {
                    try { point = UsbPointer.Read(_capture); }
                    catch { cursor = false; }
                }
                int generation;
                FrameWindow window;
                lock (_outbox)
                {
                    if (run != _runId || !_connected) break;
                    generation = _generation;
                    window = _flow;
                    if (_queue.Count > 0) msg = _queue.Dequeue();
                    else if (cursor && currentPeer == _video && (point != previous || Environment.TickCount64 >= nextRefresh))
                    {
                        previous = point;
                        nextRefresh = Environment.TickCount64 + 500;
                        msg = new OutMessage { Type = TypePointer, Data = point.Pack(), Length = 7 };
                    }
                    else if (_nextFrame != null && !window.Full)
                    {
                        msg = _nextFrame;
                        _nextFrame = null;
                    }
                }
                if (msg == null)
                {
                    if (window.TimedOut) Disconnect(generation);
                    break;
                }
                if (msg.Pooled && window.Negotiated) window.Sent(msg.SourceTick);
                bool ok = WriteMessage(msg, generation);
                if (msg.Pooled) ArrayPool<byte>.Shared.Return(msg.Data);
                if (!ok) { Disconnect(generation); break; }
            }
        }
    }

    private bool WriteMessage(OutMessage msg, int generation)
    {
        lock (_writeGate)
        {
            var stream = _stream;
            if (stream == null || !_connected || generation != _generation) return false;
            int len = msg.Length;
            byte[] frame = msg.Pooled ? msg.Data : ArrayPool<byte>.Shared.Rent(5 + len);
            try
            {
                frame[0] = msg.Type;
                System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(1, 4), len);
                if (!msg.Pooled) Buffer.BlockCopy(msg.Data, 0, frame, 5, len);
                long sw = Stopwatch.GetTimestamp();
                stream.Write(frame, 0, 5 + len);
                double writeMs = Stopwatch.GetElapsedTime(sw).TotalMilliseconds;
                lock (_statsGate)
                {
                    if (writeMs > _maxWriteMs) _maxWriteMs = writeMs;
                    if (msg.Pooled)
                    {
                        ++_writtenFrames;
                        if (msg.Type == TypePatch) ++_writtenPatches;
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
            catch { return false; }
            finally
            {
                if (!msg.Pooled) ArrayPool<byte>.Shared.Return(frame);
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
        TcpClient closed;
        bool was;
        lock (_outbox)
        {
            if (generation >= 0 && generation != _generation) return;
            ++_generation;
            was = _connected;
            _connected = false;
            _video?.Disable();
            if (_capture.VideoPeer == _video) _capture.VideoPeer = null;
            _video = null;
            if (_nextFrame != null) ArrayPool<byte>.Shared.Return(_nextFrame.Data);
            _nextFrame = null;
            _queue.Clear();
            closed = _client;
            _client = null;
            _stream = null;
            if (was) _capture.RemoveClient();
        }
        try { closed?.Close(); } catch { }
        if (was)
        {
            _input?.ReleaseAll();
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
