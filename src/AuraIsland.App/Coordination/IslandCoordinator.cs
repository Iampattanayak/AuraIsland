using System.Globalization;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using AuraIsland.App.Views;
using AuraIsland.Core.Events;
using AuraIsland.Core.Models;
using AuraIsland.Core.Modules;
using AuraIsland.Core.Physics;
using AuraIsland.Core.State;
using AuraIsland.Modules;
using AuraIsland.Modules.AI;
using AuraIsland.Modules.Clipboard;
using AuraIsland.Modules.CommandBar;
using AuraIsland.Modules.FileShelf;
using AuraIsland.Modules.Idle;
using AuraIsland.Native.Audio;
using AuraIsland.Native.Clipboard;
using AuraIsland.Native.Fullscreen;
using AuraIsland.Native.Hardware;
using AuraIsland.Native.Hotkeys;
using AuraIsland.Native.Monitors;
using AuraIsland.Native.Power;
using AuraIsland.Native.Privacy;
using AuraIsland.Native.Screen;
using AuraIsland.Native.Tray;
using AuraIsland.Native.Windowing;
using AuraIsland.Rendering;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.Audio;
using AuraIsland.Services.Clipboard;
using AuraIsland.Services.Command;
using AuraIsland.Services.FileShelf;
using AuraIsland.Services.Media;
using AuraIsland.Services.Network;
using AuraIsland.Services.Storage;
using AuraIsland.Services.Telemetry;
using AuraIsland.Services.Updates;
using SkiaSharp;

namespace AuraIsland.App.Coordination;

/// <summary>
/// Central coordinator bridging Native OS hooks, Core physics/state machine,
/// Services, Modules, and SkiaSharp rendering.
/// </summary>
public sealed class IslandCoordinator : IDisposable
{
    public const double OverlayWidthDip = 760.0;
    public const double OverlayHeightDip = 380.0;

    private readonly IEventBus _eventBus;
    private readonly IslandStateMachine _stateMachine;
    private readonly SpringPhysicsEngine _physics;
    private readonly ModuleRegistry _moduleRegistry;
    private readonly FullscreenDetector _fullscreenDetector;
    private readonly SmtcMediaService _mediaService;
    private readonly WasapiSpectrumService _spectrumService;
    private readonly CoreAudioSessionService _coreAudioService;
    private readonly BrightnessService _brightnessService;
    private readonly PrivacyMonitorService _privacyService;
    private readonly SystemTelemetryService _telemetryService;
    private readonly Win32ClipboardBridge _clipboardBridge;
    private readonly ClipboardRepository _clipboardRepository;
    private readonly FileShelfService _fileShelfService;
    private readonly LanDropServer _lanDropServer;
    private readonly GlobalHotkeyManager _hotkeyManager;
    private readonly AgentTelemetryServer _agentServer;
    private readonly CommandBarService _commandService;
    private readonly UpdateCheckerService _updateChecker;
    private readonly DemoShowcaseService _demoShowcase;
    private readonly ClipboardIslandModule _clipboardModule;
    private readonly FileShelfModule _fileShelfModule;
    private readonly AiAssistantModule _aiModule;
    private readonly CommandBarModule _commandBarModule;
    private readonly IdleClockBatteryModule _idleModule;
    private readonly AppDatabase _database;
    private readonly TrayIconController _trayController;

    private readonly DispatcherTimer _sensorTimer;
    private readonly List<IDisposable> _subscriptions = [];

    private AuraSettings _settings;
    private MonitorDescriptor _targetMonitor;
    private OverlayWindowController? _windowController;
    private IslandSkiaCanvas? _canvas;
    private Window? _overlayWindow;
    private IntPtr _previousForegroundHwnd;
    private IntPtr _foregroundWhenExpanded;
    private bool _wasAnyMouseButtonDown;
    private bool _wasEscapeKeyDown;
    private bool _isManuallyHidden;
    private int _lastCursorPxX = int.MinValue;
    private int _lastCursorPxY = int.MinValue;
    private DateTimeOffset _lastFullscreenCheck = DateTimeOffset.MinValue;
    private DateTimeOffset _lastClockMinute = DateTimeOffset.MinValue;
    private Action<string, bool>? _showCommandInput;
    private Action? _hideCommandInput;
    private Action? _openSettingsAction;
    private Action? _shutdownAction;

