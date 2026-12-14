using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;
using AuraIsland.Core.Models;

namespace AuraIsland.Native.Hotkeys;

public enum AuraHotkeyAction
{
    RegionScreenshot = 9001,
    RegionOcr = 9002,
    ColorPicker = 9003,
    CommandBar = 9004
}

/// <summary>
/// Registers and dynamically remaps global Win32 hotkeys (Snip, OCR, Color Picker, Command Bar).
/// </summary>
public sealed class GlobalHotkeyManager : IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const uint MOD_ALT = 0x0001;
    private const uint MOD_CONTROL = 0x0002;
    private const uint MOD_SHIFT = 0x0004;
    private const uint MOD_WIN = 0x0008;
    private const uint MOD_NOREPEAT = 0x4000;
    private const int VK_LBUTTON = 0x01;
    private const int VK_RBUTTON = 0x02;
    private const int VK_MBUTTON = 0x04;
    private const int VK_ESCAPE = 0x1B;

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _attached;

    public event Action<AuraHotkeyAction>? HotkeyPressed;

    public void Attach(IntPtr hwnd, AuraSettings? settings = null)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        if (!_attached)
        {
            _hwnd = hwnd;
            _hwndSource = HwndSource.FromHwnd(_hwnd);
            _hwndSource?.AddHook(WndProc);
            _attached = true;
        }

        ApplyHotkeys(settings ?? new AuraSettings());
    }

    public void ApplyHotkeys(AuraSettings settings)
    {
        if (!_attached || _hwnd == IntPtr.Zero)
        {
            return;
        }

        UnregisterAll();
        RegisterFromString(AuraHotkeyAction.RegionScreenshot, settings.SnipHotkey, MOD_CONTROL | MOD_ALT, (uint)'S');
        RegisterFromString(AuraHotkeyAction.RegionOcr, settings.OcrHotkey, MOD_CONTROL | MOD_ALT, (uint)'O');
        RegisterFromString(AuraHotkeyAction.ColorPicker, settings.ColorPickerHotkey, MOD_CONTROL | MOD_ALT, (uint)'C');
        RegisterFromString(AuraHotkeyAction.CommandBar, settings.CommandBarHotkey, MOD_CONTROL | MOD_ALT, 0x20 /* VK_SPACE */);
    }

    private void RegisterFromString(AuraHotkeyAction action, string? combo, uint defaultMods, uint defaultVk)
    {
        if (!TryParseHotkey(combo, out uint mods, out uint vk))
        {
            mods = defaultMods;
            vk = defaultVk;
        }

        RegisterHotKey(_hwnd, (int)action, mods | MOD_NOREPEAT, vk);
    }

    public static bool TryParseHotkey(string? combo, out uint modifiers, out uint virtualKey)
    {
        modifiers = 0;
        virtualKey = 0;
        if (string.IsNullOrWhiteSpace(combo))
        {
            return false;
        }

        string[] parts = combo.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (string part in parts)
        {
            switch (part.ToLowerInvariant())
            {
                case "ctrl":
                case "control":
                    modifiers |= MOD_CONTROL;
                    break;
                case "alt":
                    modifiers |= MOD_ALT;
                    break;
                case "shift":
                    modifiers |= MOD_SHIFT;
                    break;
                case "win":
                    modifiers |= MOD_WIN;
                    break;
                default:
                    if (Enum.TryParse<Key>(part, ignoreCase: true, out Key key) && key != Key.None)
                    {
                        virtualKey = (uint)KeyInterop.VirtualKeyFromKey(key);
                    }
                    else if (part.Length == 1 && char.IsLetterOrDigit(part[0]))
                    {
                        virtualKey = char.ToUpperInvariant(part[0]);
                    }
                    break;
            }
        }

        return virtualKey != 0;
    }

    public static bool IsLeftMouseButtonDown() => (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0;

    public static bool IsAnyMouseButtonDown() =>
        (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0 ||
        (GetAsyncKeyState(VK_RBUTTON) & 0x8000) != 0 ||
        (GetAsyncKeyState(VK_MBUTTON) & 0x8000) != 0;

    public static bool IsEscapeKeyDown() => (GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0;

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_HOTKEY)
        {
            int id = wParam.ToInt32();
            if (Enum.IsDefined(typeof(AuraHotkeyAction), id))
            {
                HotkeyPressed?.Invoke((AuraHotkeyAction)id);
                handled = true;
            }
        }

        return IntPtr.Zero;
    }

    private void UnregisterAll()
    {
        if (_hwnd == IntPtr.Zero) return;
        UnregisterHotKey(_hwnd, (int)AuraHotkeyAction.RegionScreenshot);
        UnregisterHotKey(_hwnd, (int)AuraHotkeyAction.RegionOcr);
        UnregisterHotKey(_hwnd, (int)AuraHotkeyAction.ColorPicker);
        UnregisterHotKey(_hwnd, (int)AuraHotkeyAction.CommandBar);
    }

    public void Dispose()
    {
        if (_attached)
        {
            UnregisterAll();
            _attached = false;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("user32.dll")]
    private static extern short GetAsyncKeyState(int vKey);
}
