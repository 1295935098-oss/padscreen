using System.Diagnostics;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using RawRect = SharpDX.Mathematics.Interop.RawRectangle;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Resource = SharpDX.DXGI.Resource;

namespace PadScreen;

/// <summary>
/// GPU 桌面复制 + GPU 计算着色器缩放。
/// 每帧只做一次 GPU 到 staging 的复制。光标在独立 DIB 上绘制，staging 始终保留干净像素。
/// 静态桌面无需读回；仅光标变化时可直接重新映射干净底图。
/// 显卡/远程桌面/虚拟屏不支持时 CaptureEngine 自动回退 GDI。
/// </summary>
public sealed class DxgiCapture : IDisposable
{
    private Device _device;
    private DeviceContext _context;
    private OutputDuplication _duplication;
    private Texture2D _stagingFrame;
    private Texture2D _scaled;
    private UnorderedAccessView _scaledUav;
    private ComputeShader _scaleShader;
    private SamplerState _sampler;
    private int _scaledW;
    private int _scaledH;
    private int _frameW;
    private int _frameH;
    private string _monitorKey;
    private bool _initFailed;

    private const string ScaleShaderSource = @"
Texture2D<float4> Src : register(t0);
SamplerState Samp : register(s0);
RWTexture2D<float4> Dst : register(u0);

[numthreads(8, 8, 1)]
void CSMain(uint3 id : SV_DispatchThreadID)
{
    uint w, h;
    Dst.GetDimensions(w, h);
    if (id.x >= w || id.y >= h) return;
    float2 uv = (float2(id.xy) + 0.5) / float2(w, h);
    Dst[id.xy] = Src.SampleLevel(Samp, uv, 0);
}
";

    public int Accumulated { get; private set; }
    public bool IsAvailable => _duplication != null;
    public bool InitFailed => _initFailed;
    public string Error { get; private set; }

