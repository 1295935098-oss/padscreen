using System.Buffers;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace PadScreen;

public sealed class ServerStats
{
    public double Fps { get; set; }
    public double Mbps { get; set; }
    public int Clients { get; set; }
    public int Quality { get; set; }
    public int Width { get; set; }
    public int Height { get; set; }
    public double EncodeMs { get; set; }
}

public sealed class WebServer : IDisposable
{
    private TcpListener _listener;
    private Thread _acceptThread;
    private volatile bool _running;
    private readonly object _clientsGate = new object();
    private readonly List<ClientSession> _clients = new List<ClientSession>();
    private sealed class PinFailState
    {
        public int Count;
        public DateTime LockedUntil;
    }

    private readonly object _pinGate = new object();
    private readonly Dictionary<string, PinFailState> _pinFails = new Dictionary<string, PinFailState>(StringComparer.OrdinalIgnoreCase);
    private int _globalPinFails;
    private DateTime _globalPinLockedUntil;
    private System.Threading.Timer _statsTimer;
    private long _totalBytes;
    private long _lastBytes;
    private DateTime _lastStatsAt = DateTime.UtcNow;
    private readonly CaptureEngine _capture;
    private readonly InputController _input;

    public int Port { get; private set; }
    public string Pin { get; set; }
    public int LinkMode { get; set; }
    public Func<bool> UsbConnectedProvider { get; set; }
    public bool UsbConnected => UsbConnectedProvider != null && UsbConnectedProvider();
    public bool IsRunning => _running;
    public int ClientCount { get { lock (_clientsGate) return _clients.Count; } }
    public InputController Input => _input;
    public MonitorInfo CurrentMonitor => _capture.Monitor;
    public int CurrentFps => Math.Max(5, Math.Min(120, _capture.TargetFps));
    public int CurrentMaxWidth => Math.Max(640, Math.Min(2560, _capture.MaxWidth));
    public int CurrentQuality => Math.Max(35, Math.Min(90, _capture.Quality));

    internal string BuildHelloJson(string clientKind, string transport)
    {
        if (UsbConnected) transport = "usb";
        int w = ExpectedStreamWidth;
        int h = ExpectedStreamHeight;
        var mon = CurrentMonitor;
        string name = JsonEscape(Environment.MachineName);
        return "{\"t\":\"hello\",\"proto\":1,\"codec\":\"jpeg\","
            + "\"w\":" + w + ",\"h\":" + h
            + ",\"sw\":" + (mon != null ? mon.Bounds.Width : w)
            + ",\"sh\":" + (mon != null ? mon.Bounds.Height : h)
            + ",\"fps\":" + CurrentFps
            + ",\"name\":\"" + name + "\""
            + ",\"platform\":\"windows\",\"transport\":\"" + JsonEscape(transport) + "\""
            + ",\"clientKind\":\"" + JsonEscape(clientKind) + "\""
            + ",\"features\":{\"touch\":true,\"scroll\":true,\"keyboard\":false,\"audio\":false}"
            + ",\"settings\":{\"fps\":" + CurrentFps
            + ",\"maxw\":" + CurrentMaxWidth
            + ",\"quality\":" + CurrentQuality
            + ",\"mode\":\"" + (mon != null && !mon.IsPrimary ? "extend" : "mirror") + "\"}"
            + ",\"monitors\":" + MonitorsJson()
            + ",\"monitor\":\"" + JsonEscape(mon != null ? mon.DeviceName : "") + "\""
            + ",\"capture\":\"" + JsonEscape(_capture.Backend) + "\"}";
    }

    public string MonitorsJson()
    {
        var list = MonitorService.GetMonitors();
        var sb = new StringBuilder("[");
        for (int i = 0; i < list.Count; i++)
        {
            if (i > 0) sb.Append(',');
            var m = list[i];
            sb.Append("{\"name\":\"").Append(JsonEscape(m.DeviceName))
              .Append("\",\"label\":\"").Append(JsonEscape(m.Label))
              .Append("\",\"w\":").Append(m.Bounds.Width)
              .Append(",\"h\":").Append(m.Bounds.Height)
              .Append(",\"primary\":").Append(m.IsPrimary ? "true" : "false")
              .Append(",\"virtual\":").Append(m.IsVirtual ? "true" : "false").Append('}');
        }
        return sb.Append(']').ToString();
    }

    public int CurrentStreamWidth
    {
        get
        {
            if (_capture.CurrentWidth > 0) return _capture.CurrentWidth;
            var m = _capture.Monitor;
            if (m == null) return 1280;
            return Math.Min(_capture.MaxWidth, m.Bounds.Width);
        }
    }

    public int ExpectedStreamWidth
    {
        get
        {
            var m = _capture.Monitor;
            if (m == null) return 1280;
            return Math.Min(_capture.MaxWidth, m.Bounds.Width);
        }
    }

    public int ExpectedStreamHeight
    {
        get
        {
            var m = _capture.Monitor;
            if (m == null) return 720;
            int w = ExpectedStreamWidth;
            return (int)Math.Round(w * (double)m.Bounds.Height / Math.Max(1, m.Bounds.Width));
        }
    }

