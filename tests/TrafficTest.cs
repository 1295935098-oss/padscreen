using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Buffers.Binary;
using PadScreen;
using SharpDX;
using SharpDX.Direct3D11;
using Gpu=SharpDX.Direct3D11.Device;
using Format=SharpDX.DXGI.Format;
using Resource=SharpDX.DXGI.Resource;
using Bitmap=System.Drawing.Bitmap;

internal sealed class GeneratedFeed : IDisposable
{
    private readonly Texture2D[] textures=new Texture2D[2];
    private int index;
    [DllImport("user32.dll")] static extern IntPtr LoadCursorW(IntPtr inst,IntPtr name);
    static readonly IntPtr pointer=LoadCursorW(IntPtr.Zero,(IntPtr)32512);
    public static bool Cursor(ref Native.CURSORINFO ci){
        ci.hCursor=pointer;ci.flags=Native.CURSOR_SHOWING;
        ci.ptScreenPos.X=300+(int)(Environment.TickCount64%800);ci.ptScreenPos.Y=100;
        return true;
    }
    public GeneratedFeed(Gpu d)
    {
        int w=2240,h=1400;
        for (int j=0;j<2;j++){
            using var src=new Bitmap(w,h,System.Drawing.Imaging.PixelFormat.Format32bppRgb);
            using(var g=Graphics.FromImage(src)){
                g.Clear(System.Drawing.Color.White);
                for(int y=0;y<h;y+=45)for(int x=0;x<w;x+=440)
                    g.DrawString($"Document {x+j}  text {y+j}     A B C",SystemFonts.DefaultFont,System.Drawing.Brushes.Black,x,y);
                g.FillRectangle(j==0?System.Drawing.Brushes.Red:System.Drawing.Brushes.Blue,0,0,100,100);
            }
            var bits=src.LockBits(new System.Drawing.Rectangle(0,0,w,h),System.Drawing.Imaging.ImageLockMode.ReadOnly,src.PixelFormat);
            try {
                textures[j]=new Texture2D(d,new Texture2DDescription{
                    Width=w, Height=h,MipLevels=1,ArraySize=1,Format=Format.B8G8R8A8_UNorm,SampleDescription=new SharpDX.DXGI.SampleDescription(1,0),
                    Usage=ResourceUsage.Default,BindFlags=BindFlags.ShaderResource
                }, new DataRectangle(bits.Scan0,bits.Stride));
            } finally {src.UnlockBits(bits);}
        }
    }
    public Result TryAcquireNextFrame(int wait, out SharpDX.DXGI.OutputDuplicateFrameInformation info, out Resource resource)
    {
        info=default;info.AccumulatedFrames=1;
        resource=textures[index++%2].QueryInterface<Resource>();
        return Result.Ok;
    }
    public void GetFrameMoveRects(int n, SharpDX.DXGI.OutputDuplicateMoveRectangle[] a, out int count) { count = 0; }
    public void GetFrameDirtyRects(int n, SharpDX.Mathematics.Interop.RawRectangle[] a, out int count) { count = 0; }
    public void ReleaseFrame(){}
    public void Dispose(){foreach(var t in textures)t?.Dispose();}
}
class Test
{
    [DllImport("user32.dll")] static extern uint GetGuiResources(IntPtr process,uint flags);
    static void Main(string[] args){
        foreach(var spec in args){
            var a=spec.Split('-');
            int width=int.Parse(a[0]),fps=int.Parse(a[1]),quality=int.Parse(a[2]),duration=int.Parse(a[3]);
            using var engine=new CaptureEngine();
            var server=new WebServer(engine,null);
            var usb=new UsbTransport(server,engine,null);
            engine.SetMonitor(new MonitorInfo{DeviceName="bench",Bounds=new System.Drawing.Rectangle(0,0,2240,1400)});
            engine.MaxWidth=width;engine.TargetFps=fps;engine.Quality=quality;engine.AdaptiveQuality=false;
            int errors=0;
            engine.Error+=s=>{if(Interlocked.Increment(ref errors)==1)Console.WriteLine("ERROR "+s);};
            var captureTimes=new List<double>();var cursors=new List<double>();var encodes=new List<double>();var gaps=new List<double>();
            var clock=Stopwatch.StartNew();
            engine.FrameReady+=f=>{
                if(clock.ElapsedMilliseconds>=1500){
                    captureTimes.Add(f.CopyMs);cursors.Add(f.CursorMs);encodes.Add(f.EncodeMs);
                }
            };
            using var listener=new TcpListener(IPAddress.Loopback,0);listener.Start();
            using var tablet=new TcpClient("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port);
            using var pc=listener.AcceptTcpClient();
            tablet.NoDelay=pc.NoDelay=true;pc.SendBufferSize=128*1024;
            var link=pc.GetStream();var wire=tablet.GetStream();wire.ReadTimeout=3000;
            const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
            object Call(string name,params object[] args)=>typeof(UsbTransport).GetMethod(name,flags).Invoke(usb,args);
            void Set(string name,object value)=>typeof(UsbTransport).GetField(name,flags).SetValue(usb,value);
            void Json(string str){
                var payload=System.Text.Encoding.UTF8.GetBytes(str);var msg=new byte[payload.Length+5];msg[0]=1;
                BinaryPrimitives.WriteInt32BigEndian(msg.AsSpan(1,4),payload.Length);payload.CopyTo(msg,5);wire.Write(msg);
            }
            Set("_stream",link);
            Json("""{"t":"usb_ready","frameAck":true}""");
            if(!(bool)Call("WaitForUsbReady"))throw new Exception("handshake");
            Set("_running",true);Set("_connected",true);
            var sender=new Thread(()=>Call("SenderLoop",0)){IsBackground=true};
            var reader=new Thread(()=>Call("ReadLoop",link,0)){IsBackground=true};
            sender.Start();reader.Start();
            int num=0;int count=0;long sum=0;var header=new byte[5];var data=new byte[4*1024*1024];
            double prev=0;
            int checkpoint=15; int firstGap=0;
            using var self=Process.GetCurrentProcess();
            clock.Restart();engine.AddClient();engine.Start();
            while(clock.Elapsed.TotalSeconds<duration+1.5){
                wire.ReadExactly(header);
                int n=BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(1));wire.ReadExactly(data.AsSpan(0,n));
                if(header[0]!=2 || data[0]!=255||data[1]!=216||data[n-1]!=217||data[n-2]!=255)throw new Exception("bad frame");
                var now=clock.Elapsed.TotalMilliseconds;
                Json("{\"t\":\"frameAck\",\"n\":"+(++num)+"}");
                if(num==1 || num==2){
                    using var b=new Bitmap(new MemoryStream(data,0,n));
                    var c=b.GetPixel(10,10);
                    if(b.Width!=width || b.Height!=width*5/8 || Math.Abs(c.R-c.B)<160)throw new Exception("color or size");
                }
                if(now<1500)continue;
                if(prev!=0)gaps.Add(now-prev);prev=now;
                count++;sum+=n;
                if(now>=1500+1000*checkpoint){
                    var samples=gaps.Skip(firstGap).ToArray();Array.Sort(samples);firstGap=gaps.Count;
                    self.Refresh();
                    if(samples.Length>0)Console.WriteLine($"endSec={checkpoint} fps={1000*samples.Length/samples.Sum():F2} p95={samples[(int)(samples.Length*.95)]:F2} p99={samples[(int)(samples.Length*.99)]:F2} late={samples.Count(x=>x>25)} max={samples.Last():F2} mb={self.WorkingSet64/1048576.0:F1} private={self.PrivateMemorySize64/1048576.0:F1} handles={self.HandleCount} gdi={GetGuiResources(self.Handle,0)} queueDrops={usb.DroppedFrames} {engine.Timing}");
                    checkpoint+=15;
                }
            }
            engine.Stop();Set("_running",false);Set("_connected",false);
            tablet.Close();reader.Join(1500);sender.Join(1200);
            if(engine.Backend!="DXGI" || engine.EncoderName!="TurboJPEG" || errors!=0)throw new Exception("unexpected fallback");
            double P(List<double> l,double f){var sorted=l.Order().ToArray();return sorted[(int)(f*(sorted.Length-1))];}
            Console.WriteLine($"spec={spec} fps={gaps.Count*1000/gaps.Sum():F2} p50={P(gaps,.5):F2} p95={P(gaps,.95):F2} p99={P(gaps,.99):F2} over25={gaps.Count(x=>x>25)*100.0/gaps.Count:F1}% max={gaps.Max():F2} mbps={sum*8/duration/1e6:F1} copy={P(captureTimes,.5):F2} cursor={P(cursors,.5):F2} jpeg={P(encodes,.5):F2} dropped={usb.DroppedFrames} received={count}");
        }
    }
}
