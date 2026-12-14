using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using AuraIsland.App.Coordination;
using AuraIsland.App.Diagnostics;
using AuraIsland.App.Views;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Modules;
using AuraIsland.Modules.AgentHub;
using AuraIsland.Modules.AI;
using AuraIsland.Modules.Audio;
using AuraIsland.Modules.Clipboard;
using AuraIsland.Modules.CommandBar;
using AuraIsland.Modules.FileShelf;
using AuraIsland.Modules.Idle;
using AuraIsland.Modules.Media;
using AuraIsland.Modules.SystemHud;
using AuraIsland.Modules.Telemetry;
using AuraIsland.Modules.Updates;
using AuraIsland.Native.Audio;
using AuraIsland.Native.Clipboard;
using AuraIsland.Native.Fullscreen;
using AuraIsland.Native.Hardware;
using AuraIsland.Native.Hotkeys;
using AuraIsland.Native.Privacy;
using AuraIsland.Native.Telemetry;
using AuraIsland.Native.Tray;
using AuraIsland.Rendering;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.AI;
using AuraIsland.Services.Audio;
using AuraIsland.Services.Clipboard;
using AuraIsland.Services.Command;
using AuraIsland.Services.FileShelf;
using AuraIsland.Services.Lyrics;
using AuraIsland.Services.Media;
using AuraIsland.Services.Network;
using AuraIsland.Services.Security;
using AuraIsland.Services.Storage;
using AuraIsland.Services.Telemetry;
using AuraIsland.Services.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace AuraIsland.App;

public partial class App : Application
{
    private Mutex? _singleInstanceMutex;
    private ServiceProvider? _serviceProvider;
    private IslandOverlayWindow? _overlayWindow;
    private SettingsWindow? _settingsWindow;
    private OnboardingWindow? _onboardingWindow;
    private int _cleanedUp;

    protected override void OnStartup(StartupEventArgs e)
    {
        RegisterCrashGuards();
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(true, "AuraIsland_SingleInstance_Mutex", out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        var services = new ServiceCollection();
        ConfigureServices(services);
        _serviceProvider = services.BuildServiceProvider();

        IslandCoordinator coordinator = _serviceProvider.GetRequiredService<IslandCoordinator>();
        _overlayWindow = new IslandOverlayWindow(coordinator, OpenSettingsWindow, () => Shutdown());
        _overlayWindow.Show();

        bool demoMode = e.Args.Any(a => string.Equals(a, "--demo", StringComparison.OrdinalIgnoreCase));
        if (demoMode)
        {
            _overlayWindow.Dispatcher.BeginInvoke(
                DispatcherPriority.Loaded,
                () => coordinator.StartDemoShowcase());
        }
        else if (!coordinator.Settings.OnboardingCompleted)
        {
            _onboardingWindow = new OnboardingWindow(coordinator, _serviceProvider.GetRequiredService<DpapiSecretStore>());
            _onboardingWindow.Closed += (_, _) => _onboardingWindow = null;
            _onboardingWindow.Show();
        }
    }

    private void RegisterCrashGuards()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            CrashLogger.WriteCrashEntry("AppDomain.UnhandledException", args.ExceptionObject as Exception);
            CleanupResources();
        };