    /// <summary>无新画面或采集失败时返回 false。仅在 HasBase 为真时重用上一次底图。</summary>
    internal bool TryGrabFrame(MonitorInfo monitor, int outW, int outH, DibSurface target, int waitMs, out double copyMs)
    {
        SourceTick = 0;
        copyMs = 0;
        Accumulated = 0;
        if (monitor == null || outW <= 0 || outH <= 0) return false;

        if (_monitorKey != monitor.DeviceName) _initFailed = false;
        if (_duplication == null || !string.Equals(_monitorKey, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
        {
            Reset();
            if (!TryInit(monitor)) return false;
        }

        Resource resource = null;
        Texture2D texture = null;
        bool acquired = false;
        try
        {
            var result = _duplication.TryAcquireNextFrame(waitMs, out var frameInfo, out resource);
            if (!result.Success)
            {
                if (result.Code == SharpDX.DXGI.ResultCode.WaitTimeout.Code) return false;
                Reset();
                Error = UiLanguage.T("DXGI 暂时不可用");
                return false;
            }

            acquired = true;
            Accumulated = frameInfo.AccumulatedFrames;
            SourceTick = frameInfo.LastPresentTime;
            texture = resource.QueryInterface<Texture2D>();
            var desc = texture.Description;
            var sw = Stopwatch.StartNew();
            EnsureStaging(outW, outH);

            if (desc.Width == outW && desc.Height == outH)
            {
                _context.CopyResource(texture, _stagingFrame);
            }
            else
            {
                Scale(texture, outW, outH);
                _context.CopyResource(_scaled, _stagingFrame);
            }

            texture.Dispose();
            texture = null;
            resource.Dispose();
            resource = null;
            // 只释放一次：见 finally 的 acquired 分支。重复 ReleaseFrame 会让
            // Desktop Duplication 状态异常，长时间跑会掉帧/周期性卡顿。

            var box = _context.MapSubresource(_stagingFrame, 0, MapMode.Read, MapFlags.None);
            try { target.CopyFrom(box.DataPointer, box.RowPitch); }
            finally { _context.UnmapSubresource(_stagingFrame, 0); }
            copyMs = sw.Elapsed.TotalMilliseconds;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Reset();
            return false;
        }
        finally
        {
            try { texture?.Dispose(); } catch { }
            try { resource?.Dispose(); } catch { }
            // 只有真正 Acquire 成功过才 ReleaseFrame；WaitTimeout/失败时释放会
            // 返回错误并可能破坏 duplication 状态。
            if (acquired)
            {
                try { _duplication?.ReleaseFrame(); } catch { }
            }
        }
    }

    internal bool HasBase(int width, int height) =>
        _stagingFrame != null && _frameW == width && _frameH == height;

    internal bool TryRenderLastFrame(DibSurface target)
    {
        if (!HasBase(target.Image.Width, target.Image.Height)) return false;
        try
        {
            var box = _context.MapSubresource(_stagingFrame, 0, MapMode.Read, MapFlags.None);
            try { target.CopyFrom(box.DataPointer, box.RowPitch); }
            finally { _context.UnmapSubresource(_stagingFrame, 0); }
            return true;
        }
        catch { Reset(); return false; }
    }

    private bool TryInit(MonitorInfo monitor, bool forVideo = false)
    {
        if (_initFailed) return false;
        try
        {
            // Locate the requested output on its actual adapter. Never mirror the
            // first physical display as a substitute for a virtual display.
            using (var factory = new Factory1())
            {
                for (int i = 0; i < factory.GetAdapterCount1() && _duplication == null; i++)
                {
                    using var adapter = factory.GetAdapter1(i);
                    for (int j = 0; j < adapter.GetOutputCount(); j++)
                    {
                        using var output = adapter.GetOutput(j);
                        var desc = output.Description;
                        if (!string.Equals(desc.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase)) continue;
                        if (desc.Rotation != DisplayModeRotation.Identity && desc.Rotation != DisplayModeRotation.Unspecified)
                            throw new NotSupportedException(UiLanguage.T("旋转屏使用 GDI 保持方向正确"));
                        var flags = DeviceCreationFlags.BgraSupport;
                        if (forVideo && adapter.Description.VendorId is 0x8086 or 0x10de)
                            flags |= DeviceCreationFlags.VideoSupport;
                        _device = new Device(adapter, flags);
                        _context = _device.ImmediateContext;
                        using var output1 = output.QueryInterface<Output1>();
                        _duplication = output1.DuplicateOutput(_device);
                        break;
                    }
                }
            }
            if (_duplication == null) throw new InvalidOperationException(UiLanguage.T("目标显示器不支持 DXGI 采集"));

            _monitorKey = monitor.DeviceName;
            Error = null;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Reset();
            _initFailed = true;
            // The video path owns the retry schedule. Do not mask an access
            // loss during DuplicateOutput as a permanently unsupported GPU.
            if (forVideo && ex is SharpDXException dx)
                throw new DesktopCaptureException("init", dx.ResultCode.Code, dx);
            return false;
        }
    }

    private void EnsureStaging(int width, int height)
    {
        if (HasBase(width, height)) return;
        _stagingFrame?.Dispose();
        _stagingFrame = null;
        _stagingFrame = new Texture2D(_device, new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Staging,
            BindFlags = BindFlags.None,
            CpuAccessFlags = CpuAccessFlags.Read,
            OptionFlags = ResourceOptionFlags.None
        });
        _frameW = width;
        _frameH = height;
    }

    private void Scale(Texture2D texture, int width, int height)
    {
        EnsureScaled(width, height);
        using var srv = new ShaderResourceView(_device, texture);
        _context.ComputeShader.Set(_scaleShader);
        _context.ComputeShader.SetShaderResource(0, srv);
        _context.ComputeShader.SetSampler(0, _sampler);
        _context.ComputeShader.SetUnorderedAccessView(0, _scaledUav);
        _context.Dispatch((width + 7) / 8, (height + 7) / 8, 1);
        _context.ComputeShader.SetUnorderedAccessView(0, null);
        _context.ComputeShader.SetShaderResource(0, null);
    }

    private Texture2D _videoFrame;
    private readonly RawRect[] _dirty = new RawRect[128];
    private readonly OutputDuplicateMoveRectangle[] _moves = new OutputDuplicateMoveRectangle[128];
    private int _dirtyCount;
    private bool _scaledVideo;
    internal Texture2D VideoFrame => _scaledVideo ? _scaled : _videoFrame;
    internal long SourceTick { get; private set; }
    internal bool HasVideoFrame { get; private set; }
    internal bool? SeparatePointer { get; private set; }

    internal GpuEncoder StartVideo(MonitorInfo monitor, int width, int height, int fps, int quality)
    {
        Reset();
        _initFailed = false;
        if (!TryInit(monitor, true)) throw new InvalidOperationException("DXGI init");
        return new GpuEncoder(_device, width, height, fps, quality);
    }

    // Retain a GPU-owned clean frame for static desktop refreshes. Release
    // each duplication surface once, before waiting for encoding or USB.
    internal bool CaptureVideo(int width, int height, int waitMs, bool inspectDamage, out double copyMs, out double ageMs)
    {
        SourceTick = 0;
        _dirtyCount = 0;
        copyMs = ageMs = 0;
        var result = _duplication.TryAcquireNextFrame(waitMs, out var info, out var resource);
        if (!result.Success)
        {
            resource?.Dispose();
            if (result.Code == SharpDX.DXGI.ResultCode.WaitTimeout.Code) return false;
            throw new DesktopCaptureException("acquire", result.Code);
        }
        try
        {
            Accumulated = info.AccumulatedFrames;
            if (info.LastMouseUpdateTime != 0) SeparatePointer = info.PointerPosition.Visible;
            if (HasVideoFrame && info.LastPresentTime == 0 && Accumulated == 0) return false;
            long start = Stopwatch.GetTimestamp();
            if (info.LastPresentTime > 0 && info.LastPresentTime <= start)
            {
                SourceTick = info.LastPresentTime;
                ageMs = Stopwatch.GetElapsedTime(info.LastPresentTime, start).TotalMilliseconds;
            }
            using var source = resource.QueryInterface<Texture2D>();
            var desc = source.Description;
            if (desc.Format != Format.B8G8R8A8_UNorm) throw new NotSupportedException("DXGI BGRA");
            if (desc.Width == width && desc.Height == height)
            {
                _videoFrame ??= new Texture2D(_device, new Texture2DDescription {
                    Width = width, Height = height, MipLevels = 1, ArraySize = 1,
                    Format = Format.B8G8R8A8_UNorm, SampleDescription = new SampleDescription(1, 0),
                    Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
                });
                if (inspectDamage && info.TotalMetadataBufferSize is > 0 and <= 2048)
                {
                    try
                    {
                        _duplication.GetFrameMoveRects(_moves.Length * 24, _moves, out int moves);
                        if (moves == 0)
                        {
                            _duplication.GetFrameDirtyRects(_dirty.Length * 16, _dirty, out int bytes);
                            if (bytes > 0 && (bytes % 16) == 0 && bytes <= _dirty.Length * 16)
                                _dirtyCount = bytes / 16;
                        }
                    }
                    catch (SharpDXException) { _dirtyCount = 0; }
                }
                // The surface owned by this session already contains the last
                // desktop. With complete dirty metadata and no moves, a single
                // GPU region copy preserves its exact current contents.
                if (HasVideoFrame && !_scaledVideo && TryDamageBounds(width, height, out var region))
                    _context.CopySubresourceRegion(source, 0, region, _videoFrame, 0, region.Left, region.Top, 0);
                else
                    _context.CopyResource(source, _videoFrame);
                _scaledVideo = false;
            }
            else
            {
                Scale(source, width, height);
                // The scaler already owns a BGRA texture. Read it in place and
                // avoid an extra full-frame copy on both discrete and UMA GPUs.
                _scaledVideo = true;
            }
            copyMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            HasVideoFrame = true;
            return true;
        }
        finally
        {
            resource?.Dispose();
            _duplication.ReleaseFrame();
        }
    }

    private bool TryDamageBounds(int width, int height, out ResourceRegion region)
    {
        region = default;
        if (_dirtyCount <= 0) return false;
        int left = width, top = height, right = 0, bottom = 0;
        for (int i = 0; i < _dirtyCount; i++)
        {
            var r = _dirty[i];
            if (r.Left < 0 || r.Top < 0 || r.Right > width || r.Bottom > height ||
                r.Right <= r.Left || r.Bottom <= r.Top) return false;
            left = Math.Min(left, r.Left);
            top = Math.Min(top, r.Top);
            right = Math.Max(right, r.Right);
            bottom = Math.Max(bottom, r.Bottom);
        }
        if ((right - left) * (bottom - top) > width * height / 8) return false;
        region = new ResourceRegion(left, top, 0, right, bottom, 1);
        return true;
    }

    internal bool ReadDelta(DeltaRegion delta, int width, int height)
    {
        if (_dirtyCount == 0) return false;
        for (int i = 0; i < _dirtyCount; ++i)
        {
            var r = _dirty[i];
            if (r.Left < 0 || r.Top < 0 || r.Right > width || r.Bottom > height ||
                r.Right <= r.Left || r.Bottom <= r.Top ||
                !delta.Include(System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom))) return false;
        }
        var area = delta.Area;
        // Avoid mapping a full 16 MB desktop for a few updated glyphs.
        // Reuse this staging surface until the cumulative rectangle grows.
        if (_stagingFrame == null || _frameW < area.Width || _frameH < area.Height)
            EnsureStaging((area.Width + 63) & ~63, (area.Height + 15) & ~15);
        var box = new ResourceRegion(area.Left, area.Top, 0, area.Right, area.Bottom, 1);
        _context.CopySubresourceRegion(VideoFrame, 0, box, _stagingFrame, 0, 0, 0, 0);
        // Submit the small staging copy before the CPU needs its result.
        // Keep this explicit flush off the full-frame video path.
        _context.Flush();
        var mapped = _context.MapSubresource(_stagingFrame, 0, MapMode.Read, MapFlags.None);
        try { delta.ReadPixels(mapped.DataPointer, mapped.RowPitch); }
        finally { _context.UnmapSubresource(_stagingFrame, 0); }
        return delta.Compress();
    }

