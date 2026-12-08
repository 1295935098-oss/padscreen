using System.Drawing;
using System.Drawing.Imaging;
using System.Diagnostics;
using SharpDX;
using SharpDX.D3DCompiler;
using SharpDX.Direct3D;
using SharpDX.Direct3D11;
using SharpDX.DXGI;
using Device = SharpDX.Direct3D11.Device;
using MapFlags = SharpDX.Direct3D11.MapFlags;
using Resource = SharpDX.DXGI.Resource;

namespace PadScreen;

/// <summary>
/// GPU 桌面复制 + GPU 计算着色器缩放。
/// 输出先进入 stagingBase（干净底图），再 GPU 拷贝到 stagingFrame 供画光标/JPEG；
/// 静态桌面时只做一次 GPU CopyResource，避免每帧 CPU 读回/保存整张底图。
/// 显卡/远程桌面/虚拟屏不支持时 CaptureEngine 自动回退 GDI。
/// </summary>
public sealed class DxgiCapture : IDisposable
{
    private Device _device;
    private DeviceContext _context;
    private OutputDuplication _duplication;
    // 干净底图必须是 Default usage：staging→staging 的 CopyResource 在部分 D3D 驱动上会失败，
    // 一旦失败会退回 GDI（18 FPS），这是“帧率突然下降”的一个隐蔽原因。
    private Texture2D _clean;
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

    public bool IsAvailable => _duplication != null;
    public bool InitFailed => _initFailed;
    public string Error { get; private set; }

