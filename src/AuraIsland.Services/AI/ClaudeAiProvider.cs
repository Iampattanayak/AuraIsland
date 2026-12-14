using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.AI;

/// <summary>
/// Streaming Anthropic Claude Messages SSE provider.
/// </summary>
public sealed class ClaudeAiProvider : IAiProvider
{
    private readonly HttpClient _http;

    public ClaudeAiProvider(HttpClient http)
    {
        _http = http;
    }

    public AiProviderKind Kind => AiProviderKind.Claude;

    public async IAsyncEnumerable<string> StreamChatAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException("Claude API key is not configured in Settings.");
        }

        string model = string.IsNullOrWhiteSpace(request.ModelName) ? "claude-sonnet-4-5" : request.ModelName;
        var contentBlocks = new List<object>();

        if (request.AttachmentBytes is { Length: > 0 } &&
            request.AttachmentMimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
        {
            contentBlocks.Add(new
            {
                type = "image",
                source = new
                {
                    type = "base64",
                    media_type = request.AttachmentMimeType,
                    data = Convert.ToBase64String(request.AttachmentBytes)
                }
            });
        }
        contentBlocks.Add(new { type = "text", text = request.Prompt });

        var body = new Dictionary<string, object>
        {
            ["model"] = model,
            ["max_tokens"] = 1024,
            ["stream"] = true,
            ["messages"] = new[] { new { role = "user", content = contentBlocks } }
        };
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            body["system"] = request.SystemPrompt;
        }

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, "https://api.anthropic.com/v1/messages")
        {
            Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json")
        };
        httpReq.Headers.Add("x-api-key", request.ApiKey);
        httpReq.Headers.Add("anthropic-version", "2023-06-01");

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
            string? delta = null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("type", out JsonElement typeEl) &&
                    string.Equals(typeEl.GetString(), "content_block_delta", StringComparison.Ordinal) &&
                    doc.RootElement.TryGetProperty("delta", out JsonElement deltaEl) &&
                    deltaEl.TryGetProperty("text", out JsonElement textEl) &&
                    textEl.ValueKind == JsonValueKind.String)
                {
                    delta = textEl.GetString();
                }
            }
            catch
            {
            }

            if (!string.IsNullOrEmpty(delta))
            {
                yield return delta;
            }
        }
    }
}
