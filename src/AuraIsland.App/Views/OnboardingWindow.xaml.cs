using System.Windows;
using AuraIsland.App.Coordination;
using AuraIsland.Core.Models;
using AuraIsland.Native.Power;
using AuraIsland.Native.Windowing;
using AuraIsland.Services.AgentHub;
using AuraIsland.Services.Security;

namespace AuraIsland.App.Views;

/// <summary>
/// Minimal 3-step first-run onboarding card (Autostart, Media/HUD permissions, Optional AI/Agent hooks).
/// </summary>
public partial class OnboardingWindow : Window
{
    private readonly IslandCoordinator _coordinator;
    private readonly DpapiSecretStore _secretStore;
    private int _step = 1;

    public OnboardingWindow(IslandCoordinator coordinator, DpapiSecretStore secretStore)
    {
        _coordinator = coordinator;
        _secretStore = secretStore;
        InitializeComponent();
        SourceInitialized += (_, _) => OverlayWindowController.EnableDarkTitleBar(this);
        UpdateStepUi();
    }

    private void UpdateStepUi()
    {
        StepBadge.Text = $"STEP {_step} OF 3";
        Step1Panel.Visibility = _step == 1 ? Visibility.Visible : Visibility.Collapsed;
        Step2Panel.Visibility = _step == 2 ? Visibility.Visible : Visibility.Collapsed;
        Step3Panel.Visibility = _step == 3 ? Visibility.Visible : Visibility.Collapsed;
        BackBtn.Visibility = _step > 1 ? Visibility.Visible : Visibility.Collapsed;
        NextBtn.Content = _step == 3 ? "Finish Setup" : "Continue";

        switch (_step)
        {
            case 1:
                StepTitle.Text = "Launch Preferences";
                StepSubtitle.Text = "Choose whether Aura Island should open automatically when you sign in.";
                break;
            case 2:
                StepTitle.Text = "Media, Privacy & Alerts";
                StepSubtitle.Text = "Pick which live system and media indicators appear on your screen.";
                break;
            case 3:
                StepTitle.Text = "Shortcuts & Developer Tools";
                StepSubtitle.Text = "Connect local Claude Code telemetry or jump straight in with global hotkeys.";
                break;
        }
    }

    private void OnBackClick(object sender, RoutedEventArgs e)
    {
        if (_step > 1)
        {
            _step--;
            UpdateStepUi();
        }
    }

    private void OnNextClick(object sender, RoutedEventArgs e)
    {
        if (_step < 3)
        {
            _step++;
            UpdateStepUi();
            return;
        }

        AuraSettings updated = _coordinator.Settings.Clone();
        updated.StartWithWindows = AutostartCheck.IsChecked == true;
        updated.EnableSyncedLyrics = MediaLyricsCheck.IsChecked == true;
        updated.EnablePrivacyDots = PrivacyDotsCheck.IsChecked == true;
        updated.EnableHardwareOsd = OsdCheck.IsChecked == true;
        updated.OnboardingCompleted = true;

        if (updated.StartWithWindows)
        {
            SystemActionsHelper.SetStartWithWindows(true, Environment.ProcessPath);
        }
        if (ConnectClaudeCheck.IsChecked == true)
        {
            ClaudeHookInstaller.Connect(ipcToken: _secretStore.GetOrCreateAgentIpcToken());
        }

        _coordinator.UpdateSettings(updated);
        Close();
    }

    private void OnSkipClick(object sender, RoutedEventArgs e)
    {
        AuraSettings updated = _coordinator.Settings.Clone();
        updated.OnboardingCompleted = true;
        _coordinator.UpdateSettings(updated);
        Close();
    }
}