    public int CurrentStreamHeight
    {
        get
        {
            if (_capture.CurrentHeight > 0) return _capture.CurrentHeight;
            var m = _capture.Monitor;
            if (m == null) return 720;
            int w = CurrentStreamWidth;
            return (int)Math.Round(w * (double)m.Bounds.Height / Math.Max(1, m.Bounds.Width));
        }
    }

    public event Action ClientsChanged;
    public event Action<ServerStats> StatsUpdated;
    public event Action<string> Log;
    public event Action<int, int, int, string, bool> SettingsChanged;

    public WebServer(CaptureEngine capture, InputController input)
    {
        _capture = capture;
        _input = input;
        _capture.FrameReady += OnFrame;
    }

    public void Start(int port, string pin)
    {
        if (_running) return;
        Port = port;
        Pin = pin;
        _listener = new TcpListener(IPAddress.Any, port);
        _listener.Start(24);
        _running = true;
        _acceptThread = new Thread(AcceptLoop);
        _acceptThread.IsBackground = true;
        _acceptThread.Name = "PadScreen http";
        _acceptThread.Start();
        _statsTimer = new System.Threading.Timer(StatsTick, null, 1000, 1000);
        EmitLog("服务已启动，端口 " + port);
    }

    public void Stop()
    {
        _running = false;
        try { _listener?.Stop(); } catch { }
        if (_statsTimer != null) { _statsTimer.Dispose(); _statsTimer = null; }
        List<ClientSession> copy;
        lock (_clientsGate) copy = new List<ClientSession>(_clients);
        foreach (var c in copy) c.Close();
        lock (_clientsGate) _clients.Clear();
        _input.ReleaseAll();
        EmitLog("服务已停止");
    }

    private void AcceptLoop()
    {
        while (_running)
        {
            TcpClient client = null;
            try
            {
                client = _listener.AcceptTcpClient();
                client.NoDelay = true;
                client.ReceiveTimeout = 10000;
                client.SendTimeout = 10000;
                var session = new ClientSession(this, client);
                ThreadPool.QueueUserWorkItem(delegate { session.Run(); });
            }
            catch (ObjectDisposedException) { break; }
            catch (SocketException) { if (!_running) break; }
            catch (Exception ex) { EmitLog("接受连接失败：" + ex.Message); }
        }
    }

    internal bool CheckPin(string pin, string remoteIp)
    {
        if (pin == null) pin = "";
        string expected = Pin ?? "";
        bool ok = pin.Length == expected.Length;
        int diff = 0;
        for (int i = 0; i < expected.Length; i++)
        {
            char a = i < pin.Length ? pin[i] : '\0';
            diff |= a ^ expected[i];
        }
        ok &= diff == 0;

        bool locked = false;
        lock (_pinGate)
        {
            DateTime now = DateTime.UtcNow;
            if (now < _globalPinLockedUntil)
            {
                locked = true;
            }
            else if (!ok && remoteIp != null)
            {
                PinFailState state;
                if (!_pinFails.TryGetValue(remoteIp, out state))
                {
                    state = new PinFailState();
                    _pinFails[remoteIp] = state;
                }
                if (now < state.LockedUntil)
                {
                    locked = true;
                }
                else
                {
                    state.Count++;
                    _globalPinFails++;
                    if (state.Count >= 5)
                    {
                        state.Count = 0;
                        state.LockedUntil = now.AddSeconds(60);
                    }
                    if (_globalPinFails >= 30)
                    {
                        _globalPinFails = 0;
                        _globalPinLockedUntil = now.AddSeconds(30);
                        _pinFails.Clear();
                    }
                }
            }
            else if (ok && remoteIp != null)
            {
                _pinFails.Remove(remoteIp);
                if (_globalPinFails > 0) _globalPinFails--;
            }
        }

        if (locked) { Thread.Sleep(400); return false; }
        if (!ok) Thread.Sleep(600);
        return ok;
    }

    internal void SessionOpened(ClientSession session)
    {
        if (!_running || session.IsClosed) return;
        lock (_clientsGate)
        {
            if (_clients.Contains(session)) return;
            _clients.Add(session);
        }
        _capture.AddClient();
        EmitLog("设备已连接（" + session.ClientKind + "）：" + session.RemoteName);
        var handler = ClientsChanged;
        if (handler != null) handler();
    }

    internal void SessionClosed(ClientSession session)
    {
        bool removed;
        lock (_clientsGate) removed = _clients.Remove(session);
        if (removed)
        {
            _capture.RemoveClient();
            EmitLog("连接断开：" + session.RemoteName);
        }
        if (ClientCount == 0) _input.ReleaseAll();
        var handler = ClientsChanged;
        if (handler != null) handler();
    }

    private void OnFrame(FramePacket packet)
    {
        if (!_running) return;
        ClientSession[] snapshot;
        lock (_clientsGate) snapshot = _clients.ToArray();
        foreach (var c in snapshot) c.EnqueueFrame(packet.Jpeg, packet.Length);
    }

    internal void AddBytes(long bytes)
    {
        Interlocked.Add(ref _totalBytes, bytes);
    }

    private readonly object _diagGate = new object();
    private string _diagJson = "{}";

