using System.Windows;
using System.Windows.Interop;
using AuraIsland.Native.Win32;

namespace AuraIsland.Native.Windowing;

/// <summary>
/// Manages zero-focus-stealing Win32 extended styles and dynamic WS_EX_TRANSPARENT click-through
/// for the Aura Island overlay window.
/// </summary>
public sealed class OverlayWindowController : IDisposable
{
    private readonly Window _window;
    private IntPtr _hwnd;
    private HwndSource? _hwndSource;
    private bool _isClickThrough;
    private bool _isInteractiveTyping;

    public OverlayWindowController(Window window)
    {
        _window = window;
    }

    public IntPtr Handle => _hwnd;
    public bool IsClickThrough => _isClickThrough;
    public bool IsInteractiveTyping => _isInteractiveTyping;

    public event Action? DpiChanged;

    /// <summary>
    /// Attaches Win32 extended styles (WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)
    /// and a WndProc hook suppressing WM_MOUSEACTIVATE. Call in SourceInitialized.
    /// </summary>
    public void Attach()
    {
        _hwnd = new WindowInteropHelper(_window).Handle;
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);

        long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        style |= NativeMethods.WS_EX_TOPMOST
               | NativeMethods.WS_EX_TOOLWINDOW
               | NativeMethods.WS_EX_NOACTIVATE;

        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);

        SetClickThrough(true);
    }

    /// <summary>
    /// Dynamically toggles WS_EX_TRANSPARENT so clicks outside the pill bounds pass seamlessly
    /// to underlying windows (e.g., browser tabs).
    /// </summary>
    public void SetClickThrough(bool clickThrough)
    {
        if (_hwnd == IntPtr.Zero || _isClickThrough == clickThrough)
        {
            return;
        }

        long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if (clickThrough)
        {
            style |= NativeMethods.WS_EX_TRANSPARENT;
        }
        else
        {
            style &= ~NativeMethods.WS_EX_TRANSPARENT;
        }

        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        _isClickThrough = clickThrough;
    }

    /// <summary>
    /// Re-asserts HWND_TOPMOST without activating the overlay.
    /// </summary>
    public void EnsureTopmost()
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            0, 0, 0, 0,
            NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE);
    }

    /// <summary>
    /// Moves the overlay window in physical screen pixels without activating it.
    /// </summary>
    public void PositionOverlayPhysical(int x, int y, int widthPx, int heightPx)
    {
        if (_hwnd == IntPtr.Zero)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _hwnd,
            NativeMethods.HWND_TOPMOST,
            x, y, widthPx, heightPx,
            NativeMethods.SWP_NOACTIVATE);
    }

    public static bool TryGetCursorPosition(out int screenX, out int screenY)
    {
        if (NativeMethods.GetCursorPos(out NativeMethods.POINT pt))
        {
            screenX = pt.X;
            screenY = pt.Y;
            return true;
        }

        screenX = 0;
        screenY = 0;
        return false;
    }

    public void SetInteractiveTypingMode(bool enabled)
    {
        if (_hwnd == IntPtr.Zero || _isInteractiveTyping == enabled)
        {
            return;
        }

        _isInteractiveTyping = enabled;
        long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        if (enabled)
        {
            style &= ~NativeMethods.WS_EX_NOACTIVATE;
            style &= ~NativeMethods.WS_EX_TRANSPARENT;
            _isClickThrough = false;
        }
        else
        {
            style |= NativeMethods.WS_EX_NOACTIVATE;
        }

        NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
        if (enabled)
        {
            _window.Focusable = true;
            _window.Activate();
        }
        else
        {
            _window.Focusable = false;
        }
    }

    /// <summary>
    /// Ensures WS_EX_TOPMOST | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE are intact whenever not typing.
    /// </summary>
    public void AssertZeroFocusStyles()
    {
        if (_hwnd == IntPtr.Zero || _isInteractiveTyping)
        {
            return;
        }

        long style = NativeMethods.GetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE).ToInt64();
        long required = NativeMethods.WS_EX_TOPMOST | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_NOACTIVATE;
        if ((style & required) != required)
        {
            style |= required;
            NativeMethods.SetWindowLongPtr(_hwnd, NativeMethods.GWL_EXSTYLE, new IntPtr(style));
            NativeMethods.SetWindowPos(
                _hwnd,
                NativeMethods.HWND_TOPMOST,
                0, 0, 0, 0,
                NativeMethods.SWP_NOMOVE | NativeMethods.SWP_NOSIZE | NativeMethods.SWP_NOACTIVATE | NativeMethods.SWP_FRAMECHANGED);
        }
        _window.Focusable = false;
    }

    public static IntPtr GetCurrentForegroundWindow() => NativeMethods.GetForegroundWindow();

    /// <summary>
    /// Enables Windows 10/11 native dark title bar chrome so WPF dialog headers match dark surfaces.
    /// </summary>
    public static void EnableDarkTitleBar(Window window)
    {
        IntPtr hwnd = new WindowInteropHelper(window).Handle;
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        int useDark = 1;
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMUTABLE_DARK_MODE */, ref useDark, sizeof(int));
        _ = NativeMethods.DwmSetWindowAttribute(hwnd, 19 /* Win10 fallback */, ref useDark, sizeof(int));
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == NativeMethods.WM_MOUSEACTIVATE && !_isInteractiveTyping)
        {
            handled = true;
            return new IntPtr(NativeMethods.MA_NOACTIVATE);
        }

        if ((msg == NativeMethods.WM_ACTIVATE || msg == NativeMethods.WM_SETFOCUS) && !_isInteractiveTyping)
        {
            AssertZeroFocusStyles();
        }
        else if (msg == NativeMethods.WM_DPICHANGED)
        {
            DpiChanged?.Invoke();
        }

        return IntPtr.Zero;
    }

    public void Dispose()
    {
        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }
}
