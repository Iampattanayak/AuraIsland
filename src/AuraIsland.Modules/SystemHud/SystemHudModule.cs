using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Rendering;
using SkiaSharp;

namespace AuraIsland.Modules.SystemHud;

/// <summary>
/// Transient LiveActivity OSD module for hardware Volume, Brightness, Mic-Mute,
/// AC Charging, and Low-Battery (20% / 10% / 5%) alerts.
/// </summary>
public sealed class SystemHudModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly IslandStateMachine _stateMachine;
    private readonly Func<AuraSettings> _getSettings;

    private IDisposable? _osdSub;
    private OsdTriggeredEvent? _activeOsd;
    private float _displayedLevel;

    public SystemHudModule(
        IEventBus eventBus,
        IslandStateMachine stateMachine,
        Func<AuraSettings> getSettings)
    {
        _eventBus = eventBus;
        _stateMachine = stateMachine;
        _getSettings = getSettings;
    }

    public string Id => "system-hud";
    public string ModuleId => Id;
    public string DisplayName => "System HUD";
    public int Priority => 110;
    public bool HasActiveContent => false; // Only activates via TriggerLiveActivity
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _osdSub = _eventBus.Subscribe<OsdTriggeredEvent>(OnOsdTriggered);
        return Task.CompletedTask;
    }

    private void OnOsdTriggered(OsdTriggeredEvent evt)
    {
        if (!IsEnabled || !_getSettings().EnableHardwareOsd)
        {
            return;
        }

        _activeOsd = evt;
        _displayedLevel = Math.Clamp(evt.Level, 0f, 1f);

        TimeSpan duration = evt.Kind switch
        {
            OsdKind.Charging or OsdKind.LowBattery or OsdKind.ColorSwatch => TimeSpan.FromSeconds(2.6),
            OsdKind.Toast => TimeSpan.FromSeconds(2.2),
            _ => TimeSpan.FromSeconds(2.0)
        };

        _stateMachine.TriggerLiveActivity(Id, duration, evt.Timestamp);
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.LiveActivity
        ? new PillTarget(336, 56, 22, 0.99)
        : null;

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: true, RequestExpand: false, RequestCollapse: true);

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public void RenderContent(IslandRenderContext context)
    {
        if (_activeOsd is null || context.State != IslandState.LiveActivity)
        {
            return;
        }

        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette palette = context.Palette;

        SKColor barColor = ResolveBarColor(_activeOsd, context.AccentColor);

        // Left icon circle
        float iconCenterX = rect.Left + 26f;
        float iconCenterY = rect.MidY;
        using (var badgeBg = new SKPaint { IsAntialias = true, Color = new SKColor(barColor.Red, barColor.Green, barColor.Blue, 42) })
        {
            canvas.DrawCircle(iconCenterX, iconCenterY, 15f, badgeBg);
        }

        DrawOsdGlyph(canvas, iconCenterX, iconCenterY, _activeOsd.Kind, _activeOsd.IsAlertOrMuted, barColor);

        float contentLeft = rect.Left + 50f;
        float contentRight = rect.Right - 18f;

        using SKPaint labelPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12.5f, palette.PrimaryText, SKFontStyleWeight.SemiBold);

        if (_activeOsd.Kind == OsdKind.MicMute)
        {
            canvas.DrawText(_activeOsd.Label, contentLeft, rect.MidY + 4f, labelPaint);
            return;
        }

        if (_activeOsd.Kind is OsdKind.Toast or OsdKind.ColorSwatch)
        {
            canvas.DrawText(SkiaTextHelper.TruncateText(_activeOsd.Label, labelPaint, contentRight - contentLeft), contentLeft, rect.Top + 24f, labelPaint);
            if (!string.IsNullOrWhiteSpace(_activeOsd.Detail))
            {
                using SKPaint detailOnlyPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, palette.SecondaryText);
                canvas.DrawText(SkiaTextHelper.TruncateText(_activeOsd.Detail, detailOnlyPaint, contentRight - contentLeft), contentLeft, rect.Top + 41f, detailOnlyPaint);
            }
            return;
        }

        canvas.DrawText(_activeOsd.Label, contentLeft, rect.Top + 23f, labelPaint);

        if (!string.IsNullOrWhiteSpace(_activeOsd.Detail))
        {
            using SKPaint detailPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10f, palette.SecondaryText);
            float detailW = detailPaint.MeasureText(_activeOsd.Detail);
            canvas.DrawText(_activeOsd.Detail, contentRight - detailW, rect.Top + 22f, detailPaint);
        }

        // Animated progress bar
        float barY = rect.Top + 36f;
        var bgRect = new SKRect(contentLeft, barY, contentRight, barY + 6f);
        using var bgPaint = new SKPaint
        {
            IsAntialias = true,
            Color = palette.TrackBackground
        };
        canvas.DrawRoundRect(bgRect, 3f, 3f, bgPaint);

        float fillW = Math.Max(4f, (contentRight - contentLeft) * _displayedLevel);
        var fillRect = new SKRect(contentLeft, barY, Math.Min(contentRight, contentLeft + fillW), barY + 6f);
        using var fillPaint = new SKPaint
        {
            IsAntialias = true,
            Color = barColor
        };
        canvas.DrawRoundRect(fillRect, 3f, 3f, fillPaint);
    }

    private static SKColor ResolveBarColor(OsdTriggeredEvent evt, RgbColor accent) => evt.Kind switch
    {
        OsdKind.LowBattery => evt.Level <= 0.06f ? new SKColor(239, 68, 68) : new SKColor(251, 146, 60),
        OsdKind.Charging => evt.IsAlertOrMuted ? new SKColor(251, 191, 36) : new SKColor(48, 209, 88),
        OsdKind.MicMute => evt.IsAlertOrMuted ? new SKColor(239, 68, 68) : new SKColor(48, 209, 88),
        OsdKind.Brightness => new SKColor(250, 204, 21),
        OsdKind.Toast => new SKColor(56, 189, 248),
        OsdKind.ColorSwatch => TryParseHexColor(evt.Label, out SKColor parsed) ? parsed : new SKColor(accent.R, accent.G, accent.B),
        _ => evt.IsAlertOrMuted
            ? new SKColor(239, 68, 68)
            : new SKColor(accent.R, accent.G, accent.B)
    };

    private static bool TryParseHexColor(string? text, out SKColor color)
    {
        color = SKColors.Transparent;
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        int hashIdx = text.IndexOf('#');
        if (hashIdx >= 0 && hashIdx + 7 <= text.Length)
        {
            return SKColor.TryParse(text.Substring(hashIdx, 7), out color);
        }
        return false;
    }

    private static void DrawOsdGlyph(SKCanvas canvas, float cx, float cy, OsdKind kind, bool isAlertOrMuted, SKColor color)
    {
        using var stroke = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.8f,
            StrokeCap = SKStrokeCap.Round
        };
        using var fill = new SKPaint
        {
            IsAntialias = true,
            Color = color,
            Style = SKPaintStyle.Fill
        };

        switch (kind)
        {
            case OsdKind.Volume:
                using (var speaker = new SKPath())
                {
                    speaker.MoveTo(cx - 6f, cy - 3f);
                    speaker.LineTo(cx - 3f, cy - 3f);
                    speaker.LineTo(cx + 1.5f, cy - 6.5f);
                    speaker.LineTo(cx + 1.5f, cy + 6.5f);
                    speaker.LineTo(cx - 3f, cy + 3f);
                    speaker.LineTo(cx - 6f, cy + 3f);
                    speaker.Close();
                    canvas.DrawPath(speaker, fill);
                }
                if (isAlertOrMuted)
                {
                    canvas.DrawLine(cx + 4f, cy - 3f, cx + 8f, cy + 3f, stroke);
                    canvas.DrawLine(cx + 8f, cy - 3f, cx + 4f, cy + 3f, stroke);
                }
                else
                {
                    canvas.DrawArc(new SKRect(cx + 1f, cy - 4.5f, cx + 6f, cy + 4.5f), -50, 100, false, stroke);
                }
                break;

            case OsdKind.Brightness:
                canvas.DrawCircle(cx, cy, 4f, fill);
                for (int i = 0; i < 8; i++)
                {
                    double angle = i * (Math.PI / 4.0);
                    float x1 = cx + (float)Math.Cos(angle) * 6.2f;
                    float y1 = cy + (float)Math.Sin(angle) * 6.2f;
                    float x2 = cx + (float)Math.Cos(angle) * 8.2f;
                    float y2 = cy + (float)Math.Sin(angle) * 8.2f;
                    canvas.DrawLine(x1, y1, x2, y2, stroke);
                }
                break;

            case OsdKind.MicMute:
                canvas.DrawRoundRect(new SKRect(cx - 2.8f, cy - 6.5f, cx + 2.8f, cy + 1.5f), 2.8f, 2.8f, fill);
                canvas.DrawArc(new SKRect(cx - 5.5f, cy - 3f, cx + 5.5f, cy + 4.5f), 0, 180, false, stroke);
                canvas.DrawLine(cx, cy + 4.5f, cx, cy + 7.5f, stroke);
                if (isAlertOrMuted)
                {
                    canvas.DrawLine(cx - 6.5f, cy + 6.5f, cx + 6.5f, cy - 6.5f, stroke);
                }
                break;

            case OsdKind.Charging:
            case OsdKind.LowBattery:
                canvas.DrawRoundRect(new SKRect(cx - 7f, cy - 4.5f, cx + 5.5f, cy + 4.5f), 2f, 2f, stroke);
                canvas.DrawRect(new SKRect(cx + 6f, cy - 2f, cx + 7.5f, cy + 2f), fill);
                if (kind == OsdKind.Charging && !isAlertOrMuted)
                {
                    canvas.DrawLine(cx, cy - 2.8f, cx - 2f, cy + 0.3f, stroke);
                    canvas.DrawLine(cx - 2f, cy + 0.3f, cx + 1.2f, cy + 0.3f, stroke);
                    canvas.DrawLine(cx + 1.2f, cy + 0.3f, cx - 0.5f, cy + 3f, stroke);
                }
                break;

            case OsdKind.Toast:
                canvas.DrawLine(cx - 5.5f, cy + 0.5f, cx - 1.5f, cy + 4.5f, stroke);
                canvas.DrawLine(cx - 1.5f, cy + 4.5f, cx + 6f, cy - 4f, stroke);
                break;

            case OsdKind.ColorSwatch:
                canvas.DrawRoundRect(new SKRect(cx - 8f, cy - 8f, cx + 8f, cy + 8f), 4f, 4f, fill);
                using (var border = new SKPaint { IsAntialias = true, Color = SKColors.White, Style = SKPaintStyle.Stroke, StrokeWidth = 1.2f })
                {
                    canvas.DrawRoundRect(new SKRect(cx - 8f, cy - 8f, cx + 8f, cy + 8f), 4f, 4f, border);
                }
                break;
        }
    }

    public void Dispose()
    {
        _osdSub?.Dispose();
    }
}
