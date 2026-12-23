using System.Reflection;
using System.Text.Json;
using PadScreen;

class Test
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }

    [STAThread]
    static void Main()
    {
        var saved = JsonSerializer.Deserialize<AppSettings>("""{"Language":"en","TargetFps":60,"MaxWidth":2560,"Quality":60}""");
        var roundTrip = JsonSerializer.SerializeToElement(saved);
        Check(roundTrip.TryGetProperty("Language", out var lang) && lang.GetString() == "en"
            && saved.TargetFps == 60 && saved.MaxWidth == 2560 && saved.Quality == 60, "Settings round trip");
        Check(JsonSerializer.Deserialize<AppSettings>("{}").Language == "system", "Older settings");
        Check(UiLanguage.Resolve("system", "zh-Hans-CN") == "zh"
            && UiLanguage.Resolve("system", "zh-TW") == "zh-Hant"
            && UiLanguage.Resolve("system", "fr-FR") == "fr"
            && UiLanguage.Resolve("system", "pt_BR") == "pt-BR"
            && UiLanguage.Resolve("ja", "en") == "ja"
            && UiLanguage.Resolve("system", "xx-YY") == "en"
            && UiLanguage.Resolve("unknown", "zh-CN") == "zh"
            && UiLanguage.Resolve(null, "en-US") == "en"
            && UiLanguage.Resolve("zh", "en-US") == "zh"
            && UiLanguage.Resolve("en", "zh-CN") == "en", "OS locale and manual override");

        // Use a standalone form, no capture thread, network listener, tray icon or display changes.
        var path = Path.GetTempFileName();
        var location = typeof(AppSettings).GetField("_settingsPath", BindingFlags.Static | BindingFlags.NonPublic);
        location.SetValue(null, path);
        try
        {
            saved.SettingsVersion = 2;
            saved.Pin = "1729";
            saved.MonitorDevice = "test-2";
            saved.LinkMode = 1;
            File.WriteAllText(path, """{"SettingsVersion":2,"Quality":-1}""");
            Check(AppSettings.Load().Quality == 60, "Fallback quality");
            using var form = new MainForm(saved);
            T Field<T>(string name) => (T)typeof(MainForm)
                .GetField(name, BindingFlags.NonPublic | BindingFlags.Instance).GetValue(form);
            using var tray = Field<NotifyIcon>("_tray");
            using var capture = Field<CaptureEngine>("_capture");
            using var server = Field<WebServer>("_server");
            using var usb = Field<UsbTransport>("_usb");
            Check(capture.Quality == 60 && new AppSettings().Quality == 60, "Default quality");
            var picker = Field<UiCombo>("_languageCombo");
            var display = Field<UiCombo>("_displayCombo");
            var mode = Field<UiCombo>("_modeCombo");
            var monitors = Field<List<MonitorInfo>>("_monitors");
            monitors.Add(new MonitorInfo { DeviceName = "test-1", AdapterName = "Panel",
                IsPrimary = true, Bounds = new Rectangle(0, 0, 1920, 1080), RefreshHz = 60 });
            monitors.Add(new MonitorInfo { DeviceName = "test-2", AdapterName = "Parsec",
                Bounds = new Rectangle(1920, 0, 2560, 1600), RefreshHz = 60 });
            capture.SetMonitor(monitors[1]);
            string wireLabel = monitors[1].Label;
            display.SetItems(monitors.Select(m => m.Label), 1);
            mode.SetItems(mode.Items.ToArray(), 1);
            int changes = 0;
            foreach (var combo in new[] { mode, display, Field<UiCombo>("_widthCombo"), Field<UiCombo>("_linkCombo") })
                combo.SelectedIndexChanged += (_, _) => ++changes;

            Check(picker.SelectedIndex == 2 && form.Text.Contains("Second display")
                && Field<UiButton>("_serviceButton").Text == "Start server", "English on launch");
            foreach (int index in new[] { 1, 2, 1, 2 })
            {
                picker.SelectedIndex = index;
                bool zh = index == 1;
                Check(AppSettings.ReadLanguage() == (zh ? "zh" : "en"), "Language persisted");
                var restored = AppSettings.Load();
                Check(changes == 0 && display.SelectedIndex == 1 && mode.SelectedIndex == 1
                    && capture.Monitor == monitors[1] && capture.Quality == 60 && capture.TargetFps == 60
                    && restored.Pin == "1729" && restored.MonitorDevice == "test-2" && restored.MaxWidth == 2560
                    && restored.LinkMode == 1 && restored.TargetFps == 60 && restored.Quality == 60,
                    "Language switch must preserve the stream and PIN");
                Check(display.SelectedItem.StartsWith(zh ? "2  虚拟" : "2  Virtual")
                    && display.Items[0].StartsWith(zh ? "1  主屏" : "1  Main") && monitors[1].Label == wireLabel,
                    "Display names are localized only in the view");
                Check(mode.SelectedItem.StartsWith(zh ? "扩展" : "Extend")
                    && Field<UiCombo>("_widthCombo").SelectedItem.StartsWith("2560")
                    && Field<UiCheck>("_adaptiveCheck").Text == (zh ? "自适应画质" : "Adaptive quality")
                    && Field<Label>("_headerSub").Text.Contains(zh ? "源屏" : "Source")
                    && Field<Label>("_usbHint").Text == (zh ? "USB 未连接" : "USB disconnected")
                    && tray.ContextMenuStrip.Items[2].Text == (zh ? "重试 GPU 采集" : "Retry GPU capture")
                    && tray.ContextMenuStrip.Items[4].Text == (zh ? "退出" : "Exit") && tray.Text == form.Text,
                    "Static and dynamic UI captions");
            }
            Check(picker.Items.Count() == 34, "33 locales plus system");
            for (var i = 3; i < UiLanguage.Choices.Length; i++)
            {
                picker.SelectedIndex = i;
                Check(AppSettings.ReadLanguage() == UiLanguage.Choices[i] && changes == 0
                    && capture.Quality == 60 && display.SelectedIndex == 1
                    && !string.IsNullOrEmpty(UiLanguage.T("跟随系统")), "Preserve settings in " + UiLanguage.Choices[i]);
                if (UiLanguage.Choices[i] == "ja") Check(UiLanguage.T("语言") == "言語" || UiLanguage.T("跟随系统").Contains("システム"), "Japanese controls");
            }
            saved.Quality = 77;
            picker.SelectedIndex = 0;
            Check(AppSettings.Load().Quality == 77, "User quality override");
            Check(AppSettings.Load().Language == "system", "Restore system language");
            Console.WriteLine("PASS: Windows language persistence, OS fallback, tray, controls, display, PIN and stream isolation.");
        }
        finally
        {
            location.SetValue(null, null);
            File.Delete(path);
        }
    }
}
