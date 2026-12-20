using System.Runtime.InteropServices;
using System.Text;
using static PadScreen.UiLanguage;

namespace PadScreen;

internal static class Program
{
    [DllImport("winmm.dll", EntryPoint = "timeBeginPeriod")]
    private static extern uint TimeBeginPeriod(uint milliseconds);

    [DllImport("winmm.dll", EntryPoint = "timeEndPeriod")]
    private static extern uint TimeEndPeriod(uint milliseconds);

    [STAThread]
    private static void Main()
    {
        // 1ms 定时器精度：推流循环按 16/33ms 节拍走，默认 15.6ms 粒度会额外抖动。
        try { TimeBeginPeriod(1); } catch { }
        try { System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency; } catch { }

        // 单实例：双开会让第二个窗口端口被占用、两个 iproxy 抢 18765，
        // 表现成“有时连不上/反复重连”。
        bool isFirst;
        using (var mutex = new System.Threading.Mutex(true, "PadScreen.SingleInstance.v1", out isFirst))
        {
            if (!isFirst)
            {
                UiLanguage.Set(AppSettings.ReadLanguage());
                MessageBox.Show(T("PadScreen 已经在运行。请使用任务栏/托盘里的现有窗口。"), "PadScreen",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            Native.EnableBestDpiAwareness();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }

        Application.ThreadException += delegate (object sender, ThreadExceptionEventArgs e)
        {
            LogFatal(e.Exception);
            MessageBox.Show(T("PadScreen 遇到错误：\r\n") + e.Exception.Message, "PadScreen",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        };
        AppDomain.CurrentDomain.UnhandledException += delegate (object sender, UnhandledExceptionEventArgs e)
        {
            LogFatal(e.ExceptionObject as Exception);
        };

        try
        {
            Application.Run(new MainForm());
        }
        catch (Exception ex)
        {
            LogFatal(ex);
            MessageBox.Show(T("PadScreen 启动失败：\r\n") + ex, "PadScreen",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
        }
        finally
        {
            try { TimeEndPeriod(1); } catch { }
        }
        }
    }

    private static void LogFatal(Exception ex)
    {
        if (ex == null) return;
        string text = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "\r\n" + ex + "\r\n\r\n";
        try
        {
            File.AppendAllText(Path.Combine(AppContext.BaseDirectory, "crash.log"), text, Encoding.UTF8);
        }
        catch { }
        try
        {
            string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PadScreen");
            Directory.CreateDirectory(dir);
            File.AppendAllText(Path.Combine(dir, "error.log"), text, Encoding.UTF8);
        }
        catch { }
    }
}
