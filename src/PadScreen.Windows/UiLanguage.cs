using System.Globalization;

namespace PadScreen;

// Keep UI language separate from numeric formatting and the settings protocol.
internal static class UiLanguage
{
    internal const string SystemDefault = "system";
    internal static readonly string[] Choices =
    {
        SystemDefault, "zh", "en", "zh-Hant", "ar", "bn", "cs", "da", "de", "el", "es", "fa", "fi", "fr", "he", "hi", "hu", "id", "it", "ja", "ko", "ms", "nl", "pl", "pt", "pt-BR", "ro", "ru", "sv", "th", "fil", "tr", "uk", "vi"
    };
    private static readonly string[] Names =
    {
        "简体中文", "English", "繁體中文", "العربية", "বাংলা", "Čeština", "Dansk", "Deutsch", "Ελληνικά", "Español", "فارسی", "Suomi", "Français", "עברית", "हिन्दी", "Magyar", "Bahasa Indonesia", "Italiano", "日本語", "한국어", "Bahasa Melayu", "Nederlands", "Polski", "Português (Portugal)", "Português (Brasil)", "Română", "Русский", "Svenska", "ไทย", "Filipino", "Türkçe", "Українська", "Tiếng Việt"
    };

    internal static IEnumerable<string> Menu() => Names.Prepend(T("跟随系统"));
    internal static string Normalize(string choice) =>
        Array.IndexOf(Choices, choice) >= 0 ? choice : SystemDefault;

    internal static string Resolve(string choice, string system)
    {
        if (Normalize(choice) != SystemDefault) return choice;
        var parts = (system ?? "").ToLowerInvariant().Split('-', '_');
        string root = parts[0];
        if (root == "zh")
            return !parts.Contains("hans") && parts.Any(p => p is "hant" or "tw" or "hk" or "mo")
                ? "zh-Hant" : "zh";
        if (root == "pt" && parts.Contains("br")) return "pt-BR";
        root = root switch { "iw" => "he", "in" => "id", "tl" => "fil", _ => root };
        return Normalize(root) == SystemDefault ? "en" : root;
    }

    private static readonly Lazy<Dictionary<string, Dictionary<string, string>>> Locales = new(() =>
    {
        using var stream = typeof(UiLanguage).Assembly.GetManifestResourceStream("PadScreen.Locales.json");
        return System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(stream);
    });
    private static volatile string _current = Resolve(SystemDefault, CultureInfo.CurrentUICulture.Name);

    internal static void Set(string choice) =>
        _current = Resolve(choice, CultureInfo.CurrentUICulture.Name);

    internal static string DeviceCount(int n) => _current switch
    {
        "zh" => n + " 台设备",
        "en" => n == 1 ? "1 device" : n + " devices",
        _ => T("__devices") + " · " + n
    };

    internal static bool HasCaption(string text) => !string.IsNullOrEmpty(text) && English.ContainsKey(text);

    internal static string T(string text)
    {
        var code = _current;
        if (code == "zh" || text == null) return text;
        if (code != "en" && Locales.Value.TryGetValue(code, out var map)
                         && map.TryGetValue(text, out var localized)) return localized;
        return English.TryGetValue(text, out var value) ? value : text;
    }

    // Never translate device names, URLs or text supplied by a driver.
    internal static string MonitorLabel(MonitorInfo screen)
    {
        string name = string.IsNullOrWhiteSpace(screen.AdapterName) ? screen.DeviceName : screen.AdapterName;
        if (name == "主显示器") name = T(name);
        string rate = screen.RefreshHz > 0 ? $" · {screen.RefreshHz} Hz" : "";
        // Put the mode and dimensions before the adapter model so they remain
        // readable when a long GPU name is shortened in the collapsed picker.
        string primary = screen.IsPrimary ? T("主屏") + " · " : "";
        string virtualScreen = screen.IsVirtual ? T("虚拟") + " · " : "";
        return $"{primary}{virtualScreen}{screen.Bounds.Width}×{screen.Bounds.Height}{rate} · {name}";
    }

