using System.Net;
using System.Net.Sockets;
using System.Reflection;
using PadScreen;
class Test {
 static void Main(){
 GpuRouteTests.Run();

 using var capture=new CaptureEngine();
 var server=new WebServer(capture,null);
 using var listener=new TcpListener(IPAddress.Loopback,0);
 listener.Start();
 using var c=new TcpClient("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port);
 using var peer=listener.AcceptTcpClient();
 var session=new ClientSession(server,peer);
 const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
 void Call(string name)=>typeof(ClientSession).GetMethod(name,flags).Invoke(session,null);
 foreach(string field in new[]{"_running","_webSocket"})typeof(ClientSession).GetField(field,flags).SetValue(session,true);
 Call("StartSender");
 new Thread(()=>Call("ReadFrames")) { IsBackground=true }.Start();
 var s=c.GetStream();s.ReadTimeout=1500;
 byte[] Read(int size){var a=new byte[size];s.ReadExactly(a);return a;}
 void Send(byte n)=>session.EnqueueFrame(new byte[]{n},1);
 byte[] Receive(byte n){
 var h=Read(3);if(h[0]!=130||h[1]!=1||h[2]!=n)throw new Exception("wrong frame");
 var ping=Read(10);if(ping[0]!=137)throw new Exception("ping");
 ping[0]=138;return ping;
 }
 Send(1);var ack=Receive(1);
 Send(2);Receive(2);
 for(byte i=3;i<=100;i++)Send(i);
 Thread.Sleep(60);
 if(c.Available!=0)throw new Exception("backlog");
 s.Write(ack);Receive(100);
 Console.WriteLine("WS: 1,2 then latest 100, no stale frames");
 var timing=new FrameWindow();
 timing.Sent();timing.Sent();timing.Ack(1);timing.Ack(2);
 if(!timing.TakeTiming().Contains("ackSamples=2") || !timing.TakeTiming().Equals("ackSamples=0")) throw new Exception("ack sample counters");
 Console.WriteLine("Ack sampling passed");
 var cadence=UsbTransport.Cadence(new double[]{16.4,25,26,15,80,500},5);
 if(!cadence.Contains("sendOver25=2") || !cadence.Contains("sendMax=80.00") ||
    UsbTransport.Cadence(Array.Empty<double>(),0)!="sendSamples=0")throw new Exception("Send cadence "+cadence);
 var trace=new FrameWindow(true,true);
 long tick=System.Diagnostics.Stopwatch.GetTimestamp();
 long source=tick-System.Diagnostics.Stopwatch.Frequency/100;
 var legacySource=new FrameWindow();
 if(legacySource.Sent(source)!=1 || legacySource.SourceTime(1)!=source || legacySource.SourceTime(2)!=0)
    throw new Exception("legacy source timing");
 for(int i=0;i<128;i++)legacySource.Sent();
 if(legacySource.SourceTime(1)!=0)throw new Exception("reused source timing");
 trace.Sent(source); trace.Presented(1,6.5);
 trace.Ack(1); trace.Presented(99,6.5);
 trace.Presented(1,double.NaN); trace.Presented(1,-9);
 trace.Presented(1,6.5); trace.Presented(1,7.5);
 trace.DisplayRate(59.92);trace.DisplayRate(-1);trace.DisplayRate(double.PositiveInfinity);
 string sample=trace.TakeTiming();
 if(!sample.Contains("displayFps=59.9"))throw new Exception("Presentation rate was lost");
 if(!sample.Contains("videoSamples=1 ")||!sample.Contains("rxMetalP50=6.50")||
    !sample.Contains("sourceMetalLo50=")||!sample.Contains("sourceMetalHi50="))throw new Exception("invalid timing "+sample);
 if(!trace.TakeTiming().Equals("ackSamples=0")) throw new Exception("stale timing");
 trace.Sent();trace.Ack(2);trace.Presented(2,1);
 if(trace.TakeTiming().Contains("videoSamples")) throw new Exception("stale source");
 Console.WriteLine("Matched capture, receipt and presentation timing passed");
 var win=new FrameWindow();win.Sent();win.Sent();win.Ack(99);
 if(!win.Full)throw new Exception("unexpected ACK");
 Thread.Sleep(550);
 if(win.Full || win.Active || new FrameWindow(false).Active)throw new Exception("fallback");
 Console.WriteLine("Timeout fallback and legacy mode passed");
 foreach(bool enhanced in new[]{false,true}){
 using var tablet=new TcpClient("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port);
 using var winSock=listener.AcceptTcpClient();
 var usb=new UsbTransport(server,capture,null);
 var type=usb.GetType();
 object Invoke(string name,params object[] args)=>type.GetMethod(name,flags).Invoke(usb,args);
 void Field(string name,object value)=>type.GetField(name,flags).SetValue(usb,value);
 var wire=tablet.GetStream();wire.ReadTimeout=1800;
 var pc=winSock.GetStream();
 Field("_stream",pc);
 void Json(string str){var bytes=System.Text.Encoding.UTF8.GetBytes(str);wire.Write(new byte[]{1,0,0,0,(byte)bytes.Length});wire.Write(bytes);}
 Json(enhanced?"""{"t":"usb_ready","frameAck":true}""":"""{"t":"usb_ready"}""");
 if(!(bool)Invoke("WaitForUsbReady")||pc.ReadTimeout!=-1)throw new Exception("handshake");
 Field("_running",true);Field("_connected",true);
 new Thread(()=>Invoke("SenderLoop",0)){IsBackground=true}.Start();
 void Video(byte n)=>Invoke("OnFrame",new FramePacket(new byte[]{n},1,1,1,n,0));
 void Check(byte n){var buf=new byte[6];wire.ReadExactly(buf);if(buf[0]!=2||buf[5]!=n)throw new Exception("USB frame");}
 Video(1);Check(1);Video(2);Check(2);
 if(enhanced){
 for(byte i=3;i<=100;i++)Video(i);
 Thread.Sleep(70);if(tablet.Available!=0)throw new Exception("USB queued");
 Invoke("HandleInput","""{"t":"frameAck","n":1}""");Check(100);
 }else{Thread.Sleep(3000);Video(3);Check(3);}
 Field("_connected",false);Field("_running",false);
 Console.WriteLine("USB passed enhanced="+enhanced);
 }
 CheckLowLatency(listener,server,capture);
 CheckLateDisconnect(server);
 CheckPatchPerformance();
 CheckLogBackpressure();
 CheckDisplayReadings();
 CheckVideoCadence();
 CheckVideoRecovery();
 CheckNegotiatedRate();
 CheckAdaptiveVideo();
 }
 static void CheckNegotiatedRate() {
  foreach(var (request,source,panel,expected) in new[]{
    (120,60,60,60),(120,120,60,60),(120,120,120,120),(90,120,120,90),
    (60,120,120,60),(120,0,60,60),(120,0,0,120),(120,60,0,60),
    (120,59,120,60),(60,59,60,60),(120,119,120,120),(24,60,60,24)}) {
    if (VideoCadence.Limit(request,source,panel)!=expected) throw new Exception("Wrong negotiated rate "+(request,source,panel));
  }
  var meter=new FrameWindow(true,true);
  meter.Sent();meter.Ack(1);
  meter.DisplayRate(59.7,ticks:60,skipped:1,waitMs:0.4,mode:"direct",toCommit:0.85,toPresent:12.5,late:1);
  var line=meter.TakeTiming();
  if (!line.Contains("renderMode=direct")||!line.Contains("decodeCommit=0.85")||!line.Contains("commitDisplay=12.50")||
      !line.Contains("displayOver25=1"))throw new Exception("Bad stage measurements "+line);
  if (meter.TakeFeedback() is not { Samples:1, Skipped:1 } || meter.TakeFeedback()!=null)
    throw new Exception("Reused or absent link feedback");
  meter.DisplayRate(60,mode:"bogus extra=1",toCommit:-0.1,toPresent:double.NaN,late:999999);
  line=meter.TakeTiming();
  if(line.Contains("renderMode")||line.Contains("decodeCommit")||line.Contains("commitDisplay")||line.Contains("displayOver"))
    throw new Exception("Untrusted diagnostic values");
  Console.WriteLine("Negotiated 60/120 limits, stage measurements and one-shot feedback passed");
 }
 static void CheckAdaptiveVideo() {
  var policy=new VideoBitrate();
  const int max=71000000,min=39321600;
  long now=1000;
  int Next(double ack=11,int skipped=6,int full=58,bool enabled=true,long age=0) {
    now+=1000;
    return policy.Adjust(enabled,max,min,60,full,now,new VideoFeedback(58,ack,skipped,now-age));
  }
  for(int i=0;i<6;i++)if(Next(full:3)!=max || Next(age:6000)!=max || Next(1,9)!=max)
    throw new Exception("Patches, stale samples or local display misses cut the bitrate");
  if(Next()!=max || Next()>=max)throw new Exception("Jitter filter or pressure detection failed");
  for(int i=0;i<20;i++)if(Next()<min)throw new Exception("Bitrate floor");
  if(Next()!=min)throw new Exception("Sustained pressure did not reach the floor");
  for(int i=0;i<3;i++)if(Next(2,0)!=min)throw new Exception("Oscillating rate");
  for(int i=0;i<30;i++)Next(2,0);
  if(Next(2,0)!=max)throw new Exception("Recovery to requested quality");
    for(int i=0;i<8;i++)Next();
    if(Next(2,0,1)!=min)throw new Exception("A single patch cannot reset rate control");
    for(int i=0;i<15;i++)Next(2,0,1);
    if(Next(2,0,1)!=max)throw new Exception("Quality stuck low after switching to patches");
  Next();Next();
  if(Next(enabled:false)!=max)throw new Exception("Disabled auto quality lost user's bitrate");
  Console.WriteLine("Adaptive AVC bitrate guard, pressure, floor, recovery and opt-out passed");
 }
 static void CheckVideoRecovery() {
  var loss = new DesktopCaptureException("acquire", -2005270490);
  if (!VideoRecovery.CanRetry(loss) || loss.Message != "DXGI acquire -2005270490" ||
      !VideoRecovery.CanRetry(new DesktopCaptureException("init", unchecked((int)0x80070005))) ||
      !VideoRecovery.CanRetry(new TimeoutException()) ||
      VideoRecovery.CanRetry(new DesktopCaptureException("acquire", unchecked((int)0x887A0001))) ||
      VideoRecovery.CanRetry(new NotSupportedException()) || VideoRecovery.CanRetry(new InvalidOperationException()))
      throw new Exception("Incorrect classification of desktop duplication failures");
  var desktop = new VideoRecovery();
  desktop.Failed(100, VideoRecovery.CanRetry(loss));
  if (desktop.Ready(1599) || !desktop.Ready(1600)) throw new Exception("ACCESS_LOST did not retry");
  desktop.Failed(1600, VideoRecovery.CanRetry(new DesktopCaptureException("init", -2005270490)));
  if (desktop.Ready(6599) || !desktop.Ready(6600)) throw new Exception("Desktop rebuild stopped retrying");
  desktop.Succeeded(6600);
  desktop.Succeeded(16600);
  if (desktop.Active) throw new Exception("Desktop recovery did not settle");
  Console.WriteLine("PASS: DXGI access loss, failed reinitialization and recovery on unchanged settings");
  var retry = new VideoRecovery();
  if (!retry.Ready(0)) throw new Exception("Blocked initial AVC startup");
  long now=500;
  foreach (int delay in new[] {1500,5000,15000,60000,60000}) {
   retry.Failed(now,transient:true);
   if (retry.Ready(now+delay-1) || !retry.Ready(now+delay)) throw new Exception("Unsafe hardware retry interval");
   now+=delay;
   retry.Succeeded(now);
   now+=1200;
  }
  retry.Succeeded(now+11000);
  retry.Failed(now+11500,transient:true);
  if (!retry.Ready(now+13000)) throw new Exception("A healthy run did not reset the retry interval");
  retry.Failed(now+13500,transient:false);
  if (retry.Ready(now+10000000))throw new Exception("Repeated initialization of an unsupported device");
  try { GpuEncoder.CheckOutput(-999); throw new Exception("Ignored output timeout"); }
  catch (TimeoutException) {}
  try { GpuEncoder.CheckOutput(-901); throw new Exception("Ignored AMF failure"); }
  catch (InvalidOperationException) {}
  Console.WriteLine("AMF output timeout, bounded retry and permanent failure rules passed");
 }
 static void CheckDisplayReadings() {
  var stream = new FrameWindow(true, true);
  if(stream.CurrentDisplayRate(5000) != null) throw new Exception("No initial measurement");
  stream.DisplayRate(30, at:5000, ticks:60, skipped:29, waitMs:8.25);
  var row = stream.TakeTiming();
  if(!row.Contains("displayFps=30.0") || !row.Contains("linkFps=60.0") ||
     !row.Contains("renderSkipped=29") || !row.Contains("renderWait=8.25"))
   throw new Exception("Missing client telemetry: "+row);
  if(stream.CurrentDisplayRate(5800)!=30 || stream.TakeTiming().Contains("displayFps"))
   throw new Exception("Log reads cleared the UI or replayed stale measurements");
  stream.DisplayRate(250, at:6500);
  if(stream.CurrentDisplayRate(6500)!=30 || stream.CurrentDisplayRate(8600)!=null)
   throw new Exception("Old or invalid display feedback visible");
  stream.DisplayRate(0, at:9000);
  if(stream.CurrentDisplayRate(9500)!=0)throw new Exception("Zero displayed frames is a valid reading");
  var jpeg = new FrameWindow();
  jpeg.DisplayRate(59,at:9000);
  if(jpeg.CurrentDisplayRate(9200)!=null)throw new Exception("JPEG was labelled as Metal");
  Console.WriteLine("Independent render rate, expiry, zero and legacy peers passed");
 }
 static void CheckVideoCadence() {
  long hz=System.Diagnostics.Stopwatch.Frequency;
  foreach (var (requested, refresh, expected) in new[] {(60,60,60),(120,60,60),(60,59,60),(120,120,120),(30,30,30)}) {
   var pace = new VideoCadence();
   long now=5*hz, start=now;
   for(int n=0;n<expected*10;n++){
    pace.Acquired(now,requested,refresh);
    // Already-encoded time belongs inside the period.
    now=Math.Max(pace.Deadline,now+hz*6/1000);
   }
   if(Math.Abs(now-start-10*hz)>hz/500) throw new Exception("Wrong budget "+(requested,refresh,now-start));
   now+=hz*2;
   pace.Acquired(now,requested,refresh);
   if(Math.Abs(pace.Deadline-now-hz/expected)>hz/500) throw new Exception("Burst after idle");
  }
  var native = new VideoCadence();
  for(int n=0;n<600;n++){
   long signal=hz+n*hz/60;
   if(native.Deadline>signal)throw new Exception("Pacer blocks a native refresh");
   native.Acquired(signal,60,60);
  }
  Console.WriteLine("Native cadence, virtual bursts, idle reset and 120/60 Hz passed");
 }
 static void CheckLogBackpressure() {
 using var busy = new ManualResetEventSlim();
 using var release = new ManualResetEventSlim();
 using var done = new ManualResetEventSlim();
 int calls=0;
 var log = new DiagnosticLog(line => {
     int k=Interlocked.Increment(ref calls);
     if(k==1) {
         busy.Set();
         release.Wait(4000);
         throw new IOException("Simulated disk failure");
     }
     if(line=="200")done.Set();
 });
 try {
     var task = Task.Run(() => {
         log.Post("first");
         if(!busy.Wait(2000)) throw new Exception("No log writer");
         for(int i=1;i<=200;i++) log.Post(i.ToString());
     });
     if(!task.Wait(2500)||log.Latest!="200"||calls!=1)throw new Exception("Log I/O blocked receiver");
 } finally {release.Set();}
 if(!done.Wait(2500)||calls!=2)throw new Exception("Failed to coalesce logs after a blocked write");
 Console.WriteLine("Blocked diagnostic sink and I/O error left the receiver responsive, latest update retained");
 }
 static void CheckPatchPerformance() {
 var underLoad=new PatchPacer();
 for(int i=0;i<30;i++)underLoad.Observe(2000+17*i,9.5,60,11.8);
 if(!underLoad.Ready(2520))throw new Exception("Cheaper patches were suspended in favor of slower AVC");
 underLoad.Observe(2521,15.4,60,21); underLoad.Observe(2538,15.4,60,21);
 if(underLoad.Ready(2540))throw new Exception("Severely late patches still need a cooldown");
 var pace = new PatchPacer();
 long now = 10_000;
 for(int i=0; i<90; i++) {
     pace.Observe(now, i%20==0?14:1.2, 60);
     if(!pace.Ready(now)) throw new Exception("A single spike disabled patch delivery");
     now += 17;
 }
 foreach(int expected in new[]{160,320,640,1280,2560,5000,5000}) {
     pace.Observe(now,11,60); now+=17;
     if(!pace.Ready(now)) throw new Exception("Spurious cooldown");
     pace.Observe(now,13,60);
     if(pace.Ready(now+expected-1)||!pace.Ready(now+expected)) throw new Exception("Wrong patch backoff");
     now+=expected;
 }
 for(int i=0; i<65; i++){pace.Observe(now,1.5,60); now+=17;}
 pace.Observe(now,12,60); pace.Observe(now+17,11,60);
 if(!pace.Ready(now+177)||pace.Ready(now+176)) throw new Exception("Healthy patches should reset backoff");
 now+=177;
 for(int i=0;i<80;i++) { pace.Observe(now,i%20==0 ? 10 : 2,60); now+=17; }
 pace.Observe(now,12,60); pace.Observe(now+17,12,60);
 if(!pace.Ready(now+177))throw new Exception("Isolated spikes kept the long cooldown alive");
 pace = default;
 pace.Observe(18,7,120); pace.Observe(26,6,120);
 if(pace.Ready(180)) throw new Exception("Refresh-dependent patch budget");
 pace.TooLarge(225);
 if(pace.Ready(1724)||!pace.Ready(1725)) throw new Exception("Noisy patch backoff");
 var noisy = new DeltaRegion(2560,1600);
 if(!noisy.Include(new Rectangle(0,0,512,512))) throw new Exception("Largest legal patch rejected");
 var source = new byte[512*512*4]; new Random(321).NextBytes(source);
 var pin = System.Runtime.InteropServices.GCHandle.Alloc(source,System.Runtime.InteropServices.GCHandleType.Pinned);
 try {
     noisy.ReadPixels(pin.AddrOfPinnedObject(),512*4);
     if(noisy.Compress()||noisy.Length<=DeltaRegion.MaxBytes||noisy.Length>DeltaRegion.MaxBytes*3)
         throw new Exception("Abort noisy patch before compressing the entire region: " + noisy.Length);
     Console.WriteLine($"Incompressible 1 MiB patch abandoned at {noisy.Length} compressed bytes");
     Array.Fill(source,(byte)0x8a);
     noisy.ReadPixels(pin.AddrOfPinnedObject(),512*4);
     if(!noisy.Compress())throw new Exception("Reused patch buffer retained aborted data");
     using var packed = new System.IO.Compression.DeflateStream(new MemoryStream(noisy.Bytes,8,noisy.Length-8),
          System.IO.Compression.CompressionMode.Decompress);
     var received=new byte[source.Length];
     packed.ReadExactly(received);
     if(!source.SequenceEqual(received)||packed.ReadByte()!=-1) throw new Exception("Corrupt multi-part BGRA");
 } finally {pin.Free();}
 Console.WriteLine("Patch spike recovery, sustained pressure, early compression cutoff and buffer reuse passed");
 }
 static void CheckLateDisconnect(WebServer server) {
 using var engine=new CaptureEngine();
 using var usb=new UsbTransport(server,engine,new InputController{Enabled=false});
 const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
 int closes=0;
 usb.ConnectedChanged+=up=>{if(!up)Interlocked.Increment(ref closes);};
 var drop=typeof(UsbTransport).GetMethod("Disconnect",flags);
 void Mark(int id){
    typeof(UsbTransport).GetField("_generation",flags).SetValue(usb,id);
    typeof(UsbTransport).GetField("_connected",flags).SetValue(usb,true);
    engine.AddClient();
 }
 void Call(int n)=>drop.Invoke(usb,new object[]{n});
 Mark(3);
 Call(2);
 if(!usb.IsConnected || closes!=0)throw new Exception("stale disconnect");
 var runTag=typeof(UsbTransport).GetField("_runId",flags);
 if(runTag==null)throw new Exception("missing restart guard");
 var wake=(AutoResetEvent)typeof(UsbTransport).GetField("_queueSignal",flags).GetValue(usb);
 var running=typeof(UsbTransport).GetField("_running",flags);
 running.SetValue(usb,true);
 var old=new Thread(()=>typeof(UsbTransport).GetMethod("SenderLoop",flags).Invoke(usb,new object[]{0})){IsBackground=true};
 old.Start();
 if(!SpinWait.SpinUntil(()=>(old.ThreadState & System.Threading.ThreadState.WaitSleepJoin)!=0,2000))
    throw new Exception("sender not waiting");
 runTag.SetValue(usb,(int)runTag.GetValue(usb)+1);wake.Set();
 if(!old.Join(1200))throw new Exception("stale sender survived restart");
 running.SetValue(usb,false);
 Parallel.For(0,8,_=>Call(3));
 if(usb.IsConnected||closes!=1)throw new Exception("concurrent disconnect");
 Mark(7);Call(3);
 if(!usb.IsConnected)throw new Exception("old reader closed new socket");
 Call(7);
 Console.WriteLine("Restart, stale reader, concurrent disconnect passed");
 }
 static void CheckLowLatency(TcpListener listener, WebServer server, CaptureEngine capture) {
 var dirty=new DeltaRegion(2560,1600);
 var r=new Rectangle(480,90,320,90);
 if(!dirty.Include(r) || dirty.Area!=r ||
    !dirty.Include(new Rectangle(720,120,200,120))||dirty.Area!=new Rectangle(480,90,440,150))
     throw new Exception("A patch must include ALL changes since last AVC picture");
 if(dirty.Include(new Rectangle(2400,1450,90,30)))throw new Exception("Oversized patch");
 dirty.Clear();
 if(dirty.Include(new Rectangle(-1,0,2,10)) || dirty.Include(new Rectangle(2559,0,3,1)) ||
    dirty.Include(Rectangle.Empty))throw new Exception("Out-of-frame dirty region");
 Console.WriteLine("Cumulative dirty area, cutover and bounds passed");
 var p=UsbPointer.Position(new Rectangle(-2560,200,2560,1600),-1280,1000,32,1);
 if(!p.Pack().SequenceEqual(new byte[]{1,128,0,128,0,3,51}) ||
    UsbPointer.Position(new Rectangle(0,0,2560,1600),2560,100,32,1).Style!=0)
     throw new Exception("Pointer normalization or off-screen cursor");
 if (!GpuEncoder.Supported(2560,1600,60) || GpuEncoder.Supported(2560,1599,60) ||
     GpuEncoder.Supported(4096,4096,60) || GpuEncoder.TargetBits(2560,1600,60,66)!=39321600 ||
     GpuEncoder.TargetBits(2560,1600,60,AppSettings.DefaultQuality)!=33894150)
     throw new Exception("AVC dimensions/bitrate");
 foreach(string caps in new[]{"""{"t":"not_usb_ready"}""", """{"t":"usb_ready","avc":1}""",
 """{"t":"usb_ready","avc":2,"frameAck":true}""", """{"t":"usb_ready","avc":1,"frameAck":true}""",
 """{"t":"usb_ready","avc":1,"frameAck":true,"panelHz":60}""",
 """{"t":"usb_ready","avc":1,"frameAck":true,"panelHz":"60"}""",
 """{"t":"usb_ready","avc":1,"frameAck":true,"panelHz":9999}"""}) {
 using var tablet=new TcpClient("127.0.0.1",((IPEndPoint)listener.LocalEndpoint).Port);
 using var sock=listener.AcceptTcpClient();
 using var transport=new UsbTransport(server,capture,null);
 var type=transport.GetType();
 const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
 object Invoke(string name,params object[] args)=>type.GetMethod(name,flags).Invoke(transport,args);
 void Field(string name,object value)=>type.GetField(name,flags).SetValue(transport,value);
 var wire=tablet.GetStream(); wire.ReadTimeout=1800;
 Field("_stream",sock.GetStream());
 var bytes=System.Text.Encoding.UTF8.GetBytes(caps);
 wire.Write(new byte[]{1,0,0,0,(byte)bytes.Length});wire.Write(bytes);
 bool ok=(bool)Invoke("WaitForUsbReady");
 if(ok==caps.Contains("not_usb"))throw new Exception("bad handshake validation");
 var peer=transport.Video;
 if(peer==null){
     if(caps.Contains("1,\"frameAck\""))throw new Exception("AVC not negotiated");
     continue;
 }
 if(!caps.Contains("1,\"frameAck\""))throw new Exception("AVC negotiated without capability or ACK");
 if(peer.PanelHz!=(caps.Contains("\"panelHz\":60") ? 60 : 0))throw new Exception("Invalid panel rate handshake");
 Field("_running",true);Field("_connected",true);
 var sender=new Thread(()=>Invoke("SenderLoop",0)){IsBackground=true};sender.Start();
 void Check(byte value, byte kind=3){
     var buf=new byte[6]; wire.ReadExactly(buf);
     if(buf[0]!=kind||buf[4]!=1||buf[5]!=value)throw new Exception("USB message order");
 }
 if(!peer.TakeKeyRequest()||peer.TakeKeyRequest())throw new Exception("initial keyframe");
 if(!peer.Post(new byte[]{11},1))throw new Exception("AVC first");Check(11);
 if(!peer.Post(new byte[]{12},1)||peer.CanEncode||peer.Post(new byte[]{13},1))
     throw new Exception("AVC references must never be overwritten");
 Invoke("EnqueueJson","x"); Check((byte)'x',1);
 Invoke("HandleInput","""{"t":"frameAck","n":2}""");
 Thread.Sleep(65); if(tablet.Available!=0)throw new Exception("AVC queued beyond receipt window");
 Invoke("HandleInput","""{"t":"frameAck","n":1}""");Check(12);
 Invoke("HandleInput","""{"t":"avcSync"}""");
 if(!peer.TakeKeyRequest())throw new Exception("missing recovery IDR");
 Invoke("HandleInput","""{"t":"avcOff"}""");
 if(peer.Enabled||peer.Post(new byte[]{14},1))throw new Exception("off ignored");
 Invoke("OnFrame",new FramePacket(new byte[]{15},1,1,1,1,0));
 Invoke("HandleInput","""{"t":"frameAck","n":2}""");Check(15,2);
 Field("_connected",false);Field("_running",false);sender.Join(1000);
 Console.WriteLine("USB AVC: opt-in, bounded receipt, ordered references, control bypass, resync and JPEG fallback passed");
 }
 }
}
