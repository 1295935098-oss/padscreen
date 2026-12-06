using System.Text.Json;

namespace PadScreen;

public sealed class AppSettings
{
    public int Port { get; set; } = 8765;
    public string Pin { get; set; } = "";
    public int TargetFps { get; set; } = 30;
    public int MaxWidth { get; set; } = 1920;
    public int Quality { get; set; } = 72;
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

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                {
                    if (string.IsNullOrEmpty(s.Pin) || s.Pin.Length != 4) s.Pin = NewPin();
                    if (s.Port < 1024 || s.Port > 65535) s.Port = 8765;
                    if (s.TargetFps < 5 || s.TargetFps > 60) s.TargetFps = 30;
                    if (s.MaxWidth < 640 || s.MaxWidth > 4096) s.MaxWidth = 1920;
                    if (s.Quality < 30 || s.Quality > 95) s.Quality = 72;
                    if (s.LinkMode < 0 || s.LinkMode > 1) s.LinkMode = 0;
                    return s;
                }
            }
        }
        catch { }

        var fresh = new AppSettings();
        fresh.Pin = NewPin();
        return fresh;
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
