using System.Diagnostics;
using System.Drawing.Imaging;
using System.Buffers.Binary;
using PadScreen;
using SharpDX.Direct3D11;
using Gpu = SharpDX.Direct3D11.Device;
using Format = SharpDX.DXGI.Format;

// Opt-in: only creates new synthetic GPU textures. No desktop access or
// screen-mode changes. Run on an AMD GPU with the AMF runtime installed.
class Test
{
    internal static Texture2D Image(Gpu device, int width, int height, int index)
    {
        using var bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb);
        using (var g = Graphics.FromImage(bitmap))
        {
            g.Clear(Color.FromArgb(250, 250, 250));
            for (int y = 0; y < height; y += 46)
                for (int x = 0; x < width; x += 400)
                    g.DrawString($"PadScreen 0123   {x}, {y}", SystemFonts.DefaultFont, Brushes.Black, x, y);
            g.FillRectangle(index % 2 == 0 ? Brushes.Red : Brushes.Blue, 0, 0, 128, 128);
            g.FillRectangle(Brushes.Lime, width - 128, height - 128, 128, 128);
            g.FillRectangle(Brushes.Black, width / 2 + (index % 16) * 25, 0, 32, height);
        }
        var bits = bitmap.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.ReadOnly, bitmap.PixelFormat);
        try
        {
            return new Texture2D(device, new Texture2DDescription {
                Width = width, Height = height, MipLevels = 1, ArraySize = 1,
                Format = Format.B8G8R8A8_UNorm, SampleDescription = new SharpDX.DXGI.SampleDescription(1, 0),
                Usage = ResourceUsage.Default, BindFlags = BindFlags.ShaderResource | BindFlags.RenderTarget
            }, new SharpDX.DataRectangle(bits.Scan0, bits.Stride));
        }
        finally { bitmap.UnlockBits(bits); }
    }

    static void Main(string[] args)
    {
        using var device = new Gpu(SharpDX.Direct3D.DriverType.Hardware, DeviceCreationFlags.BgraSupport);
        using var dxgi = device.QueryInterface<SharpDX.DXGI.Device>();
        using var adapter = dxgi.Adapter;
        Console.WriteLine("Synthetic BGRA input on " + adapter.Description.Description);
        int width = 2560, height = 1600;
        var frames = Enumerable.Range(0, 8).Select(i => Image(device, width, height, i)).ToArray();
        try
        {
            using var encoder = new GpuEncoder(device, width, height, 60, 66);
            Console.WriteLine("Hardware encoder " + encoder.Name);
            var elapsed = new List<double>();
            int bytes = 0, count = args.Length > 1 ? int.Parse(args[1]) : 160;
            using var fixture = args.Length > 0 && args[0] != "-" ? File.Create(args[0]) : null;
            var prefix = new byte[4];
            for (int i = 0; i < count; i++)
            {
                bool refresh = i % 100 == 0 || i == 5;
                long start = Stopwatch.GetTimestamp();
                int size = encoder.Encode(frames[i % frames.Length], refresh);
                double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (size <= 0 || size > 4 * 1024 * 1024) throw new Exception("Bad AU size " + size);
                if (i >= 10) { elapsed.Add(ms); bytes += size; }
                var data = encoder.Bytes;
                var types = new List<int>();
                for (int j = 2; j < size - 1; ++j)
                    if (data[j] == 1 && data[j-1] == 0 && data[j-2] == 0) types.Add(data[j+1] & 31);
                if (i < 6) Console.WriteLine($"frame={i} NAL={string.Join(',', types)} bytes={size} ms={ms:F2}");
                if (refresh && !(types.Contains(7) && types.Contains(8) && types.Contains(5))) throw new Exception("IDR missing SPS/PPS");
                if (!types.Contains(5) && !types.Contains(1)) throw new Exception("No picture");
                if (i < 6 && fixture != null)
                {
                    BinaryPrimitives.WriteInt32BigEndian(prefix, size);
                    fixture.Write(prefix);
                    fixture.Write(data, 0, size);
                }
            }
            elapsed.Sort();
            Console.WriteLine($"2560x1600 Q66 60fps settings N={elapsed.Count} avg={elapsed.Average():F2}ms p50={elapsed[elapsed.Count/2]:F2}ms p95={elapsed[(elapsed.Count*95-1)/100]:F2}ms p99={elapsed[(elapsed.Count*99-1)/100]:F2}ms avgBytes={bytes/elapsed.Count}");
        }
        finally { foreach (var tex in frames) tex.Dispose(); }
    }
}
