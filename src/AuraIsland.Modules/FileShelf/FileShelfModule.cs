using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Rendering;
using AuraIsland.Services.FileShelf;
using AuraIsland.Services.Network;
using SkiaSharp;

namespace AuraIsland.Modules.FileShelf;

/// <summary>
/// Drag-and-Drop File Shelf with right-click ZIP packaging, drag-out support,
/// and ephemeral LAN QR Phone Drop (HttpListener + QRCoder).
/// </summary>
public sealed class FileShelfModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly FileShelfService _shelf;
    private readonly LanDropServer _lanServer;
    private readonly List<FileHitBox> _fileHitBoxes = [];

    private IReadOnlyList<FileShelfItem> _items = [];
    private IDisposable? _sub;
    private bool[,]? _qrMatrix;
    private SKRect _sendPhoneBtnRect;
    private SKRect _zipBtnRect;
    private SKRect _clearBtnRect;
    private int _scrollOffset;

    private sealed record FileHitBox(FileShelfItem Item, SKRect RowRect, SKRect RemoveRect);

    public FileShelfModule(IEventBus eventBus, FileShelfService shelf, LanDropServer lanServer)
    {
        _eventBus = eventBus;
        _shelf = shelf;
        _lanServer = lanServer;
    }

    public string Id => "file-shelf";
    public string ModuleId => Id;
    public string DisplayName => "Shelf";
    public int Priority => 68;
    public bool HasActiveContent => _items.Count > 0 || _lanServer.IsRunning;
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _items = _shelf.Items;
        _sub = _eventBus.Subscribe<FileShelfChangedEvent>(e => _items = e.Items);
        _lanServer.StateChanged += OnLanServerStateChanged;
        return Task.CompletedTask;
    }

    private void OnLanServerStateChanged()
    {
        _qrMatrix = _lanServer.IsRunning ? _lanServer.GenerateQrMatrix() : null;
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.Expanded
        ? new PillTarget(500, 246, 28, 0.99)
        : null;

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
    }

    public string? GetDragFilePathAt(double localX, double localY)
    {
        foreach (FileHitBox hit in _fileHitBoxes)
        {
            if (hit.RowRect.Contains((float)localX, (float)localY) && !hit.RemoveRect.Contains((float)localX, (float)localY))
            {
                return hit.Item.FullPath;
            }
        }
        return null;
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: true, RequestExpand: true);
        }

        float x = (float)localX;
        float y = (float)localY;

        if (_sendPhoneBtnRect.Contains(x, y))
        {
            if (_lanServer.IsRunning) _lanServer.Stop();
            else _lanServer.Start();
            return new ModuleInteractionResult(Handled: true);
        }

        if (_zipBtnRect.Contains(x, y))
        {
            TriggerZipPackage();
            return new ModuleInteractionResult(Handled: true);
        }

        if (_clearBtnRect.Contains(x, y))
        {
            _shelf.Clear();
            _lanServer.Stop();
            return new ModuleInteractionResult(Handled: true);
        }

        foreach (FileHitBox hit in _fileHitBoxes)
        {
            if (hit.RemoveRect.Contains(x, y))
            {
                _shelf.RemoveItem(hit.Item.Id);
                if (_shelf.Items.Count == 0 && _lanServer.IsRunning) _lanServer.Stop();
                return new ModuleInteractionResult(Handled: true);
            }
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnSecondaryPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (state == IslandState.Expanded && _items.Count > 0)
        {
            TriggerZipPackage();
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state)
    {
        if (state == IslandState.Expanded && _items.Count > 4)
        {
            _scrollOffset = Math.Clamp(_scrollOffset + (delta < 0 ? 1 : -1), 0, _items.Count - 4);
            return new ModuleInteractionResult(Handled: true);
        }
        return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
    }

    private void TriggerZipPackage()
    {
        string? zipPath = _shelf.CreateZipArchive();
        if (!string.IsNullOrEmpty(zipPath))
        {
            _eventBus.Publish(new OsdTriggeredEvent(
                OsdKind.Toast,
                1f,
                false,
                "Shelf Packaged as ZIP",
                Path.GetFileName(zipPath),
                DateTimeOffset.UtcNow));
        }
    }

    public void RenderContent(IslandRenderContext context)
    {
        if (context.State != IslandState.Expanded)
        {
            return;
        }

        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette p = context.Palette;
        _fileHitBoxes.Clear();

        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 8f;

        using SKPaint headerPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13.5f, p.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint namePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, p.PrimaryText, SKFontStyleWeight.Medium);
        using SKPaint subPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 9.8f, p.SecondaryText);

        context.BeginStaggerLayer(0, 3);
        SkiaTextHelper.DrawTextCenteredY(canvas, $"Shelf ({_items.Count})", rect.Left + 18f, contentTop + 9f, headerPaint);

        float actionY = contentTop - 1f;
        _sendPhoneBtnRect = DrawActionChip(
            context, rect, rect.Left + 96f, actionY,
            _lanServer.IsRunning ? "Stop Drop" : "Send to Phone",
            _lanServer.IsRunning ? new SKColor(239, 68, 68) : p.Accent);

        _zipBtnRect = DrawActionChip(
            context, rect, rect.Left + 96f + _sendPhoneBtnRect.Width + 6f, actionY,
            "ZIP All", p.ButtonBackground, p.PrimaryText);

        _clearBtnRect = DrawActionChip(
            context, rect, rect.Right - 66f, actionY,
            "Clear", new SKColor(239, 68, 68, 38), new SKColor(248, 113, 113));
        context.EndStaggerLayer();

        float listRight = _lanServer.IsRunning && _qrMatrix is not null ? rect.Right - 166f : rect.Right - 16f;

        if (_items.Count == 0)
        {
            context.BeginStaggerLayer(1, 3);
            SkiaTextHelper.DrawTextCenteredY(canvas, "Drag files onto the island or use Send to Phone to transfer over Wi-Fi.", rect.Left + 18f, rect.MidY + 14f, subPaint);
            context.EndStaggerLayer();
        }
        else
        {
            const int maxRows = 4;
            int start = Math.Clamp(_scrollOffset, 0, Math.Max(0, _items.Count - maxRows));
            int count = Math.Min(maxRows, _items.Count - start);
            float rowTop = contentTop + 28f;
            float rowH = 36f;

            for (int i = 0; i < count; i++)
            {
                context.BeginStaggerLayer(Math.Min(i + 1, 2), 3);
                FileShelfItem item = _items[start + i];
                float y = rowTop + (i * rowH);
                var rowAbs = new SKRect(rect.Left + 16f, y, listRight, y + rowH - 4f);

                using var bgPaint = new SKPaint { IsAntialias = true, Color = p.CardBackground };
                canvas.DrawRoundRect(rowAbs, 9f, 9f, bgPaint);

                float maxNameW = Math.Max(40f, rowAbs.Width - 46f);
                canvas.DrawText(SkiaTextHelper.TruncateText(item.FileName, namePaint, maxNameW), rowAbs.Left + 10f, y + 14f, namePaint);

                string sizeLabel = item.IsDirectory ? "Folder" : FormatBytes(item.SizeBytes);
                canvas.DrawText(sizeLabel, rowAbs.Left + 10f, y + 25f, subPaint);

                var remAbs = new SKRect(rowAbs.Right - 28f, y + 5f, rowAbs.Right - 6f, y + 27f);
                bool pRem = context.PushButtonPress(remAbs);
                using var remBg = new SKPaint { IsAntialias = true, Color = new SKColor(239, 68, 68, 38) };
                canvas.DrawRoundRect(remAbs, 6f, 6f, remBg);
                SkiaIconHelper.DrawCloseGlyph(canvas, remAbs.MidX, remAbs.MidY, 3.2f, new SKColor(248, 113, 113), 1.4f);
                context.PopButtonPress(pRem);

                _fileHitBoxes.Add(new FileHitBox(item, ToLocal(rowAbs, rect), ToLocal(remAbs, rect)));
                context.EndStaggerLayer();
            }
        }

        if (_lanServer.IsRunning && _qrMatrix is not null)
        {
            context.BeginStaggerLayer(2, 3);
            DrawQrPanel(canvas, rect, contentTop, _qrMatrix, _lanServer);
            context.EndStaggerLayer();
        }
    }

    private static void DrawQrPanel(SKCanvas canvas, SKRect rect, float contentTop, bool[,] matrix, LanDropServer server)
    {
        float qrSize = 112f;
        var cardAbs = new SKRect(rect.Right - 154f, contentTop + 26f, rect.Right - 16f, rect.Bottom - 16f);
        using var cardBg = new SKPaint { IsAntialias = true, Color = SKColors.White };
        canvas.DrawRoundRect(cardAbs, 12f, 12f, cardBg);

        int modules = matrix.GetLength(0);
        float cell = Math.Min((qrSize - 8f) / modules, (cardAbs.Height - 28f) / modules);
        float startX = cardAbs.MidX - ((modules * cell) * 0.5f);
        float startY = cardAbs.Top + 7f;

        using var darkPaint = new SKPaint { IsAntialias = false, Color = new SKColor(12, 14, 22) };
        for (int r = 0; r < modules; r++)
        {
            for (int c = 0; c < modules; c++)
            {
                if (matrix[r, c])
                {
                    canvas.DrawRect(startX + c * cell, startY + r * cell, cell, cell, darkPaint);
                }
            }
        }

        using SKPaint urlPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 8.5f, new SKColor(30, 41, 59), SKFontStyleWeight.SemiBold);
        string ipText = $"{server.LanIpAddress}:{server.Port}";
        SkiaTextHelper.DrawTextCenteredY(canvas, ipText, cardAbs.MidX - (urlPaint.MeasureText(ipText) * 0.5f), cardAbs.Bottom - 10f, urlPaint);
    }

    private static SKRect DrawActionChip(IslandRenderContext context, SKRect pillRect, float absX, float absY, string label, SKColor bgColor, SKColor? fgOverride = null)
    {
        SKCanvas canvas = context.Canvas;
        using SKPaint font = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10f, fgOverride ?? SKColors.White, SKFontStyleWeight.SemiBold);
        float w = font.MeasureText(label) + 16f;
        var chipAbs = new SKRect(absX, absY, absX + w, absY + 21f);
        bool pushed = context.PushButtonPress(chipAbs);
        using var bg = new SKPaint { IsAntialias = true, Color = bgColor };
        canvas.DrawRoundRect(chipAbs, 10.5f, 10.5f, bg);
        SkiaTextHelper.DrawTextCentered(canvas, label, chipAbs, font);
        context.PopButtonPress(pushed);
        return ToLocal(chipAbs, pillRect);
    }

    private static SKRect ToLocal(SKRect abs, SKRect origin) =>
        new(abs.Left - origin.Left, abs.Top - origin.Top, abs.Right - origin.Left, abs.Bottom - origin.Top);

    private static string FormatBytes(long bytes)
    {
        if (bytes < 1024) return $"{bytes} B";
        if (bytes < 1024 * 1024) return $"{bytes / 1024.0:0.0} KB";
        return $"{bytes / (1024.0 * 1024.0):0.0} MB";
    }

    public void Dispose()
    {
        _sub?.Dispose();
        _lanServer.StateChanged -= OnLanServerStateChanged;
    }
}
