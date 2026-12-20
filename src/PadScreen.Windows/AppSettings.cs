using System.Text.Json;

namespace PadScreen;

public sealed class AppSettings
{
    public string Language { get; set; } = UiLanguage.SystemDefault;
    public int Port { get; set; } = 8765;
    public string Pin { get; set; } = "";
    public int SettingsVersion { get; set; } = 0;
    public int TargetFps { get; set; } = 60;
    public int MaxWidth { get; set; } = 1280;
    public const int DefaultQuality = 60;
    public int Quality { get; set; } = DefaultQuality;
    public bool DrawCursor { get; set; } = true;
    public bool AdaptiveQuality { get; set; } = true;
    public bool InputEnabled { get; set; } = true;
    public int LinkMode { get; set; } = 0;
    public string MonitorDevice { get; set; } = "";
    public bool StartMinimized { get; set; } = false;

    private static string _settingsPath;

    private static string SettingsPath
    {
        get
        {
            if (_settingsPath != null) return _settingsPath;
            foreach (var root in new[]
            {
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                AppContext.BaseDirectory
            })
            {
                if (string.IsNullOrWhiteSpace(root)) continue;
                try
                {
                    string dir = Path.Combine(root, "PadScreen");
                    Directory.CreateDirectory(dir);
                    string probe = Path.Combine(dir, ".write-test");
                    File.WriteAllText(probe, "ok");
                    File.Delete(probe);
                    _settingsPath = Path.Combine(dir, "settings.json");
                    return _settingsPath;
                }
                catch { }
            }
            _settingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
            return _settingsPath;
        }
    }

    // A second instance should never rewrite the running instance's settings.
    internal static string ReadLanguage()
    {
        try
        {
            return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath))?.Language;
        }
        catch { return UiLanguage.SystemDefault; }
    }

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                {
                    s.Language = UiLanguage.Normalize(s.Language);
                    if (!IsValidPin(s.Pin)) s.Pin = NewPin();
                    if (s.Port < 1024 || s.Port > 65535) s.Port = 8765;
                    if (s.TargetFps < 5 || s.TargetFps > 120) s.TargetFps = 30;
                    if (s.MaxWidth < 640 || s.MaxWidth > 4096) s.MaxWidth = 1920;
                    if (s.Quality < 30 || s.Quality > 95) s.Quality = DefaultQuality;
                    if (s.LinkMode < 0 || s.LinkMode > 1) s.LinkMode = 0;
                    // v2 推荐档：实测 1280/60 在 USB 上最稳、延迟最低。
                    // 只迁移一次（旧配置文件没有 SettingsVersion），之后尊重用户自定义。
                    if (s.SettingsVersion < 2)
                    {
                        s.SettingsVersion = 2;
                        s.TargetFps = 60;
                        s.MaxWidth = 1280;
                        if (s.Quality > DefaultQuality) s.Quality = DefaultQuality;
                    }
                    // 首次运行/旧配置没有 PIN 时立刻落盘，避免崩溃后 PIN 悄悄变化。
                    s.Save();
                    return s;
                }
            }
        }
        catch { }

        var fresh = new AppSettings();
        fresh.Pin = NewPin();
        fresh.SettingsVersion = 2;
        fresh.Save();
        return fresh;
    }

    public static bool IsValidPin(string pin)
    {
        if (string.IsNullOrEmpty(pin) || pin.Length != 4) return false;
        foreach (char c in pin) if (c < '0' || c > '9') return false;
        return true;
    }

    public void Save()
    {
        try
        {
            var json = JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true });
            File.WriteAllText(SettingsPath, json);
        }
        catch { }
    }

    public static string NewPin()
    {
        return Random.Shared.Next(0, 10000).ToString("D4");
    }
}
