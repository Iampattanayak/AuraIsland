using AuraIsland.Core.State;

namespace AuraIsland.Core.Models;

public sealed class AuraSettings
{
    public IslandThemeMode Theme { get; set; } = IslandThemeMode.LiquidGlass;
    public IslandThemeProfile CustomTheme { get; set; } = ThemePresets.LiquidGlass;
    public FullscreenBehavior FullscreenBehavior { get; set; } = FullscreenBehavior.TranslucentStrip;
    public string PreferredMonitorDeviceName { get; set; } = string.Empty; // Empty = Primary monitor
    public double TopMarginDip { get; set; } = 8.0;
    public int MaxRefreshRateHz { get; set; } = 120;
    public bool EnableFerrofluidHover { get; set; } = true;
    public bool EnableVisualizer { get; set; } = true;
    public bool EnableSyncedLyrics { get; set; } = true;
    public bool EnableLiveActivityOnTrackChange { get; set; } = true;
    public bool EnablePrivacyDots { get; set; } = true;
    public bool EnableHardwareOsd { get; set; } = true;
    public bool ShowGameHudInFullscreen { get; set; } = true;
    public bool EnableClipboardHistory { get; set; } = true;
    public bool EnableFileShelf { get; set; } = true;
    public int LanDropMaxFileSizeMb { get; set; } = 100;
    public double PillScale { get; set; } = 1.0;
    public AiProviderKind SelectedAiProvider { get; set; } = AiProviderKind.Ollama;
    public string AiModelName { get; set; } = "llama3.2";
    public string OllamaEndpoint { get; set; } = "http://localhost:11434";
    public string SnipHotkey { get; set; } = "Ctrl+Alt+S";
    public string OcrHotkey { get; set; } = "Ctrl+Alt+O";
    public string ColorPickerHotkey { get; set; } = "Ctrl+Alt+C";
    public string CommandBarHotkey { get; set; } = "Ctrl+Alt+Space";
    public bool EnableAgentHub { get; set; } = true;
    public bool CheckForUpdatesOnStartup { get; set; } = true;
    public string GitHubReleasesRepo { get; set; } = "iampattanayak/AuraIsland";
    public bool StartWithWindows { get; set; } = false;
    public bool OnboardingCompleted { get; set; } = false;

    public AuraSettings Clone() => new()
    {
        Theme = Theme,
        CustomTheme = CustomTheme.Sanitize(),
        FullscreenBehavior = FullscreenBehavior,
        PreferredMonitorDeviceName = PreferredMonitorDeviceName,
        TopMarginDip = TopMarginDip,
        MaxRefreshRateHz = MaxRefreshRateHz,
        EnableFerrofluidHover = EnableFerrofluidHover,
        EnableVisualizer = EnableVisualizer,
        EnableSyncedLyrics = EnableSyncedLyrics,
        EnableLiveActivityOnTrackChange = EnableLiveActivityOnTrackChange,
        EnablePrivacyDots = EnablePrivacyDots,
        EnableHardwareOsd = EnableHardwareOsd,
        ShowGameHudInFullscreen = ShowGameHudInFullscreen,
        EnableClipboardHistory = EnableClipboardHistory,
        EnableFileShelf = EnableFileShelf,
        LanDropMaxFileSizeMb = LanDropMaxFileSizeMb,
        PillScale = PillScale,
        SelectedAiProvider = SelectedAiProvider,
        AiModelName = AiModelName,
        OllamaEndpoint = OllamaEndpoint,
        SnipHotkey = SnipHotkey,
        OcrHotkey = OcrHotkey,
        ColorPickerHotkey = ColorPickerHotkey,
        CommandBarHotkey = CommandBarHotkey,
        EnableAgentHub = EnableAgentHub,
        CheckForUpdatesOnStartup = CheckForUpdatesOnStartup,
        GitHubReleasesRepo = GitHubReleasesRepo,
        StartWithWindows = StartWithWindows,
        OnboardingCompleted = OnboardingCompleted
    };
}
