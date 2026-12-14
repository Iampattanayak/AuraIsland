using System.IO;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using AuraIsland.Core.Models;

namespace AuraIsland.Services.AI;

/// <summary>
/// Local Ollama provider (http://localhost:11434/api/chat) with NDJSON streaming and installed model auto-detection.
/// </summary>
public sealed class OllamaAiProvider : IAiProvider
{
    private readonly HttpClient _http;

    public OllamaAiProvider(HttpClient http)
    {
        _http = http;
    }

    public AiProviderKind Kind => AiProviderKind.Ollama;

    public async Task<IReadOnlyList<string>> DetectInstalledModelsAsync(string endpoint = "http://localhost:11434", CancellationToken ct = default)
    {
        try
        {
            string baseUrl = string.IsNullOrWhiteSpace(endpoint) ? "http://localhost:11434" : endpoint.TrimEnd('/');
            using HttpResponseMessage resp = await _http.GetAsync($"{baseUrl}/api/tags", ct);
            if (!resp.IsSuccessStatusCode)
            {
                return [];
            }

            await using Stream stream = await resp.Content.ReadAsStreamAsync(ct);
            using JsonDocument doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
            if (!doc.RootElement.TryGetProperty("models", out JsonElement modelsEl) || modelsEl.ValueKind != JsonValueKind.Array)
            {
                return [];
            }

            var list = new List<string>();
            foreach (JsonElement item in modelsEl.EnumerateArray())
            {
                if (item.TryGetProperty("name", out JsonElement nameEl) && nameEl.ValueKind == JsonValueKind.String)
                {
                    string? name = nameEl.GetString();
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        list.Add(name);
                    }
                }
            }
            return list;
        }
        catch
        {
            return [];
        }
    }

    public async IAsyncEnumerable<string> StreamChatAsync(
        AiChatRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string baseUrl = string.IsNullOrWhiteSpace(request.EndpointOverride)
            ? "http://localhost:11434"
            : request.EndpointOverride.TrimEnd('/');
        string model = string.IsNullOrWhiteSpace(request.ModelName) ? "llama3.2" : request.ModelName;

        var messageObj = new Dictionary<string, object>
        {
            ["role"] = "user",
            ["content"] = request.Prompt
        };
        if (request.AttachmentBytes is { Length: > 0 } &&
            request.AttachmentMimeType?.StartsWith("image/", StringComparison.OrdinalIgnoreCase) == true)
        {
            messageObj["images"] = new[] { Convert.ToBase64String(request.AttachmentBytes) };
        }

        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
        {
            messages.Add(new { role = "system", content = request.SystemPrompt });
        }
        messages.Add(messageObj);

        string payloadJson = JsonSerializer.Serialize(new
        {
            model,
            messages,
            stream = true
        });

        using var httpReq = new HttpRequestMessage(HttpMethod.Post, $"{baseUrl}/api/chat")
        {
            Content = new StringContent(payloadJson, Encoding.UTF8, "application/json")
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
            if (string.IsNullOrWhiteSpace(line))
            {
                continue;
            }

            string? token = null;
            bool done = false;
            try
            {
                using JsonDocument doc = JsonDocument.Parse(line);
                if (doc.RootElement.TryGetProperty("message", out JsonElement msgEl) &&
                    msgEl.TryGetProperty("content", out JsonElement contentEl) &&
                    contentEl.ValueKind == JsonValueKind.String)
                {
                    token = contentEl.GetString();
                }

                if (doc.RootElement.TryGetProperty("done", out JsonElement doneEl) &&
                    doneEl.ValueKind == JsonValueKind.True)
                {
                    done = true;
                }
            }
            catch
            {
            }

            if (!string.IsNullOrEmpty(token))
            {
                yield return token;
            }
            if (done)
            {
                break;
            }
        }
    }
}
