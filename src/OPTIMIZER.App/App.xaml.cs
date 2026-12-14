using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using OPTIMIZER.App.Services;
using OPTIMIZER.App.ViewModels;
using OPTIMIZER.App.Views;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Profiles.GameActions;
using OPTIMIZER.Core.System;
using OPTIMIZER.Core.Verification;
using OPTIMIZER.Core.Watchdog;
using Serilog;

namespace OPTIMIZER.App;

/// <summary>
/// Application entry lifecycle for OPTIMIZER by HMR Priyanath.
/// Handles single-instance coordination, admin elevation check, background Core service wiring,
/// system tray integration, and clean shutdown revert of all active optimizations + Magpie sidecar.
/// </summary>
public partial class App : Application
{
    private static Mutex? _singleInstanceMutex;
    private static bool _ownsMutex;

    private TrayIconManager? _trayManager;
    private MainWindow? _mainWindow;
    private bool _mainWindowShown;
    private bool _mainWindowClosed;

    private GlobalHotkeyService? _hotkeyService;
    private SingleInstancePipe? _singleInstancePipe;
    private WatchdogHeartbeatClient? _watchdogHeartbeat;
    private EventSubscriptions? _eventSubs;
    private Action<string>? _tipTriggeredHandler;

    internal static bool TrayAvailable { get; private set; }
    internal static Func<Task<bool>>? TogglePause { get; private set; }
    internal static string? PauseHotkey { get; private set; }

    public static ServiceRegistry Services { get; } = new();

