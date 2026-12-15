using System.Net;
using System.Net.Sockets;
using System.Reflection;
using PadScreen;
class Test {
 static void Main(){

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
 new Thread(()=>Invoke("SenderLoop")){IsBackground=true}.Start();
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
 }
}
