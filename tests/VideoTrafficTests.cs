using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using PadScreen;
using SharpDX.Direct3D11;
using Resource = SharpDX.DXGI.Resource;
using DXGI = SharpDX.DXGI;

// This test MUST be compiled using prepare.py, which replaces desktop
// duplication. The resulting program has no physical display as a source.
internal sealed class GeneratedFeed : IDisposable
{
    private readonly Texture2D[] _textures;
    private long _start;
    private int _index;
    public static volatile bool StaticScene;
    public static bool SmallMoves, Scrolling;
    public static int EventHz = 60;
    public static int TimeoutOnce;
    public void GetFrameMoveRects(int bytes, DXGI.OutputDuplicateMoveRectangle[] output, out int count) { count = 0; }
    public void GetFrameDirtyRects(int bytes, SharpDX.Mathematics.Interop.RawRectangle[] output, out int count) {
        count = 16;
        output[0] = Scrolling ? new SharpDX.Mathematics.Interop.RawRectangle(0, 0, 2560, 1600)
                              : new SharpDX.Mathematics.Interop.RawRectangle(0, 64, 640, 240);
    }
    public static int Missed;

    public static bool Cursor(ref Native.CURSORINFO ci) => false;

    public GeneratedFeed(Device device)
    {
        _textures = Enumerable.Range(0, 8).Select(i => Create(device, i)).ToArray();
    }
    private static Texture2D Create(Device device, int index)
    {
        using var bitmap = new Bitmap(2560, 1600, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.White);
            // An independently positioned full desktop of scrolling text
            // exercises motion, in addition to the bounded rectangle case.
            if (Scrolling)
            {
                using var header = new SolidBrush(Color.FromArgb(30, 62, 97));
                for (int k = -1; k <= 5; k++)
                    g.FillRectangle(header, 0, k * 336 + 68 - index * 5, 2560, 32);
            }
            for (int y = 0; y < 1660; y += 42)
                for (int x = 0; x < 2560; x += 380)
                    g.DrawString($"Document   # {x} / {y}  PadScreen", SystemFonts.DefaultFont, Brushes.Black, x, y - (Scrolling ? 5 * index : 0));
            if (SmallMoves) g.FillRectangle(Brushes.Blue, 40 * index, 64, 360, 176);
            else {
            g.FillRectangle(Brushes.Blue, 40 * index, 64, 360, 400);
            g.FillRectangle(Brushes.Black, 1000 + index * 44, 0, 38, 1600);
            }
        }
        var bits = bitmap.LockBits(new Rectangle(0, 0, 2560, 1600), System.Drawing.Imaging.ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try {
            return new Texture2D(device, new Texture2DDescription {
                Width = 2560, Height = 1600, MipLevels = 1, ArraySize = 1,
                Format = DXGI.Format.B8G8R8A8_UNorm, SampleDescription = new DXGI.SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource
            }, new SharpDX.DataRectangle(bits.Scan0, bits.Stride));
        } finally { bitmap.UnlockBits(bits); }
    }
    public SharpDX.Result TryAcquireNextFrame(int wait, out DXGI.OutputDuplicateFrameInformation info, out Resource resource)
    {
        info = default; resource = null;
        if (Interlocked.Exchange(ref TimeoutOnce, 0) != 0)
            AmfEncoder.CheckOutput(-999);
        if (_start == 0) _start = Stopwatch.GetTimestamp();
        if (StaticScene && _index > 0) { Thread.Sleep(wait); return DXGI.ResultCode.WaitTimeout; }
        long target = _start + _index * Stopwatch.Frequency / EventHz;
        double delta = Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(), target).TotalMilliseconds;
        if (delta > wait) { Thread.Sleep(wait); return DXGI.ResultCode.WaitTimeout; }
        if (delta > 1) Thread.Sleep((int)delta);
        while (Stopwatch.GetTimestamp() < target) Thread.SpinWait(100);
        var now = Stopwatch.GetTimestamp();
        int actual = (int)((now - _start) * EventHz / Stopwatch.Frequency);
        info.AccumulatedFrames = Math.Max(1, 1 + actual - _index);
        Interlocked.Add(ref Missed, info.AccumulatedFrames - 1);
        _index += info.AccumulatedFrames;
        resource = _textures[_index % _textures.Length].QueryInterface<Resource>();
        info.LastPresentTime = now;
        if (SmallMoves || Scrolling) info.TotalMetadataBufferSize = 16;
        return SharpDX.Result.Ok;
    }
    public void ReleaseFrame() {}
    public void Dispose() { foreach (var t in _textures) t.Dispose(); }
}

