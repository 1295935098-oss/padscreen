using System.Diagnostics;
using Microsoft.Win32;
using static PadScreen.UiLanguage;

namespace PadScreen;

public sealed class VirtualDisplayInfo
{
    public string CommandPath;
    public string ControlPanelPath;
    public bool Installed;
    public string StatusText;
}

public static class VirtualDisplayService
{
    public static VirtualDisplayInfo Detect()
    {
        var info = new VirtualDisplayInfo();
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;

        foreach (var p in new[]
        {
            Path.Combine(baseDir, "vdd", "vdd.exe"),
            Path.Combine(baseDir, "tools", "parsec", "vdd.exe")
        })
        {
            if (File.Exists(p)) { info.CommandPath = p; break; }
        }

        if (info.CommandPath == null)
        {
            foreach (var p in CandidateDirs())
            {
                try
                {
                    string exe = Path.Combine(p, "vdd.exe");
                    if (File.Exists(exe)) { info.CommandPath = exe; break; }
                }
                catch { }
            }
        }

        if (info.ControlPanelPath == null)
        {
            foreach (var p in CandidateDirs())
            {
                try
                {
                    string exe = Path.Combine(p, "ParsecVDisplay.exe");
                    if (File.Exists(exe)) { info.ControlPanelPath = exe; break; }
                }
                catch { }
            }
        }

        info.Installed = info.CommandPath != null || info.ControlPanelPath != null;
        if (info.CommandPath != null)
        {
            var r = Run(info.CommandPath, "-v", 3500);
            info.StatusText = string.IsNullOrWhiteSpace(r.Output) ? "已安装" : r.Output.Trim();
        }
        else if (info.ControlPanelPath != null)
        {
            info.StatusText = "已安装控制面板（vdd 命令行未找到）";
        }
        else
        {
            info.StatusText = "未安装虚拟显示器驱动";
        }
        return info;
    }

    private static IEnumerable<string> CandidateDirs()
    {
        var list = new List<string>();
        string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        string local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        foreach (var root in new[] { pf, pf86 })
        {
            if (string.IsNullOrEmpty(root)) continue;
            list.Add(Path.Combine(root, "ParsecVDisplay"));
            list.Add(Path.Combine(root, "Parsec", "ParsecVDisplay"));
            list.Add(Path.Combine(root, "ParsecVDD"));
        }
        if (!string.IsNullOrEmpty(local))
        {
            list.Add(Path.Combine(local, "Programs", "ParsecVDisplay"));
            list.Add(Path.Combine(local, "ParsecVDisplay"));
        }

        try
        {
            foreach (var keyName in new[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            })
            {
                using (var key = Registry.LocalMachine.OpenSubKey(keyName))
                {
                    if (key == null) continue;
                    foreach (var sub in key.GetSubKeyNames())
                    {
                        using (var subKey = key.OpenSubKey(sub))
                        {
                            if (subKey == null) continue;
                            string name = subKey.GetValue("DisplayName") as string;
                            if (name == null || !name.ToLowerInvariant().Contains("parsec")) continue;
                            string loc = subKey.GetValue("InstallLocation") as string;
                            if (!string.IsNullOrEmpty(loc)) list.Add(loc);
                        }
                    }
                }
            }
        }
        catch { }
        return list.Distinct(StringComparer.OrdinalIgnoreCase);
    }

    public static bool TryAdd(out string message)
    {
        var info = Detect();
        if (info.CommandPath == null)
        {
            if (info.ControlPanelPath != null)
            {
                try
                {
                    Process.Start(new ProcessStartInfo(info.ControlPanelPath) { UseShellExecute = true });
                    message = T("已打开 Parsec 虚拟显示器控制面板。请点 “Add display” 添加一块虚拟屏，然后回到 PadScreen 点刷新。");
                    return false;
                }
                catch (Exception ex)
                {
                    message = T("无法打开控制面板：") + ex.Message;
                    return false;
                }
            }
            message = T("还没有安装虚拟显示器驱动。请先点“安装虚拟显示器”。");
            return false;
        }

        var r = Run(info.CommandPath, "-a", 10000);
        if (r.ExitCode >= 0)
        {
            message = string.Format(T("已添加虚拟显示器（驱动索引 {0}）。Windows 可能需要几秒钟识别它。"), r.ExitCode);
            return true;
        }
        message = T("添加失败：") + (string.IsNullOrWhiteSpace(r.Output) ? T("退出码 ") + r.ExitCode : r.Output.Trim());
        return false;
    }

