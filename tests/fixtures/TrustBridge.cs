using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;

// The bridge started before pairing accepts TCP but never forwards usb_ready.
// A fresh instance started after pairing serves a real framed handshake.
class TrustBridge {
    static void Main(string[] args) {
        if(!File.Exists("fixture-only")) return;
        bool trusted = File.Exists("trusted");
        var listener = new TcpListener(IPAddress.Loopback, Int32.Parse(args[0]));
        listener.Start();
        File.AppendAllText("starts.txt", trusted ? "paired\n" : "not-paired\n");
        while(true) using(var client=listener.AcceptTcpClient()){
            File.AppendAllText("attempts.txt", "attempt\n");
            if (!trusted) continue;
            try {
                var stream=client.GetStream();
                byte[] msg=Encoding.UTF8.GetBytes("{\"t\":\"usb_ready\",\"name\":\"iPad\",\"proto\":1}");
                stream.Write(new byte[]{1,0,0,0,(byte)msg.Length},0,5);
                stream.Write(msg,0,msg.Length);
                byte[] block=new byte[4096];
                while(stream.Read(block,0,block.Length)>0) {}
            } catch(IOException) {}
        }
    }
}
