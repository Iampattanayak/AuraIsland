using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.AI;

/// <summary>
/// Streaming SSE client supporting OpenAI, Groq, and OpenRouter chat completions endpoints.
/// </summary>
public sealed class OpenAiCompatibleAiProvider : IAiProvider
{
    private readonly HttpClient _http;
    private readonly string _endpointUrl;
    private readonly string _defaultModel;

    public OpenAiCompatibleAiProvider(HttpClient http, AiProviderKind kind, string endpointUrl, string defaultModel)
    {
        _http = http;
        Kind = kind;
        _endpointUrl = endpointUrl;
        _defaultModel = defaultModel;
    }

    public AiProviderKind Kind { get; }

    public async IAsyncEnumerable<string> StreamChatAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.ApiKey))
        {
            throw new InvalidOperationException($"{Kind} API key is not configured in Settings.");
        }

        string model = string.IsNullOrWhiteSpace(request.ModelName) ? _defaultModel : request.ModelName;
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new { role = "system", content = request.SystemPrompt });
        }

        if (request.AttachmentBytes is { Length: > 0 } &&
            request.AttachmentMimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
        {
            string dataUri = $"data:{request.AttachmentMimeType};base64,{Convert.ToBase64String(request.AttachmentBytes)}";
            messages.Add(new
            {
                role = "user",
                content = new object[]
                {
                    new { type = "text", text = request.Prompt },
                    new { type = "image_url", image_url = new { url = dataUri } }
                }
            });
        }
        else
        {
            messages.Add(new { role = "user", content = request.Prompt });
        }

        string payloadJson = JsonSerializer.Serialize(new
        {
            model,
            messages,
            stream = true
        });

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, _endpointUrl)
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
        };
        httpReq.Headers.Authorization = new AuthenticationHeaderValue("Bearer", request.ApiKey);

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
            if (data == "[DONE]")
            {
                break;
            }

            string? delta = null;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(data);
                if (doc.RootElement.TryGetProperty("choices", out JsonElement choices) &&
                    choices.ValueKind == JsonValueKind.Array &&
                    choices.GetArrayLength() > 0)
                {
                    JsonElement first = choices[0];
                    if (first.TryGetProperty("delta", out JsonElement deltaEl) &&
                        deltaEl.TryGetProperty("content", out JsonElement contentEl) &&
                        contentEl.ValueKind == JsonValueKind.String)
                    {
                        delta = contentEl.GetString();
                    }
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