    /// <summary>接收 iPad 端每 2 秒上报的接收/解码/主线程延迟，并写入 diag.log 供定位。</summary>
    internal void ReportDiag(string source, string json)
    {
        string line = DateTime.Now.ToString("HH:mm:ss.fff") + " [" + source + "] " + json;
        lock (_diagGate) _diagJson = line;
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "diag.log"), line + "\r\n");
        }
        catch { }
    }

    internal string BuildDiagJson()
    {
        lock (_diagGate) return _diagJson;
    }

    internal string BuildSettingsJson()
    {
        var target = _capture.Monitor;
        return "{\"t\":\"settings\",\"fps\":" + CurrentFps
            + ",\"maxw\":" + CurrentMaxWidth
            + ",\"quality\":" + CurrentQuality
            + ",\"mode\":\"" + (target != null && !target.IsPrimary ? "extend" : "mirror") + "\""
            + ",\"display\":\"" + JsonEscape(target != null ? target.DeviceName : "") + "\"}";
    }

    /// <summary>Windows 本地改设置后广播给所有已连接客户端（含 USB 由 MainForm 另发）。</summary>
    public void PublishSettings()
    {
        string text = BuildSettingsJson();
        ClientSession[] snapshot;
        lock (_clientsGate) snapshot = _clients.ToArray();
        foreach (var c in snapshot) c.EnqueueText(text);
    }

    internal string ApplyClientSettings(JsonElement root)
    {
        try
        {
            var monitors = MonitorService.GetMonitors();
            string display = GetJsonString(root, "display");
            string mode = GetJsonString(root, "mode");
            int fps = GetJsonInt(root, "fps", _capture.TargetFps);
            int maxw = GetJsonInt(root, "maxw", _capture.MaxWidth);
            int quality = GetJsonInt(root, "quality", _capture.Quality);

            MonitorInfo target = _capture.Monitor;
            if (!string.IsNullOrEmpty(display))
            {
                target = MonitorService.Find(monitors, display);
            }
            else if (mode == "mirror")
            {
                target = monitors.FirstOrDefault(m => m.IsPrimary) ?? monitors.FirstOrDefault() ?? target;
            }
            else if (mode == "extend")
            {
                target = monitors.FirstOrDefault(m => m.IsVirtual);
                if (target == null) return "{\"t\":\"settings_ack\",\"ok\":false,\"error\":\"未检测到虚拟显示器，请先在 Windows 端安装并添加虚拟屏\"}";
            }

            if (target != null)
            {
                _capture.SetMonitor(target);
                _input.Monitor = target;
            }
            _capture.TargetFps = Math.Max(5, Math.Min(120, fps));
            _capture.MaxWidth = Math.Max(640, Math.Min(2560, maxw));
            _capture.Quality = Math.Max(35, Math.Min(90, quality));

            string text = "{\"t\":\"settings\",\"fps\":" + _capture.TargetFps
                + ",\"maxw\":" + _capture.MaxWidth
                + ",\"quality\":" + _capture.Quality
                + ",\"mode\":\"" + (target != null && !target.IsPrimary ? "extend" : "mirror") + "\""
                + ",\"display\":\"" + JsonEscape(target != null ? target.DeviceName : "") + "\"}";
            ClientSession[] snapshot;
            lock (_clientsGate) snapshot = _clients.ToArray();
            foreach (var c in snapshot) c.EnqueueText(text);
            EmitLog("客户端已更新设置：" + _capture.TargetFps + " FPS · " + _capture.MaxWidth + "px · 画质 " + _capture.Quality);
            var changed = SettingsChanged;
            if (changed != null) changed(_capture.TargetFps, _capture.MaxWidth, _capture.Quality, target != null ? target.DeviceName : "", target != null && !target.IsPrimary);
            return "{\"t\":\"settings_ack\",\"ok\":true,\"fps\":" + _capture.TargetFps
                + ",\"maxw\":" + _capture.MaxWidth + ",\"quality\":" + _capture.Quality
                + ",\"mode\":\"" + (target != null && !target.IsPrimary ? "extend" : "mirror") + "\""
                + ",\"display\":\"" + JsonEscape(target != null ? target.DeviceName : "") + "\"}";
        }
        catch (Exception ex)
        {
            return "{\"t\":\"settings_ack\",\"ok\":false,\"error\":\"" + JsonEscape(ex.Message) + "\"}";
        }
    }

    private static string GetJsonString(JsonElement root, string name)
    {
        if (root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String) return p.GetString();
        return "";
    }

    private static int GetJsonInt(JsonElement root, string name, int fallback)
    {
        if (root.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var v)) return v;
        return fallback;
    }

    internal string BuildInfoJson()
    {
        string transport = UsbConnected ? "usb" : (LinkMode == 1 ? "wired" : "wireless");
        return "{\"app\":\"PadScreen\",\"version\":\"1.0.0\",\"protocol\":1,"
            + "\"server\":{\"platform\":\"windows\",\"port\":" + Port + "},"
            + "\"transport\":\"" + transport + "\","
            + "\"transports\":[\"websocket\",\"usb\"],\"codec\":\"jpeg\",\"auth\":\"pin\","
            + "\"clients\":[\"web\",\"ios\",\"android\",\"harmony\",\"desktop\"],"
            + "\"features\":{\"touch\":true,\"scroll\":true,\"keyboard\":false,\"audio\":false,\"clipboard\":false},"
            + "\"endpoints\":{\"web\":\"/\",\"health\":\"/health\",\"info\":\"/api/info\",\"websocket\":\"/ws\"}"
            + ",\"usb\":{\"ipadPort\":8765,\"hostPort\":18765,\"requires\":\"Apple Mobile Device Service\"}}";
    }

    internal static string SanitizeClientKind(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "unknown";
        var sb = new StringBuilder();
        foreach (char c in value.Trim().ToLowerInvariant())
        {
            if ((c >= 'a' && c <= 'z') || (c >= '0' && c <= '9') || c == '-' || c == '_') sb.Append(c);
            if (sb.Length >= 24) break;
        }
        return sb.Length == 0 ? "unknown" : sb.ToString();
    }

    private static string JsonEscape(string s)
    {
        return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
    }

    private void StatsTick(object state)
    {
        try
        {
            long now = Interlocked.Read(ref _totalBytes);
            var elapsed = DateTime.UtcNow - _lastStatsAt;
            if (elapsed.TotalSeconds <= 0.05) elapsed = TimeSpan.FromSeconds(1);
            double mbps = (now - _lastBytes) * 8.0 / 1e6 / elapsed.TotalSeconds;
            _lastBytes = now;
            _lastStatsAt = DateTime.UtcNow;

            int clients = ClientCount + (UsbConnected ? 1 : 0);
            var stats = new ServerStats
            {
                Fps = clients == 0 ? 0 : _capture.CurrentFps,
                Mbps = Math.Round(mbps, 2),
                Clients = clients,
                Quality = _capture.Quality,
                Width = _capture.CurrentWidth,
                Height = _capture.CurrentHeight,
                EncodeMs = Math.Round(_capture.CurrentEncodeMs, 1)
            };

            string text = "{\"t\":\"stats\",\"fps\":" + stats.Fps.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                + ",\"mbps\":" + stats.Mbps.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)
                + ",\"clients\":" + stats.Clients
                + ",\"quality\":" + stats.Quality
                + ",\"ms\":" + stats.EncodeMs.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)
                + ",\"w\":" + stats.Width + ",\"h\":" + stats.Height
                + ",\"capture\":\"" + JsonEscape(_capture.Backend) + "\"}";

            ClientSession[] snapshot;
            lock (_clientsGate) snapshot = _clients.ToArray();
            foreach (var c in snapshot) c.EnqueueText(text);

            var handler = StatsUpdated;
            if (handler != null) handler(stats);
        }
        catch { }
    }

    internal void EmitLog(string message)
    {
        var handler = Log;
        if (handler != null) handler(message);
    }

    public void Dispose()
    {
        Stop();
        _capture.FrameReady -= OnFrame;
    }
}

