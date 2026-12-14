using AuraIsland.Core.Models;
using AuraIsland.Core.State;

namespace AuraIsland.Core.Events;

public sealed record IslandStateChangedEvent(
    IslandState PreviousState,
    IslandState NewState,
    string? ActiveModuleId,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record MediaTrackChangedEvent(
    MediaTrackInfo Track,
    bool IsNewTrack,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record AudioSpectrumUpdatedEvent(
    float[] Bands,
    float PeakLevel,
    bool HasActiveAudio,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record LyricsUpdatedEvent(
    string TrackKey,
    IReadOnlyList<LyricLine> Lines,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record FullscreenStateChangedEvent(
    bool IsFullscreen,
    string? ForegroundProcessName,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record LiveActivityRequestedEvent(
    string ModuleId,
    string Title,
    string? Subtitle,
    TimeSpan Duration,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record SettingsChangedEvent(
    AuraSettings Settings,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record OsdTriggeredEvent(
    OsdKind Kind,
    float Level,
    bool IsAlertOrMuted,
    string Label,
    string? Detail,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record PrivacyIndicatorsChangedEvent(
    PrivacyStatusInfo Status,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record AudioSessionsChangedEvent(
    IReadOnlyList<AudioSessionInfo> Sessions,
    float MasterVolume,
    bool IsMasterMuted,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record SystemTelemetryUpdatedEvent(
    SystemTelemetrySnapshot Snapshot,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record ClipboardHistoryChangedEvent(
    IReadOnlyList<ClipboardEntry> Entries,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record FileShelfChangedEvent(
    IReadOnlyList<FileShelfItem> Items,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record AgentTelemetryUpdatedEvent(
    AgentTelemetryState State,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record AiStreamUpdatedEvent(
    string Prompt,
    string ResponseText,
    bool IsStreaming,
    string? Error,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record ActiveTimerUpdatedEvent(
    ActiveTimerState? Timer,
    DateTimeOffset Timestamp) : IIslandEvent;

public sealed record UpdateAvailableEvent(
    string LatestVersion,
    string ReleaseUrl,
    string? PortableExeUrl,
    DateTimeOffset Timestamp) : IIslandEvent;
