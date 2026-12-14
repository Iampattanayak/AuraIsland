using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Rendering;
using AuraIsland.Services.AgentHub;
using SkiaSharp;

namespace AuraIsland.Modules.AgentHub;

/// <summary>
/// Live Coding Agent Telemetry Hub module (Claude Code, Codex, GitHub Actions)
/// rendering traffic-light status and interactive Allow/Deny permission controls.
/// </summary>
public sealed class AgentHubModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly AgentTelemetryServer _server;
    private readonly IslandStateMachine _stateMachine;
    private readonly Func<AuraSettings> _getSettings;

    private IDisposable? _sub;
    private AgentTelemetryState _state = AgentTelemetryState.Empty;
    private SKRect _allowBtnLocalRect;
    private SKRect _denyBtnLocalRect;

    public AgentHubModule(
        IEventBus eventBus,
        AgentTelemetryServer server,
        IslandStateMachine stateMachine,
        Func<AuraSettings> getSettings)
    {
        _eventBus = eventBus;
        _server = server;
        _stateMachine = stateMachine;
        _getSettings = getSettings;
    }

    public string Id => "agent-hub";
    public string ModuleId => Id;
    public string DisplayName => "Agents";
    public int Priority => 105;
    public bool HasActiveContent => _state.Status != AgentTelemetryStatus.Idle;
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _sub = _eventBus.Subscribe<AgentTelemetryUpdatedEvent>(OnAgentEvent);
        return Task.CompletedTask;
    }

    private void OnAgentEvent(AgentTelemetryUpdatedEvent evt)
    {
        _state = evt.State;
        if (!IsEnabled || !_getSettings().EnableAgentHub)
        {
            return;
        }

        switch (evt.State.Status)
        {
            case AgentTelemetryStatus.PermissionRequired:
                _stateMachine.TriggerLiveActivity(Id, TimeSpan.FromSeconds(120), evt.Timestamp);
                break;
            case AgentTelemetryStatus.Done:
            case AgentTelemetryStatus.Error:
                _stateMachine.TriggerLiveActivity(Id, TimeSpan.FromSeconds(3.5), evt.Timestamp);
                break;
        }
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state switch
    {
        IslandState.Idle => new PillTarget(236, 36, 18, 0.97),
        IslandState.HoverPeek => new PillTarget(286, 44, 22, 0.99),
        IslandState.LiveActivity => _state.Status == AgentTelemetryStatus.PermissionRequired
            ? new PillTarget(420, 84, 24, 0.99)
            : new PillTarget(360, 62, 22, 0.99),
        IslandState.Expanded => new PillTarget(500, 184, 28, 0.99),
        _ => null
    };

    public void OnStateChanged(IslandState previousState, IslandState newState)
    {
    }

    public ModuleInteractionResult OnPointerDown(double localX, double localY, double pillWidth, double pillHeight, IslandState state)
    {
        float x = (float)localX;
        float y = (float)localY;

        if (_state.Status == AgentTelemetryStatus.PermissionRequired && _state.RequestId is { } reqId)
        {
            if (_allowBtnLocalRect.Contains(x, y))
            {
                _server.SubmitPermissionDecision(reqId, allow: true);
                return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
            }

            if (_denyBtnLocalRect.Contains(x, y))
            {
                _server.SubmitPermissionDecision(reqId, allow: false);
                return new ModuleInteractionResult(Handled: true, RequestCollapse: true);
            }
        }

        return new ModuleInteractionResult(Handled: true, RequestExpand: state != IslandState.Expanded);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public void RenderContent(IslandRenderContext context)
    {
        SKCanvas canvas = context.Canvas;
        SKRect rect = context.PillRect;
        ThemePalette palette = context.Palette;
        _allowBtnLocalRect = SKRect.Empty;
        _denyBtnLocalRect = SKRect.Empty;

        SKColor statusColor = _state.Status switch
        {
            AgentTelemetryStatus.Working => new SKColor(48, 209, 88),
            AgentTelemetryStatus.PermissionRequired => new SKColor(255, 159, 10),
            AgentTelemetryStatus.Done => new SKColor(16, 185, 129),
            AgentTelemetryStatus.Error => new SKColor(239, 68, 68),
            _ => new SKColor(100, 116, 139)
        };

        using SKPaint titlePaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 12.5f, palette.PrimaryText, SKFontStyleWeight.SemiBold);
        using SKPaint subPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, palette.SecondaryText);

        if (context.State is IslandState.Idle or IslandState.HoverPeek)
        {
            string label = $"{_state.AgentName}: {(_state.ActionOrTool is { Length: > 0 } ? _state.ActionOrTool : _state.Status.ToString())}";
            float leftX = rect.Left + Math.Max(22f, context.LeftBadgeInset + 6f);
            float maxW = Math.Max(40f, rect.Right - 16f - context.RightBadgeInset - leftX);
            SkiaTextHelper.DrawTextCenteredY(canvas, SkiaTextHelper.TruncateText(label, titlePaint, maxW), leftX, rect.MidY, titlePaint);
            return;
        }

        // LiveActivity or Expanded
        float topY = context.State == IslandState.Expanded
            ? rect.Top + IslandRenderContext.ExpandedHeaderHeight + 10f
            : rect.Top + 14f;

        if (context.State == IslandState.Expanded)
        {
            var cardRect = new SKRect(rect.Left + 18f, topY - 4f, rect.Right - 18f, rect.Bottom - 16f);
            using var cardBg = new SKPaint { IsAntialias = true, Color = palette.CardBackground };
            canvas.DrawRoundRect(cardRect, 14f, 14f, cardBg);
            topY += 8f;
        }

        using var dotPaint = new SKPaint { IsAntialias = true, Color = statusColor };
        float dotX = context.State == IslandState.Expanded ? rect.Left + 34f : rect.Left + 24f;
        canvas.DrawCircle(dotX, topY + 11f, 6f, dotPaint);

        string header = _state.Status switch
        {
            AgentTelemetryStatus.PermissionRequired => $"{_state.AgentName} • Permission Required",
            AgentTelemetryStatus.Done => $"{_state.AgentName} • Done",
            AgentTelemetryStatus.Error => $"{_state.AgentName} • Error",
            _ => $"{_state.AgentName} • Working"
        };

        float textLeft = dotX + 16f;
        float textW = Math.Max(60f, rect.Right - 28f - textLeft);
        canvas.DrawText(SkiaTextHelper.TruncateText(header, titlePaint, textW), textLeft, topY + 12f, titlePaint);

        string detail = string.IsNullOrWhiteSpace(_state.ActionOrTool)
            ? _state.Message
            : $"{_state.ActionOrTool} — {_state.Message}";
        canvas.DrawText(SkiaTextHelper.TruncateText(detail, subPaint, textW), textLeft, topY + 29f, subPaint);

        if (_state.Status == AgentTelemetryStatus.PermissionRequired)
        {
            float btnY = context.State == IslandState.Expanded ? rect.Bottom - 44f : rect.Bottom - 32f;
            var allowAbs = new SKRect(textLeft, btnY, textLeft + 84f, btnY + 22f);
            var denyAbs = new SKRect(allowAbs.Right + 8f, btnY, allowAbs.Right + 92f, btnY + 22f);

            bool pAllow = context.PushButtonPress(allowAbs);
            DrawButton(canvas, allowAbs, "Allow", new SKColor(16, 185, 129));
            context.PopButtonPress(pAllow);

            bool pDeny = context.PushButtonPress(denyAbs);
            DrawButton(canvas, denyAbs, "Deny", new SKColor(239, 68, 68));
            context.PopButtonPress(pDeny);

            _allowBtnLocalRect = ToLocal(allowAbs, rect);
            _denyBtnLocalRect = ToLocal(denyAbs, rect);
        }
    }

    private static void DrawButton(SKCanvas canvas, SKRect rect, string label, SKColor color)
    {
        using var bg = new SKPaint { IsAntialias = true, Color = color };
        canvas.DrawRoundRect(rect, 8f, 8f, bg);
        using SKPaint txt = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10.5f, SKColors.White, SKFontStyleWeight.Bold);
        SkiaTextHelper.DrawTextCentered(canvas, label, rect, txt);
    }

    private static SKRect ToLocal(SKRect abs, SKRect origin) =>
        new(abs.Left - origin.Left, abs.Top - origin.Top, abs.Right - origin.Left, abs.Bottom - origin.Top);

    public void Dispose() => _sub?.Dispose();
}
