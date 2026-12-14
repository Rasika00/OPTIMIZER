using System;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using OPTIMIZER.App.ViewModels;
using OPTIMIZER.Core.Config;

namespace OPTIMIZER.App.Views;

public partial class MainWindow : Window
{
    public MainWindowViewModel ViewModel { get; }

    public MainWindow()
    {
        InitializeComponent();
        ViewModel = new MainWindowViewModel(App.Services);
        DataContext = ViewModel;
    }

    public void InitializeViews()
    {
        ViewModel.InitializeAfterServicesReady();
    }

    public void NavigateTo(NavSection section)
    {
        ViewModel.Navigate(section);
    }

    public async void ShowToast(string title, string message, TimeSpan duration)
    {
        ViewModel.ToastMessage = string.IsNullOrWhiteSpace(title) ? message : $"{title}: {message}";
        await Task.Delay(duration);
        ViewModel.ToastMessage = string.Empty;
    }

    private void OnMinimizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState.Minimized;
    }

    private void OnMaximizeClick(object sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // Hide to system tray when tray is available and user wants minimize-to-tray behavior.
        var settings = SettingsManager.Load();
        if (App.TrayAvailable && settings.StartMinimized)
        {
            e.Cancel = true;
            Hide();
            return;
        }

        ViewModel.Dispose();
        base.OnClosing(e);
    }
}
