using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.System;

namespace OPTIMIZER.App.ViewModels;

public sealed partial class SettingsAboutViewModel : ObservableObject
{
    private bool _loading;

    [ObservableProperty]
    private bool _startWithWindows;

    [ObservableProperty]
    private bool _minimizeToTray = true;

    [ObservableProperty]
    private bool _showNotifications = true;

    [ObservableProperty]
    private string _globalHotkey = "Ctrl+Shift+G";

    public string AppName => "OPTIMIZER";
    public string AuthorName => "HMR Priyanath";
    public string CopyrightText => "Copyright © 2026 HMR Priyanath. All rights reserved.";
    public string AppVersion { get; }
    public string AppDataDirectory => SettingsManager.GetAppDataPath();
    public string LogsDirectory => SettingsManager.GetLogsPath();

    public SettingsAboutViewModel()
    {
        var ver = Assembly.GetEntryAssembly()?.GetName().Version;
        AppVersion = ver != null ? $"v{ver.Major}.{ver.Minor}.{Math.Max(ver.Build, 0)}" : "v1.0.0";
        Load();
    }

    public void Load()
    {
        _loading = true;
        try
        {
            var settings = SettingsManager.Load();
            StartWithWindows = settings.StartWithWindows;
            MinimizeToTray = settings.StartMinimized;
            ShowNotifications = settings.ShowNotifications;
            GlobalHotkey = string.IsNullOrWhiteSpace(settings.GlobalHotkeyBinding)
                ? "Ctrl+Shift+G"
                : settings.GlobalHotkeyBinding;
        }
        finally
        {
            _loading = false;
        }
    }

    partial void OnStartWithWindowsChanged(bool value)
    {
        if (_loading) return;
        try
        {
            StartupManager.SetStartWithWindows(value);
            SettingsManager.Update(s => s.StartWithWindows = value);
        }
        catch
        {
            // Non-fatal
        }
    }

    partial void OnMinimizeToTrayChanged(bool value)
    {
        if (_loading) return;
        try
        {
            SettingsManager.Update(s => s.StartMinimized = value);
        }
        catch
        {
            // Non-fatal
        }
    }

    partial void OnShowNotificationsChanged(bool value)
    {
        if (_loading) return;
        try
        {
            SettingsManager.Update(s => s.ShowNotifications = value);
        }
        catch
        {
            // Non-fatal
        }
    }

    [RelayCommand]
    private void OpenAppDataFolder() => OpenFolderSafe(AppDataDirectory);

    [RelayCommand]
    private void OpenLogsFolder() => OpenFolderSafe(LogsDirectory);

    private static void OpenFolderSafe(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            Process.Start(new ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch
        {
            // Non-fatal
        }
    }
}
