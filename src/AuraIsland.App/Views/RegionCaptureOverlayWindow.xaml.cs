using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using AuraIsland.Native.Screen;
using AuraIsland.Rendering;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace AuraIsland.App.Views;

/// <summary>
/// Fullscreen dim overlay for drag-selecting a screen region (Screenshot or Offline Windows OCR).
/// </summary>
public partial class RegionCaptureOverlayWindow : Window
{
    private readonly ScreenSnapshot _snapshot;
    private readonly SKImage? _screenImage;
    private readonly Action<byte[]> _onCaptured;
    private readonly string _modeLabel;

    private bool _dragging;
    private Point _startDip;
    private Point _currentDip;
    private double _dpiScale = 1.0;

    public RegionCaptureOverlayWindow(ScreenSnapshot snapshot, string modeLabel, Action<byte[]> onCaptured)
    {
        _snapshot = snapshot;
        _modeLabel = modeLabel;
        _onCaptured = onCaptured;

        byte[] bgra = ScreenCaptureHelper.CopyBgra32Pixels(snapshot.Bitmap, out int w, out int h, out int stride);
        GCHandle pin = GCHandle.Alloc(bgra, GCHandleType.Pinned);
        try
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Unpremul);
            _screenImage = SKImage.FromPixelCopy(info, pin.AddrOfPinnedObject(), stride);
        }
        finally
        {
            pin.Free();
        }

        InitializeComponent();

        Loaded += (_, _) =>
        {
            _dpiScale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
            if (_dpiScale <= 0) _dpiScale = 1.0;

            Left = _snapshot.VirtualLeftPx / _dpiScale;
            Top = _snapshot.VirtualTopPx / _dpiScale;
            Width = _snapshot.VirtualWidthPx / _dpiScale;
            Height = _snapshot.VirtualHeightPx / _dpiScale;
            Activate();
        };

        KeyDown += (_, e) =>
        {
            if (e.Key == Key.Escape)
            {
                Close();
            }
        };

        Closed += (_, _) =>
        {
            _screenImage?.Dispose();
            _snapshot.Dispose();
        };
    }

    private void OnMouseDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = true;
        _startDip = e.GetPosition(CanvasElement);
        _currentDip = _startDip;
        CanvasElement.CaptureMouse();
        CanvasElement.InvalidateVisual();
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _currentDip = e.GetPosition(CanvasElement);
        CanvasElement.InvalidateVisual();
    }

    private void OnMouseUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging)
        {
            return;
        }

        _dragging = false;
        CanvasElement.ReleaseMouseCapture();
        _currentDip = e.GetPosition(CanvasElement);

        int xPx = (int)Math.Round(Math.Min(_startDip.X, _currentDip.X) * _dpiScale);
        int yPx = (int)Math.Round(Math.Min(_startDip.Y, _currentDip.Y) * _dpiScale);
        int wPx = (int)Math.Round(Math.Abs(_currentDip.X - _startDip.X) * _dpiScale);
        int hPx = (int)Math.Round(Math.Abs(_currentDip.Y - _startDip.Y) * _dpiScale);

        if (wPx >= 6 && hPx >= 6)
        {
            byte[] png = ScreenCaptureHelper.CropRegionToPngBytes(_snapshot, xPx, yPx, wPx, hPx);
            Close();
            _onCaptured(png);
        }
        else
        {
            Close();
        }
    }

    private void OnCancelMouse(object sender, MouseButtonEventArgs e) => Close();

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        SKCanvas canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Black);

        if (_screenImage is not null)
        {
            canvas.DrawImage(_screenImage, new SKRect(0, 0, e.Info.Width, e.Info.Height));
        }

        using var dimPaint = new SKPaint { Color = new SKColor(6, 8, 14, 138) };
        canvas.DrawRect(0, 0, e.Info.Width, e.Info.Height, dimPaint);

        if (!_dragging)
        {
            using SKPaint hintPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", (float)(16 * _dpiScale), SKColors.White, SKFontStyleWeight.SemiBold);
            string hint = $"{_modeLabel} — Drag to select region (Esc / Right-click to cancel)";
            float w = hintPaint.MeasureText(hint);
            canvas.DrawText(hint, (e.Info.Width - w) * 0.5f, (float)(48 * _dpiScale), hintPaint);
            return;
        }

        float left = (float)(Math.Min(_startDip.X, _currentDip.X) * _dpiScale);
        float top = (float)(Math.Min(_startDip.Y, _currentDip.Y) * _dpiScale);
        float right = (float)(Math.Max(_startDip.X, _currentDip.X) * _dpiScale);
        float bottom = (float)(Math.Max(_startDip.Y, _currentDip.Y) * _dpiScale);
        var selRect = new SKRect(left, top, right, bottom);

        if (_screenImage is not null && selRect.Width > 1 && selRect.Height > 1)
        {
            canvas.Save();
            canvas.ClipRect(selRect);
            canvas.DrawImage(_screenImage, new SKRect(0, 0, e.Info.Width, e.Info.Height));
            canvas.Restore();
        }

        using var borderPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(56, 189, 248),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(2.0 * _dpiScale)
        };
        canvas.DrawRect(selRect, borderPaint);

        string dims = $"{(int)selRect.Width} × {(int)selRect.Height}";
        using SKPaint dimText = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", (float)(12 * _dpiScale), SKColors.White, SKFontStyleWeight.SemiBold);
        float dw = dimText.MeasureText(dims);
        var badgeRect = new SKRect(selRect.Left, Math.Max(4f, selRect.Top - (float)(26 * _dpiScale)), selRect.Left + dw + (float)(14 * _dpiScale), Math.Max((float)(22 * _dpiScale), selRect.Top - (float)(4 * _dpiScale)));
        using var badgeBg = new SKPaint { IsAntialias = true, Color = new SKColor(15, 23, 42, 225) };
        canvas.DrawRoundRect(badgeRect, (float)(6 * _dpiScale), (float)(6 * _dpiScale), badgeBg);
        SkiaTextHelper.DrawTextCentered(canvas, dims, badgeRect, dimText);
    }
}
