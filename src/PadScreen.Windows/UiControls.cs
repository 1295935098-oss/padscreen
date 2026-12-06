using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace PadScreen;

internal static class Palette
{
    public static readonly Color Bg = Color.FromArgb(6, 9, 18);
    public static readonly Color Bg2 = Color.FromArgb(10, 15, 28);
    public static readonly Color Card = Color.FromArgb(15, 23, 42);
    public static readonly Color Card2 = Color.FromArgb(17, 26, 46);
    public static readonly Color Line = Color.FromArgb(35, 48, 72);
    public static readonly Color Text = Color.FromArgb(241, 245, 249);
    public static readonly Color Muted = Color.FromArgb(148, 163, 184);
    public static readonly Color Dim = Color.FromArgb(100, 116, 139);
    public static readonly Color Cyan = Color.FromArgb(34, 211, 238);
    public static readonly Color Violet = Color.FromArgb(167, 139, 250);
    public static readonly Color Green = Color.FromArgb(52, 211, 153);
    public static readonly Color Red = Color.FromArgb(251, 113, 133);
    public static readonly Color Amber = Color.FromArgb(251, 191, 36);
}

internal sealed class CardPanel : Panel
{
    public int Radius { get; set; } = 16;
    public Color BorderColor { get; set; } = Palette.Line;
    public bool DrawBorder { get; set; } = true;

    public CardPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
        BackColor = Palette.Card;
        Padding = new Padding(20);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        e.Graphics.Clear(Parent != null ? Parent.BackColor : Palette.Bg);
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = Rounded(rect, Radius))
        using (var brush = new SolidBrush(BackColor))
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.FillPath(brush, path);
            if (DrawBorder)
            {
                using (var pen = new Pen(BorderColor))
                    e.Graphics.DrawPath(pen, path);
            }
        }
    }

    public static GraphicsPath Rounded(Rectangle r, int radius)
    {
        int d = Math.Max(1, Math.Min(radius * 2, Math.Min(r.Width, r.Height)));
        var path = new GraphicsPath();
        path.AddArc(r.X, r.Y, d, d, 180, 90);
        path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}

internal sealed class GradientPanel : Panel
{
    public Color TopColor { get; set; } = Color.FromArgb(12, 18, 34);
    public Color BottomColor { get; set; } = Color.FromArgb(7, 11, 22);

    public GradientPanel()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        using (var brush = new LinearGradientBrush(ClientRectangle, TopColor, BottomColor, LinearGradientMode.Vertical))
            e.Graphics.FillRectangle(brush, ClientRectangle);
        using (var pen = new Pen(Color.FromArgb(25, 40, 62)))
            e.Graphics.DrawLine(pen, 0, Height - 1, Width, Height - 1);
    }
}

internal sealed class UiButton : Control
{
    private bool _hover;
    private bool _pressed;

    public bool Accent { get; set; }
    public bool Danger { get; set; }
    public bool Ghost { get; set; } = true;
    public int Radius { get; set; } = 10;

