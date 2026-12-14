using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Native.Clipboard;
using AuraIsland.Rendering;
using AuraIsland.Services.Clipboard;
using SkiaSharp;

namespace AuraIsland.Modules.Clipboard;

/// <summary>
/// Zero-focus Clipboard History module backed by local SQLite (last 30 text/image entries),
/// supporting pin/unpin, source-app filtering, and direct SendInput Ctrl+V caret paste.
/// </summary>
public sealed class ClipboardIslandModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly ClipboardRepository _repository;
    private readonly Win32ClipboardBridge _clipboardBridge;
    private readonly Dictionary<long, SKImage?> _thumbCache = [];
    private readonly List<EntryHitBox> _hitBoxes = [];

    private IReadOnlyList<ClipboardEntry> _entries = [];
    private IDisposable? _sub;
    private bool _pinnedOnly;
    private int _scrollOffset;
    private SKRect _allFilterRect;
    private SKRect _pinnedFilterRect;
    private SKRect _clearBtnRect;
    private Func<IntPtr>? _getOwnHwnd;
    private Func<IntPtr>? _getPrevFgHwnd;

    private sealed record EntryHitBox(ClipboardEntry Entry, SKRect RowRect, SKRect PinRect, SKRect DeleteRect);

    public ClipboardIslandModule(
        IEventBus eventBus,
        ClipboardRepository repository,
        Win32ClipboardBridge clipboardBridge)
    {
        _eventBus = eventBus;
        _repository = repository;
        _clipboardBridge = clipboardBridge;
    }

    public string Id => "clipboard";
    public string ModuleId => Id;
    public string DisplayName => "Clip";
    public int Priority => 65;
    public bool HasActiveContent => true;
    public bool IsEnabled { get; set; } = true;

    public void BindWindowHandles(Func<IntPtr> getOwnHwnd, Func<IntPtr> getPrevFgHwnd)
    {
        _getOwnHwnd = getOwnHwnd;
        _getPrevFgHwnd = getPrevFgHwnd;
    }

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        Refresh();
        _sub = _eventBus.Subscribe<ClipboardHistoryChangedEvent>(_ => Refresh());
        return Task.CompletedTask;
    }

    public void Refresh()
    {
        _entries = _repository.GetEntries(pinnedOnly: _pinnedOnly);
        var activeIds = _entries.Select(e => e.Id).ToHashSet();
        foreach (long staleId in _thumbCache.Keys.Where(id => !activeIds.Contains(id)).ToList())
        {
            _thumbCache[staleId]?.Dispose();
            _thumbCache.Remove(staleId);
        }
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.Expanded
        ? new PillTarget(500, 246, 28, 0.99)
        : null;

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
        if (newState == IslandState.Expanded)
        {
            Refresh();
        }
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: true, RequestExpand: true);
        }

        float x = (float)localX;
        float y = (float)localY;

        if (_allFilterRect.Contains(x, y))
        {
            _pinnedOnly = false;
            _scrollOffset = 0;
            Refresh();
            return new ModuleInteractionResult(Handled: true);
        }

        if (_pinnedFilterRect.Contains(x, y))
        {
            _pinnedOnly = true;
            _scrollOffset = 0;
            Refresh();
            return new ModuleInteractionResult(Handled: true);
        }

        if (_clearBtnRect.Contains(x, y))
        {
            _repository.ClearUnpinned();
            _scrollOffset = 0;
            return new ModuleInteractionResult(Handled: true);
        }

        foreach (EntryHitBox row in _hitBoxes)
        {
            if (row.PinRect.Contains(x, y))
            {
                _repository.TogglePin(row.Entry.Id);
                return new ModuleInteractionResult(Handled: true);
            }

            if (row.DeleteRect.Contains(x, y))
            {
                _repository.Delete(row.Entry.Id);
                return new ModuleInteractionResult(Handled: true);
            }

            if (row.RowRect.Contains(x, y))
            {
                IntPtr own = _getOwnHwnd?.Invoke() ?? IntPtr.Zero;
                IntPtr prev = _getPrevFgHwnd?.Invoke() ?? IntPtr.Zero;
                _clipboardBridge.PasteToPreviousCaret(row.Entry, own, prev);
                return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
            }
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state)
    {
        if (state == IslandState.Expanded && _entries.Count > 4)
        {
            _scrollOffset = Math.Clamp(_scrollOffset + (delta < 0 ? 1 : -1), 0, _entries.Count - 4);
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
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
        _hitBoxes.Clear();

        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 8f;

        using SKPaint headerPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13.5f, p.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint textPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, p.PrimaryText, SKFontStyleWeight.Medium);
        using SKPaint metaPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 9.5f, p.SecondaryText);

        context.BeginStaggerLayer(0, 3);
        SkiaTextHelper.DrawTextCenteredY(canvas, $"Clipboard ({_entries.Count})", rect.Left + 18f, contentTop + 9f, headerPaint);

        float chipY = contentTop - 1f;
        _allFilterRect = DrawChip(context, rect, rect.Left + 122f, chipY, "All", !_pinnedOnly, p);
        _pinnedFilterRect = DrawChip(context, rect, rect.Left + 122f + _allFilterRect.Width + 6f, chipY, "Pinned", _pinnedOnly, p);
        _clearBtnRect = DrawChip(context, rect, rect.Right - 72f, chipY, "Clear", false, p, new SKColor(239, 68, 68));
        context.EndStaggerLayer();

        if (_entries.Count == 0)
        {
            context.BeginStaggerLayer(1, 3);
            SkiaTextHelper.DrawTextCenteredY(canvas, "Copied text and images appear here. Click any item to paste.", rect.Left + 18f, rect.MidY + 14f, metaPaint);
            context.EndStaggerLayer();
            return;
        }

        const int maxRows = 4;
        int start = Math.Clamp(_scrollOffset, 0, Math.Max(0, _entries.Count - maxRows));
        int count = Math.Min(maxRows, _entries.Count - start);

        float rowTop = contentTop + 26f;
        float rowH = 38f;

        for (int i = 0; i < count; i++)
        {
            context.BeginStaggerLayer(Math.Min(i + 1, 2), 3);
            ClipboardEntry entry = _entries[start + i];
            float y = rowTop + (i * rowH);
            var rowAbs = new SKRect(rect.Left + 16f, y, rect.Right - 16f, y + rowH - 4f);

            using var bgPaint = new SKPaint { IsAntialias = true, Color = p.CardBackground };
            canvas.DrawRoundRect(rowAbs, 10f, 10f, bgPaint);

            float textLeft = rowAbs.Left + 10f;
            if (entry.Kind == ClipboardEntryKind.Image && entry.ImagePngBytes is { Length: > 0 })
            {
                var thumbAbs = new SKRect(rowAbs.Left + 6f, rowAbs.Top + 4f, rowAbs.Left + 32f, rowAbs.Bottom - 4f);
                DrawThumbnail(canvas, thumbAbs, entry);
                textLeft = thumbAbs.Right + 8f;
            }

            float maxTextW = rowAbs.Width - (textLeft - rowAbs.Left) - 82f;
            canvas.DrawText(SkiaTextHelper.TruncateText(entry.PreviewText, textPaint, maxTextW), textLeft, y + 14f, textPaint);

            string meta = $"{entry.SourceApp} · {FormatAge(entry.CreatedAt)}";
            canvas.DrawText(SkiaTextHelper.TruncateText(meta, metaPaint, maxTextW), textLeft, y + 27f, metaPaint);

            var pinAbs = new SKRect(rowAbs.Right - 58f, y + 6f, rowAbs.Right - 34f, y + 28f);
            bool pPin = context.PushButtonPress(pinAbs);
            using var pinBg = new SKPaint
            {
                IsAntialias = true,
                Color = entry.IsPinned ? new SKColor(p.Accent.Red, p.Accent.Green, p.Accent.Blue, 220) : p.ButtonBackground
            };
            canvas.DrawRoundRect(pinAbs, 7f, 7f, pinBg);
            SkiaIconHelper.DrawPinGlyph(canvas, pinAbs.MidX, pinAbs.MidY, entry.IsPinned, entry.IsPinned ? SKColors.White : p.SecondaryText);
            context.PopButtonPress(pPin);

            var delAbs = new SKRect(rowAbs.Right - 30f, y + 6f, rowAbs.Right - 6f, y + 28f);
            bool pDel = context.PushButtonPress(delAbs);
            using var delBg = new SKPaint { IsAntialias = true, Color = new SKColor(239, 68, 68, 38) };
            canvas.DrawRoundRect(delAbs, 7f, 7f, delBg);
            SkiaIconHelper.DrawCloseGlyph(canvas, delAbs.MidX, delAbs.MidY, 3.2f, new SKColor(248, 113, 113), 1.4f);
            context.PopButtonPress(pDel);

            _hitBoxes.Add(new EntryHitBox(entry, ToLocal(rowAbs, rect), ToLocal(pinAbs, rect), ToLocal(delAbs, rect)));
            context.EndStaggerLayer();
        }
    }

    private static SKRect DrawChip(IslandRenderContext context, SKRect pillRect, float absX, float absY, string label, bool active, ThemePalette p, SKColor? overrideColor = null)
    {
        SKCanvas canvas = context.Canvas;
        SKColor fg = active ? SKColors.White : (overrideColor ?? p.PrimaryText);
        using SKPaint font = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10f, fg, SKFontStyleWeight.SemiBold);
        float w = font.MeasureText(label) + 16f;
        var chipAbs = new SKRect(absX, absY, absX + w, absY + 20f);
        bool pushed = context.PushButtonPress(chipAbs);
        using var bg = new SKPaint
        {
            IsAntialias = true,
            Color = active ? p.Accent : (overrideColor is { } oc ? new SKColor(oc.Red, oc.Green, oc.Blue, 38) : p.ButtonBackground)
        };
        canvas.DrawRoundRect(chipAbs, 10f, 10f, bg);
        SkiaTextHelper.DrawTextCentered(canvas, label, chipAbs, font);
        context.PopButtonPress(pushed);
        return ToLocal(chipAbs, pillRect);
    }

    private void DrawThumbnail(SKCanvas canvas, SKRect rect, ClipboardEntry entry)
    {
        if (!_thumbCache.TryGetValue(entry.Id, out SKImage? img) && entry.ImagePngBytes is { Length: > 0 })
        {
            img = SKImage.FromEncodedData(entry.ImagePngBytes);
            _thumbCache[entry.Id] = img;
        }

        if (img is null) return;

        using var clip = new SKPath();
        clip.AddRoundRect(rect, 4f, 4f);
        canvas.Save();
        canvas.ClipPath(clip, SKClipOperation.Intersect, antialias: true);
        using var p = new SKPaint { IsAntialias = true, FilterQuality = SKFilterQuality.Medium };
        canvas.DrawImage(img, rect, p);
        canvas.Restore();
    }

    private static SKRect ToLocal(SKRect abs, SKRect origin) =>
        new(abs.Left - origin.Left, abs.Top - origin.Top, abs.Right - origin.Left, abs.Bottom - origin.Top);

    private static string FormatAge(DateTimeOffset ts)
    {
        TimeSpan age = DateTimeOffset.UtcNow - ts;
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes}m";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours}h";
        return $"{(int)age.TotalDays}d";
    }

    public void Dispose()
    {
        _sub?.Dispose();
        foreach (SKImage? img in _thumbCache.Values) img?.Dispose();
        _thumbCache.Clear();
    }
}
