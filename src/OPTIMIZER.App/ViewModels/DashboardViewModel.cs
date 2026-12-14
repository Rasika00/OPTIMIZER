using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OPTIMIZER.App.Services;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Monitoring;
using OPTIMIZER.Core.Optimization;

namespace OPTIMIZER.App.ViewModels;

public sealed partial class OptimizationModuleRow : ObservableObject
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Description { get; init; } = string.Empty;

    [ObservableProperty]
    private string _statusText = "Standby";

    [ObservableProperty]
    private string _statusKind = "Idle"; // Active | Standby | Off | Unavailable
}

public sealed partial class DashboardViewModel : ObservableObject, IDisposable
{
    private readonly ServiceRegistry _services;
    private readonly DispatcherTimer _pollTimer;
    private bool _isLoading;
    private bool _disposed;

    [ObservableProperty]
    private string _statusHeadline = "IDLE — Monitoring for games";

    [ObservableProperty]
    private string _statusSubtitle = "Launch any game from your library to automatically apply system boost and Magpie FSR upscaling.";

    [ObservableProperty]
    private string _statusState = "Idle"; // Idle | Active | Paused

    [ObservableProperty]
    private bool _isBoosting;

    [ObservableProperty]
    private bool _isAutoMonitorEnabled = true;

    [ObservableProperty]
    private bool _isDefaultMagpieEnabled;

    [ObservableProperty]
    private string _activeBoostsSummary = "0 / 0";

    [ObservableProperty]
    private string _magpieStatusText = "Checking...";

    [ObservableProperty]
    private string _magpieStatusSubtext = "tools\\Magpie\\Magpie.exe";

    [ObservableProperty]
    private string _libraryCountText = "0";

    [ObservableProperty]
    private string _librarySubtext = "0 with Magpie FSR";

    [ObservableProperty]
    private string _systemMetricsText = "—";

    [ObservableProperty]
    private string _systemMetricsSubtext = "CPU • RAM";

    [ObservableProperty]
    private bool _isBusy;

    public ObservableCollection<OptimizationModuleRow> Modules { get; } = new();

    public DashboardViewModel(ServiceRegistry services)
    {
        _services = services;

        // Poll gently only while idle and visible; while a game is active, polling stops completely
        // so OPTIMIZER uses ~0% CPU and does zero disk/process enumeration during gameplay.
        _pollTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _pollTimer.Tick += (_, _) =>
        {
            var win = Application.Current?.MainWindow;
            if (win is { IsVisible: true, WindowState: not WindowState.Minimized } &&
                !(_services.Orchestrator?.IsOptimizing ?? false))
            {
                RefreshState();
            }
        };

        if (_services.PerfMon != null)
        {
            _services.PerfMon.SampleUpdated += OnPerformanceSample;
            if (!_services.PerfMon.IsMonitoring)
                _services.PerfMon.Start();
        }

        if (_services.Engine != null)
        {
            _services.Engine.ActivationCompleted += OnEngineChanged;
            _services.Engine.DeactivationCompleted += OnEngineChanged;
            _services.Engine.OptimizationApplied += OnEngineChanged;
            _services.Engine.OptimizationReverted += OnEngineChanged;
        }

        if (_services.Detector != null)
        {
            _services.Detector.GameStarted += OnEngineChanged;
            _services.Detector.GameStopped += OnEngineChanged;
            _services.Detector.AllGamesStopped += OnEngineChanged;
        }

        RefreshState();
        _pollTimer.Start();
    }

    partial void OnIsAutoMonitorEnabledChanged(bool value)
    {
        if (_isLoading) return;
        _ = SetAutoMonitoringAsync(value);
    }

