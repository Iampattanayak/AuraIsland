using System.Diagnostics;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Rendering;
using SkiaSharp;

namespace AuraIsland.Modules.Updates;

/// <summary>
/// Non-intrusive LiveActivity notification pill shown when a newer GitHub release is detected.
/// </summary>
public sealed class UpdateBannerModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly IslandStateMachine _stateMachine;

    private IDisposable? _sub;
    private UpdateAvailableEvent? _latest;
    private SKRect _openBtnLocal;
    private SKRect _downloadBtnLocal;

    public UpdateBannerModule(IEventBus eventBus, IslandStateMachine stateMachine)
    {
        _eventBus = eventBus;
        _stateMachine = stateMachine;
    }

    public string Id => "update-banner";
    public string ModuleId => Id;
    public string DisplayName => "Updates";
    public int Priority => 85;
    public bool HasActiveContent => false; // Triggered strictly via LiveActivity
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _sub = _eventBus.Subscribe<UpdateAvailableEvent>(evt =>
        {
            _latest = evt;
            _stateMachine.TriggerLiveActivity(Id, TimeSpan.FromSeconds(8), evt.Timestamp);
        });
        return Task.CompletedTask;
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.LiveActivity
        ? new PillTarget(420, 68, 24, 0.99)
        : null;

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        if (_latest is null)
        {
            return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
        }

        float x = (float)localX;
        float y = (float)localY;

        if (_downloadBtnLocal.Contains(x, y))
        {
            OpenUrl(_latest.PortableExeUrl ?? _latest.ReleaseUrl);
            return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
        }

        if (_openBtnLocal.Contains(x, y))
        {
            OpenUrl(_latest.ReleaseUrl);
            return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
        }

        return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public void RenderContent(IslandRenderContext context)
    {
        if (_latest is null || context.State != IslandState.LiveActivity)
        {
            return;
        }

        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette palette = context.Palette;

        using var badgePaint = new SKPaint { IsAntialias = true, Color = new SKColor(16, 185, 129, 45) };
        canvas.DrawCircle(rect.Left + 26f, rect.MidY, 14f, badgePaint);

        using var arrowPaint = new SKPaint
        {
            IsAntialias = true,
            Color = new SKColor(16, 185, 129),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2f,
            StrokeCap = SKStrokeCap.Round
        };
        canvas.DrawLine(rect.Left + 26f, rect.MidY + 5f, rect.Left + 26f, rect.MidY - 5f, arrowPaint);
        canvas.DrawLine(rect.Left + 22f, rect.MidY - 1f, rect.Left + 26f, rect.MidY - 5f, arrowPaint);
        canvas.DrawLine(rect.Left + 30f, rect.MidY - 1f, rect.Left + 26f, rect.MidY - 5f, arrowPaint);

        using SKPaint titlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12.5f, palette.PrimaryText, SKFontStyleWeight.SemiBold);
        using SKPaint subPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, palette.SecondaryText);

        string title = $"Aura Island {_latest.LatestVersion} is out";
        canvas.DrawText(SkiaTextHelper.TruncateText(title, titlePaint, 185f), rect.Left + 48f, rect.Top + 28f, titlePaint);
        canvas.DrawText("Update available on GitHub", rect.Left + 48f, rect.Top + 45f, subPaint);

        var openAbs = new SKRect(rect.Right - 166f, rect.MidY - 13f, rect.Right - 92f, rect.MidY + 13f);
        var dlAbs = new SKRect(rect.Right - 86f, rect.MidY - 13f, rect.Right - 14f, rect.MidY + 13f);

        DrawChip(context, openAbs, "Release", palette.ButtonBackground, palette.PrimaryText);
        DrawChip(context, dlAbs, "Download", palette.Accent, SKColors.White);

        _openBtnLocal = ToLocal(openAbs, rect);
        _downloadBtnLocal = ToLocal(dlAbs, rect);
    }

    private static void DrawChip(IslandRenderContext context, SKRect absRect, string label, SKColor bg, SKColor fg)
    {
        bool pushed = context.PushButtonPress(absRect);
        using var bgPaint = new SKPaint { IsAntialias = true, Color = bg };
        context.Canvas.DrawRoundRect(absRect, 9f, 9f, bgPaint);
        using SKPaint txt = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10f, fg, SKFontStyleWeight.SemiBold);
        SkiaTextHelper.DrawTextCentered(context.Canvas, label, absRect, txt);
        context.PopButtonPress(pushed);
    }

    private static SKRect ToLocal(SKRect abs, SKRect origin) =>
        new(abs.Left - origin.Left, abs.Top - origin.Top, abs.Right - origin.Left, abs.Bottom - origin.Top);

    private static void OpenUrl(string url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo { FileName = uri.AbsoluteUri, UseShellExecute = true });
        }
        catch
        {
        }
    }

    public void Dispose() => _sub?.Dispose();
}
