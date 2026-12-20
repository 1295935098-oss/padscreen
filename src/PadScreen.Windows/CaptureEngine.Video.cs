using System.Diagnostics;

namespace PadScreen;

public sealed partial class CaptureEngine
{
    private readonly record struct VideoConfig(UsbVideoPeer Peer, string Source, Rectangle Bounds,
        int Hz, int Width, int Height, int Rate, int Quality);
    private static readonly bool AllowHardware = Environment.GetEnvironmentVariable("PADSCREEN_DISABLE_AMF") != "1";
    private VideoConfig? _videoConfig, _failedConfig;
    private AmfEncoder _hardware;
    private long _startedAt, _lastVideoAt, _lastKeyAt, _periodStart;
    private int _pictures, _repeats;
    private double _videoEncode, _videoAge, _videoCopy, _videoMax;
    internal volatile bool OverlayCursor;
    internal string VideoError { get; private set; } = "";

    private void EndVideo()
    {
        if (!VideoActive) return;
        OverlayCursor = false;
        _hardware?.Dispose();
        _hardware = null;
        _videoConfig = null;
        _dxgi.Reset();
        _sourceKey = null;
        _needRefresh = true;
        VideoActive = false;
    }

    // The capture thread owns D3D11, AMF and their lifetime. In this mode
    // there is no DIB, CPU map, JPEG worker queue or frame reordering.
    private bool StreamVideo(MonitorInfo monitor, int fps, out bool eventPaced)
    {
        eventPaced = false;
        var peer = VideoPeer;
        var bounds = monitor.Bounds;
        int w = Math.Min(Math.Max(320, MaxWidth), bounds.Width);
        int h = Math.Max(1, (int)Math.Round(w * (double)bounds.Height / bounds.Width));
        var config = new VideoConfig(peer, monitor.DeviceName, bounds, monitor.RefreshHz, w, h, fps, Quality);
        if (_videoConfig != config) EndVideo();
        if (!AllowHardware || peer == null || !peer.Enabled || Volatile.Read(ref _clients) != 1 ||
            !AmfEncoder.Supported(w, h, fps) || config == _failedConfig)
        {
            EndVideo();
            return false;
        }

        try
        {
            if (!VideoActive)
            {
                Interlocked.Increment(ref _sourceEpoch);
                VideoActive = true;
                lock (_gate) _pending = null;
                _hardware = _dxgi.StartVideo(monitor, w, h, fps, config.Quality);
                _videoConfig = config;
                _failedConfig = null;
                VideoError = "";
                _startedAt = Environment.TickCount64;
                _lastVideoAt = _lastKeyAt = 0;
                peer.RequestKey();
                ResetVideoCounters();
            }
            // Wait on desktop changes instead of sleeping until the next
            // independent 60-Hz timer tick. Keep the cap for faster sources.
            eventPaced = monitor.RefreshHz > 0 && monitor.RefreshHz <= fps;
            if (!peer.CanEncode)
            {
                Thread.Sleep(1);
                eventPaced = true;
                return true;
            }
            bool changed = _dxgi.CaptureVideo(w, h, eventPaced ? 18 : 1, out double copy, out double age);
            long now = Environment.TickCount64;
            OverlayCursor = DrawCursor && _dxgi.SeparatePointer != false;
            if (!_dxgi.HasVideoFrame)
            {
                if (now - _startedAt > 1500) throw new TimeoutException("DXGI first frame");
                return true;
            }
            bool key = peer.TakeKeyRequest();
            if (!changed && !key && now - _lastVideoAt < 450) return true;
            if (changed)
            {
                Interlocked.Exchange(ref _lastChange, now);
                if (_dxgi.Accumulated > 1) Interlocked.Add(ref _merged, _dxgi.Accumulated - 1);
            }
            // Recover on demand and periodically on active content. A still
            // desktop only needs an inexpensive P frame to satisfy liveness.
            key |= _lastKeyAt == 0 || (changed && now - _lastKeyAt >= 4000);
            long start = Stopwatch.GetTimestamp();
            int size = _hardware.Encode(_dxgi.VideoFrame, key);
            double encode = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (peer != VideoPeer || !peer.Enabled || monitor.DeviceName != _monitor?.DeviceName ||
                Volatile.Read(ref _clients) != 1 || !peer.Post(_hardware.Bytes, size))
            {
                peer.RequestKey();
                return true;
            }
            _lastVideoAt = now;
            if (key) _lastKeyAt = now;
            CurrentWidth = w;
            CurrentHeight = h;
            CurrentEncodeMs = encode;
            EncoderName = "AMF-H264";
            Backend = "DXGI";
            if (!changed) ++_repeats;
            ++_pictures;
            _videoCopy += copy;
            _videoAge += age;
            _videoEncode += encode;
            _videoMax = Math.Max(_videoMax, encode);
            double seconds = Stopwatch.GetElapsedTime(_periodStart).TotalSeconds;
            if (seconds >= 1)
            {
                CurrentFps = _pictures / seconds;
                Timing = FormattableString.Invariant($"backend=DXGI target={fps} screenHz={monitor.RefreshHz} freshFps={(_pictures - _repeats) / seconds:F1} repeats={_repeats} sourceAge={_videoAge / _pictures:F2} gpuSubmit={_videoCopy / _pictures:F2} avcAvg={_videoEncode / _pictures:F2} stageMax={_videoMax:F2} merged={Interlocked.Read(ref _merged)} quality={config.Quality} bps={_hardware.Bitrate}");
                ResetVideoCounters();
            }
            return true;
        }
        catch (Exception ex)
        {
            // Reject only this peer/configuration. A new mode or session can
            // retry; a missing driver must not cause a retry every frame.
            _failedConfig = config;
            VideoError = ex is InvalidOperationException or NotSupportedException or TimeoutException
                ? ex.Message : ex.GetType().Name;
            EndVideo();
            eventPaced = false;
            return false;
        }
    }

    private void ResetVideoCounters()
    {
        _pictures = _repeats = 0;
        _videoAge = _videoCopy = _videoEncode = _videoMax = 0;
        _periodStart = Stopwatch.GetTimestamp();
    }
}