internal sealed class ClientSession
{
    private readonly WebServer _server;
    private readonly TcpClient _client;
    private readonly NetworkStream _stream;
    private readonly Queue<OutMessage> _outbox = new Queue<OutMessage>();
    private Thread _sender;
    private volatile bool _running;
    private bool _webSocket;
    private int _closed;
    private string _remote;
    private string _clientKind = "unknown";
    private readonly object _writeGate = new object();

    private sealed class OutMessage
    {
        public byte[] Data;
        public int Length;
        public bool Binary;
        public bool Pooled;
    }

    public string RemoteName
    {
        get
        {
            if (string.IsNullOrEmpty(_remote)) return "未知设备";
            return _remote;
        }
    }

    public string ClientKind
    {
        get { return _clientKind; }
    }

    public bool IsClosed
    {
        get { return _closed != 0; }
    }

    public ClientSession(WebServer server, TcpClient client)
    {
        _server = server;
        _client = client;
        _stream = client.GetStream();
        try { _remote = client.Client.RemoteEndPoint.ToString(); } catch { _remote = "?"; }
    }

    public void Run()
    {
        try
        {
            string header = ReadHeader();
            if (header == null) return;
            var lines = header.Split(new[] { "\r\n" }, StringSplitOptions.None);
            if (lines.Length == 0) return;
            var request = lines[0].Split(' ');
            if (request.Length < 2) return;
            string path = request[1];
            var headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 1; i < lines.Length; i++)
            {
                int colon = lines[i].IndexOf(':');
                if (colon > 0) headers[lines[i].Substring(0, colon).Trim()] = lines[i].Substring(colon + 1).Trim();
            }

            string target = path;
            string query = "";
            int q = path.IndexOf('?');
            if (q >= 0)
            {
                target = path.Substring(0, q);
                query = path.Substring(q + 1);
            }

            if (target == "/ws" || target == "/ws/")
            {
                if (!_server.CheckPin(GetQuery(query, "pin"), RemoteIp()))
                {
                    WriteHttp(401, "text/plain; charset=utf-8", "PIN incorrect");
                    return;
                }
                if (!headers.ContainsKey("Sec-WebSocket-Key")) { WriteHttp(400, "text/plain", "Bad WebSocket request"); return; }
                string clientKind = WebServer.SanitizeClientKind(GetQuery(query, "client"));
                UpgradeWebSocket(headers["Sec-WebSocket-Key"], clientKind);
                return;
            }

            if (target == "/" || target == "/index.html")
            {
                WriteHttp(200, "text/html; charset=utf-8", WebAssets.IndexHtml);
                return;
            }
            if (target == "/manifest.webmanifest")
            {
                WriteHttp(200, "application/manifest+json; charset=utf-8", WebAssets.Manifest);
                return;
            }
            if (target == "/health")
            {
                WriteHttp(200, "application/json; charset=utf-8",
                    "{\"ok\":true,\"app\":\"PadScreen\",\"version\":\"1.0.0\",\"protocol\":1}");
                return;
            }
            if (target == "/api/info")
            {
                WriteHttp(200, "application/json; charset=utf-8", _server.BuildInfoJson());
                return;
            }
            if (target == "/api/diag")
            {
                WriteHttp(200, "application/json; charset=utf-8", _server.BuildDiagJson());
                return;
            }
            if (target == "/favicon.ico")
            {
                WriteHttp(204, "image/x-icon", "");
                return;
            }
            if (target == "/favicon.svg")
            {
                WriteHttp(200, "image/svg+xml", WebAssets.FaviconSvg);
                return;
            }
            if (target == "/icon-180.png" || target == "/apple-touch-icon.png")
            {
                WriteHttpBytes(200, "image/png", WebAssets.IconBytes(180));
                return;
            }
            if (target == "/icon-512.png")
            {
                WriteHttpBytes(200, "image/png", WebAssets.IconBytes(512));
                return;
            }

            WriteHttp(404, "text/plain; charset=utf-8", "Not Found");
        }
        catch (IOException) { }
        catch (ObjectDisposedException) { }
        catch (Exception ex) { _server.EmitLog("连接异常：" + ex.Message); }
        finally { Close(); }
    }

    private string ReadHeader()
    {
        var bytes = new List<byte>(2048);
        var one = new byte[1];
        while (bytes.Count < 16384)
        {
            int n = _stream.Read(one, 0, 1);
            if (n <= 0) return null;
            bytes.Add(one[0]);
            int c = bytes.Count;
            if (c >= 4 && bytes[c - 4] == 13 && bytes[c - 3] == 10 && bytes[c - 2] == 13 && bytes[c - 1] == 10)
                return Encoding.UTF8.GetString(bytes.ToArray(), 0, bytes.Count - 4);
        }
        return null;
    }

    private void UpgradeWebSocket(string key, string clientKind)
    {
        _clientKind = clientKind;
        string accept;
        using (var sha = SHA1.Create())
        {
            accept = Convert.ToBase64String(sha.ComputeHash(Encoding.ASCII.GetBytes(key + "258EAFA5-E914-47DA-95CA-C5AB0DC85B11")));
        }
        string response = "HTTP/1.1 101 Switching Protocols\r\n" +
                          "Upgrade: websocket\r\n" +
                          "Connection: Upgrade\r\n" +
                          "Sec-WebSocket-Accept: " + accept + "\r\n\r\n";
        byte[] resp = Encoding.ASCII.GetBytes(response);
        lock (_writeGate) { _stream.Write(resp, 0, resp.Length); _stream.Flush(); }
        _client.ReceiveTimeout = 0;
        _client.SendTimeout = 8000;
        _webSocket = true;
        _running = true;

        if (_closed != 0 || !_running) return;
        _server.SessionOpened(this);
        SendHello();
        StartSender();
        ReadFrames();
    }

    private void SendHello()
    {
        EnqueueText(_server.BuildHelloJson(_clientKind, _server.LinkMode == 1 ? "wired" : "wireless"));
    }

    private void StartSender()
    {
        _sender = new Thread(SenderLoop);
        _sender.IsBackground = true;
        _sender.Name = "PadScreen ws send";
        _sender.Start();
    }

    private void SenderLoop()
    {
        while (_running)
        {
            OutMessage msg = null;
            lock (_outbox)
            {
                while (_running && _outbox.Count == 0) Monitor.Wait(_outbox, 500);
                if (!_running) break;
                if (_outbox.Count > 0) msg = _outbox.Dequeue();
            }
            if (msg == null) continue;
            try
            {
                WriteWsMessage(msg.Binary ? (byte)2 : (byte)1, msg.Data, msg.Length);
                if (msg.Binary) _server.AddBytes(msg.Length);
            }
            catch
            {
                Close();
                break;
            }
            finally
            {
                if (msg.Pooled) ArrayPool<byte>.Shared.Return(msg.Data);
            }
        }
    }

    public void EnqueueFrame(byte[] jpeg, int length)
    {
        if (!_webSocket || !_running) return;
        byte[] copy = ArrayPool<byte>.Shared.Rent(length);
        Buffer.BlockCopy(jpeg, 0, copy, 0, length);
        lock (_outbox)
        {
            if (_outbox.Count > 0)
            {
                var kept = new List<OutMessage>();
                foreach (var m in _outbox)
                {
                    if (!m.Binary) kept.Add(m);
                    else if (m.Pooled) ArrayPool<byte>.Shared.Return(m.Data);
                }
                _outbox.Clear();
                foreach (var m in kept) _outbox.Enqueue(m);
            }
            _outbox.Enqueue(new OutMessage { Data = copy, Length = length, Binary = true, Pooled = true });
            while (_outbox.Count > 8)
            {
                var drop = _outbox.Dequeue();
                if (drop.Pooled) ArrayPool<byte>.Shared.Return(drop.Data);
            }
            Monitor.Pulse(_outbox);
        }
    }

    public void EnqueueText(string text)
    {
        if (!_webSocket || !_running) return;
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        lock (_outbox)
        {
            _outbox.Enqueue(new OutMessage { Data = bytes, Length = bytes.Length, Binary = false });
            while (_outbox.Count > 16) _outbox.Dequeue();
            Monitor.Pulse(_outbox);
        }
    }

    private void ReadFrames()
    {
        var fragment = new MemoryStream();
        int fragmentOpcode = 0;
        while (_running)
        {
            byte[] head = ReadExact(2);
            if (head == null) break;
            bool fin = (head[0] & 0x80) != 0;
            int opcode = head[0] & 0x0F;
            bool masked = (head[1] & 0x80) != 0;
            long len = head[1] & 0x7F;

            if (len == 126)
            {
                byte[] ext = ReadExact(2);
                if (ext == null) break;
                len = (ext[0] << 8) | ext[1];
            }
            else if (len == 127)
            {
                byte[] ext = ReadExact(8);
                if (ext == null) break;
                len = 0;
                for (int i = 0; i < 8; i++) len = (len << 8) | ext[i];
            }

            if (len > 2 * 1024 * 1024) break;
            byte[] mask = masked ? ReadExact(4) : null;
            if (masked && mask == null) break;
            byte[] payload = len == 0 ? new byte[0] : ReadExact((int)len);
            if (payload == null) break;
            if (masked)
            {
                for (int i = 0; i < payload.Length; i++) payload[i] ^= mask[i % 4];
            }

            if (opcode == 8) { TrySendClose(); break; }
            if (opcode == 9) { try { WriteWsMessage(10, payload); } catch { break; } continue; }
            if (opcode == 10) continue;

            if (opcode == 1 || opcode == 2)
            {
                fragment.SetLength(0);
                fragmentOpcode = opcode;
                fragment.Write(payload, 0, payload.Length);
            }
            else if (opcode == 0)
            {
                fragment.Write(payload, 0, payload.Length);
            }
            else continue;

            if (fragment.Length > 256 * 1024) break;
            if (fin)
            {
                byte[] all = fragment.ToArray();
                fragment.SetLength(0);
                if (fragmentOpcode == 1) HandleText(Encoding.UTF8.GetString(all));
            }
        }
    }

    private void HandleText(string text)
    {
        try
        {
            using (var doc = JsonDocument.Parse(text))
            {
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) return;
                string t = root.TryGetProperty("t", out var tp) ? tp.GetString() : null;
                if (t == null) return;
                var input = _server.Input;
                switch (t)
                {
                    case "diag":
                        _server.ReportDiag("ws", text);
                        break;
                    case "move":
                        input.MoveAbsolute(GetDouble(root, "x"), GetDouble(root, "y"));
                        break;
                    case "down":
                        if (HasXY(root)) input.ButtonAt(GetDouble(root, "x"), GetDouble(root, "y"), GetString(root, "button", "left"), true);
                        else input.Button(GetString(root, "button", "left"), true);
                        break;
                    case "up":
                        if (HasXY(root)) input.ButtonAt(GetDouble(root, "x"), GetDouble(root, "y"), GetString(root, "button", "left"), false);
                        else input.Button(GetString(root, "button", "left"), false);
                        break;
                    case "click":
                        if (HasXY(root)) input.ClickAt(GetDouble(root, "x"), GetDouble(root, "y"), GetString(root, "button", "left"));
                        else input.ClickCurrent(GetString(root, "button", "left"));
                        break;
                    case "rmove":
                        input.RelativeMove(ClampDelta(GetDouble(root, "dx")), ClampDelta(GetDouble(root, "dy")));
                        break;
                    case "scroll":
                        input.Scroll(GetDouble(root, "dy"));
                        break;
                    case "release":
                        input.ReleaseAll();
                        break;
                    case "settings":
                        EnqueueText(_server.ApplyClientSettings(root));
                        break;
                    case "hello":
                        // 客户端能力协商（可选）：保留给 Android / HarmonyOS 等新客户端。
                        _clientKind = WebServer.SanitizeClientKind(GetString(root, "client", _clientKind));
                        _server.EmitLog("客户端握手：" + _clientKind + " proto=" + GetDouble(root, "proto"));
                        break;
                    case "caps":
                        // 保留字段：客户端可上报 caps/input 能力，旧服务端会忽略。
                        break;
                }
            }
        }
        catch (JsonException) { }
        catch (Exception ex) { _server.EmitLog("输入处理失败：" + ex.Message); }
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

    private static double ClampDelta(double v) => Math.Max(-0.25, Math.Min(0.25, v));

    private byte[] ReadExact(int count)
    {
        byte[] buf = new byte[count];
        int read = 0;
        while (read < count)
        {
            int n;
            try { n = _stream.Read(buf, read, count - read); }
            catch (IOException) { return null; }
            if (n <= 0) return null;
            read += n;
        }
        return buf;
    }

    private void WriteWsMessage(byte opcode, byte[] payload, int length = -1)
    {
        int len = length < 0 ? payload.Length : length;
        int headerLen = len <= 125 ? 2 : (len <= 65535 ? 4 : 10);
        byte[] frame = ArrayPool<byte>.Shared.Rent(headerLen + len);
        frame[0] = (byte)(0x80 | opcode);
        if (len <= 125)
        {
            frame[1] = (byte)len;
        }
        else if (len <= 65535)
        {
            frame[1] = 126;
            frame[2] = (byte)(len >> 8);
            frame[3] = (byte)(len & 0xFF);
        }
        else
        {
            frame[1] = 127;
            long l = len;
            for (int i = 0; i < 8; i++) frame[2 + i] = (byte)(l >> (56 - i * 8));
        }
        Buffer.BlockCopy(payload, 0, frame, headerLen, len);
        try
        {
            lock (_writeGate)
            {
                _stream.Write(frame, 0, headerLen + len);
                _stream.Flush();
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(frame);
        }
    }

    private void TrySendClose()
    {
        try { WriteWsMessage(8, new byte[] { 0x03, 0xE8 }, 2); } catch { }
    }

    private void WriteHttpBytes(int code, string contentType, byte[] data)
    {
        string reason = code == 200 ? "OK" : "Not Found";
        string head = "HTTP/1.1 " + code + " " + reason + "\r\n" +
                      "Content-Type: " + contentType + "\r\n" +
                      "Content-Length: " + data.Length + "\r\n" +
                      "Cache-Control: public, max-age=86400\r\n" +
                      "Connection: close\r\n\r\n";
        byte[] h = Encoding.ASCII.GetBytes(head);
        lock (_writeGate)
        {
            _stream.Write(h, 0, h.Length);
            if (data.Length > 0) _stream.Write(data, 0, data.Length);
            _stream.Flush();
        }
    }

    private void WriteHttp(int code, string contentType, string body)
    {
        byte[] data = Encoding.UTF8.GetBytes(body ?? "");
        string reason = code == 200 ? "OK" : (code == 204 ? "No Content" : (code == 400 ? "Bad Request" : (code == 401 ? "Unauthorized" : "Not Found")));
        string head = "HTTP/1.1 " + code + " " + reason + "\r\n" +
                      "Content-Type: " + contentType + "\r\n" +
                      "Content-Length: " + data.Length + "\r\n" +
                      "Cache-Control: no-store\r\n" +
                      "Access-Control-Allow-Origin: *\r\n" +
                      "Connection: close\r\n\r\n";
        byte[] h = Encoding.ASCII.GetBytes(head);
        lock (_writeGate)
        {
            _stream.Write(h, 0, h.Length);
            if (data.Length > 0) _stream.Write(data, 0, data.Length);
            _stream.Flush();
        }
    }

    private string RemoteIp()
    {
        try
        {
            var ep = _client.Client.RemoteEndPoint as IPEndPoint;
            return ep != null ? ep.Address.ToString() : "?";
        }
        catch { return "?"; }
    }

    private static string GetQuery(string query, string key)
    {
        if (string.IsNullOrEmpty(query)) return "";
        foreach (var part in query.Split('&'))
        {
            int eq = part.IndexOf('=');
            string k = eq >= 0 ? part.Substring(0, eq) : part;
            if (string.Equals(Uri.UnescapeDataString(k), key, StringComparison.OrdinalIgnoreCase))
                return eq >= 0 ? Uri.UnescapeDataString(part.Substring(eq + 1)) : "";
        }
        return "";
    }

    private static string JsonEscape(string s)
    {
        return (s ?? "").Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "");
    }

    public void Close()
    {
        if (Interlocked.Exchange(ref _closed, 1) != 0) return;
        bool wasWs = _webSocket;
        _running = false;
        try { lock (_outbox) Monitor.PulseAll(_outbox); } catch { }
        try { _client.Close(); } catch { }
        if (wasWs) _server.SessionClosed(this);
    }
}

