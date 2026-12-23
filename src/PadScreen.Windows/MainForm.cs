using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Net.Sockets;
using static PadScreen.UiLanguage;

namespace PadScreen;

public sealed class MainForm : Form
{
    private readonly AppSettings _settings;
    private readonly CaptureEngine _capture;
    private readonly InputController _input;
    private readonly WebServer _server;
    private UsbTransport _usb;
    private Label _usbHint;

    private readonly List<MonitorInfo> _monitors = new List<MonitorInfo>();
    private MonitorInfo _current;
    private bool _syncing;
    private ServerStats _lastStats;
    private string _url = "";
    private VirtualDisplayInfo _vdd;
    private bool _vddLoading;
    private bool _vddBusy;

    private GradientPanel _header;
    private Pill _servicePill;
    private Label _headerSub;
    private FlowLayoutPanel _flow;
    private Label _addressLabel;
    private Label _ipHint;
    private Label _logLabel;
    private Label _statsLabel;
    private Label _vddStatusLabel;
    private Label _vddNoteLabel;
    private Label _qualityValue;
    private PinDisplay _pinDisplay;
    private UiCombo _displayCombo;
    private UiCombo _linkCombo;
    private UiCombo _modeCombo;
    private UiCombo _fpsCombo;
    private UiCombo _widthCombo;
    private UiSlider _qualitySlider;
    private UiCheck _cursorCheck;
    private UiCheck _adaptiveCheck;
    private UiCheck _inputCheck;
    private UiButton _serviceButton;
    private UiButton _addVddButton;
    private UiButton _removeVddButton;
    private UiButton _installVddButton;
    private NotifyIcon _tray;
    private bool _reallyExit;
    private System.Windows.Forms.Timer _uiTimer;
    private CardPanel _settingsCard;
    private CardPanel _heroCard;
    private CardPanel _vddCard;
    private Panel _content;

    internal MainForm(AppSettings settings)
    {
        _settings = settings;
        UiLanguage.Set(_settings.Language);
        _capture = new CaptureEngine
        {
            TargetFps = _settings.TargetFps,
            MaxWidth = _settings.MaxWidth,
            Quality = _settings.Quality,
            DrawCursor = _settings.DrawCursor,
            AdaptiveQuality = _settings.AdaptiveQuality
        };
        _input = new InputController { Enabled = _settings.InputEnabled };
        _server = new WebServer(_capture, _input);
        _usb = new UsbTransport(_server, _capture, _input);
        _server.UsbConnectedProvider = delegate { return _usb != null && _usb.IsConnected; };
        _server.UsbControl = _usb.SendJson;
        _usb.StatusChanged += delegate (string s) { SafeLog(T(s)); SafeUpdate(); };
        _usb.ConnectedChanged += delegate { SafeUpdate(); };
        _server.ClientsChanged += delegate { SafeUpdate(); };
        _server.SettingsChanged += delegate (int fps, int maxw, int quality, string display, bool virtualDisplay)
        {
            SafeRemoteSettings(fps, maxw, quality, display, virtualDisplay);
        };
        _server.StatsUpdated += delegate (ServerStats s) { _lastStats = s; SafeUpdate(); };
        _server.Log += delegate (string s) { SafeLog(s); };
        BuildUi();
    }