    private void EnsureScaled(int width, int height)
    {
        if (_scaled != null && _scaledW == width && _scaledH == height) return;
        try { _scaledUav?.Dispose(); } catch { }
        try { _scaled?.Dispose(); } catch { }
        _scaledW = width;
        _scaledH = height;
        if (_scaleShader == null)
        {
            using var compile = ShaderBytecode.Compile(ScaleShaderSource, "CSMain", "cs_5_0",
                ShaderFlags.OptimizationLevel3, EffectFlags.None);
            if (compile.Bytecode == null) throw new InvalidOperationException(UiLanguage.T("缩放着色器编译失败"));
            _scaleShader = new ComputeShader(_device, compile.Bytecode);
            _sampler = new SamplerState(_device, new SamplerStateDescription
            {
                Filter = Filter.MinMagMipLinear,
                AddressU = TextureAddressMode.Clamp,
                AddressV = TextureAddressMode.Clamp,
                AddressW = TextureAddressMode.Clamp,
                MinimumLod = 0,
                MaximumLod = float.MaxValue
            });

        }
        _scaled = new Texture2D(_device, new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.ShaderResource | BindFlags.UnorderedAccess,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.None
        });
        _scaledUav = new UnorderedAccessView(_device, _scaled);
    }

    public void Reset()
    {
        HasVideoFrame = false;
        _scaledVideo = false;
        SeparatePointer = null;
        _videoFrame?.Dispose();
        _videoFrame = null;
        try { _stagingFrame?.Dispose(); } catch { }
        _stagingFrame = null;
        try { _scaledUav?.Dispose(); } catch { }
        _scaledUav = null;
        try { _scaled?.Dispose(); } catch { }
        _scaled = null;
        try { _scaleShader?.Dispose(); } catch { }
        _scaleShader = null;
        try { _sampler?.Dispose(); } catch { }
        _sampler = null;
        try { _duplication?.Dispose(); } catch { }
        _duplication = null;
        try { _context?.Dispose(); } catch { }
        _context = null;
        try { _device?.Dispose(); } catch { }
        _device = null;
        _frameW = _frameH = 0;
        _monitorKey = null;
    }

    public void Dispose() => Reset();
}