public static class WebAssets
{
    private static string _index;
    private static string _manifest;

    public static string IndexHtml
    {
        get
        {
            if (_index != null) return _index;
            _index = Load("PadScreen.Web.index.html", "web/index.html");
            return _index;
        }
    }

    public static string Manifest
    {
        get
        {
            if (_manifest != null) return _manifest;
            _manifest = Load("PadScreen.Web.manifest.webmanifest", "web/manifest.webmanifest");
            return _manifest;
        }
    }

    public const string FaviconSvg =
        "<svg xmlns='http://www.w3.org/2000/svg' viewBox='0 0 64 64'><rect width='64' height='64' rx='14' fill='#0b1020'/><rect x='13' y='9' width='38' height='46' rx='6' fill='none' stroke='#22d3ee' stroke-width='3'/><rect x='18' y='15' width='28' height='30' rx='2' fill='#12203f'/><circle cx='32' cy='49' r='2.2' fill='#a78bfa'/></svg>";

    private static readonly Dictionary<int, byte[]> _icons = new Dictionary<int, byte[]>();

    public static byte[] IconBytes(int size)
    {
        lock (_icons)
        {
            if (_icons.TryGetValue(size, out var cached)) return cached;
            string resource = size >= 512 ? "PadScreen.Web.icon512" : "PadScreen.Web.icon180";
            string diskRelative = size >= 512 ? "web/icon-512.png" : "web/icon-180.png";
            byte[] bytes = LoadBytes(resource, diskRelative);
            _icons[size] = bytes;
            return bytes;
        }
    }

