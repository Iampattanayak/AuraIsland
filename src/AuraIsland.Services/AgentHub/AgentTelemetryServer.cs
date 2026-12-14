using System.Collections.Concurrent;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Services.Security;

namespace AuraIsland.Services.AgentHub;

/// <summary>
/// Loopback-only HTTP server (127.0.0.1:47890) requiring the shared X-Aura-Token secret header
/// generated on first run, receiving live coding agent lifecycle events from Claude Code, Codex, and GitHub Actions.
/// </summary>
public sealed class AgentTelemetryServer : IDisposable
{
    public const string LoopbackPrefix = "http://127.0.0.1:47890/";
    public const string TokenHeaderName = "X-Aura-Token";
    public const int MaxEventPayloadBytes = 64 * 1024;

    private readonly IEventBus _eventBus;
    private readonly string _sharedToken;
    private readonly ConcurrentDictionary<string, TaskCompletionSource<bool>> _pendingDecisions = new();

    private HttpListener? _listener;
    private CancellationTokenSource? _cts;
    private AgentTelemetryState _currentState = AgentTelemetryState.Empty;

    public AgentTelemetryServer(IEventBus eventBus, DpapiSecretStore secretStore)
        : this(eventBus, secretStore.GetOrCreateAgentIpcToken())
    {
    }

    public AgentTelemetryServer(IEventBus eventBus, string sharedToken)
    {
        _eventBus = eventBus;
        _sharedToken = sharedToken;
    }

    public bool IsListening { get; private set; }
    public string SharedToken => _sharedToken;
    public AgentTelemetryState CurrentState => _currentState;

    public bool ValidateSharedToken(string? candidate)
    {
        if (string.IsNullOrWhiteSpace(candidate) || string.IsNullOrWhiteSpace(_sharedToken))
        {
            return false;
        }

        byte[] expected = Encoding.UTF8.GetBytes(_sharedToken);
        byte[] actual = Encoding.UTF8.GetBytes(candidate.Trim());
        return expected.Length == actual.Length && CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    public bool Start()
    {
        if (IsListening)
        {
            return true;
        }

        try
        {
            var listener = new HttpListener();
            listener.Prefixes.Add(LoopbackPrefix);
            listener.Start();
            _listener = listener;
            _cts = new CancellationTokenSource();
            IsListening = true;
            _ = AcceptLoopAsync(listener, _cts.Token);
            return true;
        }
        catch
        {
            IsListening = false;
            return false;
        }
    }

    public void Stop()
    {
        IsListening = false;
        _cts?.Cancel();
        try { _listener?.Stop(); _listener?.Close(); } catch { }
        _listener = null;
        _cts?.Dispose();
        _cts = null;

        foreach (var kvp in _pendingDecisions)
        {
            kvp.Value.TrySetResult(false);
        }
        _pendingDecisions.Clear();
    }

    public bool SubmitPermissionDecision(string requestId, bool allow)
    {
        if (string.IsNullOrWhiteSpace(requestId))
        {
            return false;
        }

        if (_pendingDecisions.TryRemove(requestId, out TaskCompletionSource<bool>? tcs))
        {
            tcs.TrySetResult(allow);
            _currentState = _currentState with
            {
                Status = allow ? AgentTelemetryStatus.Working : AgentTelemetryStatus.Idle,
                Message = allow ? "Permission allowed" : "Permission denied",
                RequestId = null,
                UpdatedAt = DateTimeOffset.UtcNow
            };
            _eventBus.Publish(new AgentTelemetryUpdatedEvent(_currentState, DateTimeOffset.UtcNow));
            return true;
        }

        return false;
    }

    /// <summary>
    /// Parses a hook JSON payload and updates telemetry state.
    /// </summary>
    public (AgentTelemetryState State, TaskCompletionSource<bool>? PendingDecision) ProcessEventJson(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;

        string agent = ReadString(root, "agent")
                       ?? ReadString(root, "source")
                       ?? "Claude Code";

        string rawStatus = ReadString(root, "status")
                           ?? ReadString(root, "hook_event_name")
                           ?? "working";

        string action = ReadString(root, "tool")
                        ?? ReadString(root, "tool_name")
                        ?? ReadString(root, "action")
                        ?? ReadString(root, "workflow")
                        ?? string.Empty;

        string message = ReadString(root, "message")
                         ?? ReadString(root, "summary")
                         ?? (string.IsNullOrWhiteSpace(action) ? rawStatus : action);

        string requestId = ReadString(root, "request_id") ?? Guid.NewGuid().ToString("N")[..10];

        AgentTelemetryStatus status = rawStatus.Trim().ToLowerInvariant() switch
        {
            "permission_required" or "permission" => AgentTelemetryStatus.PermissionRequired,
            "done" or "completed" or "stop" or "success" => AgentTelemetryStatus.Done,
            "error" or "failed" or "failure" => AgentTelemetryStatus.Error,
            "idle" => AgentTelemetryStatus.Idle,
            _ => AgentTelemetryStatus.Working
        };

        TaskCompletionSource<bool>? pending = null;
        if (status == AgentTelemetryStatus.PermissionRequired)
        {
            pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _pendingDecisions[requestId] = pending;
        }

        _currentState = new AgentTelemetryState(
            agent,
            status,
            action,
            message,
            status == AgentTelemetryStatus.PermissionRequired ? requestId : null,
            DateTimeOffset.UtcNow);

        _eventBus.Publish(new AgentTelemetryUpdatedEvent(_currentState, DateTimeOffset.UtcNow));
        return (_currentState, pending);
    }

    private async Task AcceptLoopAsync(HttpListener listener, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested && listener.IsListening)
        {
            try
            {
                HttpListenerContext ctx = await listener.GetContextAsync();
                _ = Task.Run(() => HandleRequestAsync(ctx, ct), ct);
            }
            catch
            {
                if (ct.IsCancellationRequested)
                {
                    break;
                }
            }
        }
    }

