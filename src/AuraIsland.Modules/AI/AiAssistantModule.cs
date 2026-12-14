using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Rendering;
using AuraIsland.Services.AI;
using SkiaSharp;

namespace AuraIsland.Modules.AI;

/// <summary>
/// Universal AI Assistant module supporting streaming responses inside the expanded island
/// and Drop-to-Ask (screenshot, text, or PDF dropped directly onto the AI tab).
/// </summary>
public sealed class AiAssistantModule : IIslandModule, ISkiaIslandModuleRenderer, IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly UniversalAiService _aiService;
    private readonly Func<AuraSettings> _getSettings;

    private IDisposable? _streamSub;
    private string _prompt = string.Empty;
    private string _response = string.Empty;
    private string? _error;
    private bool _isStreaming;
    private int _scrollLineOffset;
    private string? _droppedFilePath;

    private SKRect _summarizeBtnRect;
    private SKRect _explainBtnRect;
    private SKRect _translateBtnRect;
    private SKRect _clearBtnRect;

    public AiAssistantModule(
        IEventBus eventBus,
        UniversalAiService aiService,
        Func<AuraSettings> getSettings)
    {
        _eventBus = eventBus;
        _aiService = aiService;
        _getSettings = getSettings;
    }

    public string Id => "ai";
    public string ModuleId => Id;
    public string DisplayName => "AI";
    public int Priority => 60;
    public bool HasActiveContent => true;
    public bool IsEnabled { get; set; } = true;

    public Task InitializeAsync(IServiceProvider services, CancellationToken cancellationToken)
    {
        _streamSub = _eventBus.Subscribe<AiStreamUpdatedEvent>(evt =>
        {
            _prompt = evt.Prompt;
            _response = evt.ResponseText;
            _isStreaming = evt.IsStreaming;
            _error = evt.Error;
        });
        return Task.CompletedTask;
    }

    public void HandleDroppedFile(string filePath)
    {
        _droppedFilePath = filePath;
        _scrollLineOffset = 0;
        _ = _aiService.AskWithDroppedFileAsync(filePath, "Summarize", _getSettings());
    }

    public void AskPrompt(string prompt)
    {
        _droppedFilePath = null;
        _scrollLineOffset = 0;
        _ = _aiService.AskAsync(prompt, _getSettings());
    }

    public PillTarget? GetPreferredTarget(IslandState state) => state == IslandState.Expanded
        ? new PillTarget(500, 246, 28, 0.99)
        : null;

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

        if (_summarizeBtnRect.Contains(x, y))
        {
            TriggerVerb("Summarize");
            return new ModuleInteractionResult(Handled: true);
        }

        if (_explainBtnRect.Contains(x, y))
        {
            TriggerVerb("Explain");
            return new ModuleInteractionResult(Handled: true);
        }

        if (_translateBtnRect.Contains(x, y))
        {
            TriggerVerb("Translate to English");
            return new ModuleInteractionResult(Handled: true);
        }

        if (_clearBtnRect.Contains(x, y))
        {
            _aiService.CancelActiveRequest();
            _prompt = string.Empty;
            _response = string.Empty;
            _error = null;
            _droppedFilePath = null;
            _scrollLineOffset = 0;
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: true, RequestRedraw: false);
    }

    public ModuleInteractionResult OnPointerMove(double localX, double localY, double pillWidth, double pillHeight, IslandState state) =>
        new(Handled: false, RequestRedraw: false);

    public ModuleInteractionResult OnMouseWheel(double localX, double localY, int delta, double pillWidth, double pillHeight, IslandState state)
    {
        if (state == IslandState.Expanded)
        {
            _scrollLineOffset = Math.Max(0, _scrollLineOffset + (delta < 0 ? 1 : -1));
            return new ModuleInteractionResult(Handled: true);
        }

        return new ModuleInteractionResult(Handled: false, RequestRedraw: false);
    }

    private void TriggerVerb(string verb)
    {
        if (!string.IsNullOrEmpty(_droppedFilePath))
        {
            _ = _aiService.AskWithDroppedFileAsync(_droppedFilePath, verb, _getSettings());
            return;
        }

        if (!string.IsNullOrWhiteSpace(_prompt))
        {
            _ = _aiService.AskAsync($"{verb}: {_prompt}", _getSettings());
            return;
        }

        try
        {
            if (System.Windows.Clipboard.ContainsText())
            {
                string clipText = System.Windows.Clipboard.GetText();
                if (!string.IsNullOrWhiteSpace(clipText))
                {
                    if (clipText.Length > 6000) clipText = clipText[..6000];
                    _ = _aiService.AskAsync($"{verb} the following text concisely:\n\n{clipText}", _getSettings());
                }
            }
        }
        catch
        {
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
        ThemePalette palette = context.Palette;
        AuraSettings settings = _getSettings();

        using SKPaint headerPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Display", 13f, palette.PrimaryText, SKFontStyleWeight.Bold);
        using SKPaint bodyPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11.2f, palette.PrimaryText);
        using SKPaint metaPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 9.8f, palette.SecondaryText);

        float contentTop = rect.Top + IslandRenderContext.ExpandedHeaderHeight + 6f;

        context.BeginStaggerLayer(0, 3);
        string title = $"AI • {settings.SelectedAiProvider} ({settings.AiModelName})";
        canvas.DrawText(SkiaTextHelper.TruncateText(title, headerPaint, 230f), rect.Left + 18f, contentTop + 14f, headerPaint);

        float chipY = contentTop + 23f;
        _summarizeBtnRect = DrawChip(context, rect, rect.Left + 18f, chipY, "Summarize", palette.Accent);
        _explainBtnRect = DrawChip(context, rect, rect.Left + 18f + _summarizeBtnRect.Width + 6f, chipY, "Explain", new SKColor(56, 189, 248));
        _translateBtnRect = DrawChip(context, rect, rect.Left + 18f + _summarizeBtnRect.Width + _explainBtnRect.Width + 12f, chipY, "Translate", new SKColor(16, 185, 129));
        _clearBtnRect = DrawChip(context, rect, rect.Right - 66f, chipY, "Clear", new SKColor(100, 116, 139));
        context.EndStaggerLayer();

        context.BeginStaggerLayer(1, 3);
        var bodyCard = new SKRect(rect.Left + 16f, chipY + 28f, rect.Right - 16f, rect.Bottom - 14f);
        using var cardBg = new SKPaint
        {
            IsAntialias = true,
            Color = palette.CardBackground
        };
        canvas.DrawRoundRect(bodyCard, 12f, 12f, cardBg);

        if (!string.IsNullOrWhiteSpace(_error))
        {
            using SKPaint errPaint = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 11f, new SKColor(248, 113, 113));
            DrawWrappedLines(canvas, bodyCard, $"Error: {_error}", errPaint, 0);
            context.EndStaggerLayer();
            return;
        }

        if (string.IsNullOrWhiteSpace(_response) && !_isStreaming)
        {
            SkiaTextHelper.DrawTextCenteredY(canvas, "Drop an image, PDF, or text file here, or press Ctrl+Alt+Space and start with ?", bodyCard.Left + 12f, bodyCard.MidY - 8f, metaPaint);
            SkiaTextHelper.DrawTextCenteredY(canvas, "Quick actions above run directly against your latest copied text.", bodyCard.Left + 12f, bodyCard.MidY + 10f, metaPaint);
            context.EndStaggerLayer();
            return;
        }

        string display = _isStreaming && string.IsNullOrWhiteSpace(_response)
            ? "Thinking..."
            : _response + (_isStreaming ? " ▌" : string.Empty);

        DrawWrappedLines(canvas, bodyCard, display, bodyPaint, _scrollLineOffset);
        context.EndStaggerLayer();
    }

    private static void DrawWrappedLines(SKCanvas canvas, SKRect bounds, string text, SKPaint paint, int scrollOffset)
    {
        float maxW = bounds.Width - 20f;
        List<string> lines = WrapText(text, paint, maxW);
        float lineH = 15.5f;
        int visible = Math.Max(1, (int)((bounds.Height - 16f) / lineH));
        int start = Math.Clamp(scrollOffset, 0, Math.Max(0, lines.Count - visible));

        canvas.Save();
        canvas.ClipRect(bounds);
        for (int i = 0; i < visible && start + i < lines.Count; i++)
        {
            canvas.DrawText(lines[start + i], bounds.Left + 10f, bounds.Top + 18f + (i * lineH), paint);
        }
        canvas.Restore();
    }

    private static List<string> WrapText(string text, SKPaint paint, float maxWidth)
    {
        var result = new List<string>();
        foreach (string para in text.Replace("\r\n", "\n").Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(para))
            {
                result.Add(string.Empty);
                continue;
            }

            string current = string.Empty;
            foreach (string word in para.Split(' '))
            {
                string candidate = string.IsNullOrEmpty(current) ? word : $"{current} {word}";
                if (paint.MeasureText(candidate) <= maxWidth)
                {
                    current = candidate;
                }
                else
                {
                    if (!string.IsNullOrEmpty(current)) result.Add(current);
                    current = word;
                }
            }
            if (!string.IsNullOrEmpty(current)) result.Add(current);
        }
        return result;
    }

    private static SKRect DrawChip(IslandRenderContext context, SKRect pillRect, float absX, float absY, string label, SKColor bgColor)
    {
        SKCanvas canvas = context.Canvas;
        using SKPaint font = SkiaTextHelper.CreateTextPaint("Segoe UI Variable Text", 10f, SKColors.White, SKFontStyleWeight.SemiBold);
        float w = font.MeasureText(label) + 16f;
        var chipAbs = new SKRect(absX, absY, absX + w, absY + 21f);
        bool pushed = context.PushButtonPress(chipAbs);
        using var bg = new SKPaint { IsAntialias = true, Color = new SKColor(bgColor.Red, bgColor.Green, bgColor.Blue, 215) };
        canvas.DrawRoundRect(chipAbs, 10.5f, 10.5f, bg);
        SkiaTextHelper.DrawTextCentered(canvas, label, chipAbs, font);
        context.PopButtonPress(pushed);
        return new SKRect(chipAbs.Left - pillRect.Left, chipAbs.Top - pillRect.Top, chipAbs.Right - pillRect.Left, chipAbs.Bottom - pillRect.Top);
    }

    public void Dispose() => _streamSub?.Dispose();
}
