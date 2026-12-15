using System.Drawing;
using System.Text.Json;
using PadScreen;

class Test
{
    static void Assert(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); }
    static JsonElement Json(object obj) => JsonSerializer.SerializeToElement(obj);
    static JsonElement Read(string result) => JsonSerializer.Deserialize<JsonElement>(result);
    static bool Good(JsonElement r) => r.GetProperty("ok").GetBoolean();

    private sealed class ScreenRig : IDisplayModes
    {
        public static MonitorInfo Make(string name, bool primary, string key, int w, int h) =>
            new() { DeviceName=name, VirtualAdapterKey=key, Bounds=new Rectangle(primary?0:2240,0,w,h),
                IsPrimary=primary, AdapterName=key==null?"Monitor":"Parsec", RefreshHz=60 };
        internal MonitorInfo secondary = Make("virtual",false,"P1",1920,1080);
        internal bool fail,unplug;
        internal Action OnApply;
        internal int writes;
        public List<MonitorInfo> Monitors()
        {
            var options = new List<MonitorInfo> { Make("primary", true, null, 2240,1400), Make("external",false,null,1920,1080) };
            if(!unplug) options.Add(secondary);
            return options;
        }
        public ScreenSize[] Available(MonitorInfo m) => !m.IsPrimary && m.VirtualAdapterKey!=null
            ? new[] {new ScreenSize(1920,1080),new ScreenSize(2560,1440),new ScreenSize(2560,1600)}
            : Array.Empty<ScreenSize>();
        public bool Apply(MonitorInfo monitor, ScreenSize target, bool testOnly)
        {
            Assert(!monitor.IsPrimary && monitor.DeviceName=="virtual" && monitor.VirtualAdapterKey=="P1","unsafe mode write");
            if(fail)return false;
            OnApply?.Invoke();
            if(!testOnly) { writes++; secondary=Make("virtual",false,"P1",target.Width,target.Height); }
            return true;
        }
    }

    [STAThread]
    static void Main()
    {
        System.Windows.Forms.Application.SetHighDpiMode(System.Windows.Forms.HighDpiMode.PerMonitorV2);
        var native = new DisplayModes();
        var actual = native.Monitors();
        foreach(var screen in actual)
        {
            var modes = native.Available(screen);
            Console.WriteLine($"{screen.DeviceName} {ScreenSize.Of(screen)} primary={screen.IsPrimary} resizableModes={modes.Length}");
            if (screen.IsPrimary || screen.VirtualAdapterKey==null) Assert(modes.Length==0,"physical screen cap");
            foreach(var mode in modes.Where(m=>m.Width==2560))
            {
                bool accepted = native.Apply(screen,mode,true);
                Console.WriteLine($"CDS_TEST ONLY {mode} {screen.RefreshHz} Hz: {accepted}");
                Assert(accepted,"driver rejected listed mode");
            }
        }
        Assert(actual.Select(m=>m.Bounds).SequenceEqual(native.Monitors().Select(m=>m.Bounds)),"desktop changed");
        var rig = new ScreenRig();
        using var capture = new CaptureEngine();
        capture.SetMonitor(rig.Monitors()[0]);
        using var server = new WebServer(capture,new InputController {Enabled=false}) {Screens=rig};
        var hello=Read(server.BuildHelloJson("ios","usb"));
        Assert(hello.GetProperty("features").GetProperty("displayModes").GetBoolean(),"feature");
        Assert(hello.GetProperty("monitors")[2].GetProperty("modes").GetArrayLength()==3,"catalog");
        JsonElement Edit(object req) => Read(server.ApplyClientSettings(Json(req)));
        JsonElement Resize(int id,string name="virtual",int w=2560,int h=1440,int fromW=1920,int fromH=1080) =>
            Edit(new {t="settings",rid=id,display=name,mode="extend",maxw=4096,fps=120,quality=80,virtualMode=new {w,h,fromW,fromH}});
        Assert(!Good(Resize(1,"primary")) && !Good(Resize(1,"external")) && !Good(Resize(1,"absent")), "protected targets");
        Assert(!Good(Resize(2,w:8000)) && !Good(Resize(3,h:1555)) && !Good(Resize(4,fromW:100)), "invalid sizes");
        Assert(!Good(Edit(new {rid=2,display="virtual",mode="mirror"})),"conflicting mode");
        Assert(rig.writes==0 && server.CurrentMonitor.IsPrimary,"write-free rejection");
        rig.fail=true;
        Assert(!Good(Resize(5)) && server.CurrentMonitor.IsPrimary && rig.writes==0,"driver failure");
        rig.fail=false;
        Assert(Good(Edit(new {mode="extend",display="virtual",maxw=2560})) && server.ExpectedStreamWidth==1920 && rig.writes==0,"legacy cap");
        Assert(Good(Edit(new {mode="mirror"})) && server.CurrentMonitor.IsPrimary,"mirror");
        var ack=Resize(6);
        string token=ack.GetProperty("confirm").GetString();
        Assert(Good(ack) && server.CurrentFps==120 && server.ExpectedStreamWidth==2560 && server.ExpectedStreamHeight==1440,"2560 applied");
        Assert(!Good(Resize(7)), "serial trial");
        Assert(!Good(Read(server.ConfirmDisplay(Json(new{rid=6,confirm=token,w=1920,h=1080})))),"wrong frame");
        Assert(!Good(Read(server.ConfirmDisplay(Json(new{rid=5,confirm=token,w=2560,h=1440})))),"stale confirmation");
        server.ExpireDisplayTrial("old");
        Assert(rig.writes==1,"ignore stale timeout");
        server.ExpireDisplayTrial(token);
        Assert(rig.writes==2 && server.ExpectedStreamWidth==1920 && server.CurrentMaxWidth==2560, "rollback");
        var good=Resize(8,h:1600);
        string key=good.GetProperty("confirm").GetString();
        Assert(Good(Read(server.ConfirmDisplay(Json(new{rid=8,confirm=key,w=2560,h=1600})))),"valid confirm");
        server.ExpireDisplayTrial(key);
        Assert(server.ExpectedStreamHeight==1600 && rig.writes==3,"confirmed retains");
        var capped=Edit(new {rid=81,mode="extend",display="virtual",fps=60,maxw=1920});
        Assert(Good(capped) && capped.GetProperty("w").GetInt32()==1920 && capped.GetProperty("h").GetInt32()==1200
            && capped.GetProperty("sw").GetInt32()==2560 && capped.GetProperty("sh").GetInt32()==1600 && rig.writes==3,"source vs encoder dimensions");
        Assert(Good(Edit(new {rid=9,mode="mirror",display="primary",fps=90,maxw=2560})) && server.ExpectedStreamWidth==2240 && server.CurrentFps==90, "return mirror");
        var moved=Resize(10,fromW:2560,fromH:1600);
        rig.secondary.VirtualAdapterKey="replacement";
        server.ExpireDisplayTrial(moved.GetProperty("confirm").GetString());
        Assert(rig.writes==4,"do not rollback replacement");
        rig.unplug=true;
        Assert(!Good(Resize(11)) && Read(server.CatalogJson()).GetProperty("monitors").GetArrayLength()==2,"removed screen");
        rig.unplug=false;
        rig.secondary=ScreenRig.Make("virtual",false,"P1",1920,1080);
        using var entered=new ManualResetEventSlim();
        using var resume=new ManualResetEventSlim();
        using var published=new ManualResetEventSlim();
        server.UsbConnectedProvider=()=>true;
        server.UsbControl=message=>
        {
            var data=Read(message);
            if (data.GetProperty("t").GetString()=="displays" && data.GetProperty("monitors")[2].GetProperty("h").GetInt32()==1600)
                published.Set();
        };
        rig.OnApply=()=>{ entered.Set(); Assert(resume.Wait(4000),"UI blocked driver during mode switch"); };
        var resize=Task.Run(()=>Resize(12,h:1600));
        try
        {
            Assert(entered.Wait(4000),"mode switch entered");
            Assert(!server.TrySyncMonitors(()=>throw new Exception("stale topology applied")), "nonblocking UI refresh");
            for(int i=0;i<80;i++) server.PublishDisplays();
        }
        finally { resume.Set(); }
        Assert(Good(resize.GetAwaiter().GetResult()) && published.Wait(4000),"fresh catalog after driver returned");
        Assert(server.TrySyncMonitors(()=>{}),"UI refresh resumed");
        rig.OnApply=null;
        server.Dispose();
        Assert(rig.writes==6 && rig.secondary.Bounds.Width==1920 && !Good(Resize(13)), "rollback on exit and no late writes");
        // Keep the real timer running on an isolated fake adapter. No call to
        // ChangeDisplaySettingsExW is made by this part of the test.
        using(var retryCapture=new CaptureEngine())
        using(var timerServer=new WebServer(retryCapture,new InputController {Enabled=false}) { Screens=rig })
        using(var received=new ManualResetEventSlim())
        {
            retryCapture.SetMonitor(rig.secondary);
            retryCapture.MaxWidth=1920;
            timerServer.UsbControl=message=>
            {
                var response=Read(message);
                if(response.GetProperty("t").GetString()=="display_reverted" && response.GetProperty("rid").GetInt32()==14)
                    received.Set();
            };
            var clock=System.Diagnostics.Stopwatch.StartNew();
            var trial=Read(timerServer.ApplyClientSettings(Json(new {rid=14,mode="extend",display="virtual",maxw=2560,
                virtualMode=new {fromW=1920,fromH=1080,w=2560,h=1600}})));
            Assert(Good(trial) && rig.secondary.Bounds.Width==2560 && timerServer.ExpectedStreamHeight==1600,"real timer trial");
            Assert(received.Wait(25000),"real timer failed to fire");
            Assert(clock.ElapsedMilliseconds>=14800 && timerServer.CurrentMaxWidth==1920 && rig.writes==8 &&
                ScreenSize.Of(rig.secondary)==new ScreenSize(1920,1080),"wrong timer rollback");
            Console.WriteLine($"PASS: no-confirmation timeout restored fake 2560x1600 to 1920x1080 after {clock.ElapsedMilliseconds} ms.");
        }
        var flow=new FrameWindow();
        flow.Sent();flow.Sent();Thread.Sleep(530);
        Assert(!flow.Full && !flow.Active,"compat fallback");
        flow.Sent();flow.Ack(3);
        Assert(flow.Active && !flow.Full,"USB ACK recovery");
        Console.WriteLine("PASS: physical/primary guards, catalog refresh during resize, legacy cap, confirmed virtual resize, timeout/exit rollback, stale replies, ACK recovery.");
    }
}
