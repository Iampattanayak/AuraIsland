using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.RegularExpressions;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Services.Security;

namespace AuraIsland.Services.AI;

/// <summary>
/// Orchestrates BYOK cloud providers and Local Ollama with streaming responses and Drop-to-Ask support.
/// </summary>
public sealed partial class UniversalAiService : IDisposable
{
    public const long MaxDroppedMediaBytes = 15L * 1024 * 1024;
    public const int MaxDroppedTextBytes = 32 * 1024;

    private readonly IEventBus _eventBus;
    private readonly DpapiSecretStore _secretStore;
    private readonly HttpClient _http;
    private readonly Dictionary<AiProviderKind, IAiProvider> _providers;
    private readonly OllamaAiProvider _ollamaProvider;

    private CancellationTokenSource? _activeStreamCts;

    public UniversalAiService(IEventBus eventBus, DpapiSecretStore secretStore)
    {
        _eventBus = eventBus;
        _secretStore = secretStore;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(120) };

        _ollamaProvider = new OllamaAiProvider(_http);
        _providers = new Dictionary<AiProviderKind, IAiProvider>
        {
            [AiProviderKind.Ollama] = _ollamaProvider,
            [AiProviderKind.Gemini] = new GeminiAiProvider(_http),
            [AiProviderKind.OpenAI] = new OpenAiCompatibleAiProvider(_http, AiProviderKind.OpenAI, "https://api.openai.com/v1/chat/completions", "gpt-4o-mini"),
            [AiProviderKind.Groq] = new OpenAiCompatibleAiProvider(_http, AiProviderKind.Groq, "https://api.groq.com/openai/v1/chat/completions", "llama-3.3-70b-versatile"),
            [AiProviderKind.OpenRouter] = new OpenAiCompatibleAiProvider(_http, AiProviderKind.OpenRouter, "https://openrouter.ai/api/v1/chat/completions", "openai/gpt-4o-mini"),
            [AiProviderKind.Claude] = new ClaudeAiProvider(_http)
        };
    }

    public string LastPrompt { get; private set; } = string.Empty;
    public string LastResponse { get; private set; } = string.Empty;
    public bool IsStreaming { get; private set; }
    public string? LastError { get; private set; }

    public Task<IReadOnlyList<string>> DetectOllamaModelsAsync(string endpoint, CancellationToken ct = default) =>
        _ollamaProvider.DetectInstalledModelsAsync(endpoint, ct);

    public void CancelActiveRequest()
    {
        _activeStreamCts?.Cancel();
        _activeStreamCts?.Dispose();
        _activeStreamCts = null;
        IsStreaming = false;
    }

    public async Task AskAsync(
        string prompt,
        AuraSettings settings,
        byte[]? attachmentBytes = null,
        string? attachmentMimeType = null)
    {
        CancelActiveRequest();
        var cts = new CancellationTokenSource();
        _activeStreamCts = cts;
        CancellationToken ct = cts.Token;

        LastPrompt = prompt;
        LastResponse = string.Empty;
        LastError = null;
        IsStreaming = true;
        _eventBus.Publish(new AiStreamUpdatedEvent(prompt, string.Empty, true, null, DateTimeOffset.UtcNow));

        try
        {
            if (!_providers.TryGetValue(settings.SelectedAiProvider, out IAiProvider? provider))
            {
                throw new InvalidOperationException($"Unsupported AI provider: {settings.SelectedAiProvider}");
            }

            string apiKey = settings.SelectedAiProvider == AiProviderKind.Ollama
                ? string.Empty
                : _secretStore.GetApiKey(settings.SelectedAiProvider);

            var request = new AiChatRequest(
                prompt,
                settings.AiModelName,
                apiKey,
                settings.OllamaEndpoint,
                "You are Aura Island AI — concise, crisp, and helpful inside a compact desktop pill.",
                attachmentBytes,
                attachmentMimeType);

            var sb = new StringBuilder();
            await foreach (string token in provider.StreamChatAsync(request, ct))
            {
                if (!ReferenceEquals(_activeStreamCts, cts))
                {
                    return;
                }

                sb.Append(token);
                LastResponse = sb.ToString();
                _eventBus.Publish(new AiStreamUpdatedEvent(prompt, LastResponse, true, null, DateTimeOffset.UtcNow));
            }

            if (ReferenceEquals(_activeStreamCts, cts))
            {
                IsStreaming = false;
                _eventBus.Publish(new AiStreamUpdatedEvent(prompt, LastResponse, false, null, DateTimeOffset.UtcNow));
            }
        }
        catch (OperationCanceledException)
        {
            if (ReferenceEquals(_activeStreamCts, cts))
            {
                IsStreaming = false;
            }
        }
        catch (Exception ex)
        {
            if (ReferenceEquals(_activeStreamCts, cts))
            {
                IsStreaming = false;
                LastError = ex.Message;
                _eventBus.Publish(new AiStreamUpdatedEvent(prompt, LastResponse, false, ex.Message, DateTimeOffset.UtcNow));
            }
        }
    }

    public async Task AskWithDroppedFileAsync(string filePath, string taskVerb, AuraSettings settings)
    {
        if (!File.Exists(filePath))
        {
            return;
        }

        var fileInfo = new FileInfo(filePath);
        string ext = fileInfo.Extension.ToLowerInvariant();
        string fileName = fileInfo.Name;

        if (ext is ".png" or ".jpg" or ".jpeg" or ".webp" or ".pdf")
        {
            if (fileInfo.Length > MaxDroppedMediaBytes)
            {
                LastError = $"File '{fileName}' exceeds the 15 MB Drop-to-Ask limit.";
                _eventBus.Publish(new AiStreamUpdatedEvent(taskVerb, string.Empty, false, LastError, DateTimeOffset.UtcNow));
                return;
            }

            if (ext == ".pdf")
            {
                byte[] pdfBytes = await File.ReadAllBytesAsync(filePath);
                if (settings.SelectedAiProvider == AiProviderKind.Gemini)
                {
                    await AskAsync($"{taskVerb} this PDF document ({fileName}) concisely.", settings, pdfBytes, "application/pdf");
                    return;
                }

                string extracted = ExtractReadablePdfText(pdfBytes);
                string snippet = string.IsNullOrWhiteSpace(extracted)
                    ? $"[PDF file: {fileName}, {pdfBytes.Length} bytes]"
                    : extracted;
                if (snippet.Length > 8000) snippet = snippet[..8000];
                await AskAsync($"{taskVerb} the following PDF content ({fileName}):\n\n{snippet}", settings);
                return;
            }

            byte[] bytes = await File.ReadAllBytesAsync(filePath);
            string mime = ext == ".png" ? "image/png" : (ext == ".webp" ? "image/webp" : "image/jpeg");
            await AskAsync($"{taskVerb} this image ({fileName}) concisely.", settings, bytes, mime);
            return;
        }

        // Read bounded header snippet safely so large logs or binaries never cause OOM
        byte[] sample = new byte[(int)Math.Min(MaxDroppedTextBytes, Math.Max(0, fileInfo.Length))];
        await using (FileStream fs = File.OpenRead(filePath))
        {
            int readTotal = 0;
            while (readTotal < sample.Length)
            {
                int n = await fs.ReadAsync(sample.AsMemory(readTotal, sample.Length - readTotal));
                if (n <= 0) break;
                readTotal += n;
            }

            if (readTotal < sample.Length)
            {
                sample = sample[..readTotal];
            }
        }

        int probeLen = Math.Min(sample.Length, 512);
        for (int i = 0; i < probeLen; i++)
        {
            if (sample[i] == 0)
            {
                LastError = $"Unsupported binary file '{fileName}'. Drop text, code, PDF, or an image.";
                _eventBus.Publish(new AiStreamUpdatedEvent(taskVerb, string.Empty, false, LastError, DateTimeOffset.UtcNow));
                return;
            }
        }

        string text = Encoding.UTF8.GetString(sample);
        if (text.Length > 8000)
        {
            text = text[..8000];
        }
        await AskAsync($"{taskVerb} the following file ({fileName}):\n\n{text}", settings);
    }

    private static string ExtractReadablePdfText(byte[] bytes)
    {
        string latin = Encoding.Latin1.GetString(bytes);
        var sb = new StringBuilder();
        foreach (Match m in PdfLiteralRegex().Matches(latin))
        {
            string s = m.Groups[1].Value.Replace(@"\(", "(").Replace(@"\)", ")");
            if (s.Length >= 3 && s.Any(char.IsLetterOrDigit))
            {
                sb.Append(s).Append(' ');
            }
            if (sb.Length > 8000)
            {
                break;
            }
        }
        return sb.ToString().Trim();
    }

    public void Dispose()
    {
        CancelActiveRequest();
        _http.Dispose();
    }

    [GeneratedRegex(@"\(([^()]{2,200})\)")]
    private static partial Regex PdfLiteralRegex();
}
