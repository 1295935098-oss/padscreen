using System.Diagnostics;

namespace PadScreen;

public sealed partial class CaptureEngine
{
    private readonly record struct VideoConfig(UsbVideoPeer Peer, string Source, Rectangle Bounds,
        int Hz, int Width, int Height, int Rate, int Quality);
    private static readonly bool AllowHardware = Environment.GetEnvironmentVariable("PADSCREEN_DISABLE_AMF") != "1"
        && !Environment.GetCommandLineArgs().Contains("--jpeg", StringComparer.OrdinalIgnoreCase);
    private static readonly bool AllowPatches =
        !Environment.GetCommandLineArgs().Contains("--avc-only", StringComparer.OrdinalIgnoreCase);
    private VideoConfig? _videoConfig, _failedConfig;
    private GpuEncoder _hardware;
    private DeltaRegion _delta;
    private int _patches;
    private PatchPacer _patchPacer;
    private VideoCadence _cadence;
    private VideoBitrate _rateControl;
    private int _bitrateFloor;
    private VideoRecovery _recovery;
    private volatile bool _temporaryJpeg;
    private int _recoveries;
    private double _fullFrameCost;
    private long _startedAt, _lastVideoAt, _lastKeyAt, _periodStart;
    private int _pictures, _repeats;
    private double _videoEncode, _videoAge, _videoCopy, _videoMax;
    internal volatile bool OverlayCursor;
    internal string VideoError { get; private set; } = "";
    private int _retryRequested;
    internal void RequestCaptureRetry() => Interlocked.Exchange(ref _retryRequested, 1);
    internal bool RetryingVideo => _temporaryJpeg;

    private void EndVideo()
    {
        if (!VideoActive) return;
        OverlayCursor = false;
        _hardware?.Dispose();
        _hardware = null;
        _delta = null;
        _videoConfig = null;
        _dxgi.Reset();
        _sourceKey = null;
        _needRefresh = true;
        VideoActive = false;
    }

