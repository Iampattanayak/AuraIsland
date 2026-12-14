using AuraIsland.Core.Models;

namespace AuraIsland.Services.AI;

public sealed record AiChatRequest(
    string Prompt,
    string ModelName,
    string? ApiKey = null,
    string? EndpointOverride = null,
    string? SystemPrompt = null,
    byte[]? AttachmentBytes = null,
    string? AttachmentMimeType = null);

public interface IAiProvider
{
    AiProviderKind Kind { get; }
    IAsyncEnumerable<string> StreamChatAsync(AiChatRequest request, CancellationToken cancellationToken);
}
