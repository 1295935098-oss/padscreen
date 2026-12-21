using System.Net;
using System.Net.Sockets;
using PadScreen;

// tests/run-trust.ps1 installs the loopback-only fixture in a fresh build directory.
class Test
{
    static int Main()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "usb");
        if (!File.Exists(Path.Combine(directory, "fixture-only"))) throw new Exception("Run tests/run-trust.ps1");
        var events = Path.Combine(directory, "attempts.txt");
        using var engine = new CaptureEngine();
        var server = new WebServer(engine, null);
        using var transport = new UsbTransport(server, engine, null);
        int connected = 0;
        transport.ConnectedChanged += value => { if (value) Interlocked.Increment(ref connected); };
        int Attempts() => File.Exists(events) ? File.ReadAllLines(events).Length : 0;
        transport.Start();
        if (!SpinWait.SpinUntil(() => Attempts() > 0, 5000)) throw new Exception("No attempt on the fixture");
        if (transport.IsConnected) throw new Exception("Connected before usb_ready");
        File.WriteAllText(Path.Combine(directory, "trusted"), "");
        if (!SpinWait.SpinUntil(() => transport.IsConnected, 15500))
        {
            Console.Error.WriteLine("FAIL after trust. No usb_ready with " + Attempts() + " attempts. " +
                "Bridge launches: " + File.ReadAllLines(Path.Combine(directory,"starts.txt")).Length);
            return 1;
        }
        var startCount = File.ReadAllLines(Path.Combine(directory,"starts.txt")).Length;
        if (startCount != 2) throw new Exception("Unexpected bridge launches " + startCount);
        Thread.Sleep(8500);
        if (!transport.IsConnected || connected != 1 || File.ReadAllLines(Path.Combine(directory,"starts.txt")).Length!=2)
            throw new Exception("A live USB session was recycled");
        transport.Stop();
        Thread.Sleep(1200);
        if (transport.IsConnected || File.ReadAllLines(Path.Combine(directory,"starts.txt")).Length!=2)
            throw new Exception("Explicit stop was ignored");
        Console.WriteLine("PASS no pre-trust connection, automatic recovery, stable stream and explicit stop");
        return 0;
    }
}
