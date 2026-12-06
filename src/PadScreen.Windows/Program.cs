using System.Text;

namespace PadScreen;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Native.EnableBestDpiAwareness();
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        try { Application.SetHighDpiMode(HighDpiMode.PerMonitorV2); } catch { }

        Application.ThreadException += delegate (object sender, ThreadExceptionEventArgs e)
        {
            LogFatal(e.Exception);
            MessageBox.Show("PadScreen 遇到错误：\r\n" + e.Exception.Message, "PadScreen",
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
            MessageBox.Show("PadScreen 启动失败：\r\n" + ex, "PadScreen",
                MessageBoxButtons.OK, MessageBoxIcon.Error);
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
