# The installer runs on an isolated Windows test desktop. Only inspect its own controls.
if ($env:GITHUB_ACTIONS -ne 'true' -or $env:RUNNER_ENVIRONMENT -ne 'github-hosted' -or !$IsWindows) {
    throw 'Use the Windows verification workflow'
}
Add-Type -TypeDefinition @'
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class SetupDialog {
    private delegate bool Callback(IntPtr h, IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumWindows(Callback f, IntPtr p);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr h, Callback f, IntPtr p);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint process);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder s, int cap);
    [DllImport("user32.dll")] public static extern IntPtr GetDlgItem(IntPtr h, int id);
    [DllImport("user32.dll")] public static extern bool IsWindowEnabled(IntPtr h);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, StringBuilder s);
    [DllImport("user32.dll", CharSet=CharSet.Unicode, EntryPoint="SendMessageW")] static extern IntPtr SetText(IntPtr h, uint msg, IntPtr w, string s);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    public static IntPtr Dialog(int pid) {
        IntPtr target = IntPtr.Zero;
        EnumWindows((h, _) => {
            uint id;
            GetWindowThreadProcessId(h, out id);
            if (id != pid || GetDlgItem(h, 1) == IntPtr.Zero || GetDlgItem(h, 2) == IntPtr.Zero) return true;
            target = h;
            return false;
        }, IntPtr.Zero);
        return target;
    }
    public static IntPtr Control(IntPtr dialog, string name) {
        IntPtr target = IntPtr.Zero;
        EnumChildWindows(dialog, (h, _) => {
            StringBuilder s = new StringBuilder(256);
            GetClassName(h, s, s.Capacity);
            if (!s.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)) return true;
            if (name == "Button" && !(Text(h).Replace("&", "").Contains("Browse") || Text(h).Contains("浏览"))) return true;
            target = h;
            return false;
        }, IntPtr.Zero);
        return target;
    }
    public static string Text(IntPtr h) {
        if (h == IntPtr.Zero) return "";
        StringBuilder s = new StringBuilder(1024);
        SendMessage(h, 13, (IntPtr)s.Capacity, s);
        return s.ToString();
    }
    public static void Choose(IntPtr edit, string value) {
        if (SetText(edit, 12, IntPtr.Zero, value) == IntPtr.Zero) throw new Exception("Directory input failed");
    }
    public static void Click(IntPtr h, int id) {
        IntPtr button = GetDlgItem(h, id);
        if (!IsWindowEnabled(button) || !PostMessage(button, 0xf5, IntPtr.Zero, IntPtr.Zero))
            throw new Exception("Installer button unavailable");
    }
}
'@

function Invoke-DirectoryUI([string] $Expected, [string] $Choose) {
    $p = Start-Process -FilePath $setup -WindowStyle Hidden -PassThru
    $window = [IntPtr]::Zero
    $edit = [IntPtr]::Zero
    for ($i = 0; $i -lt 120; $i++) {
        Start-Sleep -Milliseconds 150
        if ($p.HasExited) { throw "Installer closed before showing the folder page: $($p.ExitCode)" }
        $window = [SetupDialog]::Dialog($p.Id)
        if ($window -eq [IntPtr]::Zero) { continue }
        $edit = [SetupDialog]::Control($window, 'Edit')
        if ($edit -ne [IntPtr]::Zero -and [SetupDialog]::Text($edit)) { break }
    }
    if ($edit -eq [IntPtr]::Zero) { throw 'Directory input missing from installer UI' }
    $browse = [SetupDialog]::Control($window, 'Button')
    if ($browse -eq [IntPtr]::Zero -or ![SetupDialog]::IsWindowEnabled($browse)) { throw 'Browse button unavailable' }
    if ([SetupDialog]::Text($edit) -ne $Expected) { throw "Unexpected initial folder $([SetupDialog]::Text($edit))" }
    if (!$Choose) {
        [SetupDialog]::Click($window, 2)
        if (!$p.WaitForExit(15000) -or $p.ExitCode -ne 1) { throw "Directory page cancellation failed" }
        return
    }
    [SetupDialog]::Choose($edit, $Choose)
    Start-Sleep -Milliseconds 300
    if ([SetupDialog]::Text($edit) -ne $Choose) { throw 'Unexpected destination text' }
    [SetupDialog]::Click($window, 1)
    for ($i = 0; $i -lt 200; $i++) {
        Start-Sleep -Milliseconds 150
        $next = [SetupDialog]::GetDlgItem($window, 1)
        if ([SetupDialog]::IsWindowEnabled($next) -and [SetupDialog]::Text($next).Replace('&', '') -match 'Finish|完成') {
            [SetupDialog]::Click($window, 1)
            if (!$p.WaitForExit(15000) -or $p.ExitCode -ne 0) { throw 'Installer finish failed' }
            return
        }
    }
    throw "Setup never reached Finish. Button text $([SetupDialog]::Text($next))"
}
