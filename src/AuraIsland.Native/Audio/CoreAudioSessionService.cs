using System.Collections.Concurrent;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using NAudio.CoreAudioApi;

namespace AuraIsland.Native.Audio;

/// <summary>
/// Manages CoreAudio per-app audio sessions (IAudioSessionManager2 via NAudio) and hooks
/// render/capture endpoint volume notifications for hardware OSD and global mic mute.
/// </summary>
public sealed class CoreAudioSessionService : IDisposable
{
    private readonly IEventBus _eventBus;
    private readonly ConcurrentDictionary<string, byte[]?> _iconCache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _sync = new();

    private MMDeviceEnumerator? _enumerator;
    private MMDevice? _renderDevice;
    private MMDevice? _captureDevice;

    private float _lastKnownVolume = -1f;
    private bool _lastKnownMute;
    private bool _lastKnownMicMute;
    private bool _initialized;
    private bool _disposed;

    public CoreAudioSessionService(IEventBus eventBus)
    {
        _eventBus = eventBus;
    }

    public float MasterVolume
    {
        get
        {
            lock (_sync)
            {
                try { return _renderDevice?.AudioEndpointVolume.MasterVolumeLevelScalar ?? 0f; }
                catch { return 0f; }
            }
        }
    }

    public bool IsMasterMuted
    {
        get
        {
            lock (_sync)
            {
                try { return _renderDevice?.AudioEndpointVolume.Mute ?? false; }
                catch { return false; }
            }
        }
    }

    public bool IsGlobalMicMuted
    {
        get
        {
            lock (_sync)
            {
                try { return _captureDevice?.AudioEndpointVolume.Mute ?? false; }
                catch { return false; }
            }
        }
    }

    public void Initialize()
    {
        if (_initialized)
        {
            return;
        }

        try
        {
            _enumerator = new MMDeviceEnumerator();
            AttachDefaultRenderDevice();
            AttachDefaultCaptureDevice();
            _initialized = true;
        }
        catch
        {
            // Audio endpoints may not exist in headless environments
        }
    }

    public void RebindDevices()
    {
        lock (_sync)
        {
            if (_renderDevice is not null)
            {
                _renderDevice.AudioEndpointVolume.OnVolumeNotification -= OnRenderVolumeNotification;
                _renderDevice.Dispose();
                _renderDevice = null;
            }

            if (_captureDevice is not null)
            {
                _captureDevice.AudioEndpointVolume.OnVolumeNotification -= OnCaptureVolumeNotification;
                _captureDevice.Dispose();
                _captureDevice = null;
            }

            _enumerator?.Dispose();
            _enumerator = null;
            _initialized = false;
        }

        Initialize();
        PublishSessionsChanged();
    }

    public IReadOnlyList<AudioSessionInfo> GetActiveSessions()
    {
        var result = new List<AudioSessionInfo>();
        lock (_sync)
        {
            if (_renderDevice is null)
            {
                return result;
            }

            try
            {
                SessionCollection sessions = _renderDevice.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using AudioSessionControl session = sessions[i];
                    if (session.State == NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateExpired)
                    {
                        continue;
                    }

                    uint pid = session.GetProcessID;
                    bool isSystemSounds = session.IsSystemSoundsSession;
                    if (!isSystemSounds && session.State != NAudio.CoreAudioApi.Interfaces.AudioSessionState.AudioSessionStateActive)
                    {
                        continue;
                    }

                    (string procName, string displayName, byte[]? iconBytes) = ResolveProcessMetadata((int)pid, session.DisplayName, isSystemSounds);
                    float vol = Math.Clamp(session.SimpleAudioVolume.Volume, 0f, 1f);
                    bool muted = session.SimpleAudioVolume.Mute;

                    string sessionId = !string.IsNullOrWhiteSpace(session.GetSessionInstanceIdentifier)
                        ? session.GetSessionInstanceIdentifier
                        : $"{pid}:{i}";

                    result.Add(new AudioSessionInfo(
                        sessionId,
                        (int)pid,
                        procName,
                        displayName,
                        vol,
                        muted,
                        isSystemSounds,
                        iconBytes));
                }
            }
            catch
            {
            }
        }

