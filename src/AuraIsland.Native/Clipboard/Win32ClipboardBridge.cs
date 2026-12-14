using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using AuraIsland.Core.Models;

namespace AuraIsland.Native.Clipboard;

public sealed record CapturedClipboardPayload(
    ClipboardEntryKind Kind,
    string? TextContent,
    byte[]? ImagePngBytes,
    string PreviewText,
    string SourceApp,
    string ContentHash);

/// <summary>
/// Win32 AddClipboardFormatListener bridge with password-manager privacy guard and
/// zero-focus SendInput Ctrl+V caret paste.
/// </summary>
public sealed class Win32ClipboardBridge : IDisposable
{
    private const int WM_CLIPBOARDUPDATE = 0x031D;
    private const uint INPUT_KEYBOARD = 1;
    private const uint KEYEVENTF_KEYUP = 0x0002;
    private const ushort VK_CONTROL = 0x11;
    private const ushort VK_V = 0x56;

    private static readonly uint CfExcludeMonitor = RegisterClipboardFormat("ExcludeClipboardContentFromMonitorProcessing");
    private static readonly uint CfCanIncludeHistory = RegisterClipboardFormat("CanIncludeInClipboardHistory");

    private HwndSource? _hwndSource;
    private IntPtr _hwnd;
    private bool _listening;
    private int _suppressNextUpdateCount;
    private uint _lastSequenceNumber;

    public event Action<CapturedClipboardPayload>? ClipboardCaptured;

    public void Attach(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _listening)
        {
            return;
        }

