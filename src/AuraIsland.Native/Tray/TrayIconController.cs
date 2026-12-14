using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace AuraIsland.Native.Tray;

/// <summary>
/// Lightweight Win32 Shell_NotifyIcon tray icon controller without System.Windows.Forms overhead.
/// </summary>
public sealed class TrayIconController : IDisposable
{
    private const int WM_USER = 0x0400;
    private const int WM_TRAYICON = WM_USER + 101;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_COMMAND = 0x0111;

    private const uint NIM_ADD = 0x00000000;
    private const uint NIM_DELETE = 0x00000002;
    private const uint NIF_MESSAGE = 0x00000001;
    private const uint NIF_ICON = 0x00000002;
    private const uint NIF_TIP = 0x00000004;

    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_NONOTIFY = 0x0080;
    private const uint MF_STRING = 0x00000000;
    private const uint MF_SEPARATOR = 0x00000800;

    private const int CmdToggleExpand = 1001;
    private const int CmdCommandBar = 1002;
    private const int CmdDemo = 1003;
    private const int CmdToggleVisibility = 1004;
    private const int CmdSettings = 1005;
    private const int CmdExit = 1006;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private IntPtr _hIcon;
    private bool _added;

    public event Action? ToggleExpandRequested;
    public event Action? CommandBarRequested;
    public event Action? DemoRequested;
    public event Action? ToggleVisibilityRequested;
    public event Action? SettingsRequested;
    public event Action? ExitRequested;

    public void Initialize(IntPtr ownerHwnd, string tooltip = "Aura Island")
    {
        if (ownerHwnd == IntPtr.Zero || _added)
        {
            return;
        }

        _hwnd = ownerHwnd;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        _hIcon = CreatePillIconHandle();

        var data = new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP,
            uCallbackMessage = WM_TRAYICON,
            hIcon = _hIcon,
            szTip = tooltip
        };

        _added = Shell_NotifyIcon(NIM_ADD, ref data);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_TRAYICON)
        {
            int mouseMsg = lParam.ToInt32() & 0xFFFF;
            if (mouseMsg == WM_LBUTTONUP)
            {
                ToggleExpandRequested?.Invoke();
                handled = true;
            }
            else if (mouseMsg == WM_RBUTTONUP)
            {
                ShowContextMenu();
                handled = true;
            }
        }
        else if (msg == WM_COMMAND)
        {
            int cmd = wParam.ToInt32() & 0xFFFF;
            DispatchCommand(cmd);
        }

        return IntPtr.Zero;
    }

    private void ShowContextMenu()
    {
        IntPtr menu = CreatePopupMenu();
        if (menu == IntPtr.Zero)
        {
            return;
        }

        try
        {
            AppendMenu(menu, MF_STRING, CmdToggleExpand, "Toggle Expand / Collapse");
            AppendMenu(menu, MF_STRING, CmdToggleVisibility, "Hide / Show Island Pill");
            AppendMenu(menu, MF_STRING, CmdCommandBar, "Spotlight Command Bar");
            AppendMenu(menu, MF_STRING, CmdDemo, "Run 15s Demo Showcase");
            AppendMenu(menu, MF_STRING, CmdSettings, "Settings");
            AppendMenu(menu, MF_SEPARATOR, 0, string.Empty);
            AppendMenu(menu, MF_STRING, CmdExit, "Exit Aura Island");

            GetCursorPos(out POINT pt);
            SetForegroundWindow(_hwnd);
            int cmd = TrackPopupMenu(menu, TPM_RETURNCMD | TPM_NONOTIFY, pt.X, pt.Y, 0, _hwnd, IntPtr.Zero);
            DispatchCommand(cmd);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    private void DispatchCommand(int cmd)
    {
        switch (cmd)
        {
            case CmdToggleExpand:
                ToggleExpandRequested?.Invoke();
                break;
            case CmdToggleVisibility:
                ToggleVisibilityRequested?.Invoke();
                break;
            case CmdCommandBar:
                CommandBarRequested?.Invoke();
                break;
            case CmdDemo:
                DemoRequested?.Invoke();
                break;
            case CmdSettings:
                SettingsRequested?.Invoke();
                break;
            case CmdExit:
                ExitRequested?.Invoke();
                break;
        }
    }

    private static IntPtr CreatePillIconHandle()
    {
        using var bmp = new Bitmap(32, 32, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using Graphics g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.Clear(Color.Transparent);

        // Ambient glow behind pill
        using (var glowBrush = new SolidBrush(Color.FromArgb(95, 99, 102, 241)))
        {
            g.FillEllipse(glowBrush, 1, 5, 30, 22);
        }

        // Pill body
        using GraphicsPath pillPath = CreateRoundRectPath(new RectangleF(2.5f, 8.5f, 27f, 15f), 7.5f);
        using (var fillBrush = new LinearGradientBrush(
                   new PointF(2.5f, 8.5f),
                   new PointF(29.5f, 23.5f),
                   Color.FromArgb(255, 17, 24, 39),
                   Color.FromArgb(255, 8, 10, 16)))
        {
            g.FillPath(fillBrush, pillPath);
        }

        // Specular border
        using (var borderPen = new Pen(Color.FromArgb(200, 165, 180, 252), 1.4f))
        {
            g.DrawPath(borderPen, pillPath);
        }

        // Dynamic accent orb & waveform ticks
        using (var orbBrush = new SolidBrush(Color.FromArgb(255, 56, 189, 248)))
        {
            g.FillEllipse(orbBrush, 7.5f, 13f, 6f, 6f);
        }

        using (var barBrush = new SolidBrush(Color.FromArgb(235, 226, 232, 240)))
        {
            g.FillRectangle(barBrush, 16.5f, 14.5f, 2.2f, 3.2f);
            g.FillRectangle(barBrush, 20f, 12.8f, 2.2f, 6.4f);
            g.FillRectangle(barBrush, 23.5f, 14.0f, 2.2f, 4.0f);
        }

        return bmp.GetHicon();
    }

    private static GraphicsPath CreateRoundRectPath(RectangleF bounds, float radius)
    {
        float d = radius * 2f;
        var path = new GraphicsPath();
        path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
        path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
        path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
        path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public void Dispose()
    {
        if (_added && _hwnd != IntPtr.Zero)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1
            };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            _added = false;
        }

        if (_hIcon != IntPtr.Zero)
        {
            DestroyIcon(_hIcon);
            _hIcon = IntPtr.Zero;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)]
        public string szInfo;
        public uint uTimeoutOrVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)]
        public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, int uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenu(IntPtr hMenu, uint uFlags, int x, int y, int nReserved, IntPtr hWnd, IntPtr prcRect);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);
}