    private static byte[] LoadBytes(string resource, string diskRelative)
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string disk = Path.Combine(baseDir, diskRelative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(disk)) return File.ReadAllBytes(disk);
            using (var s = typeof(WebAssets).Assembly.GetManifestResourceStream(resource))
            {
                if (s != null)
                {
                    using (var ms = new MemoryStream())
                    {
                        s.CopyTo(ms);
                        return ms.ToArray();
                    }
                }
            }
        }
        catch { }
        return new byte[0];
    }

    private static string Load(string resource, string diskRelative)
    {
        try
        {
            string baseDir = AppDomain.CurrentDomain.BaseDirectory;
            string disk = Path.Combine(baseDir, diskRelative.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(disk)) return File.ReadAllText(disk);
            using (var s = typeof(WebAssets).Assembly.GetManifestResourceStream(resource))
            {
                if (s != null)
                {
                    using (var r = new StreamReader(s, Encoding.UTF8))
                        return r.ReadToEnd();
                }
            }
        }
        catch { }
        return "<!doctype html><meta charset='utf-8'><body style='background:#0b1020;color:#fff;font-family:sans-serif'><h1>PadScreen</h1><p>web/index.html 未找到。</p></body>";
    }
}

public sealed class NetworkEndpoint
{
    public string IP;
    public string Name;
    public bool Wireless;
    public bool Wired;
    public string Kind
    {
        get
        {
            if (Wireless) return "Wi-Fi";
            if (Wired) return "有线";
            return "网络";
        }
    }
    public override string ToString() { return IP + " · " + Kind + " · " + Name; }
}

