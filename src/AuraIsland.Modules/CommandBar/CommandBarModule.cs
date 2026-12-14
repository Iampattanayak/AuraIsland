using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Rendering;
using AuraIsland.Services.Command;
using SkiaSharp;

namespace AuraIsland.Modules.CommandBar;

/// <summary>
/// Spotlight-style Command Bar inside the island (Ctrl+Alt+Space):
/// installed apps, calculator, unit/FX conversions, Pomodoro timers, system actions, and ? AI queries.
/// </summary>
public sealed class CommandBarModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly CommandBarService _commandService;
    private readonly List<MatchHitBox> _hitBoxes = [];

    private IReadOnlyList<CommandMatch> _matches = [];
    private string _query = string.Empty;
    private int _selectedIndex;
    private ActiveTimerState? _activeTimer;
    private IDisposable? _timerSub;

    public event Action<CommandMatch>? MatchActivated;

    private sealed record MatchHitBox(int Index, CommandMatch Match, SKRect BoundsLocal);

    public CommandBarModule(IEventBus eventBus, CommandBarService commandService)
    {
        _eventBus = eventBus;
        _commandService = commandService;
    }

    public string Id => "command-bar";
    public string ModuleId => Id;
    public string DisplayName => "Command";
    public int Priority => 90;
    public bool HasActiveContent => _activeTimer is not null;
    public bool IsEnabled { get; set; } = true;

    public string Query => _query;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _matches = _commandService.EvaluateQuery(string.Empty);
        _timerSub = _eventBus.Subscribe<ActiveTimerUpdatedEvent>(evt => _activeTimer = evt.Timer);
        return Task.CompletedTask;
    }

    public void SetQuery(string query)
    {
        _query = query ?? string.Empty;
        _matches = _commandService.EvaluateQuery(_query);
        _selectedIndex = 0;
    }

    public void MoveSelection(int delta)
    {
        if (_matches.Count == 0)
        {
            _selectedIndex = 0;
            return;
        }
        _selectedIndex = Math.Clamp(_selectedIndex + delta, 0, Math.Min(3, _matches.Count - 1));
    }

    public bool ActivateSelected()
    {
        if (_matches.Count == 0)
        {
            return false;
        }

        int idx = Math.Clamp(_selectedIndex, 0, _matches.Count - 1);
        MatchActivated?.Invoke(_matches[idx]);
        return true;
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state switch
    {
        IslandState.Idle => new PillTarget(218, 34, 17, 0.96),
        IslandState.HoverPeek => new PillTarget(254, 40, 20, 0.98),
        IslandState.Expanded => new PillTarget(500, 246, 28, 0.99),
        _ => null
    };

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (state != IslandState.Expanded)
        {
            return new ModuleInteractionResult(Handled: true, RequestExpand: true);
        }

        float x = (float)localX;
        float y = (float)localY;
        foreach (MatchHitBox hit in _hitBoxes)
        {
            if (hit.BoundsLocal.Contains(x, y))
            {
                _selectedIndex = hit.Index;
                MatchActivated?.Invoke(hit.Match);
                return new ModuleInteractionResult(Handled: true);
            }
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state)
    {
        if (state == IslandState.Expanded)
        {
            MoveSelection(delta < 0 ? 1 : -1);
            return new ModuleInteractionResult(Handled: true);
        }
        return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
    }

    public void RenderContent(IslandRenderContext context)
    {
        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette palette = context.Palette;
        _hitBoxes.Clear();

        // Compact timer pill when Idle/HoverPeek
        if (context.State is IslandState.Idle or IslandState.HoverPeek)
        {
            if (_activeTimer is not null)
            {
                TimeSpan rem = _activeTimer.Remaining(DateTimeOffset.UtcNow);
                using SKPaint tPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 12.5f, palette.PrimaryText, SKFontStyleWeight.SemiBold);
                using SKPaint lPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, palette.Accent, SKFontStyleWeight.SemiBold);
                float leftEdge = rect.Left + 18f + context.LeftBadgeInset;
                float rightEdge = rect.Right - 18f - context.RightBadgeInset;
                SkiaTextHelper.DrawTextCenteredY(canvas, SkiaTextHelper.TruncateText(_activeTimer.Label, lPaint, Math.Max(40f, rightEdge - leftEdge - 50f)), leftEdge, rect.MidY, lPaint);
                string timeStr = $"{(int)rem.TotalMinutes:D2}:{rem.Seconds:D2}";
                SkiaTextHelper.DrawTextCenteredY(canvas, timeStr, rightEdge - tPaint.MeasureText(timeStr), rect.MidY, tPaint);
            }
            return;
        }

        if (context.State != IslandState.Expanded)
        {
            return;
        }

        using SKPaint rowTitlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12f, palette.PrimaryText, SKFontStyleWeight.SemiBold);
        using SKPaint rowSubPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10f, palette.SecondaryText);

        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 10f;

        // Search input box slot (the WPF TextBox overlays right inside this rect)
        context.BeginStaggerLayer(0, 2);
        var inputRect = new SKRect(rect.Left + 18f, contentTop, rect.Right - 18f, contentTop + 32f);
        using var inputBg = new SKPaint
        {
            IsAntialias = true,
            Color = palette.SubtleSurface
        };
        canvas.DrawRoundRect(inputRect, 12f, 12f, inputBg);

        if (string.IsNullOrEmpty(_query))
        {
            SkiaTextHelper.DrawTextCenteredY(canvas, "Search apps, calculate (24*7), convert units, timer 25m, or ask ? ...", inputRect.Left + 12f, inputRect.MidY, rowSubPaint);
        }
        context.EndStaggerLayer();

        context.BeginStaggerLayer(1, 2);
        int count = Math.Min(4, _matches.Count);
        float rowTop = inputRect.Bottom + 10f;
        float rowH = 35f;

        for (int i = 0; i < count; i++)
        {
            CommandMatch match = _matches[i];
            float y = rowTop + (i * rowH);
            var rowAbs = new SKRect(rect.Left + 18f, y, rect.Right - 18f, y + rowH - 4f);
            bool selected = i == _selectedIndex;

            bool pushed = context.PushButtonPress(rowAbs);
            using var bg = new SKPaint
            {
                IsAntialias = true,
                Color = selected
                    ? new SKColor(palette.Accent.Red, palette.Accent.Green, palette.Accent.Blue, 75)
                    : palette.CardBackground
            };
            canvas.DrawRoundRect(rowAbs, 10f, 10f, bg);

            canvas.DrawText(SkiaTextHelper.TruncateText(match.Title, rowTitlePaint, rowAbs.Width - 104f), rowAbs.Left + 12f, y + 13.5f, rowTitlePaint);
            canvas.DrawText(SkiaTextHelper.TruncateText(match.Subtitle, rowSubPaint, rowAbs.Width - 104f), rowAbs.Left + 12f, y + 25f, rowSubPaint);

            string badge = match.Kind.ToString().ToUpperInvariant();
            float bw = rowSubPaint.MeasureText(badge);
            canvas.DrawText(badge, rowAbs.Right - 12f - bw, y + 18.5f, rowSubPaint);
            context.PopButtonPress(pushed);

            _hitBoxes.Add(new MatchHitBox(
                i,
                match,
                new SKRect(rowAbs.Left - rect.Left, rowAbs.Top - rect.Top, rowAbs.Right - rect.Left, rowAbs.Bottom - rect.Top)));
        }
        context.EndStaggerLayer();
    }

    public void Dispose() => _timerSub?.Dispose();
}