    private async Task HandleRequestAsync(HttpListenerContext ctx, CancellationToken ct)
    {
        try
        {
            // Enforce shared secret header X-Aura-Token on all loopback IPC requests
            string? providedToken = ctx.Request.Headers[TokenHeaderName];
            if (!ValidateSharedToken(providedToken))
            {
                ctx.Response.StatusCode = 401;
                byte[] unauth = Encoding.UTF8.GetBytes("""{"error":"Unauthorized: invalid or missing X-Aura-Token"}""");
                ctx.Response.ContentType = "application/json";
                await ctx.Response.OutputStream.WriteAsync(unauth, ct);
                ctx.Response.Close();
                return;
            }

            if (string.Equals(ctx.Request.HttpMethod, "GET", StringComparison.OrdinalIgnoreCase))
            {
                byte[] statusJson = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                {
                    ok = true,
                    agent = _currentState.AgentName,
                    status = _currentState.Status.ToString().ToLowerInvariant()
                }));
                ctx.Response.ContentType = "application/json";
                ctx.Response.StatusCode = 200;
                await ctx.Response.OutputStream.WriteAsync(statusJson, ct);
                ctx.Response.Close();
                return;
            }

            if (ctx.Request.ContentLength64 > MaxEventPayloadBytes)
            {
                ctx.Response.StatusCode = 413;
                ctx.Response.Close();
                return;
            }

            string body = await ReadLimitedBodyAsync(ctx.Request.InputStream, MaxEventPayloadBytes, ct);
            if (string.IsNullOrWhiteSpace(body))
            {
                ctx.Response.StatusCode = 400;
                ctx.Response.Close();
                return;
            }

            (AgentTelemetryState state, TaskCompletionSource<bool>? pending) = ProcessEventJson(body);

            if (pending is not null && state.RequestId is not null)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(TimeSpan.FromSeconds(120));
                bool allowed = false;
                try
                {
                    allowed = await pending.Task.WaitAsync(timeoutCts.Token);
                }
                catch
                {
                    _pendingDecisions.TryRemove(state.RequestId, out _);
                }

                string decisionStr = allowed ? "allow" : "deny";
                byte[] respBytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new
                {
                    decision = decisionStr,
                    hookSpecificOutput = new
                    {
                        hookEventName = "PreToolUse",
                        permissionDecision = decisionStr
                    }
                }));
                ctx.Response.ContentType = "application/json";
                ctx.Response.StatusCode = 200;
                await ctx.Response.OutputStream.WriteAsync(respBytes, ct);
                ctx.Response.Close();
                return;
            }

            byte[] ack = Encoding.UTF8.GetBytes("""{"ok":true}""");
            ctx.Response.ContentType = "application/json";
            ctx.Response.StatusCode = 200;
            await ctx.Response.OutputStream.WriteAsync(ack, ct);
            ctx.Response.Close();
        }
        catch
        {
            try
            {
                ctx.Response.StatusCode = 400;
                ctx.Response.Close();
            }
            catch
            {
            }
        }
    }

    private static async Task<string> ReadLimitedBodyAsync(Stream stream, int maxBytes, CancellationToken ct)
    {
        byte[] buf = new byte[4096];
        using var ms = new MemoryStream();
        int read;
        while ((read = await stream.ReadAsync(buf, ct)) > 0)
        {
            if (ms.Length + read > maxBytes)
            {
                throw new InvalidOperationException("Payload too large");
            }
            ms.Write(buf, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string? ReadString(JsonElement root, string prop) =>
        root.TryGetProperty(prop, out JsonElement el) && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    public void Dispose() => Stop();
}
