using PadScreen;
using System.Diagnostics;
class Test
{
 static void Main(){
  Native.EnableBestDpiAwareness();
  var m=MonitorService.GetMonitors().First(x=>x.IsPrimary);
  Console.WriteLine($"Screen={m.Bounds.Width}x{m.Bounds.Height} {m.RefreshHz}Hz");
  using var engine=new CaptureEngine(); engine.SetMonitor(m);engine.MaxWidth=4096;
  engine.TargetFps=60;engine.Quality=70;engine.AdaptiveQuality=false;
  long total=0;long seq=0;int errors=0;int invalid=0;int repeated=0;
  engine.Error += e=>{if(Interlocked.Increment(ref errors)<3)Console.WriteLine("error: "+e);};
  engine.FrameReady+=p=>{
    if(p.Length<4 || p.Jpeg[0]!=255 || p.Jpeg[1]!=216 || p.Jpeg[p.Length-2]!=255 || p.Jpeg[p.Length-1]!=217)Interlocked.Increment(ref invalid);
    if(p.Sequence==seq) Interlocked.Increment(ref repeated);
    if(p.Sequence<seq) Interlocked.Increment(ref invalid);
    seq=p.Sequence;
    Interlocked.Increment(ref total);
  };
  for(int round=0;round<2;round++){
   engine.Start();
   foreach(int width in new[]{4096,1920,1280,4096}){
    engine.MaxWidth=width;engine.AddClient();
    long before=Interlocked.Read(ref total);
    Thread.Sleep(1800);
    Console.WriteLine($"width={width} actual={engine.CurrentWidth} delivered={Interlocked.Read(ref total)-before} {engine.EncoderName} {engine.Timing}");
    if(engine.CurrentWidth!=Math.Min(width,m.Bounds.Width)||engine.Backend!="DXGI" || Interlocked.Read(ref total)==before)invalid++;
    engine.RemoveClient();Thread.Sleep(220);
    if(engine.CurrentFps!=0)invalid++;
   }
   engine.Stop();
  }
  Console.WriteLine($"packets={total} repeats={repeated} errors={errors} invalid={invalid}");
  if(errors+invalid>0)Environment.ExitCode=1;
 }
}
