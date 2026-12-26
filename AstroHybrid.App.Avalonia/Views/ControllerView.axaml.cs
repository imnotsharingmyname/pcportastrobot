using System;
using System.Linq;
using Avalonia.Controls;
using Avalonia.Interactivity;
using AstroHybrid.App.Avalonia.Services;

namespace AstroHybrid.App.Avalonia.Views;

public partial class ControllerView : UserControl, IPageRefresh
{
    private static readonly string[] ControllerLabels =
    {
        "Auto - the controller you press (recommended)",
        "PlayStation (DualSense, DualShock 4)",
        "Xbox",
        "Switch Pro (and compatible pads)",
        "Other / generic",
    };

    private static readonly string[] ControllerValues = { "auto", "ps", "xbox", "switch", "generic" };

    private static readonly string[] PromptLabels = { "PlayStation (Default)", "Xbox" };
    private static readonly string[] CentreShortcuts = { "F9", "Home", "F12", "Insert" };
    private static readonly string[] CentreButtons = { "guide", "touchpad", "back", "start" };

    private static readonly (string Label, int Percent)[] RumbleOptions =
    {
        ("Off", 0),
        ("Almost off (5%)", 5),
        ("Minimal (10%)", 10),
        ("Very light (20%)", 20),
        ("Light (40%)", 40),
        ("Medium (70%, recommended)", 70),
        ("Full (100%)", 100),
        ("Strong (150%)", 150),
        ("Custom...", -1),
    };

    private static readonly string[] TiltModeLabels =
    {
        "Hold View/Back to tilt",
        "Press View/Back to turn tilt on/off",
    };

    private static readonly (string Label, int Percent)[] TiltStrengthOptions =
    {
        ("Very gentle (25%)", 25),
        ("Gentle (50%)", 50),
        ("Reduced (75%)", 75),
        ("Default (100%)", 100),
        ("Strong (150%)", 150),
        ("Very strong (200%)", 200),
    };

    private readonly Backend _backend;
    private readonly AppSettings _settings;
    private bool _loading = true;

    public ControllerView(Backend backend, AppSettings settings)
    {
        InitializeComponent();
        _backend = backend;
        _settings = settings;

        ControllerBox.ItemsSource = ControllerLabels;
        PromptBox.ItemsSource = PromptLabels;
        CentreShortcutBox.ItemsSource = CentreShortcuts;
        CentreButtonBox.ItemsSource = new[] { "Home / PS / Xbox only", "Touchpad press", "Back / View / Create", "Start / Menu / Options" };
        SpeakerVolumeBox.ItemsSource = Enumerable.Range(0, 21).Select(i => $"{i * 5}%").ToArray();
        RumbleBox.ItemsSource = RumbleOptions.Select(option => option.Label).ToArray();
        TiltModeBox.ItemsSource = TiltModeLabels;
        TiltStrengthBox.ItemsSource = TiltStrengthOptions.Select(option => option.Label).ToArray();

        Loaded += (_, _) => RefreshPage();
    }

