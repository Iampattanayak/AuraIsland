namespace AuraIsland.Core.Models;

public enum OsdKind
{
    Volume = 0,
    Brightness = 1,
    MicMute = 2,
    Charging = 3,
    LowBattery = 4,
    Toast = 5,
    ColorSwatch = 6
}

public enum ClipboardEntryKind
{
    Text = 0,
    Image = 1
}

public sealed record ClipboardEntry(
    long Id,
    ClipboardEntryKind Kind,
    string? TextContent,
    byte[]? ImagePngBytes,
    string PreviewText,
    string SourceApp,
    bool IsPinned,
    DateTimeOffset CreatedAt,
    string ContentHash);

public sealed record FileShelfItem(
    string Id,
    string FileName,
    string FullPath,
    long SizeBytes,
    bool IsDirectory,
    DateTimeOffset AddedAt);

public enum AiProviderKind
{
    Ollama = 0,
    Gemini = 1,
    OpenAI = 2,
    Claude = 3,
    Groq = 4,
    OpenRouter = 5
}

public enum AgentTelemetryStatus
{
    Idle = 0,
    Working = 1,
    PermissionRequired = 2,
    Done = 3,
    Error = 4
}

public sealed record AgentTelemetryState(
    string AgentName,
    AgentTelemetryStatus Status,
    string ActionOrTool,
    string Message,
    string? RequestId,
    DateTimeOffset UpdatedAt)
{
    public static AgentTelemetryState Empty { get; } = new(
        "Agent",
        AgentTelemetryStatus.Idle,
        string.Empty,
        string.Empty,
        null,
        DateTimeOffset.UtcNow);
}

public sealed record ActiveTimerState(
    string Label,
    TimeSpan TotalDuration,
    DateTimeOffset EndsAtUtc)
{
    public TimeSpan Remaining(DateTimeOffset nowUtc) =>
        EndsAtUtc > nowUtc ? EndsAtUtc - nowUtc : TimeSpan.Zero;
}

public sealed record AudioSessionInfo(
    string SessionId,
    int ProcessId,
    string ProcessName,
    string DisplayName,
    float Volume,
    bool IsMuted,
    bool IsSystemSounds,
    byte[]? IconBytes);

public sealed record PrivacyStatusInfo(
    IReadOnlyList<string> ActiveMicApps,
    IReadOnlyList<string> ActiveCameraApps,
    bool IsGlobalMicMuted)
{
    public bool IsMicActive => ActiveMicApps.Count > 0;
    public bool IsCameraActive => ActiveCameraApps.Count > 0;
    public bool HasAnyActive => IsMicActive || IsCameraActive;

    public static PrivacyStatusInfo Empty { get; } = new([], [], false);
}

public sealed record SystemTelemetrySnapshot(
    double CpuPercent,
    double RamPercent,
    double RamUsedGb,
    double RamTotalGb,
    double GpuPercent,
    bool HasBattery,
    bool IsCharging,
    int BatteryPercent,
    int DisplayRefreshHz,
    DateTimeOffset CapturedAt)
{
    public static SystemTelemetrySnapshot Empty { get; } = new(
        0, 0, 0, 0, 0, false, true, 100, 60, DateTimeOffset.UtcNow);
}

public interface ISystemTelemetryProbe
{
    double ReadCpuPercent();
    (double Percent, double UsedGb, double TotalGb) ReadMemoryStatus();
    double ReadGpuPercent();
    (bool HasBattery, bool IsCharging, int BatteryPercent) ReadBatteryStatus();
    int GetDisplayRefreshRateHz(string? deviceName);
}
