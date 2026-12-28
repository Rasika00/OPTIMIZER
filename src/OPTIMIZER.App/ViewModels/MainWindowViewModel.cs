using System;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OPTIMIZER.App.Themes;
using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Hardware;
using OPTIMIZER.Core.Models;
using OPTIMIZER.Core.Session;
using OPTIMIZER.Core.System;

namespace OPTIMIZER.App.ViewModels;

public enum NavSection
{
    Dashboard,
    MyGames,
    ChangesLog,
    SettingsAbout
}

public sealed record ThemeOption(string Id, string DisplayName, string Description);

public sealed partial class GameItemViewModel : ObservableObject
{
    private readonly Action _onChanged;
    private bool _initializing;

    public GameEntry Model { get; }

    public string Id => Model.Id;
    public string Name => Model.Name;
    public string ExecutableName => Model.ExecutableName;
    public string ExecutablePath => Model.ExecutablePath;
    public string LauncherSource => Model.LauncherSource;
    public string Monogram => string.IsNullOrWhiteSpace(Name) ? "G" : Name[..1].ToUpperInvariant();

    public string EngineBadge => Model.Engine switch
    {
        GameEngine.UnrealEngine5 => "Unreal Engine 5",
        GameEngine.UnrealEngine4 => "Unreal Engine 4",
        GameEngine.Unity => "Unity",
        GameEngine.CryEngine => "CryEngine",
        _ => "PC Game"
    };

    public string ConfigStatusText => Model.DetectedConfigFiles.Count > 0
        ? $"{Model.DetectedConfigFiles.Count} config file(s) found"
        : "No INI config found (System Boost only)";

    public string ConfigDirectoryTooltip => string.IsNullOrWhiteSpace(Model.ConfigDirectory)
        ? Model.ExecutablePath
        : Model.ConfigDirectory;

    [ObservableProperty]
    private OptimizationTier _currentTier;

    [ObservableProperty]
    private int _targetFps;

    [ObservableProperty]
    private bool _enableMagpieUpscaling;

    [ObservableProperty]
    private bool _hasBackup;

    [ObservableProperty]
    private string _resolutionScaleBadge = "Auto";

    [ObservableProperty]
    private string _resolutionScaleShortText = "80%";

    [ObservableProperty]
    private double _resolutionScaleProgress = 0.80;

    [ObservableProperty]
    private string _tierShortCode = "LOW";

    [ObservableProperty]
    private string _targetFpsText = "30";

    [ObservableProperty]
    private string _lastTelemetryBadge = "No telemetry yet";

    public GameItemViewModel(GameEntry model, Action onChanged)
    {
        Model = model;
        _onChanged = onChanged;

        _initializing = true;
        _currentTier = model.CurrentTier;
        _targetFps = model.TargetFps is 30 or 60 ? model.TargetFps : 30;
        _enableMagpieUpscaling = model.EnableMagpieUpscaling;
        _hasBackup = model.HasBackup;
        RefreshBadges();
        _initializing = false;
    }

    public void RefreshBadges()
    {
        HasBackup = Model.HasBackup;
        CurrentTier = Model.CurrentTier;
        TargetFps = Model.TargetFps is 30 or 60 ? Model.TargetFps : 30;
        int scalePct = Model.CustomResolutionScalePercent ?? Model.CurrentTier switch
        {
            OptimizationTier.Balanced => 100,
            OptimizationTier.Low => 80,
            OptimizationTier.UltraLow => 65,
            OptimizationTier.Potato => 50,
            _ => 80
        };
        ResolutionScaleBadge = $"{scalePct}% scale";
        ResolutionScaleShortText = $"{scalePct}%";
        ResolutionScaleProgress = Math.Clamp(scalePct / 100.0, 0.1, 1.0);
        TargetFpsText = TargetFps.ToString();
        TierShortCode = Model.CurrentTier switch
        {
            OptimizationTier.Balanced => "BAL",
            OptimizationTier.Low => "LOW",
            OptimizationTier.UltraLow => "ULO",
            OptimizationTier.Potato => "POT",
            _ => "LOW"
        };

        LastTelemetryBadge = Model.LastAverageFps > 0
            ? $"Last: {Model.LastAverageFps:F1} FPS avg • {Model.LastOnePercentLowFps:F1} 1% low"
            : "Not benchmarked yet";
    }

