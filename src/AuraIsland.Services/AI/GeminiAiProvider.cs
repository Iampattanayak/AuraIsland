using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.AI;

/// <summary>
/// Streaming Google Gemini SSE provider supporting text and multimodal inlineData attachments.
/// </summary>
public sealed class GeminiAiProvider : IAiProvider
{
    private readonly HttpClient _http;

    public GeminiAiProvider(HttpClient http)
    {
        _http = http;
    }

    public AiProviderKind Kind => AiProviderKind.Gemini;

    public async IAsyncEnumerable<string> StreamChatAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException("Gemini API key is not configured in Settings.");
        }

        string model = string.IsNullOrWhiteSpace(request.ModelName) ? "gemini-2.5-flash" : request.ModelName;
        string url = $"https://generativelanguage.googleapis.com/v1beta/models/{Uri.EscapeDataString(model)}:streamGenerateContent?alt=sse&key={Uri.EscapeDataString(request.ApiKey)}";

        var parts = new List<object> { new { text = request.Prompt } };
        if (request.AttachmentBytes is { Length: > 0 } && !string.IsNullOrWhiteSpace(request.AttachmentMimeType))
        {
            parts.Add(new
            {
                inlineData = new
                {
                    mimeType = request.AttachmentMimeType,
                    data = Convert.ToBase64String(request.AttachmentBytes)
                }
            });
        }

        var body = new Dictionary<string, object>
        {
            ["contents"] = new[] { new { role = "user", parts } }
        };
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            body["systemInstruction"] = new { parts = new[] { new { text = request.SystemPrompt } } };
        }

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };

        using HttpResponseMessage resp = await _http.SendAsync(httpReq, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        resp.EnsureSuccessStatusCode();

        await using Stream stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var reader = new StreamReader(stream);

        while (!cancellationToken.IsCancellationRequested)
        {
            string? line = await reader.ReadLineAsync(cancellationToken);
            if (line is null)
            {
                break;
            }
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            string data = line[5..].Trim();
            if (string.IsNullOrEmpty(data) || data == "[DONE]")
            {
                continue;
            }

            string? chunk = null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("candidates", out JsonElement candidates) &&
                    candidates.GetArrayLength() > 0 &&
                    candidates[0].TryGetProperty("content", out JsonElement content) &&
                    content.TryGetProperty("parts", out JsonElement outParts))
                {
                    var sb = new StringBuilder();
                    foreach (JsonElement p in outParts.EnumerateArray())
                    {
                        if (p.TryGetProperty("text", out JsonElement txt) && txt.ValueKind == JsonValueKind.String)
                        {
                            sb.Append(txt.GetString());
                        }
                    }
                    chunk = sb.ToString();
                }
            }
            catch
            {
            }

            if (!string.IsNullOrEmpty(chunk))
            {
                yield return chunk;
            }
        }
    }
}