    public UiButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Cursor = Cursors.Hand;
        Font = new Font("Microsoft YaHei UI", 9F, FontStyle.Regular);
        Size = new Size(96, 36);
        TabStop = true;
        BackColor = Color.Transparent;
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
    protected override void OnMouseUp(MouseEventArgs e)
    {
        bool fire = _pressed && ClientRectangle.Contains(e.Location);
        _pressed = false; Invalidate();
        if (fire) OnClick(EventArgs.Empty);
        base.OnMouseUp(e);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OnClick(EventArgs.Empty); e.Handled = true; }
        base.OnKeyDown(e);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = CardPanel.Rounded(rect, Radius))
        {
            Color fill;
            Color border;
            Color text;
            if (!Enabled)
            {
                fill = Color.FromArgb(20, 28, 44);
                border = Color.FromArgb(34, 45, 64);
                text = Palette.Dim;
            }
            else if (Accent)
            {
                using (var brush = new LinearGradientBrush(rect, Palette.Cyan, Palette.Violet, LinearGradientMode.Horizontal))
                    g.FillPath(brush, path);
                fill = Color.Transparent;
                border = Color.Transparent;
                text = Color.FromArgb(4, 16, 26);
            }
            else
            {
                fill = Danger
                    ? (_hover ? Color.FromArgb(60, 30, 42) : Color.FromArgb(38, 22, 34))
                    : (_hover ? Color.FromArgb(28, 42, 64) : Color.FromArgb(18, 28, 46));
                border = Danger ? Color.FromArgb(120, 58, 74) : Color.FromArgb(52, 70, 96);
                text = Danger ? Color.FromArgb(253, 164, 175) : Palette.Text;
            }
            if (fill != Color.Transparent)
            {
                using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
                using (var pen = new Pen(border)) g.DrawPath(pen, path);
            }
            if (_pressed) using (var brush = new SolidBrush(Color.FromArgb(30, 0, 0, 0))) g.FillPath(brush, path);
            TextRenderer.DrawText(g, Text ?? "", Font, rect, text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }
}

internal sealed class UiSlider : Control
{
    private bool _dragging;
    private int _min = 35;
    private int _max = 90;
    private int _value = 72;

    public event EventHandler ValueChanged;

    public int Minimum { get { return _min; } set { _min = value; Invalidate(); } }
    public int Maximum { get { return _max; } set { _max = value; Invalidate(); } }
    public int Value
    {
        get { return _value; }
        set
        {
            int v = Math.Max(_min, Math.Min(_max, value));
            if (v != _value) { _value = v; Invalidate(); var h = ValueChanged; if (h != null) h(this, EventArgs.Empty); }
        }
    }

    public UiSlider()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Height = 30;
        Cursor = Cursors.Hand;
        BackColor = Color.Transparent;
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        if (e.Button == MouseButtons.Left) { _dragging = true; Capture = true; SetFromX(e.X); }
        base.OnMouseDown(e);
    }
    protected override void OnMouseMove(MouseEventArgs e) { if (_dragging) SetFromX(e.X); base.OnMouseMove(e); }
    protected override void OnMouseUp(MouseEventArgs e) { _dragging = false; Capture = false; base.OnMouseUp(e); }

    private void SetFromX(int x)
    {
        int pad = 10;
        int w = Math.Max(1, Width - pad * 2);
        double t = Math.Max(0, Math.Min(1, (x - pad) / (double)w));
        Value = _min + (int)Math.Round(t * (_max - _min));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int pad = 10;
        int cy = Height / 2;
        int trackW = Width - pad * 2;
        var track = new Rectangle(pad, cy - 3, trackW, 6);
        using (var b = new SolidBrush(Color.FromArgb(30, 41, 59)))
            g.FillPath(b, CardPanel.Rounded(track, 6));
        double t = (_value - _min) / (double)Math.Max(1, _max - _min);
        int fillW = (int)Math.Round(trackW * t);
        if (fillW > 2)
        {
            var fill = new Rectangle(pad, cy - 3, fillW, 6);
            using (var b = new LinearGradientBrush(new Rectangle(pad, 0, Math.Max(2, trackW), 1), Palette.Cyan, Palette.Violet, LinearGradientMode.Horizontal))
                g.FillPath(b, CardPanel.Rounded(fill, 6));
        }
        int kx = pad + fillW;
        using (var glow = new SolidBrush(Color.FromArgb(45, Palette.Cyan)))
            g.FillEllipse(glow, kx - 11, cy - 11, 22, 22);
        using (var b = new SolidBrush(Color.FromArgb(240, 248, 252)))
            g.FillEllipse(b, kx - 7, cy - 7, 14, 14);
        using (var p = new Pen(Palette.Cyan, 2))
            g.DrawEllipse(p, kx - 7, cy - 7, 14, 14);
    }
}