    partial void OnCurrentTierChanged(OptimizationTier value)
    {
        if (_initializing) return;
        Model.CurrentTier = value;
        Model.CustomResolutionScalePercent = null;
        RefreshBadges();
        _onChanged();
    }

    partial void OnTargetFpsChanged(int value)
    {
        if (_initializing) return;
        Model.TargetFps = value;
        TargetFpsText = value.ToString();
        _onChanged();
    }

    partial void OnEnableMagpieUpscalingChanged(bool value)
    {
        if (_initializing) return;
        Model.EnableMagpieUpscaling = value;
        _onChanged();
    }
}

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly OptimizationCoordinator _coordinator;
    private readonly GameLibraryScanner _scanner = new();
    private AppPreferences _prefs;
    private bool _loadingPrefs;

    public OptimizationTier[] AvailableTiers { get; } = Enum.GetValues<OptimizationTier>();
    public int[] AvailableTargetFps { get; } = { 30, 60 };
    public ThemeOption[] AvailableThemes { get; } =
    {
        new(ThemeManager.HydraHud, "HYDRA HUD // Tactical", "Deep obsidian-charcoal, coral vermilion & sage-cream telemetry HUD"),
        new(ThemeManager.ModernDark, "MODERN DARK // Classic", "Smooth rounded dark gaming interface with cyan & emerald accents")
    };

    public ObservableCollection<GameItemViewModel> Games { get; } = new();

    [ObservableProperty]
    private GameItemViewModel? _selectedGame;

    [ObservableProperty]
    private NavSection _activeSection = NavSection.Dashboard;

    [ObservableProperty]
    private bool _isDashboardSelected = true;

    [ObservableProperty]
    private bool _isMyGamesSelected;

    [ObservableProperty]
    private bool _isChangesLogSelected;

    [ObservableProperty]
    private bool _isSettingsSelected;

    [ObservableProperty]
    private string _pageTitle = "Dashboard";

    [ObservableProperty]
    private string _pageSubtitle = "Hardware-aware one-click game optimization & real DXGI telemetry";

    // Hardware profile display
    [ObservableProperty] private string _gpuName = "Detecting...";
    [ObservableProperty] private string _vramSummary = string.Empty;
    [ObservableProperty] private string _cpuSummary = string.Empty;
    [ObservableProperty] private string _ramSummary = string.Empty;
    [ObservableProperty] private string _hardwareTierName = string.Empty;
    [ObservableProperty] private string _recommendedBaselineText = string.Empty;
    [ObservableProperty] private string _hagsStatusText = string.Empty;
    [ObservableProperty] private string _gameModeStatusText = string.Empty;
    [ObservableProperty] private string _ownMemoryText = string.Empty;
    [ObservableProperty] private string _ownMemoryMbBadge = "0 MB";
    [ObservableProperty] private double _ownMemoryRatio = 0.2;
    [ObservableProperty] private double _ramUsedRatio = 0.5;
    [ObservableProperty] private double _vramRatio = 0.4;
    [ObservableProperty] private double _cpuCoreRatio = 0.5;
    [ObservableProperty] private string _vramGbBadge = "0G";
    [ObservableProperty] private string _cpuCoreCountBadge = "0C";
    [ObservableProperty] private string _ramFreeBadge = "0G";
    [ObservableProperty] private string _hardwareTierCode = "T2";
    [ObservableProperty] private string _gameCountText = "00";

    // Session & telemetry state
    [ObservableProperty] private bool _isBusy;
    [ObservableProperty] private bool _isGameRunning;
    [ObservableProperty] private string _statusBannerText = "READY // SELECT A GAME AND CLICK OPTIMIZE & LAUNCH";
    [ObservableProperty] private string _telemetryAvgFps = "—";
    [ObservableProperty] private string _telemetryOnePercentLow = "—";
    [ObservableProperty] private double _telemetryAvgFpsValue;
    [ObservableProperty] private double _telemetryOnePercentLowValue;
    [ObservableProperty] private double _telemetryGaugeMax = 120.0;
    [ObservableProperty] private double _telemetryTargetFps = 60.0;
    [ObservableProperty] private string _telemetryVerdict = "Run a game via 'Optimize & Launch' to measure real DXGI FPS & 1% Lows.";
    [ObservableProperty] private string _changesLogContent = string.Empty;

    // Theme selection
    [ObservableProperty] private ThemeOption _selectedTheme = null!;
    [ObservableProperty] private string _themeToggleLabel = "HUD: HYDRA";

    // Preferences bindings
    [ObservableProperty] private bool _prefSwitchPowerPlan = true;
    [ObservableProperty] private bool _prefEnableGameMode = true;
    [ObservableProperty] private bool _prefBoostPriority = true;
    [ObservableProperty] private bool _prefAutoStepDown = true;
    [ObservableProperty] private bool _prefLaunchViaStoreClient = true;
    [ObservableProperty] private bool _prefMagpieMinimized = true;
    [ObservableProperty] private bool _prefMagpieAutoClose = true;

    public bool HasNoGames => Games.Count == 0;
    public bool HasSelectedGame => SelectedGame != null;
    public string MagpieStatusBadge => _coordinator.SystemOptimizer.IsMagpieAvailable
        ? "Magpie v0.13 Sidecar Ready"
        : "Magpie Sidecar Not Found";

    public MainWindowViewModel(OptimizationCoordinator coordinator)
    {
        _coordinator = coordinator;
        _prefs = _coordinator.ConfigManager.LoadPreferences();

        _coordinator.SessionStateChanged += msg =>
        {
            Application.Current?.Dispatcher.InvokeAsync(() =>
            {
                StatusBannerText = msg;
                IsGameRunning = _coordinator.IsGameRunning;
                UpdateOwnMemoryReadout();
            });
        };

        Games.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasNoGames));

        LoadHardwareSummary();
        LoadPreferencesIntoUi();
        LoadGames();
        RefreshChangesLog();
        UpdateOwnMemoryReadout();
    }

    private void LoadHardwareSummary()
    {
        var hw = _coordinator.Hardware;
        GpuName = hw.GpuName;
        VramSummary = hw.IsIntegratedGpu
            ? $"Integrated GPU • {hw.DedicatedVramGb:F1} GB dedicated / {hw.SharedMemoryGb:F1} GB shared"
            : $"{hw.DedicatedVramGb:F1} GB Dedicated VRAM";
        CpuSummary = $"{hw.CpuName} ({hw.PhysicalCores}C / {hw.LogicalProcessors}T @ {hw.CpuMaxClockMhz / 1000.0:F2} GHz)";
        RamSummary = $"{hw.AvailableRamGb:F1} GB free of {hw.TotalRamGb:F1} GB RAM";
        HardwareTierName = hw.TierDisplayName;
        RecommendedBaselineText = $"Baseline: {hw.RecommendedOptimizationTier} @ {hw.RecommendedTargetFps} FPS";
        HagsStatusText = !hw.IsHagsSupported ? "HAGS: Not Supported" : hw.IsHagsEnabled ? "HAGS: Enabled" : "HAGS: Disabled";
        GameModeStatusText = hw.IsGameModeEnabled ? "Game Mode: Enabled" : "Game Mode: Disabled";

        double effectiveVram = hw.IsIntegratedGpu ? Math.Max(hw.DedicatedVramGb, hw.SharedMemoryGb * 0.5) : hw.DedicatedVramGb;
        VramRatio = Math.Clamp(effectiveVram / 12.0, 0.12, 1.0);
        VramGbBadge = $"{hw.DedicatedVramGb:F1}G";
        CpuCoreRatio = Math.Clamp(hw.PhysicalCores / 16.0, 0.15, 1.0);
        CpuCoreCountBadge = $"{hw.PhysicalCores}C";
        RamUsedRatio = hw.TotalRamGb > 0 ? Math.Clamp((hw.TotalRamGb - hw.AvailableRamGb) / hw.TotalRamGb, 0.08, 1.0) : 0.5;
        RamFreeBadge = $"{hw.AvailableRamGb:F0}G";
        HardwareTierCode = hw.Tier switch
        {
            HardwareTier.IntegratedLowEnd => "T1",
            HardwareTier.LowEnd => "T2",
            HardwareTier.MidRange => "T3",
            HardwareTier.HighEnd => "T4",
            _ => "T0"
        };
        TelemetryTargetFps = SelectedGame?.TargetFps ?? hw.RecommendedTargetFps;
    }

    private void LoadPreferencesIntoUi()
    {
        _loadingPrefs = true;
        PrefSwitchPowerPlan = _prefs.SwitchPowerPlan;
        PrefEnableGameMode = _prefs.EnableWindowsGameMode;
        PrefBoostPriority = _prefs.BoostGamePriority;
        PrefAutoStepDown = _prefs.AutoStepDownOnLowFps;
        PrefLaunchViaStoreClient = _prefs.LaunchViaStoreClientWhenAvailable;
        PrefMagpieMinimized = _prefs.MagpieLaunchMinimized;
        PrefMagpieAutoClose = _prefs.MagpieAutoCloseOnExit;
        SelectedTheme = AvailableThemes.FirstOrDefault(t =>
            string.Equals(t.Id, _prefs.ThemeName, StringComparison.OrdinalIgnoreCase)) ?? AvailableThemes[0];
        ThemeToggleLabel = SelectedTheme.Id == ThemeManager.HydraHud ? "HUD: HYDRA" : "HUD: CLASSIC";
        _loadingPrefs = false;
    }

    private void SavePreferences()
    {
        if (_loadingPrefs) return;
        _prefs.SwitchPowerPlan = PrefSwitchPowerPlan;
        _prefs.EnableWindowsGameMode = PrefEnableGameMode;
        _prefs.BoostGamePriority = PrefBoostPriority;
        _prefs.AutoStepDownOnLowFps = PrefAutoStepDown;
        _prefs.LaunchViaStoreClientWhenAvailable = PrefLaunchViaStoreClient;
        _prefs.MagpieLaunchMinimized = PrefMagpieMinimized;
        _prefs.MagpieAutoCloseOnExit = PrefMagpieAutoClose;
        _prefs.ThemeName = SelectedTheme?.Id ?? ThemeManager.HydraHud;
        _coordinator.ConfigManager.SavePreferences(_prefs);
    }

    partial void OnSelectedThemeChanged(ThemeOption value)
    {
        if (value == null) return;
        ThemeToggleLabel = value.Id == ThemeManager.HydraHud ? "HUD: HYDRA" : "HUD: CLASSIC";
        if (_loadingPrefs) return;
        ThemeManager.ApplyTheme(value.Id);
        SavePreferences();
        StatusBannerText = $"INTERFACE THEME SWITCHED // {value.DisplayName}";
    }

    [RelayCommand]
    private void ToggleTheme()
    {
        SelectedTheme = SelectedTheme?.Id == ThemeManager.HydraHud ? AvailableThemes[1] : AvailableThemes[0];
    }

    partial void OnPrefSwitchPowerPlanChanged(bool value) => SavePreferences();
    partial void OnPrefEnableGameModeChanged(bool value) => SavePreferences();
    partial void OnPrefBoostPriorityChanged(bool value) => SavePreferences();
    partial void OnPrefAutoStepDownChanged(bool value) => SavePreferences();
    partial void OnPrefLaunchViaStoreClientChanged(bool value) => SavePreferences();
    partial void OnPrefMagpieMinimizedChanged(bool value) => SavePreferences();
    partial void OnPrefMagpieAutoCloseChanged(bool value) => SavePreferences();

    partial void OnSelectedGameChanged(GameItemViewModel? value)
    {
        OnPropertyChanged(nameof(HasSelectedGame));
        TelemetryTargetFps = value?.TargetFps ?? _coordinator.Hardware.RecommendedTargetFps;
        if (value != null && value.Model.LastAverageFps > 0)
        {
            UpdateTelemetryReadout(value.Model.LastAverageFps, value.Model.LastOnePercentLowFps);
        }
        else
        {
            TelemetryAvgFps = "—";
            TelemetryOnePercentLow = "—";
            TelemetryAvgFpsValue = 0;
            TelemetryOnePercentLowValue = 0;
        }
    }

    private void UpdateTelemetryReadout(double avgFps, double onePercentLow)
    {
        TelemetryAvgFpsValue = avgFps;
        TelemetryOnePercentLowValue = onePercentLow;
        TelemetryAvgFps = $"{avgFps:F1}";
        TelemetryOnePercentLow = $"{onePercentLow:F1}";
        TelemetryGaugeMax = Math.Max(120.0, Math.Ceiling(Math.Max(avgFps, TelemetryTargetFps) / 30.0) * 30.0);
    }

    private void LoadGames()
    {
        Games.Clear();
        var saved = _coordinator.ConfigManager.LoadGames();
        foreach (var g in saved)
        {
            _coordinator.ConfigManager.InspectGame(g);
            Games.Add(new GameItemViewModel(g, PersistGames));
        }

        OnPropertyChanged(nameof(HasNoGames));
        GameCountText = Games.Count.ToString("D2");
        SelectedGame = Games.FirstOrDefault();
    }

    private void PersistGames()
    {
        GameCountText = Games.Count.ToString("D2");
        if (SelectedGame != null)
            TelemetryTargetFps = SelectedGame.TargetFps;
        _coordinator.ConfigManager.SaveGames(Games.Select(g => g.Model));
    }

    private void UpdateOwnMemoryReadout()
    {
        double mb = SystemOptimizer.GetOwnWorkingSetMb();
        OwnMemoryText = $"OPTIMIZER RAM: {mb:F1} MB";
        OwnMemoryMbBadge = $"{mb:F0} MB";
        OwnMemoryRatio = Math.Clamp(mb / 50.0, 0.08, 1.0);
    }

    [RelayCommand]
    public void Navigate(NavSection section)
    {
        ActiveSection = section;
        IsDashboardSelected = section == NavSection.Dashboard;
        IsMyGamesSelected = section == NavSection.MyGames;
        IsChangesLogSelected = section == NavSection.ChangesLog;
        IsSettingsSelected = section == NavSection.SettingsAbout;

        switch (section)
        {
            case NavSection.Dashboard:
                PageTitle = "Dashboard";
                PageSubtitle = "Hardware-aware one-click game optimization & real DXGI telemetry";
                UpdateOwnMemoryReadout();
                break;
            case NavSection.MyGames:
                PageTitle = "My Games";
                PageSubtitle = "Auto-detected & manual games with engine detection, INI tuning, and restore";
                break;
            case NavSection.ChangesLog:
                PageTitle = "Changes Log";
                PageSubtitle = "Complete audit trail of every config modification, backup, and telemetry session";
                RefreshChangesLog();
                break;
            case NavSection.SettingsAbout:
                PageTitle = "Settings & About";
                PageSubtitle = "System optimization controls, hardware flags, and OPTIMIZER by HMR Priyanath";
                UpdateOwnMemoryReadout();
                break;
        }
    }

    [RelayCommand]
    private void AddGameExecutable()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Select Game Executable (.exe)",
            Filter = "Game Executables (*.exe)|*.exe|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() != true)
            return;

        if (Games.Any(g => string.Equals(g.ExecutablePath, dialog.FileName, StringComparison.OrdinalIgnoreCase)))
        {
            SelectedGame = Games.First(g => string.Equals(g.ExecutablePath, dialog.FileName, StringComparison.OrdinalIgnoreCase));
            StatusBannerText = $"'{SelectedGame.Name}' is already in your library.";
            return;
        }

        var entry = _coordinator.ConfigManager.CreateFromExecutable(dialog.FileName, _coordinator.Hardware, "Manual");
        var vm = new GameItemViewModel(entry, PersistGames);
        Games.Insert(0, vm);
        SelectedGame = vm;
        PersistGames();
        OnPropertyChanged(nameof(HasNoGames));

        StatusBannerText = $"Added '{entry.Name}' ({vm.EngineBadge}) — {vm.ConfigStatusText}.";
    }

    [RelayCommand]
    private async Task AutoScanGamesAsync()
    {
        if (IsBusy) return;
        IsBusy = true;
        StatusBannerText = "Scanning Steam, Epic Games, and Xbox libraries...";
        try
        {
            var scanned = await Task.Run(() => _scanner.ScanInstalledGames());
            int added = 0;
            bool metadataUpdated = false;

            foreach (var g in scanned)
            {
                var existing = Games.FirstOrDefault(e =>
                    string.Equals(e.Id, g.Id, StringComparison.OrdinalIgnoreCase) ||
                    (!string.IsNullOrWhiteSpace(g.ExecutablePath) &&
                     string.Equals(e.ExecutablePath, g.ExecutablePath, StringComparison.OrdinalIgnoreCase)));

                if (existing != null)
                {
                    // Backfill launcher URI / AppId metadata for games saved in earlier versions
                    if (string.IsNullOrWhiteSpace(existing.Model.LaunchUri) && !string.IsNullOrWhiteSpace(g.LaunchUri))
                    {
                        existing.Model.LaunchUri = g.LaunchUri;
                        existing.Model.LauncherAppId ??= g.LauncherAppId;
                        metadataUpdated = true;
                    }
                    continue;
                }

                g.CurrentTier = _coordinator.Hardware.RecommendedOptimizationTier;
                g.TargetFps = _coordinator.Hardware.RecommendedTargetFps;
                _coordinator.ConfigManager.InspectGame(g);
                Games.Add(new GameItemViewModel(g, PersistGames));
                added++;
            }

            if (added > 0 || metadataUpdated)
            {
                PersistGames();
                OnPropertyChanged(nameof(HasNoGames));
                SelectedGame ??= Games.FirstOrDefault();
            }

            StatusBannerText = added > 0
                ? $"Found and added {added} installed game(s)."
                : metadataUpdated
                    ? "Library scan complete — updated store launcher URIs for existing games."
                    : "Library scan complete — no new games found. Use 'Add Game (.exe)' for any other game.";
        }
        finally
        {
            IsBusy = false;
            UpdateOwnMemoryReadout();
        }
    }

    [RelayCommand]
    private void RemoveGame(GameItemViewModel? item)
    {
        if (item == null) return;
        Games.Remove(item);
        if (ReferenceEquals(SelectedGame, item))
            SelectedGame = Games.FirstOrDefault();
        PersistGames();
        OnPropertyChanged(nameof(HasNoGames));
    }

    [RelayCommand]
    private async Task OptimizeAndLaunchAsync(GameItemViewModel? target)
    {
        var gameVm = target ?? SelectedGame;
        if (gameVm == null || IsBusy || IsGameRunning)
            return;

        SelectedGame = gameVm;
        IsBusy = true;
        IsGameRunning = true;
        StatusBannerText = $"Optimizing '{gameVm.Name}' ({gameVm.CurrentTier}) & launching...";

        try
        {
            var result = await _coordinator.OptimizeAndLaunchAsync(
                gameVm.Model,
                _prefs,
                updated => Application.Current?.Dispatcher.Invoke(() =>
                {
                    gameVm.RefreshBadges();
                    PersistGames();
                }));

            gameVm.RefreshBadges();
            PersistGames();

            if (result.Telemetry != null && result.Telemetry.TotalFrames > 0)
            {
                UpdateTelemetryReadout(result.Telemetry.AverageFps, result.Telemetry.OnePercentLowFps);
            }

            if (result.Recommendation != null)
                TelemetryVerdict = result.Recommendation.Reason;

            StatusBannerText = result.StatusMessage;
            RefreshChangesLog();
        }
        finally
        {
            IsBusy = false;
            IsGameRunning = false;
            UpdateOwnMemoryReadout();
        }
    }

    [RelayCommand]
    private void ApplyConfigOnly(GameItemViewModel? target)
    {
        var gameVm = target ?? SelectedGame;
        if (gameVm == null || IsBusy) return;

        var changes = _coordinator.ApplyConfigOnly(gameVm.Model);
        gameVm.RefreshBadges();
        PersistGames();
        RefreshChangesLog();

        StatusBannerText = changes.Count > 0
            ? $"Applied {changes.Count} config change(s) to '{gameVm.Name}' ({gameVm.CurrentTier}). Backup saved."
            : $"'{gameVm.Name}' config already matches {gameVm.CurrentTier} (or no editable INI found).";
    }

    [RelayCommand]
    private void OptimizeDeeper(GameItemViewModel? target)
    {
        var gameVm = target ?? SelectedGame;
        if (gameVm == null || IsBusy) return;

        var (newTier, newScale, changes) = _coordinator.OptimizeDeeper(gameVm.Model);
        gameVm.RefreshBadges();
        PersistGames();
        RefreshChangesLog();

        StatusBannerText = $"Stepped '{gameVm.Name}' down to {newTier} ({newScale}% resolution scale) — {changes.Count} setting(s) updated in changes.log.";
    }

    [RelayCommand]
    private void RestoreDefaults(GameItemViewModel? target)
    {
        var gameVm = target ?? SelectedGame;
        if (gameVm == null || IsBusy) return;

        int restored = _coordinator.RestoreDefaults(gameVm.Model);
        gameVm.RefreshBadges();
        PersistGames();
        RefreshChangesLog();

        StatusBannerText = restored > 0
            ? $"Restored {restored} original config file(s) for '{gameVm.Name}' and reverted Windows Power Plan."
            : $"Reverted Windows Power Plan. No config backup existed yet for '{gameVm.Name}'.";
    }

    [RelayCommand]
    private void RefreshChangesLog()
    {
        ChangesLogContent = _coordinator.Logger.ReadRecent(300);
    }

    [RelayCommand]
    private void OpenChangesLogFile()
    {
        OpenShellPath(_coordinator.Logger.LogFilePath);
    }

    [RelayCommand]
    private void OpenBackupsFolder()
    {
        Directory.CreateDirectory(_coordinator.ConfigManager.BackupsDirectory);
        OpenShellPath(_coordinator.ConfigManager.BackupsDirectory);
    }

    [RelayCommand]
    private void OpenMagpieUi()
    {
        var path = _coordinator.SystemOptimizer.MagpieExecutablePath;
        if (File.Exists(path))
            OpenShellPath(path);
        else
            StatusBannerText = $"Magpie.exe not found at {path}";
    }

    [RelayCommand]
    private void RefreshHardware()
    {
        _coordinator.RefreshHardwareProfile();
        LoadHardwareSummary();
        UpdateOwnMemoryReadout();
        StatusBannerText = "Hardware profile refreshed via DXGI / Win32.";
    }

    private static void OpenShellPath(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = true });
        }
        catch { }
    }
}