    static App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            WriteCrashLog("STATIC_UNHANDLED", args.ExceptionObject as Exception);
        };
    }

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        WriteDiag("OPTIMIZER OnStartup entered");

        // Single-instance guard
        _singleInstanceMutex = new Mutex(true, RevertVerificationRunner.SingleInstanceMutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            WriteDiag("Another OPTIMIZER instance is running - forwarding show request.");
            SingleInstancePipe.SendShowMessage();
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            WriteCrashLog("DISPATCHER", args.Exception);
            args.Handled = true;
        };

        try
        {
            // Step 1: Administrator check
            if (!AdminHelper.IsRunningAsAdmin())
            {
                var result = MessageBox.Show(
                    "OPTIMIZER requires administrator privileges for system optimizations (power plans, CPU priority, and service control). Restart as administrator?",
                    "OPTIMIZER — Administrator Required",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);

                if (result == MessageBoxResult.Yes)
                {
                    AdminHelper.RestartAsAdmin();
                }

                Shutdown();
                return;
            }

            // Step 2: Crash recovery check
            CrashRecoveryHandler.RecoverIfNeeded();

            var startupSettings = SettingsManager.Load();
            bool startedAtLogon = Program.LaunchOptions.StartedAtLogon;
            bool startInTray = startupSettings.StartMinimized;

            // Step 3: Create and show main window immediately with loading overlay
            _mainWindow = CreateMainWindow();
            if (!StartupWindowPolicy.MayStartInTray(startedAtLogon, startInTray))
                ShowMainWindow();

            // Step 4: Initialize Core services off the UI thread
            var settings = await Task.Run(() => ServiceFactory.CreateAll(Services, WriteDiag));
            _eventSubs = EventWiringHelper.WireAll(Services);

            _tipTriggeredHandler = message =>
            {
                Dispatcher.InvokeAsync(() => _mainWindow?.ShowToast("Tip", message, TimeSpan.FromSeconds(5)));
            };
            OneTimeTipAction.TipTriggered += _tipTriggeredHandler;

            // Step 5: Initialize system tray icon
            try
            {
                if (Services.Detector != null && Services.Orchestrator != null && Services.Engine != null)
                {
                    _trayManager = new TrayIconManager(Services.Orchestrator, Services.Engine, Services.Detector, settings, Services.DpcMon);
                    TogglePause = _trayManager.TogglePauseAsync;

                    _trayManager.DashboardRequested += () => ShowAndNavigate(NavSection.Dashboard);
                    _trayManager.MyGamesRequested += () => ShowAndNavigate(NavSection.MyGames);
                    _trayManager.OptimizationsRequested += () => ShowAndNavigate(NavSection.Optimizations);
                    _trayManager.SettingsRequested += () => ShowAndNavigate(NavSection.SettingsAbout);
                }
            }
            catch (Exception ex)
            {
                Log.Error(ex, "TrayIconManager failed to initialize - continuing without tray icon");
                WriteCrashLog("TRAY_INIT", ex);
            }

            TrayAvailable = _trayManager != null;

            if (!_mainWindowShown && !TrayAvailable)
                ShowMainWindow();

            // Step 6: Bind views and drop loading overlay
            _mainWindow.InitializeViews();

            // Step 7: Single-instance pipe server
            _singleInstancePipe = new SingleInstancePipe();
            _singleInstancePipe.ShowRequested += () =>
            {
                Dispatcher.Invoke(() => ShowAndNavigate(NavSection.Dashboard));
            };
            _singleInstancePipe.StartServer();

            // Step 8: Global pause hotkey
            try
            {
                _hotkeyService = new GlobalHotkeyService();
                _hotkeyService.HotkeyPressed += OnGlobalHotkeyPressed;
                new System.Windows.Interop.WindowInteropHelper(_mainWindow).EnsureHandle();
                if (_hotkeyService.Register(_mainWindow, settings.GlobalHotkeyBinding))
                    PauseHotkey = settings.GlobalHotkeyBinding;
            }
            catch (Exception ex)
            {
                Log.Warning(ex, "Failed to register global hotkey");
            }

            // Step 9: Watchdog heartbeat (best-effort)
            _watchdogHeartbeat = new WatchdogHeartbeatClient();
            _watchdogHeartbeat.Start();

            ShutdownMode = TrayAvailable
                ? ShutdownMode.OnExplicitShutdown
                : ShutdownMode.OnMainWindowClose;

            // Step 10: Start background game detection & monitoring
            _ = Services.Orchestrator!.RemoveLeftoverFirewallRulesAsync();
            await Services.Orchestrator!.InitializeAsync();

            Log.Information("OPTIMIZER by HMR Priyanath initialized. Monitoring for games.");
        }
        catch (Exception ex)
        {
            Log.Fatal(ex, "OPTIMIZER failed to start");
            WriteCrashLog("STARTUP", ex);
            MessageBox.Show(
                $"OPTIMIZER failed to start:\n\n{ex.Message}",
                "OPTIMIZER — Startup Error",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
            Shutdown();
        }
    }

    private void ShowAndNavigate(NavSection section)
    {
        if (_mainWindow == null || _mainWindowClosed)
        {
            _mainWindow = CreateMainWindow();
            _mainWindow.InitializeViews();
            ShowMainWindow();
        }
        else
        {
            ShowMainWindow();
            if (_mainWindow.WindowState == WindowState.Minimized)
                _mainWindow.WindowState = WindowState.Normal;
            _mainWindow.Activate();
        }

        _mainWindow.NavigateTo(section);
    }

    private MainWindow CreateMainWindow()
    {
        var window = new MainWindow();
        window.Closed += (_, _) =>
        {
            if (ReferenceEquals(window, _mainWindow))
                _mainWindowClosed = true;
        };
        _mainWindowShown = false;
        _mainWindowClosed = false;
        return window;
    }

    private void ShowMainWindow()
    {
        _mainWindow!.Show();
        _mainWindowShown = true;
    }

    private async void OnGlobalHotkeyPressed()
    {
        if (_trayManager != null)
        {
            bool paused = await _trayManager.TogglePauseAsync();
            _mainWindow?.ShowToast(
                "OPTIMIZER",
                paused ? "Game monitoring paused" : "Game monitoring resumed",
                TimeSpan.FromSeconds(3));
        }
        else if (Services.Orchestrator != null)
        {
            await Services.Orchestrator.TogglePauseAsync();
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _trayManager?.BeginExit();
            if (_tipTriggeredHandler != null)
                OneTimeTipAction.TipTriggered -= _tipTriggeredHandler;

            EventWiringHelper.UnwireAll(Services, _eventSubs);
            _hotkeyService?.Dispose();
            _singleInstancePipe?.Dispose();
            _watchdogHeartbeat?.Dispose();

            // Cleanly revert all active system boosts and close Magpie if started by OPTIMIZER
            if (Services.Orchestrator != null)
            {
                try
                {
                    Services.Orchestrator.ShutdownAsync().GetAwaiter().GetResult();
                    Services.Orchestrator.Cleanup();
                }
                catch (Exception ex)
                {
                    Log.Warning(ex, "Error during orchestrator shutdown");
                }
            }

            Services.PerfMon?.Dispose();
            Services.PingMon?.Dispose();
            Services.DpcMon?.Dispose();
            Services.Engine?.Dispose();
            _trayManager?.Dispose();
            ReleaseSingleInstanceMutex();
            Log.CloseAndFlush();
        }
        catch
        {
            // Best-effort exit cleanup
        }

        base.OnExit(e);
    }

    private static void ReleaseSingleInstanceMutex()
    {
        if (_ownsMutex)
        {
            try { _singleInstanceMutex?.ReleaseMutex(); }
            catch (ApplicationException) { }
            _ownsMutex = false;
        }
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }

    private static void WriteDiag(string message)
    {
        try
        {
            if (SettingsManager.IsLogsFolderReady())
            {
                File.AppendAllText(
                    Path.Combine(SettingsManager.GetLogsPath(), "optimizer-diag.log"),
                    $"[{DateTime.Now:HH:mm:ss.fff}] {message}{Environment.NewLine}");
            }
        }
        catch { }
    }

    private static void WriteCrashLog(string source, Exception? ex)
    {
        try
        {
            if (!SettingsManager.IsLogsFolderReady()) return;
            File.WriteAllText(
                Path.Combine(SettingsManager.GetLogsPath(), "crash.log"),
                $"[{DateTime.Now}] {source} EXCEPTION:\n{ex}");
        }
        catch { }
    }
}