public static class NetworkInfo
{
    public static List<NetworkEndpoint> GetEndpoints()
    {
        var result = new List<NetworkEndpoint>();
        try
        {
            foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (ni.OperationalStatus != OperationalStatus.Up) continue;
                if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
                string ifName = (ni.Name ?? "").ToLowerInvariant();
                if (ifName.Contains("vethernet") || ifName.Contains("hyper-v") || ifName.Contains("vmware")
                    || ifName.Contains("virtualbox") || ifName.Contains("tailscale") || ifName.Contains("zerotier")
                    || ifName.Contains("wsl") || ifName.Contains("loopback")) continue;
                bool wireless = ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                bool wired = ni.NetworkInterfaceType == NetworkInterfaceType.Ethernet
                    || ni.NetworkInterfaceType == NetworkInterfaceType.GigabitEthernet
                    || ni.NetworkInterfaceType == NetworkInterfaceType.FastEthernetT
                    || ni.NetworkInterfaceType == NetworkInterfaceType.FastEthernetFx;
                var props = ni.GetIPProperties();
                foreach (var ua in props.UnicastAddresses)
                {
                    if (ua.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    string ip = ua.Address.ToString();
                    if (ip.StartsWith("169.254.")) continue;
                    if (result.Any(e => e.IP == ip)) continue;
                    result.Add(new NetworkEndpoint
                    {
                        IP = ip,
                        Name = ni.Name,
                        Wireless = wireless,
                        Wired = wired
                    });
                }
            }
        }
        catch { }
        result.Sort((a, b) => Score(b.IP).CompareTo(Score(a.IP)));
        return result;
    }

