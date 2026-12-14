using System;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Hardcodet.Wpf.TaskbarNotification;
using Microsoft.Win32;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Monitoring;
using OPTIMIZER.Core.Optimization;
using OPTIMIZER.Core.Presentation;
using Serilog;

namespace OPTIMIZER.App.Services;

/// <summary>
/// Manages the OPTIMIZER system tray icon, tooltip, and right-click context menu.
/// </summary>
public class TrayIconManager : IDisposable
{
    private readonly TaskbarIcon _taskbarIcon;
    private readonly DetectionOrchestrator _orchestrator;
    private readonly OptimizationEngine _engine;
    private readonly GameDetector _detector;
    private readonly AppSettings _settings;
    private readonly DpcLatencyMonitor? _dpcMonitor;
    private readonly ILogger _logger;
    private readonly TrayStatusTracker _status;
    private readonly DispatcherTimer _refreshTimer;
    private TrayIconTheme _iconTheme;
    private TrayIconShape _shownShape;
    private bool _disposed;

    public bool IsPaused => _orchestrator.IsPaused;

    public event Action? DashboardRequested;
    public event Action? MyGamesRequested;
    public event Action? OptimizationsRequested;
    public event Action? SettingsRequested;

    public TrayIconManager(
        DetectionOrchestrator orchestrator,
        OptimizationEngine engine,
        GameDetector detector,
        AppSettings settings,
        DpcLatencyMonitor? dpcMonitor = null)
    {
        _orchestrator = orchestrator;
        _engine = engine;
        _detector = detector;
        _settings = settings;
        _dpcMonitor = dpcMonitor;
        _logger = SettingsManager.Logger;

        _status = new TrayStatusTracker(
            () => _orchestrator.IsOptimizing,
            () => _orchestrator.IsPaused,
            () => _engine.AppliedCount,
            () => _orchestrator.GameActionsInEffect,
            () => _engine.LastOutcome,
            TimeProvider.System);
        _iconTheme = ReadIconTheme();

        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _refreshTimer.Tick += OnRefreshTimerTick;

        _taskbarIcon = new TaskbarIcon
        {
            ToolTipText = "OPTIMIZER - Idle",
            ContextMenu = BuildContextMenu()
        };
        _shownShape = TrayIconShape.Idle;
        _taskbarIcon.Icon = LoadIcon(TrayIconSets.ResourceName(_shownShape, _iconTheme));
        _taskbarIcon.TrayLeftMouseUp += OnTrayLeftClick;

        _engine.OptimizationApplied += OnEngineStateChanged;
        _engine.OptimizationReverted += OnEngineStateChanged;
        _engine.OptimizationFailed += OnEngineStateChanged;
        _engine.ActivationCompleted += OnEngineStateChanged;
        _engine.DeactivationCompleted += OnEngineStateChanged;

        _detector.GameStarted += OnGameEvent;
        _detector.GameStopped += OnGameEvent;
        _detector.AllGamesStopped += OnEngineStateChanged;

        SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged += OnSystemParameterChanged;

        _logger.Information("TrayIconManager initialized for OPTIMIZER");
    }

    private static Icon LoadIcon(string iconName)
    {
        var uri = new Uri($"pack://application:,,,/Assets/Icons/{iconName}.ico");
        var streamInfo = Application.GetResourceStream(uri)
            ?? throw new FileNotFoundException($"Tray icon resource not found: {iconName}.ico");
        using var stream = streamInfo.Stream;
        var size = GetSystemMetrics(SM_CXSMICON);
        return size > 0 ? new Icon(stream, size, size) : new Icon(stream);
    }

    private const int SM_CXSMICON = 49;

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    private TrayIconTheme ReadIconTheme()
    {
        var lightTheme = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            lightTheme = key?.GetValue("SystemUsesLightTheme") is int value && value == 1;
        }
        catch { }