class Test
{
    static void Main(string[] args)
    {
        bool legacy = args.Contains("jpeg");
        bool expectJPEG = legacy || args.Contains("--jpeg") || args.Contains("no-driver");
        bool patch = GeneratedFeed.SmallMoves = args.Contains("patch");
        GeneratedFeed.Scrolling = args.Contains("scroll");
        // Bursts from DXGI can exceed the nominal refresh, e.g. virtual outputs.
        bool fastSource = args.Contains("source120");
        int requested = args.Contains("request120") ? 120 : 60;
        int panel = args.Contains("panel120") ? 120 : 60;
        int sourceHz = fastSource ? 120 : 60;
        int limit = Math.Min(requested, Math.Min(panel,sourceHz));
        bool film = args.Contains("content30");
        GeneratedFeed.EventHz = film ? 30 : fastSource ? 120 : args.Contains("burst") ? 90 : 60;
        int quality = args.Contains("q90") ? 90 : 60;
        bool pressure = args.Contains("pressure");
        bool delayReceipts = pressure;
        long nextFeedback = 1000;
        int maxBits = AmfEncoder.TargetBits(2560,1600,limit,quality), minBits = maxBits;
        int lastBits = 0;
        bool expectPatch = patch && !args.Contains("--avc-only") && !expectJPEG;
        int patches = 0, sampledPatches = 0;
        int cooldowns = 0;
        bool lastWasPatch = false;
        int seconds = args.Length == 0 ? 10 : int.Parse(args[0]);
        using var engine = new CaptureEngine { MaxWidth = 2560, TargetFps = requested, Quality = quality, AdaptiveQuality = pressure, DrawCursor = false };
        var server = new WebServer(engine, null);
        using var usb = new UsbTransport(server, engine, null);
        engine.SetMonitor(new MonitorInfo { DeviceName = "synthetic-only", RefreshHz = sourceHz, Bounds = new Rectangle(0, 0, 2560, 1600) });
        engine.Error += msg => Console.WriteLine("Capture: " + msg);
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        using var tablet = new TcpClient("127.0.0.1", ((IPEndPoint)listener.LocalEndpoint).Port);
        using var pc = listener.AcceptTcpClient();
        tablet.NoDelay = pc.NoDelay = true;
        var link = pc.GetStream(); var stream = tablet.GetStream(); stream.ReadTimeout = 6000;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object Call(string name, params object[] values) => typeof(UsbTransport).GetMethod(name, flags).Invoke(usb, values);
        void Set(string name, object value) => typeof(UsbTransport).GetField(name, flags).SetValue(usb, value);
        void Json(string json) {
            var bytes = System.Text.Encoding.UTF8.GetBytes(json);
            var msg = new byte[5 + bytes.Length]; msg[0] = 1;
            BinaryPrimitives.WriteInt32BigEndian(msg.AsSpan(1), bytes.Length);
            bytes.CopyTo(msg, 5); stream.Write(msg);
        }
        Set("_stream", link);
        Json(legacy ? """{"t":"usb_ready","frameAck":true}""" :
            System.Text.Json.JsonSerializer.Serialize(new {t="usb_ready",frameAck=true,avc=1,patch=1,panelHz=panel}));
        if (!(bool)Call("WaitForUsbReady")) throw new Exception("Handshake");
        var window = (FrameWindow)typeof(UsbTransport).GetField("_flow", flags).GetValue(usb);
        Set("_running", true); Set("_connected", true);
        var sender = new Thread(() => Call("SenderLoop",0)) { IsBackground = true };
        var reader = new Thread(() => Call("ReadLoop", link, 0)) { IsBackground = true };
        sender.Start(); reader.Start();
        engine.VideoPeer = usb.Video;
        engine.AddClient(); engine.Start();
        int n = 0, counted = 0;
        byte[] header = new byte[5], body = new byte[4 * 1024 * 1024];
        long last = 0, sum = 0, receivedTick = 0;
        var gaps = new List<double>(); var delays = new List<double>(); var encodes = new List<double>();
        (byte kind, int length, bool key) Read() {
            while (true) {
                stream.ReadExactly(header);
                int size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));
                stream.ReadExactly(body.AsSpan(0,size));
                if (header[0] is 1 or 4) continue;
                receivedTick = Stopwatch.GetTimestamp();
                if (delayReceipts) Thread.Sleep(12);
                Json("{\"t\":\"frameAck\",\"n\":" + (++n) + "}");
                bool idr = false;
                if (header[0] == 3) {
                    for (int j = 2; j < size - 1; ++j)
                        if (body[j] == 1 && body[j-1] == 0 && body[j-2] == 0 && (body[j+1] & 31) == 5) { idr = true; break; }
                } else if (header[0] == 5 && patch) {
                    if (patches++ == 0) {
                        if (!body.AsSpan(0,8).SequenceEqual(new byte[]{0,0,0,64,2,128,0,176})) throw new Exception("Invalid patch dimensions");
                        using var z = new System.IO.Compression.DeflateStream(new MemoryStream(body,8,size-8),System.IO.Compression.CompressionMode.Decompress);
                        var raw = new byte[640*176*4]; z.ReadExactly(raw);
                        if (z.ReadByte() != -1 || raw[(80*640+310)*4] < 220 || raw[(80*640+310)*4+2] > 20)
                            throw new Exception("Invalid BGRA patch");
                        var fixture = args.FirstOrDefault(x => x.StartsWith("fixture="));
                        if (fixture != null) File.WriteAllBytes(fixture.Substring(8),body.AsSpan(0,size).ToArray());
                    }
                } else if (header[0] != 2 || body[0] != 255 || body[1] != 216) throw new Exception("Invalid frame");
                return (header[0], size, idr);
            }
        }
        void Until(Func<byte, bool, bool> condition) {
            for (int i = 0; i < 12; ++i) {
                var result = Read();
                if (condition(result.kind, result.key)) return;
            }
            throw new Exception("Transition failed: " + engine.Timing);
        }
        try
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed.TotalSeconds < seconds + 2) {
                var msg = Read();
                if (pressure) {
                    if (clock.ElapsedMilliseconds >= nextFeedback) {
                        nextFeedback += 1000;
                        window.TakeTiming();
                    }
                    if (clock.ElapsedMilliseconds >= 6000) {
                        delayReceipts = false;
                    if (!args.Contains("autoRecover")) engine.AdaptiveQuality = false;
                    }
                    var hw = (AmfEncoder)typeof(CaptureEngine).GetField("_hardware", flags).GetValue(engine);
                    if (hw == null || msg.kind != 3 || (n > 1 && msg.key))
                        throw new Exception("Rate adjustment restarted the stream or broke its reference chain");
                    lastBits = hw.Bitrate;
                    minBits = Math.Min(lastBits, minBits);
                }
                long now = receivedTick;
                long source = window.SourceTime(n);
                if (source <= 0 || source > now)
                    throw new Exception("Unexpected repeated synthetic frame");
                if ((msg.kind != (expectJPEG ? 2 : 3) && !(expectPatch && msg.kind == 5)) || (!expectJPEG && n == 1 && !msg.key))
                    throw new Exception("Unexpected video type " + msg.kind + " " + engine.Timing);
                if (clock.ElapsedMilliseconds < 2000) { GeneratedFeed.Missed = 0; continue; }
                if (last != 0) gaps.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                last = now; ++counted; sum += msg.length;
                if (msg.kind == 5) sampledPatches++;
                if (msg.kind == 3 && lastWasPatch) cooldowns++;
                lastWasPatch = msg.kind == 5;
                delays.Add(Stopwatch.GetElapsedTime(source, now).TotalMilliseconds);
                encodes.Add(engine.CurrentEncodeMs);
            }
            double P(List<double> a, double f) => a.Order().ElementAt((int)((a.Count-1)*f));
            Console.WriteLine(engine.Timing);
            long replaced = (long)typeof(CaptureEngine).GetField("_replaced", flags).GetValue(engine);
            Console.WriteLine($"codec={engine.EncoderName} patches={sampledPatches} cooldowns={cooldowns} frames={counted} fps={1000*gaps.Count/gaps.Sum():F2} gap95={P(gaps,.95):F2} gap99={P(gaps,.99):F2} over25ms={gaps.Count(g=>g>25)} enc50={P(encodes,.5):F2} enc95={P(encodes,.95):F2} acquireToLocal50={P(delays,.5):F2} acquireToLocal95={P(delays,.95):F2} mbps={sum*8e-6/seconds:F2} merged={GeneratedFeed.Missed} jpegReplaced={replaced} drops={usb.DroppedFrames}");
            if (engine.CurrentWidth != 2560 || engine.CurrentHeight != 1600 || engine.Quality != quality) throw new Exception("Format changed");
            if (pressure) {
                if (minBits >= maxBits || minBits < AmfEncoder.TargetBits(2560,1600,limit,60) || lastBits != maxBits)
                    throw new Exception($"Dynamic rate did not respond: {maxBits} -> {minBits} -> {lastBits}");
                Console.WriteLine($"Live AMF target {maxBits} -> {minBits} -> {lastBits}, no extra IDR, original dimensions and quality");
            if (args.Contains("autoRecover")) {
                if (!engine.AdaptiveQuality) throw new Exception("Adaptive mode switched off");
                Console.WriteLine("Automatic recovery with adaptive quality still enabled");
            }
            }
            if (expectJPEG) return;
            if (1000*gaps.Count/gaps.Sum() > limit+0.8)
                throw new Exception("Excess DXGI events bypassed the effective FPS budget");
        if (film && Math.Abs(1000*gaps.Count/gaps.Sum()-30) > 1)
            throw new Exception("30 FPS input dropped or duplicated on a 60 Hz source");
            if (requested > 60 && (!engine.Timing.Contains($"effectiveFps={limit} ") ||
                !engine.Timing.Contains($"bps={AmfEncoder.TargetBits(2560,1600,limit,quality)} ")))
                throw new Exception("Encoder did not negotiate the effective screen rate");
            if (!expectPatch && sampledPatches != 0) throw new Exception("Unexpected patch");
            if (expectPatch && sampledPatches < counted * 0.80) throw new Exception("Dirty region path unused");
            if (args.Contains("timeout")) {
                engine.AdaptiveQuality = true;
                var recovery = Stopwatch.StartNew();
                Interlocked.Exchange(ref GeneratedFeed.TimeoutOnce, 1);
                Until((kind, key) => kind == 2);
                if (!engine.VideoError.Contains("-999")) throw new Exception("Lost timeout reason");
                while (true) {
                    var frame = Read();
                    if (frame.kind != 2) {
                        if (frame.kind != 3 || !frame.key || engine.VideoError != "")
                            throw new Exception("Recovery must start with a fresh AVC keyframe");
                        break;
                    }
                    if (recovery.ElapsedMilliseconds > 5000)
                        throw new Exception("A single AMF timeout locked the whole connection in JPEG");
                }
                if (engine.Quality != quality || engine.CurrentWidth != 2560 || engine.CurrentHeight != 1600 ||
                    recovery.ElapsedMilliseconds < 1450)
                    throw new Exception("Retry bypassed its delay or changed the selected stream settings");
                engine.AdaptiveQuality = false;
                Console.WriteLine($"AMF timeout -> JPEG -> AVC keyframe in {recovery.ElapsedMilliseconds} ms, same connection");
            }
            GeneratedFeed.StaticScene = true;
            Json("""{"t":"avcSync"}"""); Until((kind, key) => kind == 3 && key);
            GeneratedFeed.StaticScene = false;
            engine.AddClient(); Until((kind, key) => kind == 2);
            engine.RemoveClient(); Until((kind, key) => kind == 3 && key);
            engine.MaxWidth = 1920; Until((kind, key) => kind == 3 && key && engine.CurrentWidth == 1920);
            engine.MaxWidth = 2560; Until((kind, key) => kind == 3 && key && engine.CurrentWidth == 2560);
            Json("""{"t":"avcOff"}"""); Until((kind, key) => kind == 2);
            Console.WriteLine("Passed static refresh, second viewer, reconnect IDR, resize and JPEG recovery");
        }
        finally
        {
            engine.Stop(); Set("_running", false); Set("_connected", false);
            tablet.Close(); reader.Join(1500); sender.Join(1200);
        }
    }
}
