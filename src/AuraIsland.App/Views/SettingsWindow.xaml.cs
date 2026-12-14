using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AuraIsland.App.Coordination;
using AuraIsland.Core.Models;
using AuraIsland.Core.State;
using AuraIsland.Native.Monitors;
using AuraIsland.Native.Power;
using AuraIsland.Native.Windowing;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.AI;
using AuraIsland.Services.Security;
using AuraIsland.Services.Storage;

namespace AuraIsland.App.Views;

public partial class SettingsWindow : Window
{
    private readonly IslandCoordinator _coordinator;
    private readonly DpapiSecretStore _secretStore;
    private readonly UniversalAiService _aiService;
    private readonly List<MonitorDescriptor> _monitors;
    private bool _initializing = true;

    public SettingsWindow(
        IslandCoordinator coordinator,
        DpapiSecretStore secretStore,
        UniversalAiService aiService)
    {
        _coordinator = coordinator;
        _secretStore = secretStore;
        _aiService = aiService;
        _monitors = MonitorManager.GetMonitors().ToList();
        InitializeComponent();
        SourceInitialized += (_, _) => OverlayWindowController.EnableDarkTitleBar(this);
        LoadValues();
        _initializing = false;
    }

    private void LoadValues()
    {
        AuraSettings s = _coordinator.Settings;

        var presetNames = ThemePresets.All.Select(p => p.Name).Append("Custom").ToList();
        ThemePresetCombo.ItemsSource = presetNames;
        ApplyThemeProfileToUi(s.CustomTheme);

        PillScaleSlider.Value = Math.Clamp(s.PillScale, 0.8, 1.5);
        ScaleLabel.Text = $"{(int)Math.Round(PillScaleSlider.Value * 100)}%";

        TopMarginSlider.Value = Math.Clamp(s.TopMarginDip, 0, 32);
        TopMarginLabel.Text = $"{(int)Math.Round(TopMarginSlider.Value)} DIP";

        UpdateLivePillPreview(s.CustomTheme, s.PillScale, s.TopMarginDip);

        FullscreenCombo.ItemsSource = Enum.GetValues<FullscreenBehavior>();
        FullscreenCombo.SelectedItem = s.FullscreenBehavior;

        var monitorItems = new List<string> { "Primary Monitor (Default)" };
        monitorItems.AddRange(_monitors.Select(m => $"{m.DeviceName} ({m.WidthPx}x{m.HeightPx})"));
        MonitorCombo.ItemsSource = monitorItems;

        int selectedIdx = 0;
        if (!string.IsNullOrWhiteSpace(s.PreferredMonitorDeviceName))
        {
            int idx = _monitors.FindIndex(m => string.Equals(m.DeviceName, s.PreferredMonitorDeviceName, StringComparison.OrdinalIgnoreCase));
            if (idx >= 0) selectedIdx = idx + 1;
        }
        MonitorCombo.SelectedIndex = selectedIdx;

        FerrofluidCheck.IsChecked = s.EnableFerrofluidHover;
        VisualizerCheck.IsChecked = s.EnableVisualizer;
        LyricsCheck.IsChecked = s.EnableSyncedLyrics;
        LiveActivityCheck.IsChecked = s.EnableLiveActivityOnTrackChange;
        PrivacyDotsCheck.IsChecked = s.EnablePrivacyDots;
        HardwareOsdCheck.IsChecked = s.EnableHardwareOsd;
        GameHudCheck.IsChecked = s.ShowGameHudInFullscreen;
        ClipboardHistoryCheck.IsChecked = s.EnableClipboardHistory;
        FileShelfCheck.IsChecked = s.EnableFileShelf;
        LanMaxSizeBox.Text = s.LanDropMaxFileSizeMb.ToString();
        AutostartCheck.IsChecked = s.StartWithWindows;
        AutoUpdateCheck.IsChecked = s.CheckForUpdatesOnStartup;
        AgentHubCheck.IsChecked = s.EnableAgentHub;

        CommandHotkeyBox.Text = s.CommandBarHotkey;
        SnipHotkeyBox.Text = s.SnipHotkey;
        OcrHotkeyBox.Text = s.OcrHotkey;
        ColorHotkeyBox.Text = s.ColorPickerHotkey;

        AiProviderCombo.ItemsSource = Enum.GetValues<AiProviderKind>();
        AiProviderCombo.SelectedItem = s.SelectedAiProvider;
        AiModelBox.Text = s.AiModelName;
        OllamaEndpointBox.Text = s.OllamaEndpoint;

        RefreshSecretAndHookStatus(s.SelectedAiProvider);
    }

