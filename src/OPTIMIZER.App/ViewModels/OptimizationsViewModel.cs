using System.Diagnostics;
using System.IO;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OPTIMIZER.App.Services;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Optimization;

namespace OPTIMIZER.App.ViewModels;

public sealed partial class OptimizationsViewModel : ObservableObject
{
    private readonly ServiceRegistry _services;
    private bool _loading;

    // Global system optimization defaults (stored on default GameProfile)
    [ObservableProperty]
    private bool _switchPowerPlan = true;

    [ObservableProperty]
    private bool _boostProcessPriority = true;

    [ObservableProperty]
    private bool _suppressServices = true;

    [ObservableProperty]
    private bool _enableEfficiencyMode = true;

    [ObservableProperty]
    private bool _setTimerResolution;

    [ObservableProperty]
    private bool _pinGameCores;

    // Global Magpie FSR Upscaler defaults
    [ObservableProperty]
    private bool _defaultEnableMagpieUpscaling;

    [ObservableProperty]
    private bool _magpieLaunchMinimized = true;

    [ObservableProperty]
    private bool _magpieAutoCloseOnExit = true;

    [ObservableProperty]
    private string _magpieBinaryStatus = "Ready";

    [ObservableProperty]
    private string _magpieBinaryPath = string.Empty;

    [ObservableProperty]
    private bool _isMagpieBinaryFound;

    public OptimizationsViewModel(ServiceRegistry services)
    {
        _services = services;
        LoadFromStore();
    }

    public void LoadFromStore()
    {
        _loading = true;
        try
        {
            var profile = _services.ProfileMgr?.GetDefaultProfile() ?? Core.Profiles.GameProfile.CreateDefault();
            var settings = SettingsManager.Load();

            SwitchPowerPlan = profile.SwitchPowerPlan;
            BoostProcessPriority = profile.BoostProcessPriority;
            SuppressServices = profile.SuppressServices;
            EnableEfficiencyMode = profile.EnableEfficiencyMode;
            SetTimerResolution = profile.SetTimerResolution;
            PinGameCores = profile.PinGameCores;

            DefaultEnableMagpieUpscaling = profile.EnableMagpieUpscaling || settings.DefaultEnableMagpieUpscaling;
            MagpieLaunchMinimized = settings.MagpieLaunchMinimized;
            MagpieAutoCloseOnExit = settings.MagpieAutoCloseOnExit;

            var magpie = _services.MagpieUpscaler ?? new MagpieUpscalerOptimization();
            IsMagpieBinaryFound = magpie.IsAvailable;
            MagpieBinaryPath = magpie.MagpieExecutablePath;
            MagpieBinaryStatus = MagpieUpscalerOptimization.IsRunning()
                ? "Running in background"
                : IsMagpieBinaryFound
                    ? "Bundled & Ready (Magpie v0.13.0)"
                    : "Not found in tools\\Magpie\\Magpie.exe";
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnSwitchPowerPlanChanged(bool value) => SaveDefaultProfile();
    partial void OnBoostProcessPriorityChanged(bool value) => SaveDefaultProfile();
    partial void OnSuppressServicesChanged(bool value) => SaveDefaultProfile();
    partial void OnEnableEfficiencyModeChanged(bool value) => SaveDefaultProfile();
    partial void OnSetTimerResolutionChanged(bool value) => SaveDefaultProfile();
    partial void OnPinGameCoresChanged(bool value) => SaveDefaultProfile();

    partial void OnDefaultEnableMagpieUpscalingChanged(bool value)
    {
        if (_loading) return;
        SaveDefaultProfile();
        SaveSettings();
    }

    partial void OnMagpieLaunchMinimizedChanged(bool value) => SaveSettings();
    partial void OnMagpieAutoCloseOnExitChanged(bool value) => SaveSettings();

    private void SaveDefaultProfile()
    {
        if (_loading || _services.ProfileMgr == null) return;
        try
        {
            var profile = _services.ProfileMgr.GetDefaultProfile();
            profile.SwitchPowerPlan = SwitchPowerPlan;
            profile.BoostProcessPriority = BoostProcessPriority;
            profile.SuppressServices = SuppressServices;
            profile.EnableEfficiencyMode = EnableEfficiencyMode;
            profile.SetTimerResolution = SetTimerResolution;
            profile.PinGameCores = PinGameCores;
            profile.EnableMagpieUpscaling = DefaultEnableMagpieUpscaling;
            _services.ProfileMgr.SaveProfile(profile);
        }
        catch
        {
            // Logged internally by ProfileManager
        }
    }

    private void SaveSettings()
    {
        if (_loading) return;
        try
        {
            SettingsManager.Update(s =>
            {
                s.DefaultEnableMagpieUpscaling = DefaultEnableMagpieUpscaling;
                s.MagpieLaunchMinimized = MagpieLaunchMinimized;
                s.MagpieAutoCloseOnExit = MagpieAutoCloseOnExit;
            });
        }
        catch
        {
            // Logged internally by SettingsManager
        }
    }

    [RelayCommand]
    private void OpenMagpieUi()
    {
        var magpie = _services.MagpieUpscaler ?? new MagpieUpscalerOptimization();
        if (!magpie.IsAvailable)
        {
            MessageBox.Show(
                $"Magpie.exe was not found at:\n{magpie.MagpieExecutablePath}",
                "OPTIMIZER — Magpie Sidecar",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = magpie.MagpieExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(magpie.MagpieExecutablePath) ?? string.Empty,
                UseShellExecute = true
            });
        }
        catch
        {
            // Non-fatal
        }
    }
}