        _hwnd = hwnd;
        _hwndSource = HwndSource.FromHwnd(_hwnd);
        _hwndSource?.AddHook(WndProc);
        _lastSequenceNumber = GetClipboardSequenceNumber();
        _listening = AddClipboardFormatListener(_hwnd);
    }

    public void SuppressNextUpdate()
    {
        Interlocked.Increment(ref _suppressNextUpdateCount);
    }

    public static bool ShouldIgnoreClipboardDueToPrivacy()
    {
        if (CfExcludeMonitor != 0 && IsClipboardFormatAvailable(CfExcludeMonitor))
        {
            return true;
        }

        if (CfCanIncludeHistory != 0 && IsClipboardFormatAvailable(CfCanIncludeHistory))
        {
            if (OpenClipboard(IntPtr.Zero))
            {
                try
                {
                    IntPtr hData = GetClipboardData(CfCanIncludeHistory);
                    if (hData != IntPtr.Zero)
                    {
                        IntPtr ptr = GlobalLock(hData);
                        if (ptr != IntPtr.Zero)
                        {
                            try
                            {
                                int allow = Marshal.ReadInt32(ptr);
                                if (allow == 0)
                                {
                                    return true;
                                }
                            }
                            finally
                            {
                                GlobalUnlock(hData);
                            }
                        }
                    }
                }
                finally
                {
                    CloseClipboard();
                }
            }
        }

        return false;
    }

    public void SetClipboardTextSilent(string text)
    {
        SuppressNextUpdate();
        TryClipboardOp(() => System.Windows.Clipboard.SetText(text));
    }

    public void SetClipboardImageSilent(byte[] pngBytes)
    {
        SuppressNextUpdate();
        TryClipboardOp(() =>
        {
            using var ms = new MemoryStream(pngBytes);
            var decoder = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (decoder.Frames.Count > 0)
            {
                System.Windows.Clipboard.SetImage(decoder.Frames[0]);
            }
        });
    }

    public void PasteToPreviousCaret(ClipboardEntry entry, IntPtr ownHwnd, IntPtr previousForegroundHwnd)
    {
        if (entry.Kind == ClipboardEntryKind.Text && !string.IsNullOrEmpty(entry.TextContent))
        {
            SetClipboardTextSilent(entry.TextContent);
        }
        else if (entry.Kind == ClipboardEntryKind.Image && entry.ImagePngBytes is { Length: > 0 })
        {
            SetClipboardImageSilent(entry.ImagePngBytes);
        }
        else
        {
            return;
        }

        IntPtr currentFg = GetForegroundWindow();
        if ((currentFg == ownHwnd || currentFg == IntPtr.Zero) && previousForegroundHwnd != IntPtr.Zero && previousForegroundHwnd != ownHwnd)
        {
            SetForegroundWindow(previousForegroundHwnd);
        }

        SendCtrlV();
    }

    public static void SendCtrlV()
    {
        var inputs = new INPUT[4];
        inputs[0] = CreateKeyInput(VK_CONTROL, keyUp: false);
        inputs[1] = CreateKeyInput(VK_V, keyUp: false);
        inputs[2] = CreateKeyInput(VK_V, keyUp: true);
        inputs[3] = CreateKeyInput(VK_CONTROL, keyUp: true);
        SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WM_CLIPBOARDUPDATE)
        {
            uint seq = GetClipboardSequenceNumber();
            if (seq != 0 && seq == _lastSequenceNumber)
            {
                return IntPtr.Zero;
            }
            _lastSequenceNumber = seq;

            if (Interlocked.CompareExchange(ref _suppressNextUpdateCount, 0, 0) > 0)
            {
                Interlocked.Decrement(ref _suppressNextUpdateCount);
                return IntPtr.Zero;
            }

            CaptureCurrentClipboard();
        }

        return IntPtr.Zero;
    }

    private void CaptureCurrentClipboard()
    {
        if (ShouldIgnoreClipboardDueToPrivacy())
        {
            return;
        }

        string sourceApp = ResolveClipboardSourceApp();

        TryClipboardOp(() =>
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                string text = System.Windows.Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(text))
                {
                    return;
                }

                string preview = text.Replace("\r\n", " ").Replace('\n', ' ').Trim();
                if (preview.Length > 120)
                {
                    preview = preview[..117] + "…";
                }

                string hash = ComputeSha256(Encoding.UTF8.GetBytes(text));
                ClipboardCaptured?.Invoke(new CapturedClipboardPayload(
                    ClipboardEntryKind.Text,
                    text,
                    null,
                    preview,
                    sourceApp,
                    hash));
                return;
            }

            if (System.Windows.Clipboard.ContainsImage())
            {
                BitmapSource? bmp = System.Windows.Clipboard.GetImage();
                if (bmp is null)
                {
                    return;
                }

                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bmp));
                using var ms = new MemoryStream();
                encoder.Save(ms);
                byte[] png = ms.ToArray();

                string preview = $"Image ({bmp.PixelWidth}×{bmp.PixelHeight})";
                string hash = ComputeSha256(png);
                ClipboardCaptured?.Invoke(new CapturedClipboardPayload(
                    ClipboardEntryKind.Image,
                    null,
                    png,
                    preview,
                    sourceApp,
                    hash));
            }
        });
    }

    private static string ResolveClipboardSourceApp()
    {
        try
        {
            IntPtr owner = GetClipboardOwner();
            if (owner == IntPtr.Zero)
            {
                owner = GetForegroundWindow();
            }

            if (owner == IntPtr.Zero)
            {
                return "Windows";
            }

            GetWindowThreadProcessId(owner, out uint pid);
            if (pid == 0)
            {
                return "Windows";
            }

            using Process proc = Process.GetProcessById((int)pid);
            return proc.ProcessName;
        }
        catch
        {
            return "Windows";
        }
    }

    private static void TryClipboardOp(Action action)
    {
        for (int attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                action();
                return;
            }
            catch (COMException)
            {
                Thread.Sleep(15);
            }
            catch
            {
                return;
            }
        }
    }

    public static string ComputeSha256(byte[] data) =>
        Convert.ToHexString(SHA256.HashData(data));

    private static INPUT CreateKeyInput(ushort vk, bool keyUp) => new()
    {
        type = INPUT_KEYBOARD,
        U = new InputUnion
        {
            ki = new KEYBDINPUT
            {
                wVk = vk,
                dwFlags = keyUp ? KEYEVENTF_KEYUP : 0
            }
        }
    };

    public void Dispose()
    {
        if (_listening && _hwnd != IntPtr.Zero)
        {
            RemoveClipboardFormatListener(_hwnd);
            _listening = false;
        }

        _hwndSource?.RemoveHook(WndProc);
        _hwndSource = null;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)]
        public KEYBDINPUT ki;
        [FieldOffset(0)]
        public MOUSEINPUT mi;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool AddClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RemoveClipboardFormatListener(IntPtr hwnd);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);
}