    public void RefreshPage()
    {
        _loading = true;

        var controllerIndex = Array.IndexOf(ControllerValues, _settings.ControllerPref);
        ControllerBox.SelectedIndex = controllerIndex >= 0 ? controllerIndex : 0;
        PromptBox.SelectedIndex = _settings.ControllerPrompts == 1 ? 1 : 0;
        CentreShortcutBox.SelectedIndex = Math.Max(0, Array.IndexOf(CentreShortcuts, _settings.ControlCentreKey));
        CentreButtonBox.SelectedIndex = Math.Max(0, Array.IndexOf(CentreButtons, _settings.ControlCentreButton));

        var rumbleIndex = Array.FindIndex(RumbleOptions, option => option.Percent == _settings.RumblePercent);
        RumbleBox.SelectedIndex = rumbleIndex >= 0 && _settings.RumblePercent >= 0 ? rumbleIndex : 8;
        RumbleCustomBox.Text = _settings.RumblePercent.ToString();
        RumbleCustomBox.IsEnabled = RumbleBox.SelectedIndex == 8;

        SwitchBoostBox.IsChecked = _settings.RumbleSwitchBoost;
        MotionBox.IsChecked = _settings.PadMotion;
        TiltModeBox.SelectedIndex = _settings.TiltToggle ? 1 : 0;
        var tiltStrengthIndex = Array.FindIndex(TiltStrengthOptions, option => option.Percent == _settings.TiltStrength);
        TiltStrengthBox.SelectedIndex = tiltStrengthIndex >= 0 ? tiltStrengthIndex : 3;
        TiltInvertXBox.IsChecked = _settings.TiltInvertX;
        TiltInvertYBox.IsChecked = _settings.TiltInvertY;
        DsSpeakerBox.IsChecked = _settings.DsWirelessSpeaker;
        SpeakerVolumeBox.SelectedIndex = (Math.Clamp(_settings.DsSpeakerVolume, 0, 100) + 2) / 5;
        DsHapticsBox.IsChecked = _settings.DsWirelessHaptics;

        _loading = false;

        RefreshControllers(null, null);
    }

    private void OnCommitted(object? sender, SelectionChangedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        RumbleCustomBox.IsEnabled = RumbleBox.SelectedIndex == 8;
        Save();
    }

    private void OnCheckCommitted(object? sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        Save();
    }

    private void OnCustomRumble(object? sender, RoutedEventArgs e)
    {
        if (_loading)
        {
            return;
        }

        Save();
    }

    private void Save()
    {
        if (ControllerBox.SelectedIndex >= 0)
        {
            _settings.ControllerPref = ControllerValues[ControllerBox.SelectedIndex];
        }
        _settings.ControllerPrompts = PromptBox.SelectedIndex == 1 ? 1 : 0;
        if (CentreShortcutBox.SelectedIndex >= 0) _settings.ControlCentreKey = CentreShortcuts[CentreShortcutBox.SelectedIndex];
        if (CentreButtonBox.SelectedIndex >= 0) _settings.ControlCentreButton = CentreButtons[CentreButtonBox.SelectedIndex];

        if (RumbleBox.SelectedIndex >= 0 && RumbleBox.SelectedIndex != 8)
        {
            _settings.RumblePercent = RumbleOptions[RumbleBox.SelectedIndex].Percent;
        }
        else if (int.TryParse(RumbleCustomBox.Text, out var custom))
        {
            _settings.RumblePercent = Math.Clamp(custom, 0, 200);
        }

        _settings.RumbleSwitchBoost = SwitchBoostBox.IsChecked == true;
        _settings.PadMotion = MotionBox.IsChecked == true;
        _settings.TiltToggle = TiltModeBox.SelectedIndex == 1;
        if (TiltStrengthBox.SelectedIndex >= 0 && TiltStrengthBox.SelectedIndex < TiltStrengthOptions.Length)
        {
            _settings.TiltStrength = TiltStrengthOptions[TiltStrengthBox.SelectedIndex].Percent;
        }
        _settings.TiltInvertX = TiltInvertXBox.IsChecked == true;
        _settings.TiltInvertY = TiltInvertYBox.IsChecked == true;
        _settings.DsWirelessSpeaker = DsSpeakerBox.IsChecked == true;
        if (SpeakerVolumeBox.SelectedIndex >= 0) _settings.DsSpeakerVolume = SpeakerVolumeBox.SelectedIndex * 5;
        _settings.DsWirelessHaptics = DsHapticsBox.IsChecked == true;

        _backend.SaveSettings(_settings);
        _backend.SetStatus("Settings saved");
    }

    private void RefreshControllers(object? sender, RoutedEventArgs? e)
    {
        var pads = _backend.DetectGamePads();
        PadList.ItemsSource = pads;
        EmptyText.IsVisible = pads.Count == 0;
    }
}