        DispatcherUnhandledException += (_, args) =>
        {
            CrashLogger.WriteCrashEntry("DispatcherUnhandledException", args.Exception);
            args.Handled = true;
            CleanupResources();
            Shutdown(-1);
        };

        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            CrashLogger.WriteCrashEntry("TaskScheduler.UnobservedTaskException", args.Exception);
            args.SetObserved();
        };
    }

    public static void ConfigureServices(IServiceCollection services, string? appDataRootOverride = null)
    {
        services.AddSingleton<IEventBus, EventBus>();
        services.AddSingleton<IslandStateMachine>();
        services.AddSingleton(_ => new SpringPhysicsEngine(IslandStateMachine.GetDefaultTarget(IslandState.Idle)));

        services.AddSingleton(_ => new AppDatabase(appDataRootOverride));
        services.AddSingleton(_ => new DpapiSecretStore(appDataRootOverride));
        services.AddSingleton<SmtcMediaService>();
        services.AddSingleton(sp => new LrclibLyricsService(sp.GetRequiredService<IEventBus>(), appDataRootOverride));
        services.AddSingleton<WasapiSpectrumService>();

        services.AddSingleton<CoreAudioSessionService>();
        services.AddSingleton<BrightnessService>();
        services.AddSingleton<PrivacyMonitorService>();
        services.AddSingleton<ISystemTelemetryProbe, NativeTelemetryProbe>();
        services.AddSingleton<SystemTelemetryService>();

        services.AddSingleton<Win32ClipboardBridge>();
        services.AddSingleton(sp => new ClipboardRepository(sp.GetRequiredService<IEventBus>(), appDataRootOverride));
        services.AddSingleton<FileShelfService>();
        services.AddSingleton(sp => new LanDropServer(
            sp.GetRequiredService<FileShelfService>(),
            appDataRootOverride is not null ? Path.Combine(appDataRootOverride, "Downloads") : null));
        services.AddSingleton<GlobalHotkeyManager>();

        services.AddSingleton<UniversalAiService>();
        services.AddSingleton<AgentTelemetryServer>();
        services.AddSingleton<CommandBarService>();
        services.AddSingleton<UpdateCheckerService>();
        services.AddSingleton<DemoShowcaseService>();

        services.AddSingleton<FullscreenDetector>();
        services.AddSingleton<TrayIconController>();

        services.AddSingleton<IdleClockBatteryModule>();
        services.AddSingleton<MediaIslandModule>(sp => new MediaIslandModule(
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<SmtcMediaService>(),
            sp.GetRequiredService<LrclibLyricsService>(),
            sp.GetRequiredService<IslandStateMachine>(),
            () => sp.GetRequiredService<IslandCoordinator>().Settings));
        services.AddSingleton<SystemHudModule>(sp => new SystemHudModule(
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<IslandStateMachine>(),
            () => sp.GetRequiredService<IslandCoordinator>().Settings));
        services.AddSingleton<AgentHubModule>(sp => new AgentHubModule(
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<AgentTelemetryServer>(),
            sp.GetRequiredService<IslandStateMachine>(),
            () => sp.GetRequiredService<IslandCoordinator>().Settings));
        services.AddSingleton<AiAssistantModule>(sp => new AiAssistantModule(
            sp.GetRequiredService<IEventBus>(),
            sp.GetRequiredService<UniversalAiService>(),
            () => sp.GetRequiredService<IslandCoordinator>().Settings));
        services.AddSingleton<CommandBarModule>();
        services.AddSingleton<UpdateBannerModule>();
        services.AddSingleton<AudioMixerModule>();
        services.AddSingleton<ClipboardIslandModule>();
        services.AddSingleton<FileShelfModule>();
        services.AddSingleton<SystemTelemetryModule>();

        services.AddSingleton<IEnumerable<IIslandModule>>(sp =>
        [
            sp.GetRequiredService<SystemHudModule>(),
            sp.GetRequiredService<AgentHubModule>(),
            sp.GetRequiredService<UpdateBannerModule>(),
            sp.GetRequiredService<MediaIslandModule>(),
            sp.GetRequiredService<CommandBarModule>(),
            sp.GetRequiredService<AudioMixerModule>(),
            sp.GetRequiredService<FileShelfModule>(),
            sp.GetRequiredService<ClipboardIslandModule>(),
            sp.GetRequiredService<AiAssistantModule>(),
            sp.GetRequiredService<SystemTelemetryModule>(),
            sp.GetRequiredService<IdleClockBatteryModule>()
        ]);

        services.AddSingleton<IEnumerable<ISkiaIslandModuleRenderer>>(sp =>
        [
            sp.GetRequiredService<SystemHudModule>(),
            sp.GetRequiredService<AgentHubModule>(),
            sp.GetRequiredService<UpdateBannerModule>(),
            sp.GetRequiredService<MediaIslandModule>(),
            sp.GetRequiredService<CommandBarModule>(),
            sp.GetRequiredService<AudioMixerModule>(),
            sp.GetRequiredService<FileShelfModule>(),
            sp.GetRequiredService<ClipboardIslandModule>(),
            sp.GetRequiredService<AiAssistantModule>(),
            sp.GetRequiredService<SystemTelemetryModule>(),
            sp.GetRequiredService<IdleClockBatteryModule>()
        ]);

        services.AddSingleton<ModuleRegistry>();
        services.AddSingleton<IslandCoordinator>();
    }

    private void OpenSettingsWindow()
    {
        if (_serviceProvider is null)
        {
            return;
        }

        if (_settingsWindow is not null && _settingsWindow.IsLoaded)
        {
            _settingsWindow.Activate();
            return;
        }

        _settingsWindow = new SettingsWindow(
            _serviceProvider.GetRequiredService<IslandCoordinator>(),
            _serviceProvider.GetRequiredService<DpapiSecretStore>(),
            _serviceProvider.GetRequiredService<UniversalAiService>());
        _settingsWindow.Closed += (_, _) => _settingsWindow = null;
        _settingsWindow.Show();
        _settingsWindow.Activate();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        CleanupResources();
        base.OnExit(e);
    }

    private void CleanupResources()
    {
        if (Interlocked.Exchange(ref _cleanedUp, 1) != 0)
        {
            return;
        }

        try { _onboardingWindow?.Close(); } catch { }
        try { _settingsWindow?.Close(); } catch { }
        try { _overlayWindow?.Close(); } catch { }
        try { _serviceProvider?.Dispose(); } catch { }
        try
        {
            _singleInstanceMutex?.ReleaseMutex();
            _singleInstanceMutex?.Dispose();
        }
        catch { }
    }
}
