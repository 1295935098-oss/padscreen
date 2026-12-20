using System.Text.Json;
using Timer = System.Threading.Timer;
using static PadScreen.UiLanguage;

namespace PadScreen;

public sealed partial class WebServer
{
    internal IDisplayModes Screens { get; set; } = new DisplayModes();
    internal Action<string> UsbControl { get; set; }
    private readonly object _displayGate = new();
    private int _catalogPending;
    private bool _displayClosed;
    private DisplayTrial _trial;
    private Timer _rollback;
    private sealed record DisplayTrial(string Token, int Request, MonitorInfo Previous, ScreenSize Requested,
        int PreviousLimit, int NewLimit);

    private object[] DescribeMonitors()
    {
        return Screens.Monitors().Select(m => (object)new
        {
            name = m.DeviceName, label = m.Label, w = m.Bounds.Width, h = m.Bounds.Height, hz = m.RefreshHz,
            primary = m.IsPrimary, @virtual = m.IsVirtual,
            modes = Screens.Available(m).Select(s => new { w = s.Width, h = s.Height }).ToArray()
        }).ToArray();
    }

    public string MonitorsJson() => JsonSerializer.Serialize(DescribeMonitors());

    internal string CatalogJson()
    {
        lock (_displayGate)
        {
            return JsonSerializer.Serialize(new
            {
                t = "displays", monitors = DescribeMonitors(), monitor = CurrentMonitor?.DeviceName ?? "",
                settings = JsonSerializer.Deserialize<JsonElement>(BuildSettingsJson())
            });
        }
    }

    private void BroadcastControl(string text)
    {
        ClientSession[] others;
        lock (_clientsGate) others = _clients.ToArray();
        foreach (var c in others) c.EnqueueText(text);
        UsbControl?.Invoke(text);
    }

