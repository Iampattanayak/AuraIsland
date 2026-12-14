using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Native.Power;
using AuraIsland.Rendering;
using SkiaSharp;

namespace AuraIsland.Modules.Idle;

/// <summary>
/// Default fallback module showing crisp time and battery status in Idle/HoverPeek
/// and a clean Control Center Home card with quick actions when Expanded.
/// </summary>
public sealed class IdleClockBatteryModule : IIslandModule, ISkiaIslandModuleRenderer
{
    public event Action? OpenCommandBarRequested;
    public event Action? OpenSettingsRequested;
    public event Action? StartDemoRequested;

    private SKRect _cmdBtnLocal;
    private SKRect _demoBtnLocal;
    private SKRect _settingsBtnLocal;

    public string Id => "idle-clock";
    public string ModuleId => Id;
    public string DisplayName => "Home";
    public int Priority => 10;
    public bool HasActiveContent => true;
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken) =>
        Task.CompletedTask;

    public PillTarget? GetPreferredTarget(IslandState state) => state switch
    {
        IslandState.Idle => new PillTarget(204, 34, 17, 0.96),
        IslandState.HoverPeek => new PillTarget(246, 42, 21, 0.98),
        IslandState.Expanded => new PillTarget(500, 176, 28, 0.99),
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
        if (_cmdBtnLocal.Contains(x, y))
        {
            OpenCommandBarRequested?.Invoke();
            return new ModuleInteractionResult(Handled: true);
        }
        if (_demoBtnLocal.Contains(x, y))
        {
            StartDemoRequested?.Invoke();
            return new ModuleInteractionResult(Handled: true);
        }
        if (_settingsBtnLocal.Contains(x, y))
        {
            OpenSettingsRequested?.Invoke();
            return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public void RenderContent(IslandRenderContext context)
    {
        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette p = context.Palette;

        DateTime now = DateTime.Now;
        BatteryStatusInfo battery = SystemPowerHelper.GetBatteryStatus();

        if (context.State is IslandState.Idle or IslandState.HoverPeek)
        {
            float leftPad = 16f + context.LeftBadgeInset;
            float rightPad = 16f + context.RightBadgeInset;

            string timeStr = now.ToString("HH:mm");
            using SKPaint timePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13f, p.PrimaryText, SKFontStyleWeight.SemiBold);
            SkiaTextHelper.DrawTextCenteredY(canvas, timeStr, rect.Left + leftPad, rect.MidY, timePaint);

            float dotX = rect.Left + leftPad + timePaint.MeasureText(timeStr) + 8f;
            using var dotPaint = new SKPaint
            {
                IsAntialias = true,
                Color = new SKColor(p.Accent.Red, p.Accent.Green, p.Accent.Blue, 225)
            };
            canvas.DrawCircle(dotX, rect.MidY, 2.3f, dotPaint);

            if (battery.HasBattery)
            {
                string pctStr = $"{battery.BatteryPercent}%";
                SKColor pctColor = battery.BatteryPercent <= 20
                    ? new SKColor(251, 146, 60)
                    : p.SecondaryText;

                using SKPaint rightPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, pctColor, SKFontStyleWeight.Medium);
                float pctW = rightPaint.MeasureText(pctStr);
                float textX = rect.Right - rightPad - pctW;
                SkiaTextHelper.DrawTextCenteredY(canvas, pctStr, textX, rect.MidY, rightPaint);

                SKColor batFill = battery.BatteryPercent <= 20
                    ? new SKColor(251, 146, 60)
                    : (battery.IsCharging ? new SKColor(52, 211, 153) : p.PrimaryText);
                SkiaIconHelper.DrawBatteryGlyph(canvas, textX - 24f, rect.MidY, battery.BatteryPercent, battery.IsCharging, p.SecondaryText, batFill);
            }
            else
            {
                string dateText = now.ToString("ddd d");
                using SKPaint rightPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.5f, p.SecondaryText, SKFontStyleWeight.Medium);
                float rightWidth = rightPaint.MeasureText(dateText);
                SkiaTextHelper.DrawTextCenteredY(canvas, dateText, rect.Right - rightPad - rightWidth, rect.MidY, rightPaint);
            }
        }
        else if (context.State == IslandState.Expanded)
        {
            float top = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 12f;

            context.BeginStaggerLayer(0, 2);
            using SKPaint bigTimePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 33f, p.PrimaryText, SKFontStyleWeight.Bold);
            using SKPaint datePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12.5f, p.SecondaryText, SKFontStyleWeight.Medium);
            using SKPaint statusPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, p.SecondaryText, SKFontStyleWeight.Medium);

            canvas.DrawText(now.ToString("HH:mm"), rect.Left + 22f, top + 34f, bigTimePaint);
            canvas.DrawText(now.ToString("dddd, MMM d"), rect.Left + 22f, top + 55f, datePaint);

            float statusMidY = rect.Bottom - 24f;
            if (battery.HasBattery)
            {
                SKColor batFill = battery.BatteryPercent <= 20
                    ? new SKColor(251, 146, 60)
                    : (battery.IsCharging ? new SKColor(52, 211, 153) : p.Accent);
                SkiaIconHelper.DrawBatteryGlyph(canvas, rect.Left + 22f, statusMidY, battery.BatteryPercent, battery.IsCharging, p.SecondaryText, batFill);
                string batLabel = battery.IsCharging ? $"{battery.BatteryPercent}% · Charging" : $"{battery.BatteryPercent}% · On Battery";
                SkiaTextHelper.DrawTextCenteredY(canvas, batLabel, rect.Left + 46f, statusMidY, statusPaint);
            }
            else
            {
                SkiaTextHelper.DrawTextCenteredY(canvas, "Connected to Power", rect.Left + 22f, statusMidY, statusPaint);
            }
            context.EndStaggerLayer();

            context.BeginStaggerLayer(1, 2);
            float btnW = 216f;
            float btnH = 29f;
            float btnX = rect.Right - 20f - btnW;
            var cmdAbs = new SKRect(btnX, top + 2f, btnX + btnW, top + 2f + btnH);
            var demoAbs = new SKRect(btnX, top + 37f, btnX + btnW, top + 37f + btnH);
            var settingsAbs = new SKRect(btnX, top + 72f, btnX + btnW, top + 72f + btnH);

            DrawQuickAction(context, cmdAbs, "Spotlight", "Ctrl+Alt+Space", p.Accent, isPrimary: true, p);
            DrawQuickAction(context, demoAbs, "Preview Demo", "15s", p.CardBackground, isPrimary: false, p);
            DrawQuickAction(context, settingsAbs, "Preferences", null, p.CardBackground, isPrimary: false, p);

            _cmdBtnLocal = ToLocal(cmdAbs, rect);
            _demoBtnLocal = ToLocal(demoAbs, rect);
            _settingsBtnLocal = ToLocal(settingsAbs, rect);
            context.EndStaggerLayer();
        }
    }

    private static void DrawQuickAction(
        IslandRenderContext context,
        SKRect absRect,
        string label,
        string? rightHint,
        SKColor bg,
        bool isPrimary,
        ThemePalette p)
    {
        SKCanvas canvas = context.Canvas;
        bool pushed = context.PushButtonPress(absRect);
        using var bgPaint = new SKPaint { IsAntialias = true, Color = bg };
        canvas.DrawRoundRect(absRect, 9f, 9f, bgPaint);

        if (!isPrimary)
        {
            using var border = new SKPaint
            {
                IsAntialias = true,
                Color = p.Divider,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 0.8f
            };
            canvas.DrawRoundRect(absRect, 9f, 9f, border);
        }

        SKColor fg = isPrimary ? SKColors.White : p.PrimaryText;
        using SKPaint txt = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, fg, SKFontStyleWeight.SemiBold);
        SkiaTextHelper.DrawTextCenteredY(canvas, label, absRect.Left + 12f, absRect.MidY, txt);

        if (!string.IsNullOrEmpty(rightHint))
        {
            SKColor hintColor = isPrimary ? new SKColor(255, 255, 255, 200) : p.SecondaryText;
            using SKPaint hintPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 9.5f, hintColor, SKFontStyleWeight.Medium);
            float hw = hintPaint.MeasureText(rightHint);
            SkiaTextHelper.DrawTextCenteredY(canvas, rightHint, absRect.Right - 12f - hw, absRect.MidY, hintPaint);
        }
        else
        {
            SkiaIconHelper.DrawChevronRight(canvas, absRect.Right - 14f, absRect.MidY, 4.2f, p.SecondaryText, 1.4f);
        }

        context.PopButtonPress(pushed);
    }

    private static SKRect ToLocal(SKRect abs, SKRect origin) =>
        new(abs.Left - origin.Left, abs.Top - origin.Top, abs.Right - origin.Left, abs.Bottom - origin.Top);
}