    public static NetworkEndpoint Pick(int linkMode)
    {
        var all = GetEndpoints();
        if (all.Count == 0) return null;
        IEnumerable<NetworkEndpoint> candidates = all;
        if (linkMode == 1)
        {
            var wired = all.Where(e => e.Wired).ToList();
            if (wired.Count > 0) candidates = wired;
            else
            {
                var wifi = all.Where(e => e.Wireless).ToList();
                if (wifi.Count > 0) candidates = wifi;
            }
        }
        else
        {
            var wifi = all.Where(e => e.Wireless).ToList();
            if (wifi.Count > 0) candidates = wifi;
        }
        return candidates.OrderByDescending(e => Score(e.IP)).FirstOrDefault();
    }

    public static List<string> GetLocalIPv4()
    {
        return GetEndpoints().Select(e => e.IP).ToList();
    }

    private static int Score(string ip)
    {
        if (ip.StartsWith("192.168.")) return 40;
        if (ip.StartsWith("10.")) return 30;
        if (ip.StartsWith("172.")) return 20;
        return 10;
    }

    public static string BestUrl(int port, int linkMode)
    {
        var ep = Pick(linkMode);
        string ip = ep != null ? ep.IP : "127.0.0.1";
        return "http://" + ip + ":" + port + "/";
    }
}