        return result
            .OrderBy(s => s.IsSystemSounds)
            .ThenBy(s => s.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    public void SetSessionVolume(string sessionId, float volume)
    {
        float clamped = Math.Clamp(volume, 0f, 1f);
        lock (_sync)
        {
            if (_renderDevice is null)
            {
                return;
            }

            try
            {
                SessionCollection sessions = _renderDevice.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using AudioSessionControl session = sessions[i];
                    string id = !string.IsNullOrWhiteSpace(session.GetSessionInstanceIdentifier)
                        ? session.GetSessionInstanceIdentifier
                        : $"{session.GetProcessID}:{i}";
                    if (string.Equals(id, sessionId, StringComparison.Ordinal))
                    {
                        session.SimpleAudioVolume.Volume = clamped;
                        if (clamped > 0.001f && session.SimpleAudioVolume.Mute)
                        {
                            session.SimpleAudioVolume.Mute = false;
                        }
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        PublishSessionsChanged();
    }

    public void ToggleSessionMute(string sessionId)
    {
        lock (_sync)
        {
            if (_renderDevice is null)
            {
                return;
            }

            try
            {
                SessionCollection sessions = _renderDevice.AudioSessionManager.Sessions;
                for (int i = 0; i < sessions.Count; i++)
                {
                    using AudioSessionControl session = sessions[i];
                    string id = !string.IsNullOrWhiteSpace(session.GetSessionInstanceIdentifier)
                        ? session.GetSessionInstanceIdentifier
                        : $"{session.GetProcessID}:{i}";
                    if (string.Equals(id, sessionId, StringComparison.Ordinal))
                    {
                        session.SimpleAudioVolume.Mute = !session.SimpleAudioVolume.Mute;
                        break;
                    }
                }
            }
            catch
            {
            }
        }

        PublishSessionsChanged();
    }

    public void AdjustMasterVolume(float delta)
    {
        lock (_sync)
        {
            if (_renderDevice is null)
            {
                return;
            }

            try
            {
                float next = Math.Clamp(_renderDevice.AudioEndpointVolume.MasterVolumeLevelScalar + delta, 0f, 1f);
                _renderDevice.AudioEndpointVolume.MasterVolumeLevelScalar = next;
                if (next > 0.001f && _renderDevice.AudioEndpointVolume.Mute)
                {
                    _renderDevice.AudioEndpointVolume.Mute = false;
                }
            }
            catch
            {
            }
        }
    }

    public void ToggleMasterMute()
    {
        lock (_sync)
        {
            if (_renderDevice is null)
            {
                return;
            }

            try
            {
                _renderDevice.AudioEndpointVolume.Mute = !_renderDevice.AudioEndpointVolume.Mute;
            }
            catch
            {
            }
        }
    }

    public void ToggleGlobalMicMute()
    {
        lock (_sync)
        {
            if (_captureDevice is null)
            {
                return;
            }

            try
            {
                _captureDevice.AudioEndpointVolume.Mute = !_captureDevice.AudioEndpointVolume.Mute;
            }
            catch
            {
            }
        }
    }

    public void PublishSessionsChanged()
    {
        IReadOnlyList<AudioSessionInfo> sessions = GetActiveSessions();
        _eventBus.Publish(new AudioSessionsChangedEvent(sessions, MasterVolume, IsMasterMuted, DateTimeOffset.UtcNow));
    }

    private void AttachDefaultRenderDevice()
    {
        if (_enumerator is null)
        {
            return;
        }

        try
        {
            _renderDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _lastKnownVolume = _renderDevice.AudioEndpointVolume.MasterVolumeLevelScalar;
            _lastKnownMute = _renderDevice.AudioEndpointVolume.Mute;
            _renderDevice.AudioEndpointVolume.OnVolumeNotification += OnRenderVolumeNotification;
        }
        catch
        {
            _renderDevice = null;
        }
    }

    private void AttachDefaultCaptureDevice()
    {
        if (_enumerator is null)
        {
            return;
        }

        try
        {
            _captureDevice = _enumerator.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Communications);
            _lastKnownMicMute = _captureDevice.AudioEndpointVolume.Mute;
            _captureDevice.AudioEndpointVolume.OnVolumeNotification += OnCaptureVolumeNotification;
        }
        catch
        {
            _captureDevice = null;
        }
    }

    private void OnRenderVolumeNotification(AudioVolumeNotificationData data)
    {
        if (_disposed)
        {
            return;
        }

        bool changed = Math.Abs(data.MasterVolume - _lastKnownVolume) > 0.004f || data.Muted != _lastKnownMute;
        if (!changed)
        {
            return;
        }

        _lastKnownVolume = data.MasterVolume;
        _lastKnownMute = data.Muted;

        int pct = (int)Math.Round(data.MasterVolume * 100f);
        string label = data.Muted ? "Muted" : $"Volume {pct}%";
        _eventBus.Publish(new OsdTriggeredEvent(OsdKind.Volume, data.MasterVolume, data.Muted, label, null, DateTimeOffset.UtcNow));
    }

    private void OnCaptureVolumeNotification(AudioVolumeNotificationData data)
    {
        if (_disposed)
        {
            return;
        }

        if (data.Muted == _lastKnownMicMute)
        {
            return;
        }

        _lastKnownMicMute = data.Muted;
        string label = data.Muted ? "Microphone Muted" : "Microphone Active";
        _eventBus.Publish(new OsdTriggeredEvent(OsdKind.MicMute, data.Muted ? 0f : 1f, data.Muted, label, null, DateTimeOffset.UtcNow));
    }

    private (string ProcessName, string DisplayName, byte[]? IconBytes) ResolveProcessMetadata(
        int pid,
        string sessionDisplayName,
        bool isSystemSounds)
    {
        if (isSystemSounds)
        {
            return ("System", "System Sounds", null);
        }

        try
        {
            using Process proc = Process.GetProcessById(pid);
            string procName = proc.ProcessName;
            string friendly = !string.IsNullOrWhiteSpace(sessionDisplayName) && !sessionDisplayName.StartsWith("@", StringComparison.Ordinal)
                ? sessionDisplayName
                : char.ToUpperInvariant(procName[0]) + procName[1..];

            if (_iconCache.Count > 32)
            {
                _iconCache.Clear();
            }

            byte[]? icon = null;
            try
            {
                string? exePath = proc.MainModule?.FileName;
                if (!string.IsNullOrWhiteSpace(exePath))
                {
                    icon = _iconCache.GetOrAdd(exePath, ExtractIconPngBytes);
                }
            }
            catch
            {
                // Protected/elevated processes may deny MainModule access
            }

            return (procName, friendly, icon);
        }
        catch
        {
            return ("App", string.IsNullOrWhiteSpace(sessionDisplayName) ? "Audio App" : sessionDisplayName, null);
        }
    }

    private static byte[]? ExtractIconPngBytes(string exePath)
    {
        try
        {
            using Icon? ico = Icon.ExtractAssociatedIcon(exePath);
            if (ico is null)
            {
                return null;
            }

            using Bitmap bmp = ico.ToBitmap();
            using var ms = new MemoryStream();
            bmp.Save(ms, ImageFormat.Png);
            return ms.ToArray();
        }
        catch
        {
            return null;
        }
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_sync)
        {
            if (_renderDevice is not null)
            {
                _renderDevice.AudioEndpointVolume.OnVolumeNotification -= OnRenderVolumeNotification;
                _renderDevice.Dispose();
                _renderDevice = null;
            }

            if (_captureDevice is not null)
            {
                _captureDevice.AudioEndpointVolume.OnVolumeNotification -= OnCaptureVolumeNotification;
                _captureDevice.Dispose();
                _captureDevice = null;
            }

            _enumerator?.Dispose();
            _enumerator = null;
        }
    }
}
