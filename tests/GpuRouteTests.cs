using System;
using System.Linq;
using PadScreen;

class GpuRouteTests
{
    public static void Run()
    {
        static void Verify(bool condition) { if (!condition) throw new Exception("GPU path regression"); }
        foreach (int vendor in new[] { 0x1002, 0x8086, 0x10de })
        {
            Verify(GpuRoute.PreferAmf(vendor) == (vendor == 0x1002));
            Verify(GpuRoute.MediaName(vendor).EndsWith("-H264"));
        }
        Verify(GpuRoute.MediaName(0x1414) == null && GpuRoute.MediaName(0) == null);
        Verify(GpuRoute.MediaName(0x8086) != GpuRoute.MediaName(0x10de));
        var packets = new AvcHeaders();
        byte[] header = {0,0,0,1,0x67,100,0,42,0,0,1,0x68,9};
        byte[] key = {0,0,1,0x65,3};
        byte[] p = {0,0,0,1,0x41,5};
        byte[] buffer = new byte[96];
        int Frame(byte[] bytes, bool force = false)
        {
            bytes.CopyTo(buffer, 0);
            return packets.Prepare(buffer, bytes.Length, force);
        }
        void Reject(byte[] bytes, bool force = false)
        {
            try { Frame(bytes, force); }
            catch (InvalidOperationException) { return; }
            throw new Exception("Forwarded an invalid H.264 frame");
        }
        Reject(key, true);
        Reject(header);
        Reject(p, true);
        Reject(new byte[] { 0, 1, 0x65, 2 });
        byte[] idr = header.Concat(key).ToArray();
        Verify(Frame(idr, true) == idr.Length);
        Verify(Frame(p) == p.Length);
        Verify(Frame(key, true) == idr.Length && buffer.Take(idr.Length).SequenceEqual(idr));
        Reject(new byte[] {0,0,1,0x67,1,2,3,0,0,1,0x65,7});
        Reject(key.Concat(p).ToArray());
        Reject(new byte[] {0,0,0,1,0xff,1});
        packets = new AvcHeaders();
        packets.Seed(header);
        Verify(Frame(key, true) == idr.Length);
        Console.WriteLine("PASS GPU vendor routing, per-encoder SPS/PPS, forced key frames and invalid packet rejection");
    }
}