    // The capture thread owns D3D11 and the hardware encoder. In this mode
    // no full-frame CPU map, JPEG worker queue or frame reordering.
    private bool StreamVideo(MonitorInfo monitor, int requested, FramePacer pacer)
    {
        var peer = VideoPeer;
        int fps = VideoCadence.Limit(requested, monitor.RefreshHz, peer?.PanelHz ?? 0);
        var bounds = monitor.Bounds;
        int w = Math.Min(Math.Max(320, MaxWidth), bounds.Width);
        int h = Math.Max(1, (int)Math.Round(w * (double)bounds.Height / bounds.Width));
        var config = new VideoConfig(peer, monitor.DeviceName, bounds, monitor.RefreshHz, w, h, fps, Quality);
        if (_videoConfig != config) EndVideo();
        // UI only posts a request. All device and recovery state belongs to this thread.
        bool manual = Interlocked.Exchange(ref _retryRequested, 0) != 0 && !VideoActive;
        if (manual) _sourceKey = null;
        if (manual || (_failedConfig.HasValue && _failedConfig != config))
        {
            _failedConfig = null;
            _recovery = default;
            _temporaryJpeg = false;
            VideoError = "";
        }
        if (!AllowHardware || peer == null || !peer.Enabled || Volatile.Read(ref _clients) != 1 ||
            !GpuEncoder.Supported(w, h, fps) || !_recovery.Ready(Environment.TickCount64))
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
                _delta = peer.Patches && AllowPatches ? new DeltaRegion(w, h) : null;
                _patchPacer = default;
                _cadence = default;
                _rateControl = default;
                _bitrateFloor = Math.Min(_hardware.RequestedBitrate, GpuEncoder.TargetBits(w, h, fps, AppSettings.DefaultQuality));
                peer.TakeFeedback();
                _fullFrameCost = 0;
                _startedAt = Environment.TickCount64;
                _lastVideoAt = _lastKeyAt = 0;
                peer.RequestKey();
                ResetVideoCounters();
            }
            // One clock for both native and faster outputs. The DXGI wait
            // below overlaps the budget and never fabricates a new picture.
            if (!peer.CanEncode)
            {
                Thread.Sleep(1);
                return true;
            }
            if (_cadence.Deadline != 0) pacer.WaitUntil(_cadence.Deadline);
            bool inspect = _delta != null && _lastKeyAt != 0 && _patchPacer.Ready(Environment.TickCount64);
            bool changed = _dxgi.CaptureVideo(w, h, 18, inspect, out double copy, out double age);
            long now = Environment.TickCount64;
            OverlayCursor = DrawCursor && _dxgi.SeparatePointer != false;
            if (!_dxgi.HasVideoFrame)
            {
                if (now - _startedAt > 1500) throw new TimeoutException("DXGI first frame");
                return true;
            }
            bool key = peer.TakeKeyRequest();
            if (!changed && !key && now - _lastVideoAt < 450) return true;
            _cadence.Acquired(Stopwatch.GetTimestamp(), fps, monitor.RefreshHz);
            if (changed)
            {
                Interlocked.Exchange(ref _lastChange, now);
                if (_dxgi.Accumulated > 1) Interlocked.Add(ref _merged, _dxgi.Accumulated - 1);
            }
            // The USB stream is ordered and reliable. Send an IDR at the
            // start and on explicit recovery, never on a periodic timer.
            key |= _lastKeyAt == 0;
            long start = Stopwatch.GetTimestamp();
            bool patch = false;
            if (changed && !key && inspect)
            {
                try
                {
                    patch = _dxgi.ReadDelta(_delta, w, h);
                    if (!patch && _delta.Length > DeltaRegion.MaxBytes)
                        _patchPacer.TooLarge(now);
                }
                catch
                {
                    // This optimization is optional, and never alters the
                    // retained GPU frame or the AVC reference chain.
                    _delta = null;
                }
            }
            int size = patch ? _delta.Length : _hardware.Encode(_dxgi.VideoFrame, key);
            if (!patch) _delta?.Clear();
            double encode = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            if (patch) _patchPacer.Observe(now, encode, fps, _fullFrameCost);
            else if (!key)
                _fullFrameCost = _fullFrameCost == 0 ? encode : 0.85 * _fullFrameCost + 0.15 * encode;
            if (peer != VideoPeer || !peer.Enabled || monitor.DeviceName != _monitor?.DeviceName ||
                Volatile.Read(ref _clients) != 1 || !peer.Post(patch ? _delta.Bytes : _hardware.Bytes, size, patch, _dxgi.SourceTick))
            {
                peer.RequestKey();
                return true;
            }
            if (_recovery.Active)
            {
                if (VideoError != "") ++_recoveries;
                VideoError = "";
                _temporaryJpeg = false;
                _recovery.Succeeded(now);
                if (!_recovery.Active) _failedConfig = null;
            }
            _lastVideoAt = now;
            if (key) _lastKeyAt = now;
            CurrentWidth = w;
            CurrentHeight = h;
            CurrentEncodeMs = encode;
            EncoderName = _hardware.Name;
            Backend = "DXGI";
            if (patch) ++_patches;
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
                Timing = FormattableString.Invariant($"backend=DXGI target={requested} screenHz={monitor.RefreshHz} panelHz={peer.PanelHz} effectiveFps={fps} freshFps={(_pictures - _repeats) / seconds:F1} repeats={_repeats} sourceAge={_videoAge / _pictures:F2} gpuSubmit={_videoCopy / _pictures:F2} patches={_patches} encodeAvg={_videoEncode / _pictures:F2} stageMax={_videoMax:F2} merged={Interlocked.Read(ref _merged)} quality={config.Quality} bps={_hardware.Bitrate} requestedBps={_hardware.RequestedBitrate} recoveries={_recoveries}");
                int fullRate = (int)Math.Round(Math.Max(0, _pictures - _patches - _repeats) / seconds);
                _hardware.TryAdjust(_rateControl.Adjust(AdaptiveQuality, _hardware.RequestedBitrate,
                    _bitrateFloor, fps, fullRate, now, peer.TakeFeedback()));
                ResetVideoCounters();
            }
            return true;
        }
        catch (Exception ex)
        {
            // Release the invalid duplication session and keep JPEG running
            // until StartVideo can rebuild DXGI and request a fresh keyframe.
            _failedConfig = config;
            _temporaryJpeg = VideoRecovery.CanRetry(ex);
            _recovery.Failed(Environment.TickCount64, _temporaryJpeg);
            VideoError = ex is InvalidOperationException or NotSupportedException or TimeoutException
                ? ex.Message : ex.GetType().Name;
            EndVideo();
            return false;
        }
    }

    private void ResetVideoCounters()
    {
        _pictures = _repeats = _patches = 0;
        _videoAge = _videoCopy = _videoEncode = _videoMax = 0;
        _periodStart = Stopwatch.GetTimestamp();
    }
}