internal sealed class UiCombo : Control
{
    private readonly List<string> _items = new List<string>();
    private int _selected = -1;
    private bool _hover;
    private bool _open;

    public event EventHandler SelectedIndexChanged;

    public IReadOnlyList<string> Items { get { return _items; } }
    public int SelectedIndex
    {
        get { return _selected; }
        set
        {
            int v = _items.Count == 0 ? -1 : Math.Max(-1, Math.Min(_items.Count - 1, value));
            if (v != _selected) { _selected = v; Invalidate(); var h = SelectedIndexChanged; if (h != null) h(this, EventArgs.Empty); }
        }
    }
    public string SelectedItem { get { return _selected >= 0 && _selected < _items.Count ? _items[_selected] : ""; } }

    public UiCombo()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Height = 38;
        Cursor = Cursors.Hand;
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.Transparent;
        TabStop = true;
    }

    public void SetItems(IEnumerable<string> items, int selected)
    {
        _items.Clear();
        _items.AddRange(items);
        _selected = _items.Count == 0 ? -1 : Math.Max(0, Math.Min(_items.Count - 1, selected));
        Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
    protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }
    protected override void OnClick(EventArgs e) { base.OnClick(e); OpenMenu(); }
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) { OpenMenu(); e.Handled = true; }
        base.OnKeyDown(e);
    }

    private void OpenMenu()
    {
        if (_items.Count == 0) return;
        _open = true; Invalidate();
        var menu = new ContextMenuStrip();
        menu.BackColor = Color.FromArgb(15, 23, 42);
        menu.ForeColor = Palette.Text;
        menu.ShowImageMargin = false;
        menu.Renderer = new ToolStripProfessionalRenderer(new DarkMenuColors());
        menu.Font = new Font("Microsoft YaHei UI", 9.5F);
        for (int i = 0; i < _items.Count; i++)
        {
            int idx = i;
            var item = new ToolStripMenuItem((i == _selected ? "✓  " : "    ") + _items[i]);
            item.BackColor = Color.FromArgb(15, 23, 42);
            item.ForeColor = i == _selected ? Palette.Cyan : Palette.Text;
            item.Padding = new Padding(4, 4, 10, 4);
            item.Click += delegate { SelectedIndex = idx; };
            menu.Items.Add(item);
        }
        menu.Closed += delegate { _open = false; Invalidate(); };
        menu.Show(this, new Point(0, Height + 4));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = CardPanel.Rounded(rect, 9))
        {
            using (var b = new SolidBrush(_hover || _open ? Color.FromArgb(24, 36, 58) : Color.FromArgb(11, 18, 33)))
                g.FillPath(b, path);
            using (var p = new Pen(_open ? Color.FromArgb(70, 140, 170) : Color.FromArgb(45, 60, 84)))
                g.DrawPath(p, path);
        }
        var textRect = new Rectangle(13, 0, Width - 42, Height);
        TextRenderer.DrawText(g, SelectedItem, Font, textRect, Palette.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        int cx = Width - 19, cy = Height / 2;
        using (var p = new Pen(Palette.Muted, 1.7f))
        {
            g.DrawLine(p, cx - 5, cy - 2, cx, cy + 3);
            g.DrawLine(p, cx, cy + 3, cx + 5, cy - 2);
        }
    }

    private sealed class DarkMenuColors : ProfessionalColorTable
    {
        public override Color MenuItemSelected { get { return Color.FromArgb(30, 44, 68); } }
        public override Color MenuItemBorder { get { return Color.FromArgb(45, 60, 84); } }
        public override Color MenuBorder { get { return Color.FromArgb(45, 60, 84); } }
        public override Color ToolStripDropDownBackground { get { return Color.FromArgb(15, 23, 42); } }
        public override Color ImageMarginGradientBegin { get { return Color.FromArgb(15, 23, 42); } }
        public override Color ImageMarginGradientMiddle { get { return Color.FromArgb(15, 23, 42); } }
        public override Color ImageMarginGradientEnd { get { return Color.FromArgb(15, 23, 42); } }
    }
}