    partial void OnIsDefaultMagpieEnabledChanged(bool value)
    {
        if (_isLoading) return;
        try
        {
            var profileMgr = _services.ProfileMgr;
            if (profileMgr != null)
            {
                var def = profileMgr.GetDefaultProfile();
                def.EnableMagpieUpscaling = value;
                profileMgr.SaveProfile(def);
            }
            SettingsManager.Update(s => s.DefaultEnableMagpieUpscaling = value);
            RefreshState();
        }
        catch
        {
            // Non-fatal
        }
    }

    private async Task SetAutoMonitoringAsync(bool enabled)
    {
        if (_services.Orchestrator == null) return;
        try
        {
            IsBusy = true;
            if (enabled)
                await _services.Orchestrator.ResumeAsync();
            else
                await _services.Orchestrator.PauseAsync();
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    [RelayCommand]
    private async Task ToggleQuickBoostAsync()
    {
        if (_services.Orchestrator == null || _services.ProfileMgr == null || IsBusy)
            return;

        try
        {
            IsBusy = true;
            if (_services.Orchestrator.IsSessionActive || _services.Engine?.IsSessionActive == true)
            {
                await _services.Orchestrator.EndSessionAsync();
            }
            else
            {
                var profile = _services.ProfileMgr.GetDefaultProfile();
                profile.GameName = "Quick Boost";
                await _services.Orchestrator.QuickOptimizeAsync(profile);
            }
        }
        finally
        {
            IsBusy = false;
            RefreshState();
        }
    }

    private void OnEngineChanged(object? sender, EventArgs e)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            if (_services.Orchestrator?.IsOptimizing == true)
                _pollTimer.Stop();
            else
                _pollTimer.Start();
            RefreshState();
        });
    }

    private void OnPerformanceSample(object? sender, PerformanceSample sample)
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (_disposed) return;
            SystemMetricsText = $"{sample.CpuPercent:F0}% CPU";
            SystemMetricsSubtext = $"RAM {sample.RamPercent:F0}% used";
        });
    }

    public void RefreshState()
    {
        if (_disposed) return;

        _isLoading = true;
        try
        {
            var orchestrator = _services.Orchestrator;
            var engine = _services.Engine;
            var profileMgr = _services.ProfileMgr;
            var optimizations = _services.Optimizations ?? Array.Empty<IOptimization>();
            var defaultProfile = profileMgr?.GetDefaultProfile() ?? Core.Profiles.GameProfile.CreateDefault();

            var isPaused = orchestrator?.IsPaused ?? false;
            IsAutoMonitorEnabled = !isPaused;
            IsDefaultMagpieEnabled = defaultProfile.EnableMagpieUpscaling;

            var activeGames = orchestrator?.GetActiveGames();
            var runningGame = activeGames?.Values.FirstOrDefault();
            var sessionActive = (orchestrator?.IsSessionActive ?? false) || (engine?.IsSessionActive ?? false);
            var appliedCount = engine?.AppliedCount ?? 0;

            IsBoosting = sessionActive;

            if (isPaused)
            {
                StatusState = "Paused";
                StatusHeadline = "PAUSED — Auto-monitoring suspended";
                StatusSubtitle = "Resume Auto-Monitor or press Ctrl+Shift+G to automatically boost games on launch.";
            }
            else if (sessionActive)
            {
                StatusState = "Active";
                var name = runningGame?.GameName ?? engine?.LastOutcome?.GameName ?? "Manual Boost";
                StatusHeadline = $"OPTIMIZING {name}";
                StatusSubtitle = $"{appliedCount} optimization module{(appliedCount == 1 ? "" : "s")} active • System state captured for clean revert on exit.";
            }
            else
            {
                StatusState = "Idle";
                StatusHeadline = "IDLE — Monitoring for games";
                StatusSubtitle = "Watching your game library. Optimizations and Magpie FSR will activate automatically when a game starts.";
            }

            ActiveBoostsSummary = $"{appliedCount} / {optimizations.Length}";

            // Magpie sidecar status (avoid Process.GetProcessesByName enumeration on every poll while optimizing)
            var magpie = _services.MagpieUpscaler;
            var magpieRunning = (magpie?.IsApplied == true) ||
                                (!(_services.Orchestrator?.IsOptimizing ?? false) && MagpieUpscalerOptimization.IsRunning());
            if (magpieRunning)
            {
                MagpieStatusText = "Running";
                MagpieStatusSubtext = magpie?.StartedByUs == true ? "Managed by OPTIMIZER" : "External instance active";
            }
            else if (magpie?.IsAvailable == true)
            {
                MagpieStatusText = "Ready";
                MagpieStatusSubtext = "Bundled v0.13.0 sidecar";
            }
            else
            {
                MagpieStatusText = "Missing";
                MagpieStatusSubtext = "Place Magpie.exe in tools\\Magpie";
            }

            // Library summary
            var games = orchestrator?.GetKnownGames() ?? Array.Empty<Core.Detection.GameInfo>();
            int fsrEnabledCount = 0;
            if (profileMgr != null)
            {
                foreach (var g in games)
                {
                    var p = profileMgr.GetProfileForGame(g.Id);
                    if (p.EnableMagpieUpscaling) fsrEnabledCount++;
                }
            }
            LibraryCountText = games.Count.ToString();
            LibrarySubtext = $"{fsrEnabledCount} with Magpie FSR enabled";

            // Refresh module checklist
            if (Modules.Count != optimizations.Length)
            {
                Modules.Clear();
                foreach (var opt in optimizations)
                {
                    Modules.Add(new OptimizationModuleRow
                    {
                        Id = opt.Name,
                        Name = FriendlyModuleName(opt.Name),
                        Description = opt.Description
                    });
                }
            }

            for (int i = 0; i < optimizations.Length && i < Modules.Count; i++)
            {
                var opt = optimizations[i];
                var row = Modules[i];
                if (!opt.IsAvailable)
                {
                    row.StatusText = "Unavailable";
                    row.StatusKind = "Unavailable";
                }
                else if (opt.IsApplied)
                {
                    row.StatusText = "Active";
                    row.StatusKind = "Active";
                }
                else if (defaultProfile.IsOptimizationEnabled(opt.Name))
                {
                    row.StatusText = "Standby";
                    row.StatusKind = "Standby";
                }
                else
                {
                    row.StatusText = "Off";
                    row.StatusKind = "Off";
                }
            }
        }
        finally
        {
            _isLoading = false;
        }
    }

    private static string FriendlyModuleName(string id) => id switch
    {
        PowerPlanSwitcher.OptimizationId => "High Performance Power Plan",
        ProcessPriorityBooster.OptimizationId => "CPU Process Priority Boost",
        ServiceSuppressor.OptimizationId => "Background Service Suppressor",
        EfficiencyModeController.OptimizationId => "Background Efficiency Mode",
        TimerResolutionManager.OptimizationId => "1 ms System Timer Resolution",
        HybridCpuDetector.OptimizationId => "Hybrid CPU / X3D Core Pinning",
        CpuSchedulingOptimizer.OptimizationId => "CPU Scheduling Optimizer",
        MagpieUpscalerOptimization.OptimizationId => "Magpie DirectX FSR Upscaler",
        _ => id
    };

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pollTimer.Stop();

        if (_services.PerfMon != null)
            _services.PerfMon.SampleUpdated -= OnPerformanceSample;

        if (_services.Engine != null)
        {
            _services.Engine.ActivationCompleted -= OnEngineChanged;
            _services.Engine.DeactivationCompleted -= OnEngineChanged;
            _services.Engine.OptimizationApplied -= OnEngineChanged;
            _services.Engine.OptimizationReverted -= OnEngineChanged;
        }

        if (_services.Detector != null)
        {
            _services.Detector.GameStarted -= OnEngineChanged;
            _services.Detector.GameStopped -= OnEngineChanged;
            _services.Detector.AllGamesStopped -= OnEngineChanged;
        }
    }
}