    public IslandCoordinator(
        IEventBus eventBus,
        IslandStateMachine stateMachine,
        SpringPhysicsEngine physics,
        ModuleRegistry moduleRegistry,
        FullscreenDetector fullscreenDetector,
        SmtcMediaService mediaService,
        WasapiSpectrumService spectrumService,
        CoreAudioSessionService coreAudioService,
        BrightnessService brightnessService,
        PrivacyMonitorService privacyService,
        SystemTelemetryService telemetryService,
        Win32ClipboardBridge clipboardBridge,
        ClipboardRepository clipboardRepository,
        FileShelfService fileShelfService,
        LanDropServer lanDropServer,
        GlobalHotkeyManager hotkeyManager,
        AgentTelemetryServer agentServer,
        CommandBarService commandService,
        UpdateCheckerService updateChecker,
        DemoShowcaseService demoShowcase,
        ClipboardIslandModule clipboardModule,
        FileShelfModule fileShelfModule,
        AiAssistantModule aiModule,
        CommandBarModule commandBarModule,
        IdleClockBatteryModule idleModule,
        AppDatabase database,
        TrayIconController trayController)
    {
        _eventBus = eventBus;
        _stateMachine = stateMachine;
        _physics = physics;
        _moduleRegistry = moduleRegistry;
        _fullscreenDetector = fullscreenDetector;
        _mediaService = mediaService;
        _spectrumService = spectrumService;
        _coreAudioService = coreAudioService;
        _brightnessService = brightnessService;
        _privacyService = privacyService;
        _telemetryService = telemetryService;
        _clipboardBridge = clipboardBridge;
        _clipboardRepository = clipboardRepository;
        _fileShelfService = fileShelfService;
        _lanDropServer = lanDropServer;
        _hotkeyManager = hotkeyManager;
        _agentServer = agentServer;
        _commandService = commandService;
        _updateChecker = updateChecker;
        _demoShowcase = demoShowcase;
        _clipboardModule = clipboardModule;
        _fileShelfModule = fileShelfModule;
        _aiModule = aiModule;
        _commandBarModule = commandBarModule;
        _idleModule = idleModule;
        _database = database;
        _trayController = trayController;

        _settings = _database.LoadSettings();
        _targetMonitor = MonitorManager.GetTargetMonitor(_settings.PreferredMonitorDeviceName);

        _sensorTimer = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromMilliseconds(35)
        };
        _sensorTimer.Tick += OnSensorTick;
    }

    public AuraSettings Settings => _settings;

    public async Task AttachAndStartAsync(
        Window overlayWindow,
        IslandSkiaCanvas canvas,
        Action<string, bool> showCommandInput,
        Action hideCommandInput,
        Action openSettingsAction,
        Action shutdownAction,
        CancellationToken cancellationToken)
    {
        _overlayWindow = overlayWindow;
        _canvas = canvas;
        _showCommandInput = showCommandInput;
        _hideCommandInput = hideCommandInput;
        _openSettingsAction = openSettingsAction;
        _shutdownAction = shutdownAction;

        _windowController = new OverlayWindowController(overlayWindow);
        _windowController.Attach();
        _windowController.DpiChanged += OnDisplayOrDpiChanged;
        SystemEvents.DisplaySettingsChanged += OnSystemDisplaySettingsChanged;
        SystemEvents.PowerModeChanged += OnSystemPowerModeChanged;
        RepositionOverlay();

        _clipboardModule.BindWindowHandles(() => _windowController.Handle, () => _previousForegroundHwnd);
        _commandBarModule.MatchActivated += ExecuteCommandMatch;
        _idleModule.OpenCommandBarRequested += () => _overlayWindow.Dispatcher.BeginInvoke(OpenCommandBar);
        _idleModule.OpenSettingsRequested += () => _overlayWindow.Dispatcher.BeginInvoke(() => _openSettingsAction?.Invoke());
        _idleModule.StartDemoRequested += () => _overlayWindow.Dispatcher.BeginInvoke(StartDemoShowcase);

        _trayController.Initialize(_windowController.Handle, "Aura Island — 120fps Windows Dynamic Island");
        _trayController.ToggleExpandRequested += () => _overlayWindow.Dispatcher.Invoke(ToggleExpandOrShow);
        _trayController.ToggleVisibilityRequested += () => _overlayWindow.Dispatcher.Invoke(ToggleOverlayVisibility);
        _trayController.CommandBarRequested += () => _overlayWindow.Dispatcher.Invoke(() => { EnsureOverlayVisible(); OpenCommandBar(); });
        _trayController.DemoRequested += () => _overlayWindow.Dispatcher.Invoke(() => { EnsureOverlayVisible(); StartDemoShowcase(); });
        _trayController.SettingsRequested += () => _overlayWindow.Dispatcher.Invoke(() => _openSettingsAction?.Invoke());
        _trayController.ExitRequested += () => _overlayWindow.Dispatcher.Invoke(() => _shutdownAction?.Invoke());

        _clipboardBridge.ClipboardCaptured += OnClipboardCaptured;
        _clipboardBridge.Attach(_windowController.Handle);

        _hotkeyManager.HotkeyPressed += OnHotkeyPressed;
        _hotkeyManager.Attach(_windowController.Handle, _settings);

        _canvas.Bind(
            _physics,
            () => _stateMachine.CurrentState,
            () => _settings,
            ResolveAccentColor,
            () => _moduleRegistry.ResolveRenderer(ResolveCurrentModule()),
            () => _privacyService.CurrentStatus,
            () => _telemetryService.Latest,
            GetExpandedTabs,
            () => _agentServer.CurrentState,
            () => _commandService.ActiveTimer);

        _subscriptions.Add(_eventBus.Subscribe<IslandStateChangedEvent>(evt =>
        {
            _overlayWindow?.Dispatcher.BeginInvoke(() =>
            {
                if (evt.NewState != IslandState.Expanded)
                {
                    _foregroundWhenExpanded = IntPtr.Zero;
                    CloseCommandInputOnly();
                    _windowController?.AssertZeroFocusStyles();
                }

                bool isFullscreenHidden = evt.NewState == IslandState.Hidden;
                _spectrumService.SetFullscreenPaused(_isManuallyHidden || isFullscreenHidden || !_settings.EnableVisualizer);

                if (isFullscreenHidden && _settings.FullscreenBehavior == FullscreenBehavior.HideCompletely)
                {
                    _windowController?.SetClickThrough(true);
                }

                bool highFreq = evt.NewState == IslandState.Expanded ||
                                (isFullscreenHidden &&
                                 _settings.FullscreenBehavior == FullscreenBehavior.TranslucentStrip &&
                                 _settings.ShowGameHudInFullscreen);
                _telemetryService.SetHighFrequencyActive(highFreq);

                if (evt.NewState == IslandState.Expanded)
                {
                    IntPtr activeFg = OverlayWindowController.GetCurrentForegroundWindow();
                    _foregroundWhenExpanded = (activeFg != IntPtr.Zero && activeFg != _windowController?.Handle)
                        ? activeFg
                        : _previousForegroundHwnd;
                    _wasAnyMouseButtonDown = GlobalHotkeyManager.IsAnyMouseButtonDown();
                    _wasEscapeKeyDown = GlobalHotkeyManager.IsEscapeKeyDown();
                    _coreAudioService.PublishSessionsChanged();
                }

                ResolveCurrentModule()?.OnStateChanged(evt.PreviousState, evt.NewState);
                ApplyTargetGeometry();
            });
        }));

        _subscriptions.Add(_eventBus.Subscribe<MediaTrackChangedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => { ApplyTargetGeometry(); _canvas?.RequestWakeUp(); })));

        _subscriptions.Add(_eventBus.Subscribe<AudioSpectrumUpdatedEvent>(evt =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.UpdateSpectrum(evt.Bands, evt.HasActiveAudio))));

        _subscriptions.Add(_eventBus.Subscribe<PrivacyIndicatorsChangedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.RequestWakeUp())));

        _subscriptions.Add(_eventBus.Subscribe<SystemTelemetryUpdatedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.InvalidateVisual())));

        _subscriptions.Add(_eventBus.Subscribe<AudioSessionsChangedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.InvalidateVisual())));

        _subscriptions.Add(_eventBus.Subscribe<ClipboardHistoryChangedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.InvalidateVisual())));

        _subscriptions.Add(_eventBus.Subscribe<FileShelfChangedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => { ApplyTargetGeometry(); _canvas?.RequestWakeUp(); })));

        _subscriptions.Add(_eventBus.Subscribe<AgentTelemetryUpdatedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => { ApplyTargetGeometry(); _canvas?.RequestWakeUp(); })));

        _subscriptions.Add(_eventBus.Subscribe<AiStreamUpdatedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.RequestWakeUp())));

        _subscriptions.Add(_eventBus.Subscribe<ActiveTimerUpdatedEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => _canvas?.InvalidateVisual())));

        _subscriptions.Add(_eventBus.Subscribe<UpdateAvailableEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => { ApplyTargetGeometry(); _canvas?.RequestWakeUp(); })));

        _lanDropServer.StateChanged += () =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => { ApplyTargetGeometry(); _canvas?.RequestWakeUp(); });

        _subscriptions.Add(_eventBus.Subscribe<OsdTriggeredEvent>(_ =>
            _overlayWindow?.Dispatcher.BeginInvoke(() => { ApplyTargetGeometry(); _canvas?.RequestWakeUp(); })));

        _subscriptions.Add(_eventBus.Subscribe<SettingsChangedEvent>(evt =>
        {
            _settings = evt.Settings.Clone();
            _database.SaveSettings(_settings);
            _spectrumService.IsEnabled = _settings.EnableVisualizer;
            _targetMonitor = MonitorManager.GetTargetMonitor(_settings.PreferredMonitorDeviceName);
            _telemetryService.SetPreferredMonitor(_settings.PreferredMonitorDeviceName);
            _hotkeyManager.ApplyHotkeys(_settings);
            _lanDropServer.MaxUploadBytes = Math.Clamp(_settings.LanDropMaxFileSizeMb, 1, 2048) * 1024L * 1024L;
            if (!_settings.EnableFileShelf && _lanDropServer.IsRunning)
            {
                _lanDropServer.Stop();
            }

            if (_settings.EnableAgentHub && !_agentServer.IsListening)
            {
                _agentServer.Start();
            }
            else if (!_settings.EnableAgentHub && _agentServer.IsListening)
            {
                _agentServer.Stop();
            }

            RepositionOverlay();
            ApplyTargetGeometry();
            _canvas?.RequestWakeUp();
        }));

        _coreAudioService.Initialize();
        _privacyService.Start();
        _telemetryService.SetPreferredMonitor(_settings.PreferredMonitorDeviceName);
        _telemetryService.Start();
        _lanDropServer.MaxUploadBytes = Math.Clamp(_settings.LanDropMaxFileSizeMb, 1, 2048) * 1024L * 1024L;

        if (_settings.EnableAgentHub)
        {
            _agentServer.Start();
        }

        await _moduleRegistry.InitializeAllAsync(null!, cancellationToken);
        await _mediaService.InitializeAsync(cancellationToken);
        if (_settings.EnableVisualizer)
        {
            _spectrumService.Start();
        }

        ApplyTargetGeometry(snap: true);
        _sensorTimer.Start();

        if (_settings.CheckForUpdatesOnStartup)
        {
            _ = _updateChecker.CheckForUpdatesOnceAsync(_settings.GitHubReleasesRepo, ct: cancellationToken);
        }
    }

    public void StartDemoShowcase() => _demoShowcase.StartDemo();

    public void UpdateSettings(AuraSettings updated)
    {
        _eventBus.Publish(new SettingsChangedEvent(updated.Clone(), DateTimeOffset.UtcNow));
    }

    public void OpenCommandBar()
    {
        _commandBarModule.SetQuery(string.Empty);
        _stateMachine.Expand("command-bar");
        ApplyTargetGeometry();
        _windowController?.SetInteractiveTypingMode(true);
        bool isLight = ThemePalette.Resolve(_settings.Theme, _settings.CustomTheme, ResolveAccentColor()).IsLight;
        _showCommandInput?.Invoke(string.Empty, isLight);
        _canvas?.RequestWakeUp();
    }

    public void HandleCommandBoxFocusLostInsidePill() => CloseCommandInputOnly();

    public void CloseCommandBar()
    {
        CloseCommandInputOnly();
        if (_stateMachine.CurrentState == IslandState.Expanded &&
            string.Equals(_stateMachine.ActiveModuleId, "command-bar", StringComparison.OrdinalIgnoreCase))
        {
            _stateMachine.Collapse();
        }
    }

    private void CloseCommandInputOnly()
    {
        _hideCommandInput?.Invoke();
        bool wasTyping = _windowController?.IsInteractiveTyping == true;
        _windowController?.SetInteractiveTypingMode(false);
        if (wasTyping && _stateMachine.CurrentState == IslandState.Expanded)
        {
            // Re-baseline expanded foreground tracking when returning from typing mode to another tab
            _foregroundWhenExpanded = IntPtr.Zero;
        }
    }

    public void HandleCommandQueryChanged(string query)
    {
        _commandBarModule.SetQuery(query);
        _canvas?.RequestWakeUp();
    }

    public void MoveCommandSelection(int delta)
    {
        _commandBarModule.MoveSelection(delta);
        _canvas?.InvalidateVisual();
    }

    public void ExecuteSelectedCommand()
    {
        _commandBarModule.ActivateSelected();
    }

    private void ExecuteCommandMatch(CommandMatch match)
    {
        CloseCommandInputOnly();

        switch (match.Kind)
        {
            case CommandResultKind.Calculator:
            case CommandResultKind.Conversion:
                _clipboardBridge.SetClipboardTextSilent(match.Payload);
                _stateMachine.Collapse();
                _eventBus.Publish(new OsdTriggeredEvent(OsdKind.Toast, 1f, false, "Copied Result", match.Title, DateTimeOffset.UtcNow));
                break;

            case CommandResultKind.Timer:
                if (string.Equals(match.Payload, "pomodoro", StringComparison.OrdinalIgnoreCase))
                {
                    _commandService.StartTimer(TimeSpan.FromMinutes(25), "Pomodoro");
                }
                else
                {
                    string[] parts = match.Payload.Split('|', 2);
                    if (parts.Length == 2 && int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int secs))
                    {
                        _commandService.StartTimer(TimeSpan.FromSeconds(secs), parts[1]);
                    }
                }
                _stateMachine.Collapse();
                break;

            case CommandResultKind.SystemAction:
                ExecuteSystemCommand(match.Payload);
                _stateMachine.Collapse();
                break;

            case CommandResultKind.AskAi:
                _stateMachine.Expand("ai");
                ApplyTargetGeometry();
                if (!string.IsNullOrWhiteSpace(match.Payload))
                {
                    _aiModule.AskPrompt(match.Payload);
                }
                break;

            case CommandResultKind.LaunchApp:
                CommandBarService.LaunchTarget(match.Payload);
                _stateMachine.Collapse();
                break;
        }
    }

    private void ExecuteSystemCommand(string command)
    {
        switch (command.ToLowerInvariant())
        {
            case "mute":
                _coreAudioService.ToggleMasterMute();
                break;
            case "mic mute":
                _coreAudioService.ToggleGlobalMicMute();
                break;
            case "dark mode":
                AuraSettings next = _settings.Clone();
                next.Theme = next.Theme == IslandThemeMode.FrostedLight
                    ? IslandThemeMode.LiquidGlass
                    : IslandThemeMode.FrostedLight;
                UpdateSettings(next);
                break;
            case "lock":
                SystemActionsHelper.LockWorkstation();
                break;
            case "sleep":
                SystemActionsHelper.SleepSystem();
                break;
        }
    }

    public void HandleExternalDragHover()
    {
        if (!_settings.EnableFileShelf)
        {
            return;
        }

        if (_stateMachine.CurrentState == IslandState.Expanded &&
            string.Equals(ResolveCurrentModule()?.Id, "ai", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        _stateMachine.Expand("file-shelf");
        ApplyTargetGeometry();
    }

    public void HandleFilesDropped(string[] paths)
    {
        // Drop-to-Ask when AI tab is active
        if (_stateMachine.CurrentState == IslandState.Expanded &&
            string.Equals(ResolveCurrentModule()?.Id, "ai", StringComparison.OrdinalIgnoreCase) &&
            paths.Length > 0)
        {
            _aiModule.HandleDroppedFile(paths[0]);
            _canvas?.RequestWakeUp();
            return;
        }

        if (!_settings.EnableFileShelf)
        {
            return;
        }

        _fileShelfService.AddPaths(paths);
        _stateMachine.Expand("file-shelf");
        ApplyTargetGeometry();
    }

    public string? TryGetDragOutFilePath(double hostX, double hostY)
    {
        if (_canvas is null || _stateMachine.CurrentState != IslandState.Expanded)
        {
            return null;
        }

        if (!string.Equals(ResolveCurrentModule()?.Id, "file-shelf", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        SKRect pill = _canvas.CurrentPillRectDip;
        if (!pill.Contains((float)hostX, (float)hostY))
        {
            return null;
        }

        float scale = Math.Max(0.5f, _canvas.CurrentPillScale);
        return _fileShelfModule.GetDragFilePathAt((hostX - pill.Left) / scale, (hostY - pill.Top) / scale);
    }

    public void HandlePointerDown(double hostX, double hostY)
    {
        if (_canvas is null)
        {
            return;
        }

        SKRect pill = _canvas.CurrentPillRectDip;
        if (!pill.Contains((float)hostX, (float)hostY))
        {
            CloseCommandInputOnly();
            if (_stateMachine.CurrentState == IslandState.Expanded)
            {
                _stateMachine.Collapse();
            }
            return;
        }

        _canvas.TriggerButtonPress(hostX, hostY);

        if (_stateMachine.CurrentState == IslandState.Expanded)
        {
            if (_canvas.CloseExpandedHitBoxHostDip is { } closeBounds &&
                closeBounds.Contains((float)hostX, (float)hostY))
            {
                CloseCommandInputOnly();
                _stateMachine.Collapse(forceIdle: true);
                return;
            }

            foreach (IslandSkiaCanvas.ExpandedTabHitBox tab in _canvas.ExpandedTabHitBoxes)
            {
                if (tab.Bounds.Contains((float)hostX, (float)hostY))
                {
                    if (string.Equals(tab.ModuleId, "command-bar", StringComparison.OrdinalIgnoreCase))
                    {
                        OpenCommandBar();
                        return;
                    }

                    CloseCommandInputOnly();
                    _stateMachine.SetActiveModule(tab.ModuleId);
                    IIslandModule? next = ResolveCurrentModule();
                    next?.OnStateChanged(IslandState.Idle, IslandState.Expanded);
                    ApplyTargetGeometry();
                    return;
                }
            }
        }

        IIslandModule? module = ResolveCurrentModule();
        if (module is null)
        {
            _stateMachine.ToggleExpanded();
            return;
        }

        float scale = Math.Max(0.5f, _canvas.CurrentPillScale);
        ModuleInteractionResult res = module.OnPointerDown(
            (hostX - pill.Left) / scale,
            (hostY - pill.Top) / scale,
            pill.Width / scale,
            pill.Height / scale,
            _stateMachine.CurrentState);
        ApplyInteractionResult(module.Id, res);
    }

    public void HandlePointerUp()
    {
        _canvas?.ReleaseButtonPress();
    }

    public void HandleSecondaryPointerDown(double hostX, double hostY)
    {
        if (_canvas is null)
        {
            return;
        }

        SKRect pill = _canvas.CurrentPillRectDip;
        if (!pill.Contains((float)hostX, (float)hostY))
        {
            return;
        }

        IIslandModule? module = ResolveCurrentModule();
        if (module is null)
        {
            return;
        }

        float scale = Math.Max(0.5f, _canvas.CurrentPillScale);
        ModuleInteractionResult res = module.OnSecondaryPointerDown(
            (hostX - pill.Left) / scale,
            (hostY - pill.Top) / scale,
            pill.Width / scale,
            pill.Height / scale,
            _stateMachine.CurrentState);
        if (!res.Handled && _stateMachine.CurrentState == IslandState.Expanded)
        {
            CloseCommandInputOnly();
            _stateMachine.Collapse(forceIdle: true);
            return;
        }
        ApplyInteractionResult(module.Id, res);
    }

    public void HandlePointerMove(double hostX, double hostY)
    {
        if (_canvas is null)
        {
            return;
        }

        SKRect pill = _canvas.CurrentPillRectDip;
        if (pill.Contains((float)hostX, (float)hostY))
        {
            float scale = Math.Max(0.5f, _canvas.CurrentPillScale);
            IIslandModule? module = ResolveCurrentModule();
            if (module is not null)
            {
                ModuleInteractionResult res = module.OnPointerMove(
                    (hostX - pill.Left) / scale,
                    (hostY - pill.Top) / scale,
                    pill.Width / scale,
                    pill.Height / scale,
                    _stateMachine.CurrentState);
                if (res.RequestRedraw)
                {
                    _canvas.InvalidateVisual();
                }
            }
        }
    }

    public void HandleMouseWheel(double hostX, double hostY, int delta)
    {
        if (_canvas is null)
        {
            return;
        }

        SKRect pill = _canvas.CurrentPillRectDip;
        if (!pill.Contains((float)hostX, (float)hostY))
        {
            return;
        }

        if (_stateMachine.CurrentState is IslandState.Idle or IslandState.HoverPeek)
        {
            _coreAudioService.AdjustMasterVolume(delta > 0 ? 0.04f : -0.04f);
            return;
        }

        float scale = Math.Max(0.5f, _canvas.CurrentPillScale);
        ResolveCurrentModule()?.OnMouseWheel(
            (hostX - pill.Left) / scale,
            (hostY - pill.Top) / scale,
            delta,
            pill.Width / scale,
            pill.Height / scale,
            _stateMachine.CurrentState);
        _canvas.RequestWakeUp();
    }

    private void ApplyInteractionResult(string moduleId, ModuleInteractionResult res)
    {
        if (res.RequestExpand)
        {
            _stateMachine.Expand(moduleId);
        }
        else if (res.RequestCollapse)
        {
            _stateMachine.Collapse();
        }
        else if (res.RequestRedraw)
        {
            ApplyTargetGeometry();
            _canvas?.RequestWakeUp();
        }
    }

    private void OnClipboardCaptured(CapturedClipboardPayload payload)
    {
        if (!_settings.EnableClipboardHistory)
        {
            return;
        }

        _clipboardRepository.AddOrBumpEntry(
            payload.Kind,
            payload.TextContent,
            payload.ImagePngBytes,
            payload.PreviewText,
            payload.SourceApp,
            payload.ContentHash);
    }

    private void OnHotkeyPressed(AuraHotkeyAction action)
    {
        switch (action)
        {
            case AuraHotkeyAction.RegionScreenshot:
                LaunchRegionCapture(isOcr: false);
                break;
            case AuraHotkeyAction.RegionOcr:
                LaunchRegionCapture(isOcr: true);
                break;
            case AuraHotkeyAction.ColorPicker:
                LaunchColorPicker();
                break;
            case AuraHotkeyAction.CommandBar:
                OpenCommandBar();
                break;
        }
    }

    private void LaunchRegionCapture(bool isOcr)
    {
        ScreenSnapshot snapshot = ScreenCaptureHelper.CaptureVirtualScreen();
        string label = isOcr ? "Windows Offline OCR" : "Region Screenshot";
        var overlay = new RegionCaptureOverlayWindow(snapshot, label, async pngBytes =>
        {
            if (isOcr)
            {
                string recognized = await ScreenCaptureHelper.RecognizeTextOfflineAsync(pngBytes);
                if (!string.IsNullOrWhiteSpace(recognized))
                {
                    _clipboardBridge.SetClipboardTextSilent(recognized);
                    if (_settings.EnableClipboardHistory)
                    {
                        string preview = recognized.Replace("\r\n", " ").Replace('\n', ' ').Trim();
                        if (preview.Length > 120) preview = preview[..117] + "…";
                        _clipboardRepository.AddOrBumpEntry(
                            ClipboardEntryKind.Text,
                            recognized,
                            null,
                            preview,
                            "AuraOCR",
                            Win32ClipboardBridge.ComputeSha256(Encoding.UTF8.GetBytes(recognized)));
                    }

                    _eventBus.Publish(new OsdTriggeredEvent(
                        OsdKind.Toast, 1f, false, "OCR Text Copied",
                        recognized.Length > 42 ? recognized[..39] + "…" : recognized,
                        DateTimeOffset.UtcNow));
                }
                else
                {
                    _eventBus.Publish(new OsdTriggeredEvent(
                        OsdKind.Toast, 1f, true, "No Text Recognized",
                        "Try selecting a clearer region",
                        DateTimeOffset.UtcNow));
                }
            }
            else
            {
                _clipboardBridge.SetClipboardImageSilent(pngBytes);
                if (_settings.EnableClipboardHistory)
                {
                    _clipboardRepository.AddOrBumpEntry(
                        ClipboardEntryKind.Image,
                        null,
                        pngBytes,
                        "Region Snip",
                        "AuraSnip",
                        Win32ClipboardBridge.ComputeSha256(pngBytes));
                }

                _eventBus.Publish(new OsdTriggeredEvent(
                    OsdKind.Toast, 1f, false, "Screenshot Copied",
                    "Saved to Clipboard History",
                    DateTimeOffset.UtcNow));
            }
        });
        overlay.Show();
    }

    private void LaunchColorPicker()
    {
        ScreenSnapshot snapshot = ScreenCaptureHelper.CaptureVirtualScreen();
        var picker = new ColorPickerOverlayWindow(snapshot, color =>
        {
            string hex = color.ToHex();
            _clipboardBridge.SetClipboardTextSilent(hex);
            if (_settings.EnableClipboardHistory)
            {
                _clipboardRepository.AddOrBumpEntry(
                    ClipboardEntryKind.Text,
                    hex,
                    null,
                    hex,
                    "AuraEyedropper",
                    Win32ClipboardBridge.ComputeSha256(Encoding.UTF8.GetBytes(hex)));
            }

            _eventBus.Publish(new OsdTriggeredEvent(
                OsdKind.ColorSwatch,
                1f,
                false,
                $"Copied {hex}",
                $"RGB({color.R}, {color.G}, {color.B})",
                DateTimeOffset.UtcNow));
        });
        picker.Show();
    }

    private void OnSensorTick(object? sender, EventArgs e)
    {
        if (_isManuallyHidden)
        {
            return;
        }

        DateTimeOffset now = DateTimeOffset.UtcNow;

        if (_windowController is not null)
        {
            IntPtr fg = OverlayWindowController.GetCurrentForegroundWindow();
            if (fg != IntPtr.Zero && fg != _windowController.Handle)
            {
                _previousForegroundHwnd = fg;
            }
        }

        if (HandleExpandedAutoDismiss())
        {
            return;
        }

        _stateMachine.Tick(now);

        if ((now - _lastFullscreenCheck).TotalMilliseconds >= 350 && _windowController is not null)
        {
            _lastFullscreenCheck = now;
            FullscreenCheckResult fs = _fullscreenDetector.Evaluate(_windowController.Handle, _targetMonitor);
            _stateMachine.SetFullscreenSuppressed(fs.IsFullscreen, fs.ForegroundProcessName);

            if (_settings.EnableHardwareOsd)
            {
                _brightnessService.PollAndNotifyIfChanged();
            }
        }

        UpdateCursorProximityAndHitTest();

        if (_canvas is not null)
        {
            bool minuteChanged = now.Minute != _lastClockMinute.Minute || now.Hour != _lastClockMinute.Hour;
            bool playingExpanded = _stateMachine.CurrentState == IslandState.Expanded &&
                                   _mediaService.CurrentTrack.PlaybackState == MediaPlaybackState.Playing;
            bool timerTicking = _commandService.ActiveTimer is not null;
            if (minuteChanged || timerTicking || (playingExpanded && (now - _lastClockMinute).TotalMilliseconds >= 500))
            {
                _lastClockMinute = now;
                _canvas.InvalidateVisual();
            }
        }
    }

    private bool HandleExpandedAutoDismiss()
    {
        if (_stateMachine.CurrentState != IslandState.Expanded || _windowController is null || _canvas is null)
        {
            return false;
        }

        bool anyMouseDown = GlobalHotkeyManager.IsAnyMouseButtonDown();
        bool escDown = GlobalHotkeyManager.IsEscapeKeyDown();

        bool outsideClick = false;
        if (anyMouseDown && !_wasAnyMouseButtonDown && OverlayWindowController.TryGetCursorPosition(out int cx, out int cy))
        {
            double dpi = _targetMonitor.DpiScale > 0 ? _targetMonitor.DpiScale : 1.0;
            double overlayLeftPx = _targetMonitor.LeftPx + ((_targetMonitor.WidthPx - (OverlayWidthDip * dpi)) * 0.5);
            double overlayTopPx = _targetMonitor.TopPx;
            double hostX = (cx - overlayLeftPx) / dpi;
            double hostY = (cy - overlayTopPx) / dpi;

            SKRect pill = _canvas.CurrentPillRectDip;
            if (pill.Width > 2f && !pill.Contains((float)hostX, (float)hostY))
            {
                outsideClick = true;
            }
        }

        IntPtr currentFg = OverlayWindowController.GetCurrentForegroundWindow();
        if (!_windowController.IsInteractiveTyping &&
            currentFg != IntPtr.Zero &&
            currentFg != _windowController.Handle &&
            (_foregroundWhenExpanded == IntPtr.Zero || _foregroundWhenExpanded == _windowController.Handle))
        {
            _foregroundWhenExpanded = currentFg;
        }

        bool windowSwitched = !_windowController.IsInteractiveTyping &&
                              _foregroundWhenExpanded != IntPtr.Zero &&
                              currentFg != IntPtr.Zero &&
                              currentFg != _windowController.Handle &&
                              currentFg != _foregroundWhenExpanded;

        bool escapeTriggered = escDown && !_wasEscapeKeyDown;

        _wasAnyMouseButtonDown = anyMouseDown;
        _wasEscapeKeyDown = escDown;

        if (!outsideClick && !windowSwitched && !escapeTriggered)
        {
            return false;
        }

        CloseCommandInputOnly();
        _stateMachine.OnPointerProximityChanged(isInside: false, isNearby: false);
        _stateMachine.Collapse(forceIdle: true);
        _windowController.SetClickThrough(true);
        return true;
    }

    private void ToggleExpandOrShow()
    {
        if (_isManuallyHidden)
        {
            EnsureOverlayVisible();
        }
        _stateMachine.ToggleExpanded();
    }

    private void ToggleOverlayVisibility()
    {
        if (_isManuallyHidden)
        {
            EnsureOverlayVisible();
            return;
        }

        _isManuallyHidden = true;
        CloseCommandInputOnly();
        _stateMachine.Collapse(forceIdle: true);
        _windowController?.SetClickThrough(true);
        _spectrumService.SetFullscreenPaused(true);
        _overlayWindow?.Hide();
    }

    private void EnsureOverlayVisible()
    {
        if (!_isManuallyHidden)
        {
            return;
        }

        _isManuallyHidden = false;
        _overlayWindow?.Show();
        _windowController?.AssertZeroFocusStyles();
        RepositionOverlay();
        _spectrumService.SetFullscreenPaused(_stateMachine.IsFullscreenSuppressed || !_settings.EnableVisualizer);
        ApplyTargetGeometry(snap: true);
        _canvas?.RequestWakeUp();
    }

    private void UpdateCursorProximityAndHitTest()
    {
        if (_windowController is null || _canvas is null || _overlayWindow is null)
        {
            return;
        }

        if (!OverlayWindowController.TryGetCursorPosition(out int cursorPxX, out int cursorPxY))
        {
            return;
        }

        bool cursorMoved = cursorPxX != _lastCursorPxX || cursorPxY != _lastCursorPxY;
        _lastCursorPxX = cursorPxX;
        _lastCursorPxY = cursorPxY;

        if (!cursorMoved && !_physics.IsAnimating && _stateMachine.CurrentState is IslandState.Idle or IslandState.Hidden)
        {
            return;
        }

        double dpi = _targetMonitor.DpiScale > 0 ? _targetMonitor.DpiScale : 1.0;
        double overlayLeftPx = _targetMonitor.LeftPx + ((_targetMonitor.WidthPx - (OverlayWidthDip * dpi)) * 0.5);
        double overlayTopPx = _targetMonitor.TopPx;

        double hostX = (cursorPxX - overlayLeftPx) / dpi;
        double hostY = (cursorPxY - overlayTopPx) / dpi;

        SKRect pill = _canvas.CurrentPillRectDip;
        bool isInsidePill = pill.Width > 2f && pill.Contains((float)hostX, (float)hostY);

        // Strictly pass through outside pill bounds so browser tabs/address bars never get hijacked
        _windowController.SetClickThrough(!isInsidePill);

        var (isNearby60Px, offsetX, offsetY, stretchX, stretchY) = LiquidGlassRenderer.ComputeFerrofluidPull(pill, hostX, hostY);
        bool isNearby = !_stateMachine.IsFullscreenSuppressed && isNearby60Px;

        _stateMachine.OnPointerProximityChanged(isInsidePill, isNearby);

        if (_settings.EnableFerrofluidHover &&
            isNearby &&
            _stateMachine.CurrentState is IslandState.Idle or IslandState.HoverPeek)
        {
            if (cursorMoved && _physics.SetFerrofluidPull(offsetX, offsetY, stretchX, stretchY))
            {
                _canvas.RequestWakeUp();
            }
        }
        else
        {
            if (_physics.SetFerrofluidPull(0.0, 0.0, 0.0, 0.0))
            {
                _canvas.RequestWakeUp();
            }
        }
    }

    private IReadOnlyList<(string Id, string Label)> GetExpandedTabs()
    {
        return
        [
            _mediaService.CurrentTrack.HasMedia ? ("media", "Media") : ("idle-clock", "Home"),
            ("audio-mixer", "Mixer"),
            ("clipboard", "Clip"),
            ("file-shelf", "Shelf"),
            ("ai", "AI"),
            ("command-bar", "Cmd"),
            ("system-telemetry", "Sys")
        ];
    }

    private void ApplyTargetGeometry(bool snap = false)
    {
        IslandState state = _stateMachine.CurrentState;
        IIslandModule? module = ResolveCurrentModule();
        PillTarget target = (state != IslandState.Hidden ? module?.GetPreferredTarget(state) : null)
                            ?? IslandStateMachine.GetDefaultTarget(state, _settings.FullscreenBehavior, _settings.ShowGameHudInFullscreen);

        if (snap)
        {
            _physics.Snap(target);
        }
        else
        {
            _physics.SetTarget(target);
        }

        _canvas?.RequestWakeUp();
    }

    private IIslandModule? ResolveCurrentModule()
    {
        IslandState state = _stateMachine.CurrentState;
        string? preferred = _stateMachine.ActiveModuleId;

        if (state is IslandState.Idle or IslandState.HoverPeek)
        {
            if (string.Equals(preferred, "audio-mixer", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preferred, "system-telemetry", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preferred, "system-hud", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preferred, "update-banner", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preferred, "clipboard", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preferred, "file-shelf", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(preferred, "ai", StringComparison.OrdinalIgnoreCase) ||
                (string.Equals(preferred, "command-bar", StringComparison.OrdinalIgnoreCase) && _commandService.ActiveTimer is null))
            {
                preferred = null;
            }

            return _moduleRegistry.ResolveActiveModule(preferred, requireActiveContentForPreferred: true);
        }

        // Expanded and LiveActivity selections (Cmd, empty Shelf/Mixer, OSD, Update banner)
        // must always resolve the requested module even when idle/empty.
        return _moduleRegistry.ResolveActiveModule(preferred, requireActiveContentForPreferred: false);
    }

    private RgbColor ResolveAccentColor()
    {
        if (!_settings.CustomTheme.UseDynamicAlbumAccent &&
            IslandThemeProfile.TryParseHexRgb(_settings.CustomTheme.AccentHex, out RgbColor pinned))
        {
            return pinned;
        }

        if (_mediaService.CurrentTrack.HasMedia)
        {
            return _mediaService.CurrentTrack.DominantColor;
        }

        return IslandThemeProfile.TryParseHexRgb(_settings.CustomTheme.AccentHex, out RgbColor fallback)
            ? fallback
            : RgbColor.DefaultAccent;
    }

    private void OnSystemDisplaySettingsChanged(object? sender, EventArgs e)
    {
        _overlayWindow?.Dispatcher.BeginInvoke(OnDisplayOrDpiChanged);
    }

    private void OnDisplayOrDpiChanged()
    {
        _targetMonitor = MonitorManager.GetTargetMonitor(_settings.PreferredMonitorDeviceName);
        _telemetryService.SetPreferredMonitor(_settings.PreferredMonitorDeviceName);
        _lastCursorPxX = int.MinValue;
        _lastCursorPxY = int.MinValue;
        RepositionOverlay();
        _windowController?.AssertZeroFocusStyles();
        ApplyTargetGeometry();
        _canvas?.RequestWakeUp();
    }

    private void OnSystemPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Suspend)
        {
            _spectrumService.SetFullscreenPaused(true);
            return;
        }

        if (e.Mode == PowerModes.Resume)
        {
            _overlayWindow?.Dispatcher.BeginInvoke(async () =>
            {
                _coreAudioService.RebindDevices();
                await _mediaService.RebindAsync();
                _spectrumService.SetFullscreenPaused(_stateMachine.IsFullscreenSuppressed || !_settings.EnableVisualizer);
                _spectrumService.RestartCapture();
                OnDisplayOrDpiChanged();
            });
        }
    }

    private void RepositionOverlay()
    {
        if (_windowController is null || _overlayWindow is null)
        {
            return;
        }

        double dpi = _targetMonitor.DpiScale > 0 ? _targetMonitor.DpiScale : 1.0;
        int wPx = (int)Math.Round(OverlayWidthDip * dpi);
        int hPx = (int)Math.Round(OverlayHeightDip * dpi);
        int xPx = _targetMonitor.LeftPx + ((_targetMonitor.WidthPx - wPx) / 2);
        int yPx = _targetMonitor.TopPx;

        _overlayWindow.Width = OverlayWidthDip;
        _overlayWindow.Height = OverlayHeightDip;
        _windowController.PositionOverlayPhysical(xPx, yPx, wPx, hPx);
    }

    public void Dispose()
    {
        SystemEvents.DisplaySettingsChanged -= OnSystemDisplaySettingsChanged;
        SystemEvents.PowerModeChanged -= OnSystemPowerModeChanged;
        if (_windowController is not null)
        {
            _windowController.DpiChanged -= OnDisplayOrDpiChanged;
        }

        _sensorTimer.Stop();
        foreach (IDisposable sub in _subscriptions)
        {
            sub.Dispose();
        }
        _subscriptions.Clear();
        _demoShowcase.Dispose();
        _updateChecker.Dispose();
        _commandService.Dispose();
        _agentServer.Dispose();
        _hotkeyManager.Dispose();
        _clipboardBridge.Dispose();
        _lanDropServer.Dispose();
        _trayController.Dispose();
        _windowController?.Dispose();
        _privacyService.Dispose();
        _telemetryService.Dispose();
        _coreAudioService.Dispose();
        _mediaService.Dispose();
        _spectrumService.Dispose();
        _canvas?.Dispose();
    }
}