    private void ApplyThemeProfileToUi(IslandThemeProfile profile)
    {
        bool prevInit = _initializing;
        _initializing = true;

        IslandThemeProfile? matchingPreset = ThemePresets.All.FirstOrDefault(p =>
            string.Equals(p.Name, profile.Name, StringComparison.OrdinalIgnoreCase));
        ThemePresetCombo.SelectedItem = matchingPreset?.Name ?? "Custom";
        ThemeBgHexBox.Text = profile.BackgroundHex;
        ThemeAccentHexBox.Text = profile.AccentHex;
        GlassOpacitySlider.Value = Math.Clamp(profile.GlassOpacity, 0.45, 1.0);
        OpacityLabel.Text = $"{(int)Math.Round(GlassOpacitySlider.Value * 100)}%";
        CornerRadiusSlider.Value = Math.Clamp(profile.CornerRadiusScale, 0.60, 1.35);
        RadiusScaleLabel.Text = $"{(int)Math.Round(CornerRadiusSlider.Value * 100)}%";
        DynamicAlbumAccentCheck.IsChecked = profile.UseDynamicAlbumAccent;

        _initializing = prevInit;
    }

    private void RefreshSecretAndHookStatus(AiProviderKind provider)
    {
        if (provider == AiProviderKind.Ollama)
        {
            ApiKeyStatusText.Text = "Local Ollama runs offline — no API key required.";
        }
        else
        {
            ApiKeyStatusText.Text = _secretStore.HasApiKey(provider)
                ? $"Encrypted API key stored via Windows DPAPI for {provider}."
                : $"No API key stored yet for {provider}.";
        }

        bool connected = ClaudeHookInstaller.IsConnected();
        ClaudeHookStatusText.Text = connected
            ? "Claude Code hooks active (http://127.0.0.1:47890/event)."
            : "Claude Code hooks not connected.";
    }

