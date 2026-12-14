using System.IO;
using System.Runtime.InteropServices;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Native.Audio;
using Microsoft.Win32;

namespace AuraIsland.Native.Privacy;

/// <summary>
/// Monitors HKCU CapabilityAccessManager ConsentStore keys for microphone and webcam usage
/// (LastUsedTimeStop == 0) using event-driven RegNotifyChangeKeyValue with zero idle CPU burn.
/// </summary>
public sealed class PrivacyMonitorService : IDisposable
{
    private const string MicConsentPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
    private const string CamConsentPath = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\webcam";

    private const uint REG_NOTIFY_CHANGE_NAME = 0x00000001;
    private const uint REG_NOTIFY_CHANGE_LAST_SET = 0x00000004;

    private readonly IEventBus _eventBus;
    private readonly CoreAudioSessionService _audioService;
    private readonly CancellationTokenSource _cts = new();

    private PrivacyStatusInfo _current = PrivacyStatusInfo.Empty;
    private Thread? _micWatchThread;
    private Thread? _camWatchThread;
    private IDisposable? _osdSub;

    public PrivacyMonitorService(IEventBus eventBus, CoreAudioSessionService audioService)
    {
        _eventBus = eventBus;
        _audioService = audioService;
    }

    public PrivacyStatusInfo CurrentStatus => _current;

    public void Start()
    {
        RefreshSnapshot();

        _osdSub = _eventBus.Subscribe<OsdTriggeredEvent>(evt =>
        {
            if (evt.Kind == OsdKind.MicMute)
            {
                RefreshSnapshot();
            }
        });

        _micWatchThread = StartWatcherThread(MicConsentPath, "AuraIsland.MicPrivacyWatch");
        _camWatchThread = StartWatcherThread(CamConsentPath, "AuraIsland.CamPrivacyWatch");
    }

    public void RefreshSnapshot()
    {
        IReadOnlyList<string> micApps = ReadActiveApps(MicConsentPath);
        IReadOnlyList<string> camApps = ReadActiveApps(CamConsentPath);
        bool micMuted = _audioService.IsGlobalMicMuted;

        var next = new PrivacyStatusInfo(micApps, camApps, micMuted);
        if (!AreEquivalent(_current, next))
        {
            _current = next;
            _eventBus.Publish(new PrivacyIndicatorsChangedEvent(next, DateTimeOffset.UtcNow));
        }
    }

    private Thread StartWatcherThread(string subKeyPath, string threadName)
    {
        var thread = new Thread(() => WatchRegistryLoop(subKeyPath, _cts.Token))
        {
            IsBackground = true,
            Name = threadName
        };
        thread.Start();
        return thread;
    }

    private void WatchRegistryLoop(string subKeyPath, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using RegistryKey? key = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
                if (key is null)
                {
                    ct.WaitHandle.WaitOne(2000);
                    continue;
                }

                using var waitEvent = new AutoResetEvent(false);
                int status = RegNotifyChangeKeyValue(
                    key.Handle.DangerousGetHandle(),
                    watchSubtree: true,
                    REG_NOTIFY_CHANGE_NAME | REG_NOTIFY_CHANGE_LAST_SET,
                    waitEvent.SafeWaitHandle.DangerousGetHandle(),
                    asynchronous: true);

                if (status != 0)
                {
                    ct.WaitHandle.WaitOne(1500);
                    continue;
                }

                int signaled = WaitHandle.WaitAny([ct.WaitHandle, waitEvent]);
                if (signaled == 0)
                {
                    break;
                }

                RefreshSnapshot();
            }
            catch
            {
                ct.WaitHandle.WaitOne(1500);
            }
        }
    }

    public static IReadOnlyList<string> ReadActiveApps(string subKeyPath)
    {
        var active = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        try
        {
            using RegistryKey? root = Registry.CurrentUser.OpenSubKey(subKeyPath, writable: false);
            if (root is null)
            {
                return [];
            }

            foreach (string childName in root.GetSubKeyNames())
            {
                if (string.Equals(childName, "NonPackaged", StringComparison.OrdinalIgnoreCase))
                {
                    using RegistryKey? nonPackaged = root.OpenSubKey(childName, writable: false);
                    if (nonPackaged is null)
                    {
                        continue;
                    }

                    foreach (string appKeyName in nonPackaged.GetSubKeyNames())
                    {
                        using RegistryKey? appKey = nonPackaged.OpenSubKey(appKeyName, writable: false);
                        if (IsActivelyUsingSensor(appKey))
                        {
                            active.Add(FormatAppName(appKeyName, isNonPackaged: true));
                        }
                    }
                }
                else
                {
                    using RegistryKey? appKey = root.OpenSubKey(childName, writable: false);
                    if (IsActivelyUsingSensor(appKey))
                    {
                        active.Add(FormatAppName(childName, isNonPackaged: false));
                    }
                }
            }
        }
        catch
        {
        }

        return active.OrderBy(a => a, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static bool IsActivelyUsingSensor(RegistryKey? key)
    {
        if (key is null)
        {
            return false;
        }

        object? startObj = key.GetValue("LastUsedTimeStart");
        object? stopObj = key.GetValue("LastUsedTimeStop");
        if (startObj is null || stopObj is null)
        {
            return false;
        }

        long start = Convert.ToInt64(startObj);
        long stop = Convert.ToInt64(stopObj);
        return start > 0 && stop == 0;
    }

    public static string FormatAppName(string rawSubKeyName, bool isNonPackaged)
    {
        if (isNonPackaged)
        {
            string normalized = rawSubKeyName.Replace('#', Path.DirectorySeparatorChar);
            string fileName = Path.GetFileNameWithoutExtension(normalized);
            return string.IsNullOrWhiteSpace(fileName)
                ? rawSubKeyName
                : char.ToUpperInvariant(fileName[0]) + fileName[1..];
        }

        int underscoreIdx = rawSubKeyName.IndexOf('_');
        string clean = underscoreIdx > 0 ? rawSubKeyName[..underscoreIdx] : rawSubKeyName;
        int lastDot = clean.LastIndexOf('.');
        return lastDot >= 0 && lastDot + 1 < clean.Length ? clean[(lastDot + 1)..] : clean;
    }

    private static bool AreEquivalent(PrivacyStatusInfo a, PrivacyStatusInfo b) =>
        a.IsGlobalMicMuted == b.IsGlobalMicMuted &&
        a.ActiveMicApps.SequenceEqual(b.ActiveMicApps, StringComparer.OrdinalIgnoreCase) &&
        a.ActiveCameraApps.SequenceEqual(b.ActiveCameraApps, StringComparer.OrdinalIgnoreCase);

    public void Dispose()
    {
        _cts.Cancel();
        _osdSub?.Dispose();
        _cts.Dispose();
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern int RegNotifyChangeKeyValue(
        IntPtr hKey,
        [MarshalAs(UnmanagedType.Bool)] bool watchSubtree,
        uint dwNotifyFilter,
        IntPtr hEvent,
        [MarshalAs(UnmanagedType.Bool)] bool asynchronous);
}