    private static readonly Dictionary<string, string> English = new(StringComparer.Ordinal)
    {
        ["PadScreen 仍在运行"] = "PadScreen is still running",
        ["服务没有停止，平板/手机依然可以连接。双击托盘图标恢复窗口。"] = "Devices can still connect. Double-click the tray icon to bring back the window.",
        ["PadScreen 1.0.16 · 全平台副屏"] = "PadScreen 1.0.16 · Second display for Windows",
        ["打开 PadScreen"] = "Open PadScreen",
        ["复制连接地址"] = "Copy connection link",
        ["重试 GPU 采集"] = "Retry GPU capture",
        ["自动重试中"] = "Retrying automatically",
        ["退出"] = "Exit",
        ["把平板变成 Windows 的第二块屏"] = "Use your tablet as a second display for Windows",
        ["服务启动中"] = "Starting",
        ["v1.0.16"] = "v1.0.16",
        ["正在启动服务…"] = "Starting the server…",
        ["0 台设备 · 0 FPS · 0 Mbps"] = "0 devices · 0 FPS · 0 Mbps",
        ["连接平板 / 手机"] = "Connect a tablet or phone",
        ["正在获取本机地址…"] = "Looking up the local IP address…",
        ["复制地址"] = "Copy link",
        ["本机预览"] = "Preview",
        ["刷新地址"] = "Refresh IP",
        ["热点直连"] = "Hotspot",
        ["USB 数据线：正在启动…"] = "USB: Starting…",
        ["连接 PIN"] = "Pairing PIN",
        ["每次启动可重新生成"] = "Click ↻ to generate a new PIN",
        ["显示与推流"] = "Display & streaming",
        ["启动服务"] = "Start server",
        ["无线 · 同一 Wi-Fi"] = "Wireless · Same Wi-Fi",
        ["有线 · USB-C 以太网/共享"] = "Wired · Ethernet / USB tethering",
        ["刷新"] = "Refresh",
        ["镜像 · 当前主屏"] = "Mirror · Main display",
        ["扩展 · 第二块屏"] = "Extend · Second display",
        ["1280 · 省带宽"] = "1280 · Save data",
        ["1600 · 均衡"] = "1600 · Balanced",
        ["1920 · 高清"] = "1920 · Full HD",
        ["2560 · 超清"] = "2560 · High detail",
        ["原图 · ≤4096"] = "Native · Up to 4096",
        ["网络模式"] = "Network",
        ["显示器"] = "Display",
        ["模式"] = "Mode",
        ["帧率"] = "FPS",
        ["推流上限"] = "Max width",
        ["推流画质"] = "Quality",
        ["远程控制"] = "Input",
        ["允许平板/手机触摸/鼠标（关闭后只读）"] = "Allow touch and mouse input (off for view only)",
        ["显示鼠标指针（高帧率建议关）"] = "Show cursor (off for high FPS)",
        ["自适应画质"] = "Adaptive quality",
        ["扩展模式 · 真正的第二块屏"] = "Extend your desktop",
        ["正在检测…"] = "Checking…",
        ["扩展模式需要一块虚拟显示器。安装一次即可，之后点“添加虚拟屏”会自动出现在显示器列表里。"] = "Install the virtual display driver once, then click “Add display”. The new screen will appear in the display list.",
        ["安装虚拟显示器"] = "Install driver",
        ["添加虚拟屏"] = "Add display",
        ["移除虚拟屏"] = "Remove",
        ["刷新列表"] = "Refresh",
        ["服务运行中"] = "Running",
        ["停止服务"] = "Stop server",
        ["服务已启动，等待设备连接…"] = "Server started. Waiting for a device…",
        ["端口被占用"] = "Port in use",
        ["重试启动"] = "Retry",
        ["启动失败"] = "Start failed",
        ["启动失败："] = "Could not start: ",
        ["服务已停止"] = "Stopped",
        ["服务与 USB 直连已停止。"] = "Server and USB connection stopped.",
        ["USB 数据线"] = "USB cable",
        ["Wi‑Fi / 网络"] = "Wi-Fi / LAN",
        ["未连接"] = "Offline",
        ["源屏 "] = "Source ",
        [" · 推流 "] = " · Stream ",
        [" · 编码 "] = " · Encode ",
        [" · 预计 "] = " · Expected ",
        ["USB 已连接"] = "USB online",
        ["USB：已连接（当前主通道）"] = "USB: Connected (active link)",
        [" · 当前上限 "] = " · Limit ",
        ["发送 "] = "Sent ",
        [" · 显示 "] = " · Shown ",
        ["静止 · "] = "Idle · ",
        ["静止保活"] = "Idle keepalive",
        ["正在检测虚拟显示器…"] = "Checking for virtual displays…",
        ["已连接虚拟显示器 · "] = "Virtual display connected · ",
        ["驱动已安装 · 尚未添加虚拟屏"] = "Driver installed · No virtual display added",
        ["打开控制面板"] = "Control panel",
        ["未安装 · 扩展模式需要一次性安装虚拟显示器驱动"] = "Install the virtual display driver once to use Extend mode.",
        ["已切换到 "] = "Switched to ",
        ["虚拟屏当前被 Windows 设为主屏，无法作为扩展屏。请在 Windows 显示设置里把主屏切回物理屏。"] = "Windows is using the virtual display as the main screen. Select a physical screen as your main display in Windows Display settings.",
        ["还没有第二块显示器。请先点“安装虚拟显示器”，再点“添加虚拟屏”。"] = "No second display found. Click “Install driver”, then “Add display”.",
        ["扩展模式：设备显示虚拟屏 "] = "Extend mode · Streaming ",
        ["镜像模式：设备显示主屏"] = "Mirror mode · Streaming the main display",
        ["已切换到有线模式：请让平板/手机通过 USB-C 以太网/共享接入同一网段。"] = "Wired mode · Use Ethernet or USB tethering to connect to the same network.",
        ["已切换到无线模式：平板/手机与电脑连接同一 Wi-Fi。"] = "Wireless mode · Connect both devices to the same Wi-Fi.",
        ["没有检测到可用的局域网 IPv4 地址，请检查 Wi-Fi / 网线。"] = "No local IPv4 address found. Check Wi-Fi or Ethernet.",
        [" 地址 "] = " address: ",
        ["；其他："] = " · Other: ",
        ["已请求停止电脑热点。"] = "Requested hotspot shutdown.",
        ["电脑热点：SSID PadScreen-Hotspot · 密码 12345678。iPad 连上后仍用窗口显示的地址 + PIN 连接（路由器都不需要）。"] = "Join PadScreen-Hotspot with password 12345678, then enter the address and PIN shown here. No router needed.",
        ["这张网卡不支持 hostednetwork。请改用 Windows 设置 → 网络和 Internet → 移动热点，开启后让 iPad 连接该热点，再回到 PadScreen 用新地址连接。"] = "Hosted networks are unavailable. Open Settings → Network & internet → Mobile hotspot. Connect your device, then use the new address in PadScreen.",
        ["已复制一键连接地址（含 PIN）："] = "Copied link with PIN: ",
        ["复制失败："] = "Copy failed: ",
        ["已打开本机预览："] = "Opened preview: ",
        ["打开浏览器失败："] = "Could not open the browser: ",
        ["正在安装随包附带的虚拟显示器驱动（请在 UAC 中允许）…"] = "Installing the virtual display driver. Approve the Windows prompt to continue…",
        [" 正在刷新显示器…"] = " Refreshing displays…",
        ["已打开 Parsec 控制面板，请点 Add display 添加虚拟屏。"] = "Parsec is open. Click “Add display” to add a virtual screen.",
        ["正在添加虚拟显示器…"] = "Adding a virtual display…",
        ["移除最后添加的虚拟显示器？\r\n如果设备正在使用扩展屏，请先把窗口移回主屏。"] = "Remove the last virtual display?\r\nMove your windows back to the main display first if you are using Extend mode.",
        ["服务与 USB 直连没有停止。双击托盘图标恢复窗口；右键托盘菜单可退出。"] = "The server and USB connection are still active. Double-click the tray icon to restore the window or right-click it to exit.",
        ["PadScreen 已经在运行。请使用任务栏/托盘里的现有窗口。"] = "PadScreen is already running. Open its existing window from the taskbar or system tray.",
        ["PadScreen 遇到错误：\r\n"] = "PadScreen encountered an error:\r\n",
        ["PadScreen 启动失败：\r\n"] = "PadScreen could not start:\r\n",
        ["已安装"] = "Installed",
        ["已安装控制面板（vdd 命令行未找到）"] = "Control panel installed (vdd command not found)",
        ["未安装虚拟显示器驱动"] = "Virtual display driver not installed",
        ["已打开 Parsec 虚拟显示器控制面板。请点 “Add display” 添加一块虚拟屏，然后回到 PadScreen 点刷新。"] = "Click “Add display” in the Parsec control panel. Then return to PadScreen and refresh the display list.",
        ["无法打开控制面板："] = "Could not open the control panel: ",
        ["还没有安装虚拟显示器驱动。请先点“安装虚拟显示器”。"] = "Click “Install driver” to install the virtual display driver first.",
        ["添加失败："] = "Could not add the display: ",
        ["退出码 "] = "Exit code ",
        ["未找到 vdd 命令，无法自动移除。请在 Parsec 控制面板里移除虚拟显示器。"] = "The vdd command is unavailable. Remove the virtual display in the Parsec control panel.",
        ["已移除最后添加的虚拟显示器。"] = "Removed the last virtual display.",
        ["移除失败："] = "Could not remove the display: ",
        ["安装包内没有找到 vdd/ParsecVDisplay-setup.exe。"] = "The package is missing vdd/ParsecVDisplay-setup.exe.",
        ["无法启动虚拟显示器安装程序。"] = "Could not start the virtual display installer.",
        ["虚拟显示器驱动安装程序已结束。"] = "The virtual display installer has finished.",
        ["安装虚拟显示器失败："] = "Driver installation failed: ",
        ["找不到 install-virtual-display.ps1。请从项目的 scripts 目录手动运行它。"] = "Could not find install-virtual-display.ps1. Run it manually from the scripts folder.",
        ["已启动安装程序，请在 UAC 弹窗中允许管理员权限。安装完成后回到 PadScreen 刷新显示器列表。"] = "Approve the Windows administrator prompt. After installation, return to PadScreen and refresh the display list.",
        ["启动安装程序失败："] = "Could not start the installer: ",
        ["命令超时"] = "Command timed out",
        ["USB 未连接"] = "USB disconnected",
        ["USB 组件缺失：tools/usb/iproxy.exe"] = "USB component missing: tools/usb/iproxy.exe",
        ["USB 代理启动失败，请检查 usb/iproxy.exe 与 Apple Mobile Device Service"] = "USB proxy failed. Check usb/iproxy.exe and Apple Mobile Device Service.",
        ["USB 等待设备：请打开 iPad 端并插上数据线"] = "USB: Open PadScreen on iPad and plug in the cable",
        ["USB 已停止"] = "USB stopped",
        ["USB 代理已退出，正在重启…"] = "USB proxy stopped. Restarting…",
        ["USB 代理未运行：请确认已安装 Apple Mobile Device Service（iTunes/Apple Devices）"] = "USB: Install Apple Mobile Device Service via iTunes or Apple Devices",
        ["USB 已断开，等待重新插线"] = "USB disconnected. Reconnect the cable.",
        ["adb 无响应"] = "ADB did not respond",
        ["adb 启动失败："] = "Could not start ADB: ",
        ["服务已启动，端口 "] = "Server started on port ",
        ["接受连接失败："] = "Could not accept connection: ",
        ["连接断开："] = "Disconnected: ",
        ["未知设备"] = "Unknown device",
        ["连接异常："] = "Connection error: ",
        ["客户端握手："] = "Client handshake: ",
        ["输入处理失败："] = "Input error: ",
        ["有线"] = "Ethernet",
        ["网络"] = "Network",
        ["刷新显示器失败："] = "Could not refresh displays: ",
        ["恢复虚拟屏时出现错误："] = "Could not restore the virtual display: ",
        ["未确认新画面，已恢复原分辨率。"] = "No video confirmation. Restored the original resolution.",
        ["未确认新画面，请检查 Windows 显示设置。"] = "No video confirmation. Check Windows Display settings.",
        ["虚拟屏验证失败："] = "Virtual display verification failed: ",
        ["主屏"] = "Main",
        ["虚拟"] = "Virtual",
        ["主显示器"] = "Main display",
        ["找不到 JPEG 编码器"] = "JPEG encoder not found",
        ["DXGI 暂时不可用"] = "DXGI is temporarily unavailable",
        ["旋转屏使用 GDI 保持方向正确"] = "Using GDI to preserve screen rotation",
        ["目标显示器不支持 DXGI 采集"] = "This display does not support DXGI capture",
        ["缩放着色器编译失败"] = "Could not compile the scaling shader",
        ["跟随系统"] = "System default",
        ["界面语言已切换为简体中文。"] = "Language set to English.",
        ["启动失败：端口 {0} 被占用（{1}）"] = "Could not start. Port {0} is in use ({1}).",
        ["端口 {0} 被占用，无法启动服务。\r\n请关闭占用该端口的程序后重试。"] = "Port {0} is in use.\r\nClose the program using it and try again.",
        ["PIN 已更新为 {0}，已连接的设备不受影响。"] = "New PIN: {0}. Connected devices are unaffected.",
        ["未检测到有线网卡，已回退到 {0}（{1}）。请连接 USB-C 以太网/共享后点刷新。"] = "Using {0} ({1}). Connect Ethernet or enable USB tethering, then refresh.",
        ["未检测到 Wi-Fi 地址，已回退到 {0}（{1}）。USB 直连不依赖此地址。"] = "No Wi-Fi. Using {0} ({1}). Direct USB does not need this address.",
        ["已添加虚拟显示器（驱动索引 {0}）。Windows 可能需要几秒钟识别它。"] = "Added virtual display {0}. Windows may need a few seconds to detect it.",
        ["安卓有线请开启 USB 网络共享，无需 USB 调试"] = "Android: Turn on USB tethering. No debugging needed.",
        ["安卓 USB 已就绪（adb reverse {0}）"] = "Android USB ready (adb reverse {0})",
        ["设备已连接（{0}）：{1}"] = "Connected ({0}): {1}",
        ["客户端设置：{0} · {1}×{2} · 上限 {3}px · {4} FPS"] = "Client settings: {0} · {1}×{2} · Limit {3}px · {4} FPS",
    };
}
