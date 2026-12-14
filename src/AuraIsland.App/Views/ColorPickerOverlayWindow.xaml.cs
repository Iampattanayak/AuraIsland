using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using AuraIsland.Core.Models;
using AuraIsland.Native.Screen;
using AuraIsland.Rendering;
using SkiaSharp;
using SkiaSharp.Views.Desktop;

namespace AuraIsland.App.Views;

/// <summary>
/// Fullscreen eyedropper loupe overlay (Ctrl+Alt+C). Left-click picks #RRGGBB HEX.
/// </summary>
public partial class ColorPickerOverlayWindow : Window
{
    private readonly ScreenSnapshot _snapshot;
    private readonly SKImage? _screenImage;
    private readonly Action<RgbColor> _onPicked;

    private Point _cursorDip;
    private double _dpiScale = 1.0;

    public ColorPickerOverlayWindow(ScreenSnapshot snapshot, Action<RgbColor> onPicked)
    {
        _snapshot = snapshot;
        _onPicked = onPicked;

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
            _cursorDip = new Point(Width * 0.5, Height * 0.5);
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

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        _cursorDip = e.GetPosition(CanvasElement);
        CanvasElement.InvalidateVisual();
    }

    private void OnPickColor(object sender, MouseButtonEventArgs e)
    {
        Point pt = e.GetPosition(CanvasElement);
        int screenX = _snapshot.VirtualLeftPx + (int)Math.Round(pt.X * _dpiScale);
        int screenY = _snapshot.VirtualTopPx + (int)Math.Round(pt.Y * _dpiScale);
        RgbColor color = ScreenCaptureHelper.SamplePixel(_snapshot, screenX, screenY);
        Close();
        _onPicked(color);
    }

    private void OnCancel(object sender, MouseButtonEventArgs e) => Close();

    private void OnPaintSurface(object? sender, SKPaintSurfaceEventArgs e)
    {
        SKCanvas canvas = e.Surface.Canvas;
        canvas.Clear(SKColors.Black);

        if (_screenImage is null)
        {
            return;
        }

        canvas.DrawImage(_screenImage, new SKRect(0, 0, e.Info.Width, e.Info.Height));

        float cx = (float)(_cursorDip.X * _dpiScale);
        float cy = (float)(_cursorDip.Y * _dpiScale);
        int sampleX = Math.Clamp((int)Math.Round(cx), 0, _snapshot.VirtualWidthPx - 1);
        int sampleY = Math.Clamp((int)Math.Round(cy), 0, _snapshot.VirtualHeightPx - 1);

        var px = _snapshot.Bitmap.GetPixel(sampleX, sampleY);
        var currentColor = new RgbColor(px.R, px.G, px.B);

        // Loupe position offset from cursor
        float loupeRadius = (float)(54 * _dpiScale);
        float loupeX = cx + loupeRadius + (float)(20 * _dpiScale);
        if (loupeX + loupeRadius > e.Info.Width) loupeX = cx - loupeRadius - (float)(20 * _dpiScale);
        float loupeY = cy - loupeRadius - (float)(20 * _dpiScale);
        if (loupeY - loupeRadius < 0) loupeY = cy + loupeRadius + (float)(20 * _dpiScale);

        // Magnified 11x11 source region
        const int halfPatch = 5;
        var srcRect = new SKRect(sampleX - halfPatch, sampleY - halfPatch, sampleX + halfPatch + 1, sampleY + halfPatch + 1);
        var dstRect = new SKRect(loupeX - loupeRadius, loupeY - loupeRadius, loupeX + loupeRadius, loupeY + loupeRadius);

        canvas.Save();
        using (var clip = new SKPath())
        {
            clip.AddCircle(loupeX, loupeY, loupeRadius);
            canvas.ClipPath(clip, SKClipOperation.Intersect, antialias: true);
        }
        using (var nearestPaint = new SKPaint { IsAntialias = false, FilterQuality = SKFilterQuality.None })
        {
            canvas.DrawImage(_screenImage, srcRect, dstRect, nearestPaint);
        }
        canvas.Restore();

        // Loupe border + center crosshair
        using var ring = new SKPaint
        {
            IsAntialias = true,
            Color = SKColors.White,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(2.5 * _dpiScale)
        };
        canvas.DrawCircle(loupeX, loupeY, loupeRadius, ring);

        float cellPx = (loupeRadius * 2f) / 11f;
        using var crossPaint = new SKPaint
        {
            IsAntialias = false,
            Color = SKColors.White,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = (float)(1.5 * _dpiScale)
        };
        canvas.DrawRect(loupeX - cellPx * 0.5f, loupeY - cellPx * 0.5f, cellPx, cellPx, crossPaint);

        // HEX label pill below loupe
        string hex = currentColor.ToHex();
        using SKPaint txtPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", (float)(12.5 * _dpiScale), SKColors.White, SKFontStyleWeight.Bold);
        float tw = txtPaint.MeasureText(hex);
        float pillW = tw + (float)(32 * _dpiScale);
        float pillH = (float)(26 * _dpiScale);
        var pillRect = new SKRect(loupeX - pillW * 0.5f, loupeY + loupeRadius + (float)(8 * _dpiScale), loupeX + pillW * 0.5f, loupeY + loupeRadius + (float)(8 * _dpiScale) + pillH);
        using var pillBg = new SKPaint { IsAntialias = true, Color = new SKColor(15, 23, 42, 235) };
        canvas.DrawRoundRect(pillRect, pillH * 0.5f, pillH * 0.5f, pillBg);

        using var swatchPaint = new SKPaint { IsAntialias = true, Color = new SKColor(px.R, px.G, px.B) };
        canvas.DrawCircle(pillRect.Left + (float)(13 * _dpiScale), pillRect.MidY, (float)(6 * _dpiScale), swatchPaint);
        SkiaTextHelper.DrawTextCenteredY(canvas, hex, pillRect.Left + (float)(24 * _dpiScale), pillRect.MidY, txtPaint);
    }
}