        var bg = System.Windows.SystemColors.WindowColor;
        return TrayIconSets.Choose(lightTheme, SystemParameters.HighContrast, bg.R, bg.G, bg.B);
    }

    private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        => Application.Current?.Dispatcher.InvokeAsync(RefreshIconTheme);

    private void OnSystemParameterChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(SystemParameters.HighContrast))
            Application.Current?.Dispatcher.InvokeAsync(RefreshIconTheme);
    }

    private void RefreshIconTheme()
    {
        if (_disposed) return;
        try
        {
            var theme = ReadIconTheme();
            if (theme == _iconTheme) return;
            _iconTheme = theme;
            SetTaskbarIcon(TrayIconSets.ResourceName(_shownShape, _iconTheme));
        }
        catch { }
    }

    private void SetTaskbarIcon(string iconName)
    {
        var oldIcon = _taskbarIcon.Icon;
        _taskbarIcon.Icon = LoadIcon(iconName);
        oldIcon?.Dispose();
    }

    private void OnTrayLeftClick(object sender, RoutedEventArgs e)
        => DashboardRequested?.Invoke();

    private ContextMenu BuildContextMenu()
    {
        var menu = new ContextMenu();

        var statusItem = new MenuItem { Header = "OPTIMIZER: Idle", IsEnabled = false, Tag = "status" };
        menu.Items.Add(statusItem);
        menu.Items.Add(new Separator());

        menu.Items.Add(NavItem("Open OPTIMIZER", () => DashboardRequested?.Invoke()));
        menu.Items.Add(NavItem("My Games", () => MyGamesRequested?.Invoke()));
        menu.Items.Add(NavItem("Optimizations", () => OptimizationsRequested?.Invoke()));
        menu.Items.Add(NavItem("Settings / About", () => SettingsRequested?.Invoke()));
        menu.Items.Add(new Separator());

        var pauseItem = new MenuItem { Tag = "pause" };
        pauseItem.Click += (_, _) => _ = TogglePauseAsync();
        menu.Items.Add(pauseItem);
        UpdatePauseLabel(pauseItem, _orchestrator.IsPaused);

        menu.Items.Add(new Separator());

        var exitItem = new MenuItem { Header = "Exit OPTIMIZER" };
        exitItem.Click += OnExitClicked;
        menu.Items.Add(exitItem);

        menu.Opened += (_, _) => pauseItem.InputGestureText = App.PauseHotkey ?? string.Empty;
        return menu;
    }

    private static MenuItem NavItem(string header, Action action)
    {
        var item = new MenuItem { Header = header };
        item.Click += (_, _) => action();
        return item;
    }

    private void UpdateTrayState()
    {
        var state = _status.Resolve();

        if (state.Shape != _shownShape)
        {
            SetTaskbarIcon(TrayIconSets.ResourceName(state.Shape, _iconTheme));
            _shownShape = state.Shape;
        }

        if (_taskbarIcon.ToolTipText != state.ToolTip)
            _taskbarIcon.ToolTipText = state.ToolTip;

        if (_taskbarIcon.ContextMenu != null)
        {
            foreach (var item in _taskbarIcon.ContextMenu.Items)
            {
                if (item is MenuItem mi && mi.Tag as string == "status")
                {
                    mi.Header = state.StatusText;
                    break;
                }
            }
        }

        if (_orchestrator.IsOptimizing)
            _refreshTimer.Start();
        else
            _refreshTimer.Stop();
    }

    private void OnRefreshTimerTick(object? sender, EventArgs e)
    {
        if (!_disposed) UpdateTrayState();
    }

    private void OnEngineStateChanged(object? sender, EventArgs e) => QueueUpdate();
    private void OnGameEvent(object? sender, GameDetectedEventArgs e) => QueueUpdate();

    private void QueueUpdate()
    {
        Application.Current?.Dispatcher.InvokeAsync(() =>
        {
            if (!_disposed) UpdateTrayState();
        });
    }

    public async Task<bool> TogglePauseAsync()
    {
        var paused = _orchestrator.IsPaused;
        try
        {
            paused = await _orchestrator.TogglePauseAsync();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to toggle pause state");
        }

        if (_taskbarIcon.ContextMenu != null)
        {
            foreach (var item in _taskbarIcon.ContextMenu.Items)
            {
                if (item is MenuItem mi && mi.Tag as string == "pause")
                {
                    UpdatePauseLabel(mi, _orchestrator.IsPaused);
                    break;
                }
            }
        }

        UpdateTrayState();
        return paused;
    }

    private static void UpdatePauseLabel(MenuItem item, bool paused)
        => item.Header = paused ? "Resume monitoring" : "Pause monitoring";

    public void BeginExit()
    {
        // Reserved for exit teardown hook.
    }

    private async void OnExitClicked(object sender, RoutedEventArgs e)
    {
        BeginExit();
        try
        {
            await _orchestrator.ShutdownAsync();
        }
        catch (Exception ex)
        {
            _logger.Error(ex, "Failed to shut down orchestrator on tray exit");
        }
        Application.Current.Shutdown();
    }

    public void Dispose()
    {
        if (_disposed) return;

        _engine.OptimizationApplied -= OnEngineStateChanged;
        _engine.OptimizationReverted -= OnEngineStateChanged;
        _engine.OptimizationFailed -= OnEngineStateChanged;
        _engine.ActivationCompleted -= OnEngineStateChanged;
        _engine.DeactivationCompleted -= OnEngineStateChanged;

        _detector.GameStarted -= OnGameEvent;
        _detector.GameStopped -= OnGameEvent;
        _detector.AllGamesStopped -= OnEngineStateChanged;

        _taskbarIcon.TrayLeftMouseUp -= OnTrayLeftClick;
        SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
        SystemParameters.StaticPropertyChanged -= OnSystemParameterChanged;
        _refreshTimer.Stop();
        _refreshTimer.Tick -= OnRefreshTimerTick;

        var finalIcon = _taskbarIcon.Icon;
        _taskbarIcon.Dispose();
        finalIcon?.Dispose();
        _disposed = true;
    }
}