    private void OnPresetChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || ThemePresetCombo.SelectedItem is not string presetName) return;

        IslandThemeProfile? preset = ThemePresets.All.FirstOrDefault(p =>
            string.Equals(p.Name, presetName, StringComparison.OrdinalIgnoreCase));
        if (preset is null) return;

        ApplyThemeProfileToUi(preset);
        AuraSettings updated = _coordinator.Settings.Clone();
        updated.Theme = preset.BaseMode;
        updated.CustomTheme = preset;
        _coordinator.UpdateSettings(updated);
        UpdateLivePillPreview(preset, updated.PillScale, updated.TopMarginDip);
        ThemeCodeStatusText.Text = $"Applied preset '{preset.Name}'.";
    }

    private void OnThemeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing) return;
        OpacityLabel.Text = $"{(int)Math.Round(GlassOpacitySlider.Value * 100)}%";
        RadiusScaleLabel.Text = $"{(int)Math.Round(CornerRadiusSlider.Value * 100)}%";
        CommitSettings();
    }

    private void OnThemeStudioBlur(object sender, RoutedEventArgs e)
    {
        if (!_initializing) CommitSettings();
    }

    private void OnCopyThemeCodeClick(object sender, RoutedEventArgs e)
    {
        string code = ThemeCodeSerializer.Export(_coordinator.Settings.CustomTheme);
        Clipboard.SetText(code);
        ThemeCodeStatusText.Text = "Copied aura-theme: code to clipboard!";
    }

    private void OnImportThemeCodeClick(object sender, RoutedEventArgs e)
    {
        if (!ThemeCodeSerializer.TryImport(ImportThemeCodeBox.Text, out IslandThemeProfile? imported, out string? error) || imported is null)
        {
            ThemeCodeStatusText.Text = error ?? "Invalid theme code.";
            return;
        }

        ApplyThemeProfileToUi(imported);
        AuraSettings updated = _coordinator.Settings.Clone();
        updated.Theme = imported.BaseMode;
        updated.CustomTheme = imported;
        _coordinator.UpdateSettings(updated);
        UpdateLivePillPreview(imported, updated.PillScale, updated.TopMarginDip);
        ThemeCodeStatusText.Text = $"Imported theme '{imported.Name}'!";
    }

    private void OnScaleSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing || ScaleLabel is null) return;
        ScaleLabel.Text = $"{(int)Math.Round(e.NewValue * 100)}%";
        CommitSettings();
    }

    private void OnTopMarginSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_initializing || TopMarginLabel is null) return;
        TopMarginLabel.Text = $"{(int)Math.Round(e.NewValue)} DIP";
        CommitSettings();
    }

    private void OnSettingChanged(object sender, RoutedEventArgs e)
    {
        if (_initializing) return;
        CommitSettings();
    }

    private void OnAiProviderChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_initializing || AiProviderCombo.SelectedItem is not AiProviderKind provider) return;

        AiModelBox.Text = provider switch
        {
            AiProviderKind.Ollama => "llama3.2",
            AiProviderKind.Gemini => "gemini-2.5-flash",
            AiProviderKind.OpenAI => "gpt-4o-mini",
            AiProviderKind.Claude => "claude-sonnet-4-5",
            AiProviderKind.Groq => "llama-3.3-70b-versatile",
            AiProviderKind.OpenRouter => "openai/gpt-4o-mini",
            _ => AiModelBox.Text
        };

        RefreshSecretAndHookStatus(provider);
        CommitSettings();
    }

    private void OnAiConfigBlur(object sender, RoutedEventArgs e)
    {
        if (!_initializing) CommitSettings();
    }

    private async void OnDetectOllamaClick(object sender, RoutedEventArgs e)
    {
        DetectOllamaBtn.IsEnabled = false;
        try
        {
            IReadOnlyList<string> models = await _aiService.DetectOllamaModelsAsync(OllamaEndpointBox.Text);
            if (models.Count > 0)
            {
                AiModelBox.Text = models[0];
                CommitSettings();
                ApiKeyStatusText.Text = $"Detected {models.Count} Ollama model(s): {string.Join(", ", models.Take(4))}";
            }
            else
            {
                ApiKeyStatusText.Text = "No local Ollama models detected on endpoint.";
            }
        }
        finally
        {
            DetectOllamaBtn.IsEnabled = true;
        }
    }

    private void OnSaveApiKeyClick(object sender, RoutedEventArgs e)
    {
        if (AiProviderCombo.SelectedItem is AiProviderKind provider)
        {
            _secretStore.SaveApiKey(provider, ApiKeyBox.Password);
            ApiKeyBox.Password = string.Empty;
            RefreshSecretAndHookStatus(provider);
        }
    }

    private void OnConnectClaudeClick(object sender, RoutedEventArgs e)
    {
        ClaudeHookInstaller.Connect(ipcToken: _secretStore.GetOrCreateAgentIpcToken());
        RefreshSecretAndHookStatus((AiProviderKind)(AiProviderCombo.SelectedItem ?? AiProviderKind.Ollama));
    }

    private void OnDisconnectClaudeClick(object sender, RoutedEventArgs e)
    {
        ClaudeHookInstaller.DisconnectAndRestore();
        RefreshSecretAndHookStatus((AiProviderKind)(AiProviderCombo.SelectedItem ?? AiProviderKind.Ollama));
    }

    private void OnCopyAgentTokenClick(object sender, RoutedEventArgs e)
    {
        string token = _secretStore.GetOrCreateAgentIpcToken();
        Clipboard.SetText(token);
        ClaudeHookStatusText.Text = "Copied X-Aura-Token to clipboard for local agent hooks.";
    }

    private void OnLanMaxSizeBlur(object sender, RoutedEventArgs e)
    {
        if (!_initializing) CommitSettings();
    }

    private void OnLaunchDemoClick(object sender, RoutedEventArgs e)
    {
        _coordinator.StartDemoShowcase();
    }

    private void OnCleanUninstallClick(object sender, RoutedEventArgs e)
    {
        bool deleteData = DeleteUserDataCheck.IsChecked == true;
        MessageBoxResult confirm = MessageBox.Show(
            "This will remove Aura Island's Windows autostart entry, restore ~/.claude/settings.json if backed up" +
            (deleteData ? ", delete %APPDATA%\\AuraIsland and %LOCALAPPDATA%\\AuraIsland" : "") +
            ", and exit Aura Island. Continue?",
            "Uninstall / Reset Aura Island",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        _coordinator.Dispose();
        CleanUninstallService.ExecuteCleanReset(
            deleteUserData: deleteData,
            removeAutostartAction: () => SystemActionsHelper.SetStartWithWindows(false, null));

        MessageBox.Show("Aura Island cleanup complete. You can now delete AuraIsland.exe if uninstalling.", "Aura Island", MessageBoxButton.OK, MessageBoxImage.Information);
        Application.Current.Shutdown();
    }

    private void OnHotkeyBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        if (sender is not TextBox box) return;

        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            return;
        }

        var parts = new List<string>();
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) parts.Add("Ctrl");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Alt)) parts.Add("Alt");
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) parts.Add("Shift");
        if (parts.Count == 0) return;

        parts.Add(key.ToString());
        box.Text = string.Join("+", parts);
        CommitSettings();
    }

    private void CommitSettings()
    {
        AuraSettings updated = _coordinator.Settings.Clone();

        IslandThemeProfile currentProfile = updated.CustomTheme;
        updated.CustomTheme = new IslandThemeProfile(
            ThemePresetCombo.SelectedItem as string ?? currentProfile.Name,
            currentProfile.BaseMode,
            ThemeBgHexBox.Text,
            ThemeAccentHexBox.Text,
            currentProfile.BorderHex,
            GlassOpacitySlider.Value,
            CornerRadiusSlider.Value,
            DynamicAlbumAccentCheck.IsChecked == true).Sanitize();
        updated.Theme = updated.CustomTheme.BaseMode;

        if (FullscreenCombo.SelectedItem is FullscreenBehavior fs) updated.FullscreenBehavior = fs;
        updated.PillScale = Math.Clamp(PillScaleSlider.Value, 0.8, 1.5);
        updated.TopMarginDip = Math.Clamp(TopMarginSlider.Value, 0.0, 32.0);

        int monIdx = MonitorCombo.SelectedIndex;
        updated.PreferredMonitorDeviceName = monIdx > 0 && monIdx - 1 < _monitors.Count
            ? _monitors[monIdx - 1].DeviceName
            : string.Empty;

        updated.EnableFerrofluidHover = FerrofluidCheck.IsChecked == true;
        updated.EnableVisualizer = VisualizerCheck.IsChecked == true;
        updated.EnableSyncedLyrics = LyricsCheck.IsChecked == true;
        updated.EnableLiveActivityOnTrackChange = LiveActivityCheck.IsChecked == true;
        updated.EnablePrivacyDots = PrivacyDotsCheck.IsChecked == true;
        updated.EnableHardwareOsd = HardwareOsdCheck.IsChecked == true;
        updated.ShowGameHudInFullscreen = GameHudCheck.IsChecked == true;
        updated.EnableClipboardHistory = ClipboardHistoryCheck.IsChecked == true;
        updated.EnableFileShelf = FileShelfCheck.IsChecked == true;
        if (int.TryParse(LanMaxSizeBox.Text, out int maxMb))
        {
            updated.LanDropMaxFileSizeMb = Math.Clamp(maxMb, 1, 2048);
        }
        LanMaxSizeBox.Text = updated.LanDropMaxFileSizeMb.ToString();
        updated.EnableAgentHub = AgentHubCheck.IsChecked == true;
        updated.CheckForUpdatesOnStartup = AutoUpdateCheck.IsChecked == true;

        bool autostart = AutostartCheck.IsChecked == true;
        if (autostart != updated.StartWithWindows)
        {
            updated.StartWithWindows = autostart;
            SystemActionsHelper.SetStartWithWindows(autostart, Environment.ProcessPath);
        }

        if (AiProviderCombo.SelectedItem is AiProviderKind provider) updated.SelectedAiProvider = provider;
        if (!string.IsNullOrWhiteSpace(AiModelBox.Text)) updated.AiModelName = AiModelBox.Text.Trim();
        string endpointCandidate = OllamaEndpointBox.Text.Trim();
        if (Uri.TryCreate(endpointCandidate, UriKind.Absolute, out Uri? epUri) &&
            (epUri.Scheme == Uri.UriSchemeHttp || epUri.Scheme == Uri.UriSchemeHttps))
        {
            updated.OllamaEndpoint = endpointCandidate;
        }
        else
        {
            OllamaEndpointBox.Text = updated.OllamaEndpoint;
        }

        updated.CommandBarHotkey = CommandHotkeyBox.Text;
        updated.SnipHotkey = SnipHotkeyBox.Text;
        updated.OcrHotkey = OcrHotkeyBox.Text;
        updated.ColorPickerHotkey = ColorHotkeyBox.Text;

        _coordinator.UpdateSettings(updated);
        UpdateLivePillPreview(updated.CustomTheme, updated.PillScale, updated.TopMarginDip);
    }

    private void UpdateLivePillPreview(IslandThemeProfile profile, double pillScale, double topMarginDip)
    {
        if (PreviewPillBorder is null)
        {
            return;
        }

        RgbColor bg = IslandThemeProfile.TryParseHexRgb(profile.BackgroundHex, out RgbColor parsedBg)
            ? parsedBg
            : new RgbColor(12, 14, 22);
        RgbColor accent = IslandThemeProfile.TryParseHexRgb(profile.AccentHex, out RgbColor parsedAccent)
            ? parsedAccent
            : RgbColor.DefaultAccent;

        byte alpha = (byte)Math.Clamp((int)Math.Round(profile.GlassOpacity * 255.0), 40, 255);
        double luminance = (0.2126 * bg.R + 0.7152 * bg.G + 0.0722 * bg.B) / 255.0;
        bool isLight = luminance > 0.56 || profile.BaseMode == IslandThemeMode.FrostedLight;

        var accentBrush = new SolidColorBrush(Color.FromRgb(accent.R, accent.G, accent.B));
        PreviewPillBorder.Background = new SolidColorBrush(Color.FromArgb(alpha, bg.R, bg.G, bg.B));
        PreviewPillBorder.BorderBrush = new SolidColorBrush(isLight
            ? Color.FromArgb(90, 15, 23, 42)
            : Color.FromArgb(72, 255, 255, 255));
        PreviewPillBorder.CornerRadius = new CornerRadius(Math.Clamp(17.0 * profile.CornerRadiusScale, 6.0, 22.0));

        double visualScale = Math.Clamp(pillScale * 0.85, 0.68, 1.18);
        PreviewPillScale.ScaleX = visualScale;
        PreviewPillScale.ScaleY = visualScale;

        double previewTop = Math.Clamp(topMarginDip * 0.65, 2.0, 20.0);
        PreviewPillBorder.Margin = new Thickness(0, previewTop, 0, 0);
        PreviewPillGlow.Margin = new Thickness(0, previewTop + 2.0, 0, 0);
        PreviewPillGlow.Background = accentBrush;

        PreviewPillDot.Fill = accentBrush;
        PreviewBar1.Background = accentBrush;
        PreviewBar2.Background = accentBrush;
        PreviewBar3.Background = accentBrush;

        PreviewPillText.Foreground = new SolidColorBrush(isLight
            ? Color.FromRgb(15, 23, 42)
            : Color.FromRgb(246, 248, 255));
        PreviewPillText.Text = $"Aura Island  •  {profile.Name}";
    }
}
