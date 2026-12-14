using System;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OPTIMIZER.App.Services;
using OPTIMIZER.Core.Optimization;

namespace OPTIMIZER.App.ViewModels;

public enum NavSection
{
    Dashboard,
    MyGames,
    Optimizations,
    SettingsAbout
}

public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly ServiceRegistry _services;
    private DashboardViewModel? _dashboardVm;
    private MyGamesViewModel? _myGamesVm;
    private OptimizationsViewModel? _optimizationsVm;
    private SettingsAboutViewModel? _settingsAboutVm;

    [ObservableProperty]
    private object? _currentViewModel;

    [ObservableProperty]
    private NavSection _selectedSection = NavSection.Dashboard;

    [ObservableProperty]
    private string _pageTitle = "Dashboard";

    [ObservableProperty]
    private string _pageSubtitle = "Live optimization status and active system boost summary";

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _toastMessage = string.Empty;

    [ObservableProperty]
    private bool _isDashboardSelected = true;

    [ObservableProperty]
    private bool _isMyGamesSelected;

    [ObservableProperty]
    private bool _isOptimizationsSelected;

    [ObservableProperty]
    private bool _isSettingsSelected;

    [ObservableProperty]
    private string _sidebarMagpieStatus = "Magpie Sidecar";

    public MainWindowViewModel(ServiceRegistry services)
    {
        _services = services;
    }

    public void InitializeAfterServicesReady()
    {
        _dashboardVm = new DashboardViewModel(_services);
        _myGamesVm = new MyGamesViewModel(_services);
        _optimizationsVm = new OptimizationsViewModel(_services);
        _settingsAboutVm = new SettingsAboutViewModel();

        SidebarMagpieStatus = _services.MagpieUpscaler?.IsAvailable == true
            ? "Magpie v0.13 Ready"
            : "Magpie Not Found";

        IsLoading = false;
        Navigate(NavSection.Dashboard);
    }

    [RelayCommand]
    public void Navigate(NavSection section)
    {
        SelectedSection = section;

        IsDashboardSelected = section == NavSection.Dashboard;
        IsMyGamesSelected = section == NavSection.MyGames;
        IsOptimizationsSelected = section == NavSection.Optimizations;
        IsSettingsSelected = section == NavSection.SettingsAbout;

        switch (section)
        {
            case NavSection.Dashboard:
                PageTitle = "Dashboard";
                PageSubtitle = "Live optimization status and active system boost summary";
                _dashboardVm?.RefreshState();
                CurrentViewModel = _dashboardVm;
                break;

            case NavSection.MyGames:
                PageTitle = "My Games";
                PageSubtitle = "Manage your game library with per-game System Boost and Magpie FSR Upscaling";
                _myGamesVm?.RefreshGames();
                CurrentViewModel = _myGamesVm;
                break;

            case NavSection.Optimizations:
                PageTitle = "Optimizations";
                PageSubtitle = "Configure global system tweaks and Magpie FSR sidecar defaults";
                _optimizationsVm?.LoadFromStore();
                CurrentViewModel = _optimizationsVm;
                break;

            case NavSection.SettingsAbout:
                PageTitle = "Settings & About";
                PageSubtitle = "Startup behavior, system tray preferences, and OPTIMIZER by HMR Priyanath";
                _settingsAboutVm?.Load();
                CurrentViewModel = _settingsAboutVm;
                break;
        }
    }

    public void Dispose()
    {
        _dashboardVm?.Dispose();
    }
}
