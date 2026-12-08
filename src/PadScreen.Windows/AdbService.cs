using System.Diagnostics;
using System.IO;

namespace PadScreen;

/// <summary>
/// 安卓 USB 直连：Windows 侧执行 adb reverse tcp:PORT tcp:PORT，
/// 安卓端连 127.0.0.1:PORT 即可走 USB，不依赖 Wi-Fi。
/// 手机需要开启“开发者选项 → USB 调试”。
/// </summary>
public static class AdbService
{
    private static string _adbPath;
    private static bool _searched;

    public static string FindAdb()
    {
        if (_searched) return _adbPath;
        _searched = true;
        string[] candidates =
        {
            Path.Combine(AppContext.BaseDirectory, "usb", "adb.exe"),
            Path.Combine(AppContext.BaseDirectory, "tools", "usb", "adb.exe"),
        };
        foreach (var c in candidates)
        {
            if (File.Exists(c)) { _adbPath = c; return c; }
        }
        try
        {
            using var p = Process.Start(new ProcessStartInfo("where", "adb")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                CreateNoWindow = true
            });
            var line = p?.StandardOutput.ReadLine();
            p?.WaitForExit(2000);
            if (!string.IsNullOrWhiteSpace(line) && File.Exists(line.Trim()))
            {
                _adbPath = line.Trim();
                return _adbPath;
            }
        }
        catch { }
        return null;
    }

    /// <summary>返回给界面显示的状态文本；失败原因也返回中文说明。</summary>
    public static string EnsureReverse(int port)
    {
        string adb = FindAdb();
        if (adb == null) return "未检测到 adb（USB 调试工具），安卓 USB 需手动配置";
        try
        {
            var psi = new ProcessStartInfo(adb, $"reverse tcp:{port} tcp:{port}")
            {
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true
            };
            using var p = Process.Start(psi);
            string output = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            if (!p.WaitForExit(6000)) { try { p.Kill(); } catch { } return "adb 无响应"; }
            string trimmed = output.Trim();
            if (string.IsNullOrEmpty(trimmed) && p.ExitCode == 0)
                return "安卓 USB 已就绪（adb reverse " + port + "）";
            if (trimmed.Contains("no devices", System.StringComparison.OrdinalIgnoreCase) ||
                trimmed.Contains("not found", System.StringComparison.OrdinalIgnoreCase) && trimmed.Contains("device", System.StringComparison.OrdinalIgnoreCase))
                return "未检测到安卓设备（开启 USB 调试后重插）";
            if (p.ExitCode != 0 || trimmed.Contains("error", System.StringComparison.OrdinalIgnoreCase))
            {
                string first = trimmed.Split('\n')[0].Trim();
                return "adb：" + (first.Length > 60 ? first.Substring(0, 60) : first);
            }
            return "安卓 USB 已就绪（adb reverse " + port + "）";
        }
        catch (System.Exception ex)
        {
            return "adb 启动失败：" + ex.Message;
        }
    }
}