    public static bool TryRemove(out string message)
    {
        var info = Detect();
        if (info.CommandPath == null)
        {
            message = T("未找到 vdd 命令，无法自动移除。请在 Parsec 控制面板里移除虚拟显示器。");
            return false;
        }
        var r = Run(info.CommandPath, "-r", 8000);
        message = r.ExitCode == 0 ? T("已移除最后添加的虚拟显示器。") : T("移除失败：") + r.Output.Trim();
        return r.ExitCode == 0;
    }

    public static string FindBundledSetup()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        foreach (var p in new[]
        {
            Path.Combine(baseDir, "vdd", "ParsecVDisplay-setup.exe"),
            Path.Combine(baseDir, "tools", "vdd", "ParsecVDisplay-setup.exe"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "..", "tools", "vdd", "ParsecVDisplay-setup.exe"))
        })
        {
            try { if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    public static bool InstallBundled(out string message)
    {
        string setup = FindBundledSetup();
        if (setup == null)
        {
            message = T("安装包内没有找到 vdd/ParsecVDisplay-setup.exe。");
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = setup,
                Arguments = "/S",
                UseShellExecute = true,
                Verb = "runas"
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) { message = T("无法启动虚拟显示器安装程序。"); return false; }
                p.WaitForExit(120000);
            }
            message = T("虚拟显示器驱动安装程序已结束。");
            return true;
        }
        catch (Exception ex)
        {
            message = T("安装虚拟显示器失败：") + ex.Message;
            return false;
        }
    }

    public static string FindInstallScript()
    {
        string baseDir = AppDomain.CurrentDomain.BaseDirectory;
        foreach (var p in new[]
        {
            Path.Combine(baseDir, "install-virtual-display.ps1"),
            Path.Combine(baseDir, "scripts", "install-virtual-display.ps1"),
            Path.GetFullPath(Path.Combine(baseDir, "..", "..", "..", "..", "..", "..", "scripts", "install-virtual-display.ps1"))
        })
        {
            try { if (File.Exists(p)) return p; } catch { }
        }
        return null;
    }

    public static bool LaunchInstaller(out string message)
    {
        string script = FindInstallScript();
        if (script == null)
        {
            message = T("找不到 install-virtual-display.ps1。请从项目的 scripts 目录手动运行它。");
            return false;
        }
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = "-NoProfile -ExecutionPolicy Bypass -File \"" + script + "\"",
                UseShellExecute = true,
                Verb = "runas"
            };
            Process.Start(psi);
            message = T("已启动安装程序，请在 UAC 弹窗中允许管理员权限。安装完成后回到 PadScreen 刷新显示器列表。");
            return true;
        }
        catch (Exception ex)
        {
            message = T("启动安装程序失败：") + ex.Message;
            return false;
        }
    }

    private sealed class RunResult
    {
        public int ExitCode;
        public string Output;
    }

    private static RunResult Run(string exe, string args, int timeoutMs)
    {
        var result = new RunResult { ExitCode = -1, Output = "" };
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
                WindowStyle = ProcessWindowStyle.Hidden
            };
            using (var p = Process.Start(psi))
            {
                if (p == null) return result;
                var stdoutTask = p.StandardOutput.ReadToEndAsync();
                var stderrTask = p.StandardError.ReadToEndAsync();
                if (!p.WaitForExit(timeoutMs))
                {
                    try { p.Kill(true); } catch { try { p.Kill(); } catch { } }
                    try { p.WaitForExit(1000); } catch { }
                    result.Output = T("命令超时");
                    return result;
                }
                result.ExitCode = p.ExitCode;
                result.Output = (stdoutTask.GetAwaiter().GetResult() + "\n" + stderrTask.GetAwaiter().GetResult()).Trim();
            }
        }
        catch (Exception ex)
        {
            result.Output = ex.Message;
        }
        return result;
    }
}
