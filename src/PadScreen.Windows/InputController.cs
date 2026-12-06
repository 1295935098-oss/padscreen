using System.Diagnostics;

namespace PadScreen;

public sealed class InputController
{
    private readonly object _gate = new object();
    private MonitorInfo _monitor;
    private bool _leftDown;
    private bool _rightDown;
    private int _virtualX;
    private int _virtualY;
    private bool _hasVirtualCursor;

    public bool Enabled { get; set; } = true;
    public MonitorInfo Monitor
    {
        get { lock (_gate) return _monitor; }
        set { lock (_gate) { _monitor = value; _hasVirtualCursor = false; } }
    }

    public void MoveAbsolute(double nx, double ny)
    {
        if (!Enabled) return;
        MonitorInfo m;
        lock (_gate) { m = _monitor; }
        if (m == null) return;
        nx = Math.Max(0.0, Math.Min(1.0, nx));
        ny = Math.Max(0.0, Math.Min(1.0, ny));
        int sx = m.Bounds.Left + (int)Math.Round(nx * Math.Max(0, m.Bounds.Width - 1));
        int sy = m.Bounds.Top + (int)Math.Round(ny * Math.Max(0, m.Bounds.Height - 1));
        SendAbsolute(sx, sy, 0);
        lock (_gate)
        {
            _virtualX = sx;
            _virtualY = sy;
            _hasVirtualCursor = true;
        }
    }

    public void ButtonAt(double nx, double ny, string button, bool down)
    {
        if (!Enabled) return;
        MoveAbsolute(nx, ny);
        SendButton(button, down);
    }

    public void ClickAt(double nx, double ny, string button)
    {
        if (!Enabled) return;
        MoveAbsolute(nx, ny);
        if (IsRight(button))
        {
            SendButton("right", true);
            Thread.Sleep(22);
            SendButton("right", false);
        }
        else
        {
            SendButton("left", true);
            Thread.Sleep(18);
            SendButton("left", false);
        }
    }

    public void Button(string button, bool down)
    {
        if (!Enabled) return;
        SendButton(button, down);
    }

    public void ClickCurrent(string button)
    {
        if (!Enabled) return;
        if (IsRight(button))
        {
            SendButton("right", true);
            Thread.Sleep(22);
            SendButton("right", false);
        }
        else
        {
            SendButton("left", true);
            Thread.Sleep(18);
            SendButton("left", false);
        }
    }

    public void RelativeMove(double dx, double dy)
    {
        if (!Enabled) return;
        MonitorInfo m;
        lock (_gate)
        {
            m = _monitor;
            if (m == null) return;
            if (!_hasVirtualCursor)
            {
                Native.POINT p;
                if (Native.GetCursorPos(out p))
                {
                    _virtualX = p.X;
                    _virtualY = p.Y;
                }
                else
                {
                    _virtualX = m.Bounds.Left + m.Bounds.Width / 2;
                    _virtualY = m.Bounds.Top + m.Bounds.Height / 2;
                }
                _hasVirtualCursor = true;
            }
            _virtualX += (int)Math.Round(dx * m.Bounds.Width);
            _virtualY += (int)Math.Round(dy * m.Bounds.Height);
            _virtualX = Math.Max(m.Bounds.Left, Math.Min(m.Bounds.Right - 1, _virtualX));
            _virtualY = Math.Max(m.Bounds.Top, Math.Min(m.Bounds.Bottom - 1, _virtualY));
        }
        SendAbsolute(_virtualX, _virtualY, 0);
    }

    public void Scroll(double dy)
    {
        if (!Enabled || Math.Abs(dy) < 0.01) return;
        int delta = (int)Math.Round(dy * 120.0);
        if (delta == 0) delta = dy > 0 ? 120 : -120;
        delta = Math.Max(-1200, Math.Min(1200, delta));
        var input = MakeMouse(0, 0, 0, Native.MOUSEEVENTF_WHEEL);
        input.mi.mouseData = unchecked((uint)delta);
        Send(input);
    }

    public void ReleaseAll()
    {
        lock (_gate)
        {
            if (_leftDown) { SendButton("left", false); _leftDown = false; }
            if (_rightDown) { SendButton("right", false); _rightDown = false; }
        }
    }

    private void SendButton(string button, bool down)
    {
        bool right = IsRight(button);
        uint flag;
        if (right) flag = down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP;
        else flag = down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP;

        lock (_gate)
        {
            if (right) _rightDown = down;
            else _leftDown = down;
            Send(MakeMouse(0, 0, 0, flag));
        }
    }

    private static bool IsRight(string button)
    {
        return string.Equals(button, "right", StringComparison.OrdinalIgnoreCase);
    }

    private static void SendAbsolute(int screenX, int screenY, uint extraFlags)
    {
        int vx = Native.GetSystemMetrics(Native.SM_XVIRTUALSCREEN);
        int vy = Native.GetSystemMetrics(Native.SM_YVIRTUALSCREEN);
        int vw = Math.Max(1, Native.GetSystemMetrics(Native.SM_CXVIRTUALSCREEN));
        int vh = Math.Max(1, Native.GetSystemMetrics(Native.SM_CYVIRTUALSCREEN));
        int nx = (int)Math.Round((screenX - vx) * 65535.0 / Math.Max(1, vw - 1));
        int ny = (int)Math.Round((screenY - vy) * 65535.0 / Math.Max(1, vh - 1));
        nx = Math.Max(0, Math.Min(65535, nx));
        ny = Math.Max(0, Math.Min(65535, ny));
        uint flags = Native.MOUSEEVENTF_MOVE | Native.MOUSEEVENTF_ABSOLUTE | Native.MOUSEEVENTF_VIRTUALDESK | extraFlags;
        Send(MakeMouse(nx, ny, 0, flags));
    }

    private static Native.INPUT MakeMouse(int dx, int dy, uint data, uint flags)
    {
        return new Native.INPUT
        {
            type = Native.INPUT_MOUSE,
            mi = new Native.MOUSEINPUT
            {
                dx = dx,
                dy = dy,
                mouseData = data,
                dwFlags = flags,
                time = 0,
                dwExtraInfo = IntPtr.Zero
            }
        };
    }

    private static void Send(Native.INPUT input)
    {
        var arr = new[] { input };
        uint sent = Native.SendInput(1, arr, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.INPUT)));
        if (sent == 0)
        {
            Debug.WriteLine("SendInput failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }
    }
}