internal sealed class Pill : Control
{
    private string _text = "";
    private Color _dotColor = Palette.Green;
    private Color _textColor = Palette.Green;

    public string TextValue { get { return _text; } set { _text = value ?? ""; Invalidate(); } }
    public Color DotColor { get { return _dotColor; } set { _dotColor = value; Invalidate(); } }
    public Color TextColor { get { return _textColor; } set { _textColor = value; Invalidate(); } }

    public Pill()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Height = 28;
        Width = 120;
        BackColor = Color.Transparent;
        Font = new Font("Microsoft YaHei UI", 8.5F);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using (var path = CardPanel.Rounded(rect, Height / 2))
        using (var b = new SolidBrush(Color.FromArgb(22, _dotColor)))
        {
            g.FillPath(b, path);
            using (var p = new Pen(Color.FromArgb(70, _dotColor))) g.DrawPath(p, path);
        }
        int cy = Height / 2;
        using (var b = new SolidBrush(_dotColor)) g.FillEllipse(b, 10, cy - 3, 6, 6);
        TextRenderer.DrawText(g, _text, Font, new Rectangle(22, 0, Width - 28, Height), _textColor,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class UiCheck : Control
{
    private bool _checked;

    public event EventHandler CheckedChanged;

    public bool Checked
    {
        get { return _checked; }
        set { if (_checked != value) { _checked = value; Invalidate(); var h = CheckedChanged; if (h != null) h(this, EventArgs.Empty); } }
    }

    public UiCheck()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        Height = 26;
        Cursor = Cursors.Hand;
        Font = new Font("Microsoft YaHei UI", 9F);
        BackColor = Color.Transparent;
    }

    protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int box = 18;
        var r = new Rectangle(0, (Height - box) / 2, box, box);
        using (var path = CardPanel.Rounded(r, 5))
        {
            using (var b = new SolidBrush(_checked ? Palette.Cyan : Color.FromArgb(11, 18, 33))) g.FillPath(b, path);
            using (var p = new Pen(_checked ? Palette.Cyan : Color.FromArgb(58, 76, 104))) g.DrawPath(p, path);
        }
        if (_checked)
        {
            using (var p = new Pen(Color.FromArgb(4, 20, 30), 2.2f))
            {
                p.StartCap = LineCap.Round;
                p.EndCap = LineCap.Round;
                g.DrawLines(p, new[] { new Point(4, Height / 2), new Point(8, Height / 2 + 4), new Point(15, Height / 2 - 4) });
            }
        }
        TextRenderer.DrawText(g, Text ?? "", Font, new Rectangle(26, 0, Width - 26, Height), Palette.Text,
            TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
    }
}

internal sealed class PinDisplay : Control
{
    private string _pin = "0000";
    public string Pin
    {
        get { return _pin; }
        set { _pin = value ?? ""; Invalidate(); }
    }

    public PinDisplay()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
        BackColor = Color.Transparent;
        Height = 58;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        int gap = 7;
        int bw = Math.Max(20, (Width - gap * 3) / 4);
        for (int i = 0; i < 4; i++)
        {
            var r = new Rectangle(i * (bw + gap), 0, bw, Height - 1);
            using (var path = CardPanel.Rounded(r, 10))
            using (var b = new SolidBrush(Color.FromArgb(7, 13, 26)))
            {
                g.FillPath(b, path);
                using (var p = new Pen(Color.FromArgb(46, 64, 92)))
                    g.DrawPath(p, path);
            }
            string ch = i < _pin.Length ? _pin[i].ToString() : "•";
            TextRenderer.DrawText(g, ch, new Font("Consolas", 21F, FontStyle.Bold), r,
                i < _pin.Length ? Palette.Text : Palette.Dim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }
}