    public MainForm() : this(AppSettings.Load())
    {
        _tray.Visible = true;
        Application.AddMessageFilter(_wheelFilter);
        try
        {
            System.Net.NetworkInformation.NetworkChange.NetworkAddressChanged += delegate
            {
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new Action(UpdateUrl)); }
                catch { }
            };
        }
        catch { }

        RefreshMonitors(true);
        _capture.Start();

        _uiTimer = new System.Windows.Forms.Timer { Interval = 2000 };
        _uiTimer.Tick += delegate { TickUi(); };
        _uiTimer.Start();

        Shown += delegate
        {
            // 小屏/高 DPI 下初始 1080 逻辑宽度可能超出工作区，窗口会被裁掉右侧，
            // 看起来像“接缝/拉伸错位”。启动时按实际工作区收一次尺寸。
            try
            {
                var wa = Screen.FromControl(this).WorkingArea;
                if (Width > wa.Width - 8) Width = Math.Max(MinimumSize.Width, wa.Width - 8);
                if (Height > wa.Height - 8) Height = Math.Max(MinimumSize.Height, wa.Height - 8);
            }
            catch { }
            ResizeCards();
            StartServer();
            _usb.Start();
            UpdateAll();
            RefreshVddAsync();
        };
        FormClosing += OnClosing;
        Resize += delegate
        {
            if (WindowState == FormWindowState.Minimized && _tray != null)
            {
                Hide();
                _tray.ShowBalloonTip(1200, T("PadScreen 仍在运行"), T("服务没有停止，平板/手机依然可以连接。双击托盘图标恢复窗口。"), ToolTipIcon.Info);
            }
        };
    }

    private readonly List<Action> _captions = new();
    private UiCombo _languageCombo;
    private string _serviceState = "服务启动中";
    private string _serviceCommand = "启动服务";

    // Remember original captions, never the last translation. Controls and
    // streaming services stay alive when the user changes languages.
    private void BindCaptions(Control parent)
    {
        string key = parent.Text;
        if (UiLanguage.HasCaption(key))
            _captions.Add(() => parent.Text = T(key));
        foreach (Control child in parent.Controls) BindCaptions(child);
    }

    private void BindOptions(UiCombo combo, string[] options, int initial)
    {
        combo.SetItems(options, initial);
        _captions.Add(() => combo.SetItems(options.Select(T), combo.SelectedIndex));
    }

    private IEnumerable<string> MonitorNames() =>
        _monitors.Select((m, i) => (i + 1) + "  " + UiLanguage.MonitorLabel(m));

    private void ApplyLanguage()
    {
        UiLanguage.Set(_settings.Language);
        foreach (var update in _captions) update();
        _tray.Text = Text;
        _languageCombo.SetItems(UiLanguage.Menu(),
            Array.IndexOf(UiLanguage.Choices, UiLanguage.Normalize(_settings.Language)));
        _languageCombo.AccessibleDescription = _languageCombo.SelectedItem;
        // SetItems does not raise SelectedIndexChanged. Repaint the same
        // display list without rescanning, restarting capture or sending JSON.
        _displayCombo.SetItems(MonitorNames(), _displayCombo.SelectedIndex);
        _servicePill.TextValue = T(_serviceState);
        _serviceButton.Text = T(_serviceCommand);
        Invalidate(true);
    }

    private void ChangeLanguage()
    {
        _settings.Language = UiLanguage.Choices[Math.Max(0, _languageCombo.SelectedIndex)];
        _settings.Save();
        ApplyLanguage();
        UpdateUrl();
        UpdateAll();
        _logLabel.Text = T("界面语言已切换为简体中文。");
    }

    private void SetServiceState(string state, Color color, string command = null)
    {
        _serviceState = state;
        _servicePill.TextValue = T(state);
        _servicePill.DotColor = color;
        _servicePill.TextColor = color;
        if (command == null) return;
        _serviceCommand = command;
        _serviceButton.Text = T(command);
        _serviceButton.Accent = !_server.IsRunning;
        _serviceButton.Danger = _server.IsRunning;
        _serviceButton.Invalidate();
    }

    private void BuildUi()
    {
        SuspendLayout();
        Text = "PadScreen 1.0.16 · 全平台副屏";
        BackColor = Palette.Bg;
        ForeColor = Palette.Text;
        Font = new Font("Microsoft YaHei UI", 9F);
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoScaleDimensions = new SizeF(96F, 96F);
        ClientSize = new Size(1080, 900);
        MinimumSize = new Size(900, 760);
        StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        Icon = LoadAppIcon();

        _header = BuildHeader();
        var footer = BuildFooter();
        var content = new Panel
        {
            Dock = DockStyle.Fill,
            BackColor = Palette.Bg,
            // 不用 WinForms 原生 AutoScroll：深色 UI 上滚轮一滚，右侧原生白色滚动条
            // 会重新出现。改为自己处理滚轮 + 移动 _flow，彻底不存在滚动条。
            AutoScroll = false,
            Padding = new Padding(26, 20, 26, 14)
        };
        _content = content;
        _flow = new FlowLayoutPanel
        {
            Dock = DockStyle.None,
            FlowDirection = FlowDirection.TopDown,
            WrapContents = false,
            AutoSize = false,
            BackColor = Palette.Bg,
            Margin = Padding.Empty,
            Padding = Padding.Empty,
            Location = new Point(26, 20)
        };
        _wheelFilter = new WheelFilter(this);
        _heroCard = BuildHero();
        _settingsCard = BuildSettings();
        _vddCard = BuildVirtualDisplayCard();
        _flow.Controls.Add(_heroCard);
        _flow.Controls.Add(_settingsCard);
        _flow.Controls.Add(_vddCard);
        content.Controls.Add(_flow);
        content.Resize += delegate { ResizeCards(); };

        Controls.Add(content);
        Controls.Add(footer);
        Controls.Add(_header);
        ResizeCards();

        var menu = new ContextMenuStrip();
        menu.Items.Add("打开 PadScreen", null, delegate { RestoreFromTray(); });
        menu.Items.Add("复制连接地址", null, delegate { CopyAddress(); });
        var retry = menu.Items.Add("重试 GPU 采集", null, delegate { _capture.RequestCaptureRetry(); });
        menu.Opening += (_, _) => retry.Enabled = !_capture.VideoActive &&
            (_capture.Backend == "GDI" || _capture.VideoError.Length != 0);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("退出", null, delegate { _reallyExit = true; Close(); });
        _tray = new NotifyIcon
        {
            Icon = Icon ?? SystemIcons.Application,
            Text = "PadScreen 1.0.16 · 全平台副屏",
            ContextMenuStrip = menu
        };
        _tray.DoubleClick += delegate { RestoreFromTray(); };

        BindCaptions(this);
        foreach (ToolStripItem item in menu.Items)
        {
            string key = item.Text;
            if (UiLanguage.HasCaption(key)) _captions.Add(() => item.Text = T(key));
        }
        ApplyLanguage();
        ResumeLayout(true);
    }

    private GradientPanel BuildHeader()
    {
        var header = new GradientPanel
        {
            Dock = DockStyle.Top,
            Height = 78,
            Padding = new Padding(26, 0, 26, 0),
            TopColor = Color.FromArgb(13, 20, 38),
            BottomColor = Color.FromArgb(8, 12, 24)
        };
        var logo = new PictureBox
        {
            Size = new Size(42, 42),
            Location = new Point(26, 18),
            SizeMode = PictureBoxSizeMode.Zoom,
            Image = LoadLogoBitmap(),
            BackColor = Color.Transparent
        };
        var title = new Label
        {
            Text = "PadScreen",
            Font = new Font("Segoe UI Semibold", 17F, FontStyle.Bold),
            ForeColor = Palette.Text,
            AutoSize = true,
            BackColor = Color.Transparent,
            Location = new Point(80, 13)
        };
        _headerSub = new Label
        {
            Text = "把平板变成 Windows 的第二块屏",
            Font = new Font("Microsoft YaHei UI", 8.8F),
            ForeColor = Palette.Muted,
            AutoSize = false,
            AutoEllipsis = true,
            BackColor = Color.Transparent,
            Location = new Point(82, 44)
        };
        _servicePill = new Pill
        {
            TextValue = "服务启动中",
            DotColor = Palette.Amber,
            TextColor = Palette.Amber,
            Size = new Size(126, 28),
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var version = new Label
        {
            Text = "v1.0.16",
            Font = new Font("Microsoft YaHei UI", 8F),
            ForeColor = Palette.Dim,
            AutoSize = true,
            BackColor = Color.Transparent,
            Anchor = AnchorStyles.Top | AnchorStyles.Right
        };
        var languageLabel = MakeLabel("语言 / Language", 8.3F, Palette.Muted);
        languageLabel.Location = new Point(229, 18);
        _languageCombo = new UiCombo
        {
            Name = "Language",
            AccessibleName = languageLabel.Text,
            AccessibleRole = AccessibleRole.ComboBox,
            Location = new Point(339, 9),
            Size = new Size(154, 32)
        };
        _languageCombo.SelectedIndexChanged += delegate { ChangeLanguage(); };
        header.Controls.Add(languageLabel);
        header.Controls.Add(_languageCombo);
        header.Controls.Add(logo);
        header.Controls.Add(title);
        header.Controls.Add(_headerSub);
        header.Controls.Add(_servicePill);
        header.Controls.Add(version);

        EventHandler place = delegate
        {
            int top = Math.Max(0, (header.Height - _servicePill.Height - version.Height) / 2);
            _servicePill.Location = new Point(header.Width - header.Padding.Right - _servicePill.Width, top);
            version.Location = new Point(_servicePill.Left + (_servicePill.Width - version.Width) / 2,
                _servicePill.Bottom + 2);
            _headerSub.Size = new Size(Math.Max(1, Math.Min(_servicePill.Left, version.Left) - _headerSub.Left - 8),
                _headerSub.Font.Height + 4);
        };
        version.SizeChanged += place;
        _servicePill.SizeChanged += place;
        header.Resize += place;
        place(null, EventArgs.Empty);
        return header;
    }

    private Panel BuildFooter()
    {
        var footer = new Panel
        {
            Dock = DockStyle.Bottom,
            Height = 38,
            BackColor = Color.FromArgb(8, 12, 23),
            Padding = new Padding(26, 0, 26, 0)
        };
        footer.Paint += delegate (object s, PaintEventArgs e)
        {
            using (var p = new Pen(Color.FromArgb(26, 38, 58)))
                e.Graphics.DrawLine(p, 0, 0, footer.Width, 0);
        };
        _logLabel = new Label
        {
            Dock = DockStyle.Fill,
            Text = "正在启动服务…",
            Font = new Font("Microsoft YaHei UI", 8.2F),
            ForeColor = Palette.Dim,
            TextAlign = ContentAlignment.MiddleLeft,
            AutoEllipsis = true
        };
        _statsLabel = new Label
        {
            Dock = DockStyle.Right,
            Width = 430,
            Text = "0 台设备 · 0 FPS · 0 Mbps",
            Font = new Font("Consolas", 8.5F),
            ForeColor = Palette.Muted,
            TextAlign = ContentAlignment.MiddleRight
        };
        footer.Controls.Add(_logLabel);
        footer.Controls.Add(_statsLabel);
        return footer;
    }

    private CardPanel BuildHero()
    {
        var card = new CardPanel { Height = 204, Padding = new Padding(7), BackColor = Palette.Card, Margin = new Padding(0, 0, 0, 16) };
        var grid = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 2,
            BackColor = Palette.Card,
            Padding = new Padding(15, 8, 15, 3)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 64F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36F));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100F));
        grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 32));

        var left = new Panel { Dock = DockStyle.Fill, BackColor = Palette.Card };
        var cap = MakeLabel("连接平板 / 手机", 8.8F, Palette.Muted);
        cap.Location = new Point(0, 0);
        _addressLabel = new Label
        {
            Text = "http://127.0.0.1:8765/",
            Font = new Font("Consolas", 15.5F, FontStyle.Bold),
            ForeColor = Palette.Text,
            AutoSize = false,
            Height = 32,
            Location = new Point(0, 22),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            AutoEllipsis = true
        };
        _ipHint = MakeLabel("正在获取本机地址…", 8.2F, Palette.Dim);
        _ipHint.Location = new Point(0, 58);
        _ipHint.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Location = new Point(0, 88),
            BackColor = Palette.Card
        };
        var copy = new UiButton { Text = "复制地址", Size = new Size(104, 38), Accent = true };
        copy.Click += delegate { CopyAddress(); };
        var open = new UiButton { Text = "本机预览", Size = new Size(104, 38) };
        open.Click += delegate { OpenLocalPreview(); };
        var refresh = new UiButton { Text = "刷新地址", Size = new Size(104, 38) };
        refresh.Click += delegate
        {
            // 这个按钮也承担“USB 没自动连上时手动重试”，避免用户只能重启程序。
            if (_usb != null && !_usb.IsConnected) _usb.Restart();
            UpdateUrl();
        };
        buttons.Controls.Add(copy);
        buttons.Controls.Add(open);
        buttons.Controls.Add(refresh);
        var hotspot = new UiButton { Text = "热点直连", Size = new Size(96, 38) };
        hotspot.Click += delegate { ToggleHotspotDirect(); };
        buttons.Controls.Add(hotspot);

        _usbHint = MakeLabel("USB 数据线：正在启动…", 8F, Palette.Cyan);
        _usbHint.AutoSize = false;
        _usbHint.AutoEllipsis = true;
        _usbHint.Dock = DockStyle.Fill;
        _usbHint.TextAlign = ContentAlignment.MiddleLeft;

        left.Controls.Add(cap);
        left.Controls.Add(_addressLabel);
        left.Controls.Add(_ipHint);
        left.Controls.Add(buttons);

        var right = new Panel { Dock = DockStyle.Fill, BackColor = Palette.Card };
        var pinCap = MakeLabel("连接 PIN", 8.8F, Palette.Muted);
        pinCap.Location = new Point(14, 0);
        _pinDisplay = new PinDisplay { Pin = _settings.Pin, Location = new Point(14, 24), Size = new Size(184, 58) };
        var pinRefresh = new UiButton { Text = "↻", Size = new Size(42, 38), Font = new Font("Segoe UI", 14F) };
        pinRefresh.Location = new Point(202, 34);
        pinRefresh.Click += delegate { RefreshPin(); };
        var pinNote = MakeLabel("每次启动可重新生成", 7.8F, Palette.Dim);
        pinNote.Location = new Point(14, 90);
        right.Controls.Add(pinCap);
        right.Controls.Add(_pinDisplay);
        right.Controls.Add(pinRefresh);
        right.Controls.Add(pinNote);

        grid.Controls.Add(left, 0, 0);
        grid.Controls.Add(right, 1, 0);
        grid.Controls.Add(_usbHint, 0, 1);
        grid.SetColumnSpan(_usbHint, 2);
        card.Controls.Add(grid);
        return card;
    }

    private CardPanel BuildSettings()
    {
        var card = new CardPanel { Height = 294, BackColor = Palette.Card, Margin = new Padding(0, 0, 0, 16) };
        var header = MakeLabel("显示与推流", 10.5F, Palette.Text, FontStyle.Bold);
        header.Location = new Point(22, 17);
        _serviceButton = new UiButton { Text = "启动服务", Size = new Size(104, 34), Accent = true };
        _serviceButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        _serviceButton.Click += delegate { ToggleServer(); };
        card.Controls.Add(header);
        card.Controls.Add(_serviceButton);

        var grid = new TableLayoutPanel
        {
            Location = new Point(20, 58),
            Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
            Height = 232,
            ColumnCount = 4,
            RowCount = 5,
            BackColor = Palette.Card,
            Padding = new Padding(0)
        };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36F));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 36F));
        for (int i = 0; i < 5; i++) grid.RowStyles.Add(new RowStyle(SizeType.Absolute, i == 4 ? 40 : 48));

        _linkCombo = new UiCombo { Dock = DockStyle.Fill };
        BindOptions(_linkCombo, new[] { "无线 · 同一 Wi-Fi", "有线 · USB-C 以太网/共享" }, Math.Max(0, Math.Min(1, _settings.LinkMode)));
        _linkCombo.SelectedIndexChanged += delegate { ApplyLinkMode(); };

        var displayPanel = new Panel { Dock = DockStyle.Fill, BackColor = Palette.Card };
        _displayCombo = new UiCombo { Dock = DockStyle.Fill };
        _displayCombo.SelectedIndexChanged += delegate { OnDisplayChanged(); };
        var refresh = new UiButton { Text = "刷新", Width = 77, Dock = DockStyle.Right };
        refresh.Click += delegate { RefreshMonitors(false); };
        displayPanel.Controls.Add(_displayCombo);
        displayPanel.Controls.Add(refresh);

        _modeCombo = new UiCombo { Dock = DockStyle.Fill };
        BindOptions(_modeCombo, new[] { "镜像 · 当前主屏", "扩展 · 第二块屏" }, 0);
        _modeCombo.SelectedIndexChanged += delegate { OnModeChanged(); };

        _fpsCombo = new UiCombo { Dock = DockStyle.Fill };
        _fpsCombo.SetItems(new[] { "24 FPS", "30 FPS", "45 FPS", "60 FPS", "90 FPS", "120 FPS" }, FpsIndex(_settings.TargetFps));
        _fpsCombo.SelectedIndexChanged += delegate { ApplyFps(); };

        _widthCombo = new UiCombo { Dock = DockStyle.Fill };
        BindOptions(_widthCombo, new[] { "1280 · 省带宽", "1600 · 均衡", "1920 · 高清", "2560 · 超清", "原图 · ≤4096" }, WidthIndex(_settings.MaxWidth));
        _widthCombo.SelectedIndexChanged += delegate { ApplyWidth(); };

        var qualityPanel = new Panel { Dock = DockStyle.Fill, BackColor = Palette.Card };
        _qualitySlider = new UiSlider { Dock = DockStyle.Fill, Value = _settings.Quality };
        _qualitySlider.ValueChanged += delegate
        {
            if (_syncing) return;
            _settings.Quality = _qualitySlider.Value;
            _capture.Quality = _qualitySlider.Value;
            _qualityValue.Text = _qualitySlider.Value.ToString();
            SaveSettings();
        };
        _qualityValue = new Label
        {
            Dock = DockStyle.Right,
            Width = 42,
            Text = _settings.Quality.ToString(),
            Font = new Font("Consolas", 11F, FontStyle.Bold),
            ForeColor = Palette.Cyan,
            TextAlign = ContentAlignment.MiddleRight
        };
        qualityPanel.Controls.Add(_qualitySlider);
        qualityPanel.Controls.Add(_qualityValue);

        grid.Controls.Add(MakeFieldLabel("网络模式"), 0, 0);
        grid.Controls.Add(_linkCombo, 1, 0);
        grid.Controls.Add(MakeFieldLabel("显示器"), 2, 0);
        grid.Controls.Add(displayPanel, 3, 0);
        grid.Controls.Add(MakeFieldLabel("模式"), 0, 1);
        grid.Controls.Add(_modeCombo, 1, 1);
        grid.Controls.Add(MakeFieldLabel("帧率"), 2, 1);
        grid.Controls.Add(_fpsCombo, 3, 1);
        grid.Controls.Add(MakeFieldLabel("推流上限"), 0, 2);
        grid.Controls.Add(_widthCombo, 1, 2);
        grid.Controls.Add(MakeFieldLabel("推流画质"), 2, 2);
        grid.Controls.Add(qualityPanel, 3, 2);
        grid.Controls.Add(MakeFieldLabel("远程控制"), 0, 3);
        var inputPanel = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, BackColor = Palette.Card, WrapContents = false };
        _inputCheck = new UiCheck { Text = "允许平板/手机触摸/鼠标（关闭后只读）", Checked = _settings.InputEnabled, Width = 400 };
        _inputCheck.CheckedChanged += delegate
        {
            _settings.InputEnabled = _inputCheck.Checked;
            _input.Enabled = _inputCheck.Checked;
            if (!_inputCheck.Checked) _input.ReleaseAll();
            SaveSettings();
        };
        inputPanel.Controls.Add(_inputCheck);
        grid.Controls.Add(inputPanel, 1, 3);
        grid.SetColumnSpan(inputPanel, 3);

        var checks = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            BackColor = Palette.Card
        };
        _cursorCheck = new UiCheck { Text = "显示鼠标指针（高帧率建议关）", Checked = _settings.DrawCursor, Width = 255 };
        _cursorCheck.CheckedChanged += delegate { _settings.DrawCursor = _cursorCheck.Checked; _capture.DrawCursor = _cursorCheck.Checked; SaveSettings(); };
        _adaptiveCheck = new UiCheck { Text = "自适应画质", Checked = _settings.AdaptiveQuality, Width = 165 };
        _adaptiveCheck.CheckedChanged += delegate { _settings.AdaptiveQuality = _adaptiveCheck.Checked; _capture.AdaptiveQuality = _adaptiveCheck.Checked; SaveSettings(); };
        checks.Controls.Add(_cursorCheck);
        checks.Controls.Add(_adaptiveCheck);
        grid.Controls.Add(checks, 0, 4);
        grid.SetColumnSpan(checks, 4);
        card.Controls.Add(grid);

        card.Resize += delegate
        {
            _serviceButton.Location = new Point(card.Width - 126, 16);
            grid.Width = card.Width - 40;
        };
        grid.Width = card.Width - 40;
        _serviceButton.Location = new Point(card.Width - 126, 16);
        return card;
    }

    private CardPanel BuildVirtualDisplayCard()
    {
        var card = new CardPanel { Height = 160, BackColor = Palette.Card, Margin = new Padding(0, 0, 0, 16) };
        var title = MakeLabel("扩展模式 · 真正的第二块屏", 10.5F, Palette.Text, FontStyle.Bold);
        title.Location = new Point(22, 17);
        _vddStatusLabel = MakeLabel("正在检测…", 8.5F, Palette.Muted);
        _vddStatusLabel.Location = new Point(22, 44);
        _vddNoteLabel = MakeLabel("扩展模式需要一块虚拟显示器。安装一次即可，之后点“添加虚拟屏”会自动出现在显示器列表里。", 8.2F, Palette.Dim);
        _vddNoteLabel.Location = new Point(22, 66);
        _vddNoteLabel.AutoSize = false;
        _vddNoteLabel.Height = 34;
        _vddNoteLabel.Width = card.Width - 44;
        _vddNoteLabel.Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.LeftToRight,
            WrapContents = false,
            AutoSize = true,
            Location = new Point(20, 100),
            BackColor = Palette.Card
        };
        _installVddButton = new UiButton { Text = "安装虚拟显示器", Size = new Size(126, 38) };
        _installVddButton.Click += delegate { InstallVirtualDisplay(); };
        _addVddButton = new UiButton { Text = "添加虚拟屏", Size = new Size(106, 38) };
        _addVddButton.Click += delegate { AddVirtualDisplay(); };
        _removeVddButton = new UiButton { Text = "移除虚拟屏", Size = new Size(106, 38), Danger = true };
        _removeVddButton.Click += delegate { RemoveVirtualDisplay(); };
        var refresh = new UiButton { Text = "刷新列表", Size = new Size(96, 38) };
        refresh.Click += delegate { RefreshMonitors(false); };
        buttons.Controls.Add(_installVddButton);
        buttons.Controls.Add(_addVddButton);
        buttons.Controls.Add(_removeVddButton);
        buttons.Controls.Add(refresh);

        card.Controls.Add(title);
        card.Controls.Add(_vddStatusLabel);
        card.Controls.Add(_vddNoteLabel);
        card.Controls.Add(buttons);
        return card;
    }

    private static Label MakeLabel(string text, float size, Color color, FontStyle style = FontStyle.Regular)
    {
        return new Label
        {
            Text = text,
            UseMnemonic = false,
            Font = new Font("Microsoft YaHei UI", size, style),
            ForeColor = color,
            AutoSize = true,
            BackColor = Color.Transparent
        };
    }

    private static Label MakeFieldLabel(string text)
    {
        return new Label
        {
            Text = text,
            Dock = DockStyle.Fill,
            Font = new Font("Microsoft YaHei UI", 8.8F),
            ForeColor = Palette.Muted,
            TextAlign = ContentAlignment.MiddleLeft,
            BackColor = Palette.Card
        };
    }

    private void ResizeCards()
    {
        if (_flow == null) return;
        // 不能只读 _flow.ClientSize：DPI/最大化时它可能还是上一次布局的旧宽度，
        // 会把卡片撑到窗口外面，表现为右侧被裁、拉伸时出现条带接缝。
        int available = _flow.Parent != null
            ? _flow.Parent.ClientSize.Width - _flow.Parent.Padding.Horizontal
            : _flow.ClientSize.Width;
        int width = Math.Max(640, available - 4);
        foreach (Control c in _flow.Controls) c.Width = width;
        _flow.Width = width;
        if (_vddNoteLabel != null) _vddNoteLabel.Width = Math.Max(300, width - 44);
        _flow.Height = _flow.Controls.Count > 0
            ? _flow.Controls.Cast<Control>().Sum(c => c.Height + c.Margin.Vertical) + 4
            : _flow.Height;

        int viewport = Math.Max(0, _content.ClientSize.Height - _content.Padding.Vertical);
        int maxOffset = Math.Max(0, _flow.Height - viewport);
        _scrollOffset = Math.Max(0, Math.Min(_scrollOffset, maxOffset));
        _flow.Left = _content.Padding.Left;
        _flow.Top = _content.Padding.Top - _scrollOffset;
    }

    private int _scrollOffset;
    private WheelFilter _wheelFilter;

    private void ScrollContent(int delta)
    {
        if (_content == null || _flow == null) return;
        int viewport = Math.Max(0, _content.ClientSize.Height - _content.Padding.Vertical);
        int maxOffset = Math.Max(0, _flow.Height - viewport);
        _scrollOffset = Math.Max(0, Math.Min(_scrollOffset - delta, maxOffset));
        _flow.Top = _content.Padding.Top - _scrollOffset;
    }

    /// <summary>把滚轮事件路由到内容区，不再依赖 AutoScroll 的原生滚动条。</summary>
    private sealed class WheelFilter : IMessageFilter
    {
        private const int WM_MOUSEWHEEL = 0x020A;
        private readonly MainForm _form;

        public WheelFilter(MainForm form) { _form = form; }

        public bool PreFilterMessage(ref Message m)
        {
            if (m.Msg != WM_MOUSEWHEEL || _form._content == null) return false;
            if (!_form._content.RectangleToScreen(_form._content.ClientRectangle).Contains(Cursor.Position))
                return false;
            int delta = (short)((long)m.WParam >> 16);
            _form.ScrollContent(delta);
            return true;
        }
    }

    private void StartServer()
    {
        if (_server.IsRunning) return;
        try
        {
            EnsureFirewallRule(_settings.Port);
            _server.LinkMode = _settings.LinkMode;
            _server.Start(_settings.Port, _settings.Pin);
            SetServiceState("服务运行中", Palette.Green, "停止服务");
            UpdateUrl();
            _logLabel.Text = T("服务已启动，等待设备连接…");
        }
        catch (SocketException ex)
        {
            SetServiceState("端口被占用", Palette.Red, "重试启动");
            _logLabel.Text = string.Format(T("启动失败：端口 {0} 被占用（{1}）"), _settings.Port, ex.Message);
            MessageBox.Show(this, string.Format(T("端口 {0} 被占用，无法启动服务。\r\n请关闭占用该端口的程序后重试。"), _settings.Port),
                "PadScreen", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
        catch (Exception ex)
        {
            SetServiceState("启动失败", Palette.Red, "重试启动");
            _logLabel.Text = T("启动失败：") + ex.Message;
        }
    }

    private void ToggleServer()
    {
        if (_server.IsRunning)
        {
            _server.Stop();
            _usb?.Stop();
            SetServiceState("服务已停止", Palette.Amber, "启动服务");
            _logLabel.Text = T("服务与 USB 直连已停止。");
        }
        else
        {
            StartServer();
            _usb?.Start();
        }
        UpdateAll();
    }

    private void UpdateAll()
    {
        if (IsDisposed) return;
        _pinDisplay.Pin = _settings.Pin;
        _addressLabel.Text = _url;
        int clients = _lastStats != null ? _lastStats.Clients : _server.ClientCount + (_usb != null && _usb.IsConnected ? 1 : 0);
        _statsLabel.Text = UiLanguage.DeviceCount(clients) + " · " + RateLabel() + " · " + Fmt(_lastStats != null ? _lastStats.Mbps : 0, 1) + " Mbps";
        string channel = _usb != null && _usb.IsConnected ? T("USB 数据线") : (_server.IsRunning ? T("Wi‑Fi / 网络") : T("未连接"));
        var source = _capture.Monitor;
        if (source != null)
        {
            string original = T("源屏 ") + source.Bounds.Width + "×" + source.Bounds.Height;
            var stats = _lastStats;
            if (clients > 0 && stats != null && stats.Width > 0 && stats.Height > 0)
                _headerSub.Text = channel + " · " + original + T(" · 推流 ") + stats.Width + "×" + stats.Height
                    + " · " + (_capture.VideoActive ? "H.264" : _capture.Backend) + T(" · 编码 ") + Fmt(stats.EncodeMs, 1) + " ms"
                    + EffectiveLimit(source.RefreshHz);
            else
                _headerSub.Text = channel + " · " + original + T(" · 预计 ") + _server.ExpectedStreamWidth + "×"
                    + _server.ExpectedStreamHeight + " · " + _capture.TargetFps + " FPS";
        }
        if (clients > 0 && !_capture.VideoActive && _capture.VideoError.Length != 0)
        {
            string tip = "PadScreen · " + _capture.Backend + " / JPEG · " + _capture.VideoError
                + (_capture.RetryingVideo ? " · " + T("自动重试中") : "");
            _tray.Text = tip.Length > 120 ? tip[..120] : tip;
        }
        else if (_tray.Text != Text) _tray.Text = Text;
        if (_usb != null && _usb.IsConnected)
        {
            if (_serviceState != "USB 已连接") SetServiceState("USB 已连接", Palette.Green);
        }
        else if (_serviceState == "USB 已连接")
        {
            SetServiceState(_server.IsRunning ? "服务运行中" : "服务已停止",
                _server.IsRunning ? Palette.Green : Palette.Amber);
        }
        if (_usbHint != null && _usb != null)
        {
            _usbHint.Text = _usb.IsConnected ? T("USB：已连接（当前主通道）") : T(_usb.Status ?? "");
            if (_adbStatus != null) _usbHint.Text += " · " + _adbStatus();
            _usbHint.ForeColor = _usb.IsConnected ? Palette.Green : Palette.Cyan;
        }
        UpdateVddStatus();
        _addVddButton.Enabled = !_vddBusy;
        _removeVddButton.Enabled = !_vddBusy && _vdd != null && _vdd.Installed;
    }

    private string EffectiveLimit(int screenHz)
    {
        if (!_capture.VideoActive) return "";
        int requested = _capture.TargetFps;
        int limit = VideoCadence.Limit(requested, screenHz, _usb?.Video?.PanelHz ?? 0);
        return limit < requested ? T(" · 当前上限 ") + limit + " FPS" : "";
    }

    private string RateLabel()
    {
        if (_usb != null && _usb.IsConnected)
        {
            string sent = T("发送 ") + Fmt(_usb.SentFps, 0);
            string shown = _usb.DisplayFps is double rate ? T(" · 显示 ") + Fmt(rate, 0) : "";
            return (_capture.StaticDesktop ? T("静止 · ") : "") + sent + shown + " FPS";
        }
        return _capture.StaticDesktop ? T("静止保活") : Fmt(_capture.CurrentFps, 0) + " FPS";
    }

    private void TickUi()
    {
        if (IsDisposed) return;
        if (_lastStats != null)
        {
            int clients = _lastStats.Clients;
            _statsLabel.Text = UiLanguage.DeviceCount(clients) + " · " + RateLabel() + " · " + Fmt(_lastStats.Mbps, 1) + " Mbps";
        }
        var sig = string.Join("|", _monitors.Select(m => m.DeviceName + ":" + m.Bounds + ":" + m.RefreshHz + ":" + m.IsPrimary + ":" + m.VirtualAdapterKey));
        var now = MonitorService.GetMonitors();
        var newSig = string.Join("|", now.Select(m => m.DeviceName + ":" + m.Bounds + ":" + m.RefreshHz + ":" + m.IsPrimary + ":" + m.VirtualAdapterKey));
        if (newSig != sig || _refreshPending)
        {
            RefreshMonitors(true);
            RefreshVddAsync();
        }
        // 虚拟显示器检测涉及注册表/进程查询，别每 800ms 跑一次，减少后台 CPU。
        if (_vdd == null && Environment.TickCount64 - _lastVddCheck > 10000)
        {
            _lastVddCheck = Environment.TickCount64;
            RefreshVddAsync();
        }
        UpdateVddStatus();

        // 安卓 USB：每 5 秒确保一次 adb reverse，插上开 USB 调试的手机即可用 127.0.0.1 连接。
        if (Environment.TickCount64 - _lastAdbCheck > 5000 && !_adbBusy)
        {
            _lastAdbCheck = Environment.TickCount64;
            _adbBusy = true;
            Task.Run(delegate
            {
                var status = AdbService.EnsureReverse(_settings.Port);
                try
                {
                    BeginInvoke(new Action(delegate
                    {
                        _adbStatus = status;
                        _adbBusy = false;
                        UpdateAll();
                    }));
                }
                catch { _adbBusy = false; }
            });
        }
    }

    private void UpdateVddStatus()
    {
        if (_vdd == null)
        {
            _vddStatusLabel.Text = T("正在检测虚拟显示器…");
            _vddStatusLabel.ForeColor = Palette.Muted;
            _removeVddButton.Enabled = false;
            return;
        }
        bool hasVirtual = _monitors.Any(m => m.IsVirtual);
        if (_vdd.Installed)
        {
            string firstLine = string.IsNullOrWhiteSpace(_vdd.StatusText) ? "" : _vdd.StatusText.Split('\n')[0].Trim();
            _vddStatusLabel.Text = hasVirtual ? T("已连接虚拟显示器 · ") + T(firstLine) : T("驱动已安装 · 尚未添加虚拟屏");
            _vddStatusLabel.ForeColor = hasVirtual ? Palette.Green : Palette.Cyan;
            _installVddButton.Text = string.IsNullOrEmpty(_vdd.ControlPanelPath) ? T("添加虚拟屏") : T("打开控制面板");
        }
        else
        {
            _vddStatusLabel.Text = T("未安装 · 扩展模式需要一次性安装虚拟显示器驱动");
            _vddStatusLabel.ForeColor = Palette.Amber;
            _installVddButton.Text = T("安装虚拟显示器");
        }
        _removeVddButton.Enabled = _vdd.Installed;
    }

    private bool _refreshPending;
    private void RefreshMonitors(bool preserveSelection)
    {
        _refreshPending = !_server.TrySyncMonitors(() => RefreshMonitorsCore(preserveSelection));
    }

    private void RefreshMonitorsCore(bool preserveSelection)
    {
        string wanted = preserveSelection ? (_capture.Monitor?.DeviceName ?? _current?.DeviceName ?? _settings.MonitorDevice) : _settings.MonitorDevice;
        var list = MonitorService.GetMonitors();
        _monitors.Clear();
        _monitors.AddRange(list);

        _syncing = true;
        _displayCombo.SetItems(MonitorNames(), 0);
        var target = MonitorService.Find(_monitors, wanted);
        if (target == null && _current != null) target = MonitorService.Find(_monitors, _current.DeviceName);
        int idx = target != null ? _monitors.IndexOf(target) : 0;
        _displayCombo.SelectedIndex = idx;
        _syncing = false;

        if (idx >= 0 && idx < _monitors.Count)
        {
            _current = _monitors[idx];
            _capture.SetMonitor(_current);
            _input.Monitor = _current;
            // 自动刷新（显示器休眠/驱动重载）不能把用户保存的扩展屏悄悄改回主屏。
            // 只有用户显式选择显示器/模式时才写 MonitorDevice。
        }

        // 模式只是当前选中显示器的映射：主屏=镜像，任何非主屏=扩展。
        // 不再用 IsVirtual 反推模式，否则驱动名称识别不到时会出现“实际已扩展但显示镜像”。
        _syncing = true;
        _modeCombo.SelectedIndex = _current != null && !_current.IsPrimary ? 1 : 0;
        _syncing = false;
        UpdateUrl();
        UpdateAll();
        if (IsHandleCreated) _server.PublishDisplays();
    }

    private void OnDisplayChanged()
    {
        if (_syncing) return;
        int idx = _displayCombo.SelectedIndex;
        if (idx < 0 || idx >= _monitors.Count) return;
        _current = _monitors[idx];
        _capture.SetMonitor(_current);
        _input.Monitor = _current;
        _settings.MonitorDevice = _current.DeviceName;
        SaveSettings();
        _syncing = true;
        _modeCombo.SelectedIndex = _current.IsPrimary ? 0 : 1;
        _syncing = false;
        _logLabel.Text = T("已切换到 ") + UiLanguage.MonitorLabel(_current);
        UpdateAll();
    }

    private void OnModeChanged()
    {
        if (_syncing) return;
        if (_modeCombo.SelectedIndex == 1)
        {
            var virt = _monitors.FirstOrDefault(m => m.IsVirtual && !m.IsPrimary)
                       ?? _monitors.FirstOrDefault(m => !m.IsPrimary);
            if (virt == null)
            {
                _logLabel.Text = _monitors.Any(m => m.IsVirtual && m.IsPrimary)
                    ? T("虚拟屏当前被 Windows 设为主屏，无法作为扩展屏。请在 Windows 显示设置里把主屏切回物理屏。")
                    : T("还没有第二块显示器。请先点“安装虚拟显示器”，再点“添加虚拟屏”。");
                _syncing = true;
                _modeCombo.SelectedIndex = 0;
                _syncing = false;
                UpdateVddStatus();
                return;
            }
            int idx = _monitors.IndexOf(virt);
            _syncing = true;
            _displayCombo.SelectedIndex = idx;
            _syncing = false;
            _current = virt;
            _capture.SetMonitor(virt);
            _input.Monitor = virt;
            _settings.MonitorDevice = virt.DeviceName;
            SaveSettings();
            _logLabel.Text = T("扩展模式：设备显示虚拟屏 ") + virt.DeviceName;
        }
        else
        {
            var primary = _monitors.FirstOrDefault(m => m.IsPrimary) ?? _monitors.FirstOrDefault();
            if (primary != null)
            {
                _syncing = true;
                _displayCombo.SelectedIndex = _monitors.IndexOf(primary);
                _syncing = false;
                _current = primary;
                _capture.SetMonitor(primary);
                _input.Monitor = primary;
                _settings.MonitorDevice = primary.DeviceName;
                SaveSettings();
                _logLabel.Text = T("镜像模式：设备显示主屏");
            }
        }
        UpdateAll();
    }

    private void ApplyFps()
    {
        if (_syncing) return;
        int[] values = { 24, 30, 45, 60, 90, 120 };
        int idx = Math.Max(0, Math.Min(values.Length - 1, _fpsCombo.SelectedIndex));
        _settings.TargetFps = values[idx];
        _capture.TargetFps = values[idx];
        SaveSettings();
    }

    private void ApplyWidth()
    {
        if (_syncing) return;
        int[] values = { 1280, 1600, 1920, 2560, 4096 };
        int idx = Math.Max(0, Math.Min(values.Length - 1, _widthCombo.SelectedIndex));
        _settings.MaxWidth = values[idx];
        _capture.MaxWidth = values[idx];
        SaveSettings();
    }

    private void ApplyLinkMode()
    {
        if (_syncing) return;
        _settings.LinkMode = _linkCombo.SelectedIndex == 1 ? 1 : 0;
        _server.LinkMode = _settings.LinkMode;
        SaveSettings();
        UpdateUrl();
        UpdateAll();
        _logLabel.Text = _settings.LinkMode == 1
            ? T("已切换到有线模式：请让平板/手机通过 USB-C 以太网/共享接入同一网段。")
            : T("已切换到无线模式：平板/手机与电脑连接同一 Wi-Fi。");
    }

    private static int FpsIndex(int fps)
    {
        if (fps >= 120) return 5;
        if (fps >= 90) return 4;
        if (fps >= 60) return 3;
        if (fps >= 45) return 2;
        if (fps >= 30) return 1;
        return 0;
    }

    private static int WidthIndex(int width)
    {
        if (width > 2560) return 4;
        if (width >= 2560) return 3;
        if (width >= 1920) return 2;
        if (width >= 1600) return 1;
        return 0;
    }

    private void RefreshPin()
    {
        _settings.Pin = AppSettings.NewPin();
        _server.Pin = _settings.Pin;
        _pinDisplay.Pin = _settings.Pin;
        SaveSettings();
        _logLabel.Text = string.Format(T("PIN 已更新为 {0}，已连接的设备不受影响。"), _settings.Pin);
    }

    private void UpdateUrl()
    {
        var ep = NetworkInfo.Pick(_settings.LinkMode);
        _url = ep != null
            ? "http://" + ep.IP + ":" + _settings.Port + "/"
            : "http://127.0.0.1:" + _settings.Port + "/";
        var all = NetworkInfo.GetEndpoints();
        if (_addressLabel != null) _addressLabel.Text = _url;
        if (_ipHint != null)
        {
            if (ep == null)
            {
                _ipHint.Text = T("没有检测到可用的局域网 IPv4 地址，请检查 Wi-Fi / 网线。");
            }
            else if (_settings.LinkMode == 1 && !ep.Wired)
            {
                _ipHint.Text = string.Format(T("未检测到有线网卡，已回退到 {0}（{1}）。请连接 USB-C 以太网/共享后点刷新。"), T(ep.Kind), ep.IP);
            }
            else if (_settings.LinkMode == 0 && !ep.Wireless)
            {
                _ipHint.Text = string.Format(T("未检测到 Wi-Fi 地址，已回退到 {0}（{1}）。USB 直连不依赖此地址。"), T(ep.Kind), ep.IP);
            }
            else
            {
                string others = string.Join(" · ", all.Where(e => e.IP != ep.IP).Select(e => e.IP + "(" + T(e.Kind) + ")").Take(2));
                _ipHint.Text = T(ep.Kind) + T(" 地址 ") + ep.IP + (string.IsNullOrEmpty(others) ? "" : T("；其他：") + others);
            }
        }
    }

    private long _lastVddCheck;
    private bool _hotspotOn;
    private long _lastAdbCheck;
    private bool _adbBusy;
    private Func<string> _adbStatus;

    /// <summary>
    /// 不经过路由器：尝试用 Windows 自带的 hostednetwork / 移动热点在电脑上开一个 Wi-Fi。
    /// Windows 11 部分网卡已禁用 hostednetwork，会给出“用系统移动热点”的兜底说明。
    /// </summary>
    private void ToggleHotspotDirect()
    {
        if (_hotspotOn)
        {
            _hotspotOn = false;
            try { RunTool("netsh", "wlan stop hostednetwork"); } catch { }
            _logLabel.Text = T("已请求停止电脑热点。");
            return;
        }
        try
        {
            RunTool("netsh", "wlan set hostednetwork mode=allow ssid=PadScreen-Hotspot key=12345678");
            RunTool("netsh", "wlan start hostednetwork");
            _hotspotOn = true;
            _logLabel.Text = T("电脑热点：SSID PadScreen-Hotspot · 密码 12345678。iPad 连上后仍用窗口显示的地址 + PIN 连接（路由器都不需要）。");
        }
        catch
        {
            _logLabel.Text = T("这张网卡不支持 hostednetwork。请改用 Windows 设置 → 网络和 Internet → 移动热点，开启后让 iPad 连接该热点，再回到 PadScreen 用新地址连接。");
        }
    }

    /// <summary>管理员模式下自动放行防火墙，Wi-Fi 下 iPad 才连得上；规则存在则重建。</summary>
    private static void EnsureFirewallRule(int port)
    {
        try
        {
            string exe = System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName ?? "";
            string rule = "PadScreen Streaming";
            RunTool("netsh", "advfirewall firewall delete rule name=\"" + rule + "\"");
            RunTool("netsh", "advfirewall firewall add rule name=\"" + rule + "\" dir=in action=allow protocol=TCP localport=" + port
                + " program=\"" + exe + "\" enable=yes profile=any");
            RunTool("netsh", "advfirewall firewall add rule name=\"" + rule + " Out\" dir=out action=allow protocol=TCP remoteport=" + port
                + " program=\"" + exe + "\" enable=yes profile=any");
        }
        catch { }
    }

    private static void RunTool(string file, string args)
    {
        using (var p = new System.Diagnostics.Process())
        {
            p.StartInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = file,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                WindowStyle = System.Diagnostics.ProcessWindowStyle.Hidden
            };
            p.Start();
            p.WaitForExit(15000);
            if (p.ExitCode != 0) throw new System.ComponentModel.Win32Exception(p.ExitCode);
        }
    }

    private void CopyAddress()
    {
        try
        {
            string oneClick = _url + "?pin=" + _settings.Pin;
            Clipboard.SetText(oneClick);
            _logLabel.Text = T("已复制一键连接地址（含 PIN）：") + oneClick;
        }
        catch (Exception ex)
        {
            _logLabel.Text = T("复制失败：") + ex.Message;
        }
    }

    private void OpenLocalPreview()
    {
        try
        {
            string local = "http://127.0.0.1:" + _settings.Port + "/?pin=" + _settings.Pin;
            Process.Start(new ProcessStartInfo(local) { UseShellExecute = true });
            _logLabel.Text = T("已打开本机预览：") + local;
        }
        catch (Exception ex)
        {
            _logLabel.Text = T("打开浏览器失败：") + ex.Message;
        }
    }

    private async void InstallVirtualDisplay()
    {
        if (_vdd == null || !_vdd.Installed)
        {
            string bundled = VirtualDisplayService.FindBundledSetup();
            if (bundled != null)
            {
                _logLabel.Text = T("正在安装随包附带的虚拟显示器驱动（请在 UAC 中允许）…");
                string bundledMsg = "";
                await Task.Run(delegate { VirtualDisplayService.InstallBundled(out bundledMsg); });
                _logLabel.Text = bundledMsg + T(" 正在刷新显示器…");
                await Task.Delay(2500);
                var detected = await Task.Run(delegate { return VirtualDisplayService.Detect(); });
                _vdd = detected;
                RefreshMonitors(true);
                UpdateVddStatus();
                if (_vdd.Installed)
                {
                    AddVirtualDisplay();
                }
                return;
            }
        }
        if (_vdd != null && _vdd.Installed)
        {
            if (!string.IsNullOrEmpty(_vdd.ControlPanelPath))
            {
                try
                {
                    Process.Start(new ProcessStartInfo(_vdd.ControlPanelPath) { UseShellExecute = true });
                    _logLabel.Text = T("已打开 Parsec 控制面板，请点 Add display 添加虚拟屏。");
                    return;
                }
                catch { }
            }
            AddVirtualDisplay();
            return;
        }
        string msg;
        if (VirtualDisplayService.LaunchInstaller(out msg))
        {
            _logLabel.Text = msg;
        }
        else
        {
            _logLabel.Text = msg;
            MessageBox.Show(this, msg, "PadScreen", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }

    private async void AddVirtualDisplay()
    {
        if (_vddBusy) return;
        _vddBusy = true;
        UpdateAll();
        _logLabel.Text = T("正在添加虚拟显示器…");
        string msg = "";
        try
        {
            await Task.Run(delegate { VirtualDisplayService.TryAdd(out msg); });
            _logLabel.Text = msg;
            await Task.Delay(1800);
            RefreshMonitors(true);
            RefreshVddAsync();
        }
        finally
        {
            _vddBusy = false;
            UpdateAll();
        }
    }

    private async void RemoveVirtualDisplay()
    {
        if (_vddBusy) return;
        if (MessageBox.Show(this, T("移除最后添加的虚拟显示器？\r\n如果设备正在使用扩展屏，请先把窗口移回主屏。"),
            "PadScreen", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        _vddBusy = true;
        UpdateAll();
        string msg = "";
        try
        {
            await Task.Run(delegate { VirtualDisplayService.TryRemove(out msg); });
            _logLabel.Text = msg;
            await Task.Delay(1200);
            RefreshMonitors(true);
            RefreshVddAsync();
        }
        finally
        {
            _vddBusy = false;
            UpdateAll();
        }
    }

    private async void RefreshVddAsync()
    {
        if (_vddLoading) return;
        _vddLoading = true;
        try
        {
            var detected = await Task.Run(delegate { return VirtualDisplayService.Detect(); });
            _vdd = detected;
        }
        catch { }
        finally
        {
            _vddLoading = false;
        }
        UpdateVddStatus();
    }

    private void SaveSettings()
    {
        _settings.Save();
        // Windows 本地改设置也要通知客户端；USB 没有 WebSocket 广播通道，单独发一份。
        try
        {
            _server.PublishSettings();
            if (_usb != null && _usb.IsConnected) _usb.SendJson(_server.BuildSettingsJson());
        }
        catch { }
    }

    private void SafeRemoteSettings(int fps, int maxw, int quality, string display, bool virtualDisplay)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(delegate
            {
                // A resolution change invalidates the cached bounds. An older
                // BeginInvoke must not switch back to a stale monitor or width.
                var live = _capture.Monitor;
                if (live == null || live.DeviceName != display || _capture.MaxWidth != maxw ||
                    _capture.TargetFps != fps || _capture.Quality != quality) return;
                if (!_monitors.Any(m => m.DeviceName == display && m.Bounds == live.Bounds && m.IsPrimary == live.IsPrimary))
                    RefreshMonitors(true);
                if (_capture.Monitor?.DeviceName != display) return;
                _syncing = true;
                try
                {
                    _settings.TargetFps = fps;
                    _settings.MaxWidth = maxw;
                    _settings.Quality = quality;
                    _settings.MonitorDevice = display;
                    _fpsCombo.SelectedIndex = FpsIndex(fps);
                    _widthCombo.SelectedIndex = WidthIndex(maxw);
                    _qualitySlider.Value = quality;
                    _qualityValue.Text = quality.ToString();
                    int idx = _monitors.FindIndex(m => m.DeviceName == display);
                    if (idx >= 0)
                    {
                        _displayCombo.SelectedIndex = idx;
                        _current = _capture.Monitor;
                    }
                    _modeCombo.SelectedIndex = (_current != null && !_current.IsPrimary) ? 1 : 0;
                    SaveSettings();
                }
                finally
                {
                    _syncing = false;
                }
                UpdateAll();
            }));
        }
        catch { }
    }

    private void SafeUpdate()
    {
        if (IsDisposed || !IsHandleCreated) return;
        try { BeginInvoke(new Action(UpdateAll)); } catch { }
    }

    private void SafeLog(string message)
    {
        if (IsDisposed || !IsHandleCreated) return;
        try
        {
            BeginInvoke(new Action(delegate
            {
                if (_logLabel != null) _logLabel.Text = message;
            }));
        }
        catch { }
    }

    private void RestoreFromTray()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            // 让 DWM 合成整个窗口，避免最大化/拉伸/DPI 切换时出现条带接缝。
            cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
            return cp;
        }
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        BeginInvoke(new Action(delegate
        {
            PerformLayout();
            ResizeCards();
            Invalidate(true);
            Update();
        }));
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (IsHandleCreated)
        {
            ResizeCards();
            Invalidate(true);
        }
    }

    private void OnClosing(object sender, FormClosingEventArgs e)
    {
        if (!_reallyExit && e.CloseReason == CloseReason.UserClosing && _tray != null)
        {
            // 点 X 最小化到托盘，保持服务继续运行；真正退出走托盘菜单“退出”。
            e.Cancel = true;
            Hide();
            _tray.ShowBalloonTip(1500, T("PadScreen 仍在运行"),
                T("服务与 USB 直连没有停止。双击托盘图标恢复窗口；右键托盘菜单可退出。"), ToolTipIcon.Info);
            return;
        }
        _reallyExit = true;
        if (_wheelFilter != null) Application.RemoveMessageFilter(_wheelFilter);
        _uiTimer?.Stop();
        try { _usb?.Dispose(); } catch { }
        try { _server.Dispose(); } catch { }
        try { _capture.Dispose(); } catch { }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _settings.Save();
    }

    private static string Fmt(double v, int digits)
    {
        return v.ToString("F" + digits, System.Globalization.CultureInfo.InvariantCulture);
    }

    private static Icon LoadAppIcon()
    {
        try
        {
            string disk = Path.Combine(AppContext.BaseDirectory, "padscreen.ico");
            if (File.Exists(disk))
            {
                return new Icon(disk);
            }
        }
        catch { }

        try
        {
            using (var s = typeof(MainForm).Assembly.GetManifestResourceStream("PadScreen.AppIcon"))
            {
                if (s != null) return new Icon(s);
            }
        }
        catch { }

        try
        {
            var ico = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
            if (ico != null) return ico;
        }
        catch { }
        return SystemIcons.Application;
    }

    private static Image LoadLogoBitmap()
    {
        try
        {
            var ico = LoadAppIcon();
            return ico.ToBitmap();
        }
        catch { return null; }
    }
}