    /// <summary>返回 false = 静态桌面暂无新帧，调用方可用 TryRenderLastFrame 复用底图。</summary>
    public bool TryGrabFrame(MonitorInfo monitor, int outW, int outH,
                             out Bitmap frame, out Action release, out double copyMs)
    {
        frame = null;
        release = null;
        copyMs = 0;
        if (monitor == null || outW <= 0 || outH <= 0) return false;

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
            var result = _duplication.TryAcquireNextFrame(4, out var frameInfo, out resource);
            if (!result.Success)
            {
                if (result.Code == SharpDX.DXGI.ResultCode.WaitTimeout.Code) return false;
                Reset();
                Error = "DXGI 暂时不可用";
                return false;
            }

            acquired = true;
            texture = resource.QueryInterface<Texture2D>();
            var desc = texture.Description;
            var sw = Stopwatch.StartNew();
            EnsureStaging(outW, outH);

            if (desc.Width == outW && desc.Height == outH)
            {
                _context.CopyResource(texture, _clean);
            }
            else
            {
                EnsureScaled(outW, outH);
                using (var srv = new ShaderResourceView(_device, texture))
                {
                    _context.ComputeShader.Set(_scaleShader);
                    _context.ComputeShader.SetShaderResource(0, srv);
                    _context.ComputeShader.SetSampler(0, _sampler);
                    _context.ComputeShader.SetUnorderedAccessView(0, _scaledUav);
                    _context.Dispatch((outW + 7) / 8, (outH + 7) / 8, 1);
                    _context.ComputeShader.SetUnorderedAccessView(0, null);
                    _context.ComputeShader.SetShaderResource(0, null);
                }
                _context.CopyResource(_scaled, _clean);
            }

            texture.Dispose();
            texture = null;
            resource.Dispose();
            resource = null;
            // 只释放一次：见 finally 的 acquired 分支。重复 ReleaseFrame 会让
            // Desktop Duplication 状态异常，长时间跑会掉帧/周期性卡顿。

            _context.CopyResource(_clean, _stagingFrame);
            _context.Flush();
            var box = _context.MapSubresource(_stagingFrame, 0, MapMode.Read, MapFlags.None);
            copyMs = sw.Elapsed.TotalMilliseconds;
            frame = new Bitmap(outW, outH, box.RowPitch, PixelFormat.Format32bppRgb, box.DataPointer);
            _frameW = outW;
            _frameH = outH;

            var f = frame;
            release = delegate
            {
                try { f.Dispose(); } catch { }
                try { _context.UnmapSubresource(_stagingFrame, 0); } catch { }
            };
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            try { frame?.Dispose(); } catch { }
            try { if (_stagingFrame != null) _context?.UnmapSubresource(_stagingFrame, 0); } catch { }
            Reset();
            frame = null;
            release = null;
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

    /// <summary>静态桌面：GPU 把干净底图拷到 frame staging，再返回映射 Bitmap（不含旧光标）。</summary>
    public bool TryRenderLastFrame(out Bitmap frame, out Action release)
    {
        frame = null;
        release = null;
        if (_clean == null || _frameW <= 0 || _frameH <= 0) return false;
        try
        {
            EnsureStaging(_frameW, _frameH);
            _context.CopyResource(_clean, _stagingFrame);
            _context.Flush();
            var box = _context.MapSubresource(_stagingFrame, 0, MapMode.Read, MapFlags.None);
            frame = new Bitmap(_frameW, _frameH, box.RowPitch, PixelFormat.Format32bppRgb, box.DataPointer);
            var f = frame;
            release = delegate
            {
                try { f.Dispose(); } catch { }
                try { _context.UnmapSubresource(_stagingFrame, 0); } catch { }
            };
            return true;
        }
        catch
        {
            try { frame?.Dispose(); } catch { }
            try { _context?.UnmapSubresource(_stagingFrame, 0); } catch { }
            frame = null;
            release = null;
            return false;
        }
    }

    private bool TryInit(MonitorInfo monitor)
    {
        if (_initFailed) return false;
        try
        {
            _device = new Device(DriverType.Hardware, DeviceCreationFlags.BgraSupport);
            _context = _device.ImmediateContext;
            using (var dxgiDevice = _device.QueryInterface<SharpDX.DXGI.Device>())
            using (var adapter = dxgiDevice.Adapter)
            {
                Output output = null;
                int count = adapter.GetOutputCount();
                for (int i = 0; i < count; i++)
                {
                    var candidate = adapter.GetOutput(i);
                    if (string.Equals(candidate.Description.DeviceName, monitor.DeviceName, StringComparison.OrdinalIgnoreCase))
                    {
                        if (output != null) output.Dispose();
                        output = candidate;
                        break;
                    }
                    if (output == null) output = candidate;
                    else candidate.Dispose();
                }
                if (output == null) throw new InvalidOperationException("没有可用的显示输出");

                using (var output1 = output.QueryInterface<Output1>())
                {
                    _duplication = output1.DuplicateOutput(_device);
                }
                output.Dispose();
            }

            var compile = ShaderBytecode.Compile(ScaleShaderSource, "CSMain", "cs_5_0",
                ShaderFlags.OptimizationLevel3, EffectFlags.None);
            if (compile.Bytecode == null) throw new InvalidOperationException("缩放着色器编译失败");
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

            _monitorKey = monitor.DeviceName;
            Error = null;
            return true;
        }
        catch (Exception ex)
        {
            Error = ex.Message;
            Reset();
            _initFailed = true;
            return false;
        }
    }

    private void EnsureStaging(int width, int height)
    {
        if (_clean != null && _clean.Description.Width == width && _clean.Description.Height == height) return;
        try { _clean?.Dispose(); } catch { }
        try { _stagingFrame?.Dispose(); } catch { }
        _clean = new Texture2D(_device, new Texture2DDescription
        {
            Width = width,
            Height = height,
            MipLevels = 1,
            ArraySize = 1,
            Format = Format.B8G8R8A8_UNorm,
            SampleDescription = new SampleDescription(1, 0),
            Usage = ResourceUsage.Default,
            BindFlags = BindFlags.None,
            CpuAccessFlags = CpuAccessFlags.None,
            OptionFlags = ResourceOptionFlags.None
        });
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

    private void EnsureScaled(int width, int height)
    {
        if (_scaled != null && _scaledW == width && _scaledH == height) return;
        try { _scaledUav?.Dispose(); } catch { }
        try { _scaled?.Dispose(); } catch { }
        _scaledW = width;
        _scaledH = height;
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
        try { _clean?.Dispose(); } catch { }
        _clean = null;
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