    internal void PublishDisplays()
    {
        if (ClientCount == 0 && !UsbConnected) return;
        // Win32 can synchronously notify the UI thread while a remote resize
        // holds _displayGate. Never wait for that lock from a UI callback.
        if (Interlocked.Increment(ref _catalogPending) != 1) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            int version;
            do
            {
                version = Volatile.Read(ref _catalogPending);
                try
                {
                    lock (_displayGate)
                    {
                        if (!_displayClosed) BroadcastControl(CatalogJson());
                    }
                }
                catch (Exception e) { EmitLog(T("刷新显示器失败：") + e.Message); }
            }
            while (Interlocked.CompareExchange(ref _catalogPending, 0, version) != version);
        });
    }

    // If a driver's topology is transient, leave capture alone. The next UI
    // tick retries with a fresh snapshot instead of briefly choosing DISPLAY1.
    internal bool TrySyncMonitors(Action refresh)
    {
        if (!Monitor.TryEnter(_displayGate)) return false;
        try
        {
            if (_displayClosed) return false;
            refresh();
            return true;
        }
        finally { Monitor.Exit(_displayGate); }
    }

    private static string Failure(int rid, string error) =>
        JsonSerializer.Serialize(new { t = "settings_ack", rid, ok = false, error });

    private static MonitorInfo Named(IEnumerable<MonitorInfo> displays, string name) =>
        displays.FirstOrDefault(m => string.Equals(m.DeviceName, name, StringComparison.OrdinalIgnoreCase));

    private MonitorInfo CheckLive(MonitorInfo before, ScreenSize goal)
    {
        // Some virtual display drivers publish the new bounds asynchronously.
        for (int attempt = 0; attempt < 16; ++attempt)
        {
            var actual = Named(Screens.Monitors(), before.DeviceName);
            if (actual != null && !actual.IsPrimary && actual.VirtualAdapterKey == before.VirtualAdapterKey &&
                ScreenSize.Of(actual) == goal) return actual;
            if (attempt != 15) Thread.Sleep(40);
        }
        return null;
    }

    private void CommitTarget(MonitorInfo target, int fps, int maxw, int quality)
    {
        if (_input != null) _input.Monitor = target;
        _capture.TargetFps = fps;
        _capture.MaxWidth = maxw;
        _capture.Quality = quality;
        _capture.SetMonitor(target);
        SettingsChanged?.Invoke(fps, maxw, quality, target.DeviceName, !target.IsPrimary);
        PublishSettings();
    }

    internal string ApplyClientSettings(JsonElement root)
    {
        lock (_displayGate)
        {
            int rid = GetJsonInt(root, "rid", 0);
            try
            {
                if (_displayClosed) return Failure(rid, "服务正在退出。");
                if (_trial != null) return Failure(rid, "请稍候，上一项分辨率正在验证画面。");
                var displays = Screens.Monitors();
                string name = GetJsonString(root, "display");
                string mode = GetJsonString(root, "mode");
                int fps = Math.Clamp(GetJsonInt(root, "fps", CurrentFps), 5, 120);
                int limit = Math.Clamp(GetJsonInt(root, "maxw", CurrentMaxWidth), 640, 4096);
                int quality = Math.Clamp(GetJsonInt(root, "quality", CurrentQuality), 35, 90);
                if (mode != "" && mode != "mirror" && mode != "extend") return Failure(rid, "无法识别的显示模式。");

                MonitorInfo target;
                if (name != "") target = Named(displays, name);
                else if (mode == "mirror") target = displays.FirstOrDefault(m => m.IsPrimary);
                else if (mode == "extend") target = displays.FirstOrDefault(m => m.IsVirtual && !m.IsPrimary)
                    ?? displays.FirstOrDefault(m => !m.IsPrimary);
                else target = Named(displays, CurrentMonitor?.DeviceName);
                if (target == null) return Failure(rid, "所选显示器已不可用，请刷新列表后重新选择。");
                if (rid > 0 && ((mode == "extend" && target.IsPrimary) || (mode == "mirror" && !target.IsPrimary)))
                    return Failure(rid, "显示器主副屏状态已变化，请刷新后重试。");

                string confirm = "";
                if (root.TryGetProperty("virtualMode", out var request))
                {
                    if (rid <= 0 || mode != "extend" || name == "" || target.IsPrimary ||
                        target.VirtualAdapterKey == null || request.ValueKind != JsonValueKind.Object)
                        return Failure(rid, "只能更改已识别的 Parsec 虚拟副屏分辨率。");
                    var desired = new ScreenSize(GetJsonInt(request, "w", 0), GetJsonInt(request, "h", 0));
                    var previous = new ScreenSize(GetJsonInt(request, "fromW", 0), GetJsonInt(request, "fromH", 0));
                    if (previous != ScreenSize.Of(target))
                        return Failure(rid, "虚拟屏尺寸刚刚发生变化，请刷新列表后重新选择。");
                    if (!desired.Valid || desired.Width > limit || !Screens.Available(target).Contains(desired))
                        return Failure(rid, "当前虚拟屏在此刷新率下不支持这个尺寸。");
                    if (desired != previous)
                    {
                        var before = target;
                        confirm = Guid.NewGuid().ToString("N");
                        var trial = new DisplayTrial(confirm, rid, before, desired, CurrentMaxWidth, limit);
                        if (!Screens.Apply(before, desired, false)) return Failure(rid, "驱动拒绝了分辨率切换，原有设置已保留。");
                        _trial = trial;
                        target = CheckLive(before, desired);
                        if (target == null)
                        {
                            RevertLocked(trial);
                            return Failure(rid, "未能验证屏幕分辨率，请刷新列表并检查 Windows 显示设置。");
                        }
                        _rollback = new Timer(_ => ExpireDisplayTrial(confirm), null, 15000, Timeout.Infinite);
                    }
                }

                CommitTarget(target, fps, limit, quality);
                int streamWidth = Math.Min(limit, target.Bounds.Width);
                int streamHeight = Math.Max(1, (int)Math.Round(streamWidth * (double)target.Bounds.Height / Math.Max(1, target.Bounds.Width)));
                EmitLog(string.Format(T("客户端设置：{0} · {1}×{2} · 上限 {3}px · {4} FPS"),
                    target.DeviceName, target.Bounds.Width, target.Bounds.Height, limit, fps));
                return JsonSerializer.Serialize(new
                {
                    t = "settings_ack", rid, ok = true, fps, maxw = limit, quality,
                    mode = target.IsPrimary ? "mirror" : "extend", display = target.DeviceName,
                    sw = target.Bounds.Width, sh = target.Bounds.Height, w = streamWidth, h = streamHeight, confirm
                });
            }
            catch (Exception e)
            {
                if (_trial != null) RevertLocked(_trial);
                return Failure(rid, e.Message);
            }
        }
    }

    internal string ConfirmDisplay(JsonElement root)
    {
        lock (_displayGate)
        {
            var trial = _trial;
            int rid = GetJsonInt(root, "rid", 0);
            bool accepted = trial != null && rid == trial.Request && trial.Token == GetJsonString(root, "confirm")
                && GetJsonInt(root, "w", 0) == trial.Requested.Width && GetJsonInt(root, "h", 0) == trial.Requested.Height
                && CurrentMonitor?.DeviceName == trial.Previous.DeviceName;
            if (accepted)
            {
                var active = Named(Screens.Monitors(), trial.Previous.DeviceName);
                accepted = active != null && !active.IsPrimary && active.VirtualAdapterKey == trial.Previous.VirtualAdapterKey
                    && ScreenSize.Of(active) == trial.Requested;
            }
            if (accepted) ClearTrial();
            return JsonSerializer.Serialize(new { t = "display_confirmed", rid, ok = accepted });
        }
    }

    private void ClearTrial()
    {
        _trial = null;
        _rollback?.Dispose();
        _rollback = null;
    }

    private void RevertLocked(DisplayTrial trial)
    {
        ClearTrial();
        bool restored = false;
        try
        {
            var current = Named(Screens.Monitors(), trial.Previous.DeviceName);
            // Never override a subsequent user choice or reuse a hot-plugged display name.
            if (current != null && !current.IsPrimary && current.VirtualAdapterKey == trial.Previous.VirtualAdapterKey &&
                ScreenSize.Of(current) == trial.Requested && current.RefreshHz == trial.Previous.RefreshHz &&
                Screens.Apply(current, ScreenSize.Of(trial.Previous), false))
            {
                var original = CheckLive(current, ScreenSize.Of(trial.Previous));
                restored = original != null;
                if (restored && CurrentMonitor?.DeviceName == original.DeviceName)
                    CommitTarget(original, CurrentFps, CurrentMaxWidth == trial.NewLimit ? trial.PreviousLimit : CurrentMaxWidth, CurrentQuality);
            }
        }
        catch (Exception ex) { EmitLog(T("恢复虚拟屏时出现错误：") + ex.Message); }
        string message = restored ? "未确认新画面，已恢复原分辨率。" : "未确认新画面，请检查 Windows 显示设置。";
        EmitLog(T(message));
        BroadcastControl(JsonSerializer.Serialize(new { t = "display_reverted", rid = trial.Request, error = message }));
        PublishDisplays();
    }

    internal void ExpireDisplayTrial(string token)
    {
        lock (_displayGate)
        {
            try { if (_trial?.Token == token && token != null) RevertLocked(_trial); }
            catch (Exception ex) { EmitLog(T("虚拟屏验证失败：") + ex.Message); }
        }
    }

    private void CancelDisplayTrial()
    {
        lock (_displayGate)
        {
            _displayClosed = true;
            if (_trial != null) ExpireDisplayTrial(_trial.Token);
        }
    }
}
