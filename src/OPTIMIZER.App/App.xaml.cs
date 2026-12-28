using System;
using System.Threading;
using System.Windows;
using OPTIMIZER.App.Themes;
using OPTIMIZER.App.Views;
using OPTIMIZER.Core.Session;

namespace OPTIMIZER.App;

public partial class App : Application
{
    private const string MutexName = "Global\\OPTIMIZER_SingleInstance_v2";
    private Mutex? _mutex;
    private bool _ownsMutex;

    public static OptimizationCoordinator Coordinator { get; private set; } = null!;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _mutex = new Mutex(true, MutexName, out bool createdNew);
        _ownsMutex = createdNew;
        if (!createdNew)
        {
            MessageBox.Show("OPTIMIZER is already running.", "OPTIMIZER", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, args) =>
        {
            MessageBox.Show($"Unexpected error:\n{args.Exception.Message}", "OPTIMIZER", MessageBoxButton.OK, MessageBoxImage.Warning);
            args.Handled = true;
        };

        Coordinator = new OptimizationCoordinator();
        var prefs = Coordinator.ConfigManager.LoadPreferences();
        ThemeManager.ApplyTheme(prefs.ThemeName);

        var window = new MainWindow();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            Coordinator?.Dispose();
            if (_ownsMutex)
            {
                try { _mutex?.ReleaseMutex(); } catch { }
            }
            _mutex?.Dispose();
        }
        catch { }

        base.OnExit(e);
    }
}
