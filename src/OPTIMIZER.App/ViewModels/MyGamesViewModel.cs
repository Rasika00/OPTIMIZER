using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using OPTIMIZER.App.Services;
using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Profiles;

namespace OPTIMIZER.App.ViewModels;

public sealed partial class GameCardItem : ObservableObject
{
    private readonly ProfileManager _profileManager;
    private readonly GameInfo _gameInfo;
    private bool _initializing;

    public string Id => _gameInfo.Id;
    public string GameName => _gameInfo.GameName;
    public string LauncherSource => string.IsNullOrWhiteSpace(_gameInfo.LauncherSource) ? "Manual" : _gameInfo.LauncherSource;
    public string ExecutableName => string.IsNullOrWhiteSpace(_gameInfo.ExecutablePath)
        ? _gameInfo.GameName
        : Path.GetFileName(_gameInfo.ExecutablePath);
    public string DisplayPath => string.IsNullOrWhiteSpace(_gameInfo.ExecutablePath)
        ? _gameInfo.InstallDirectory
        : _gameInfo.ExecutablePath;
    public string Monogram => string.IsNullOrWhiteSpace(GameName) ? "G" : GameName[..1].ToUpperInvariant();

    [ObservableProperty]
    private bool _enableSystemBoost;

    [ObservableProperty]
    private bool _enableMagpieUpscaling;

    public GameCardItem(GameInfo gameInfo, ProfileManager profileManager)
    {
        _gameInfo = gameInfo;
        _profileManager = profileManager;

        _initializing = true;
        var profile = _profileManager.GetOrCreateProfileForGame(gameInfo);
        _enableSystemBoost = profile.EnableSystemBoost;
        _enableMagpieUpscaling = profile.EnableMagpieUpscaling;
        _initializing = false;
    }

    partial void OnEnableSystemBoostChanged(bool value)
    {
        if (_initializing) return;
        PersistToggles();
    }

    partial void OnEnableMagpieUpscalingChanged(bool value)
    {
        if (_initializing) return;
        PersistToggles();
    }

    private void PersistToggles()
    {
        try
        {
            var profile = _profileManager.GetOrCreateProfileForGame(_gameInfo);
            profile.EnableSystemBoost = EnableSystemBoost;
            profile.EnableMagpieUpscaling = EnableMagpieUpscaling;
            _profileManager.SaveProfile(profile);
        }
        catch
        {
            // Profile persistence failures are logged by ProfileManager.
        }
    }
}

public sealed partial class MyGamesViewModel : ObservableObject
{
    private readonly ServiceRegistry _services;
    private readonly List<GameCardItem> _allGames = new();

    [ObservableProperty]
    private string _searchText = string.Empty;

    [ObservableProperty]
    private bool _hasNoGames = true;

    [ObservableProperty]
    private string _gamesCountBadge = "0 Games";

    public ObservableCollection<GameCardItem> FilteredGames { get; } = new();

    public MyGamesViewModel(ServiceRegistry services)
    {
        _services = services;
        RefreshGames();
    }

    partial void OnSearchTextChanged(string value)
    {
        ApplyFilter();
    }

    public void RefreshGames()
    {
        _allGames.Clear();
        var orchestrator = _services.Orchestrator;
        var profileMgr = _services.ProfileMgr;
        if (orchestrator == null || profileMgr == null)
        {
            ApplyFilter();
            return;
        }

        // Show manual games first, then alphabetically so manually added .exe games are front and center.
        var ordered = orchestrator.GetKnownGames()
            .OrderByDescending(g => string.Equals(g.LauncherSource, "Manual", StringComparison.OrdinalIgnoreCase))
            .ThenBy(g => g.GameName, StringComparer.OrdinalIgnoreCase);

        foreach (var game in ordered)
        {
            _allGames.Add(new GameCardItem(game, profileMgr));
        }

        GamesCountBadge = _allGames.Count == 1 ? "1 Game" : $"{_allGames.Count} Games";
        ApplyFilter();
    }

    private void ApplyFilter()
    {
        FilteredGames.Clear();
        var query = SearchText?.Trim() ?? string.Empty;

        foreach (var item in _allGames)
        {
            if (string.IsNullOrEmpty(query) ||
                item.GameName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.ExecutableName.Contains(query, StringComparison.OrdinalIgnoreCase) ||
                item.LauncherSource.Contains(query, StringComparison.OrdinalIgnoreCase))
            {
                FilteredGames.Add(item);
            }
        }

        HasNoGames = FilteredGames.Count == 0;
    }

    [RelayCommand]
    private void AddGame()
    {
        var orchestrator = _services.Orchestrator;
        var profileMgr = _services.ProfileMgr;
        if (orchestrator == null || profileMgr == null) return;

        var dialog = new OpenFileDialog
        {
            Title = "Select Game Executable (.exe)",
            Filter = "Game Executables (*.exe)|*.exe|All Files (*.*)|*.*",
            CheckFileExists = true
        };

        if (dialog.ShowDialog() == true)
        {
            var added = orchestrator.AddManualGame(dialog.FileName);
            if (added != null)
            {
                // Persist an explicit profile immediately so both toggles are saved right away.
                var profile = profileMgr.GetOrCreateProfileForGame(added);
                profileMgr.SaveProfile(profile);
                RefreshGames();
            }
            else
            {
                MessageBox.Show(
                    "Could not add the selected executable. Please make sure the file exists.",
                    "OPTIMIZER — Add Game",
                    MessageBoxButton.OK,
                    MessageBoxImage.Warning);
            }
        }
    }

    [RelayCommand]
    private void RemoveGame(GameCardItem? game)
    {
        if (game == null || _services.Orchestrator == null) return;

        var answer = MessageBox.Show(
            $"Remove '{game.GameName}' from your OPTIMIZER library?",
            "Remove Game",
            MessageBoxButton.YesNo,
            MessageBoxImage.Question);

        if (answer != MessageBoxResult.Yes) return;

        if (_services.Orchestrator.RemoveGame(game.Id))
        {
            _services.ProfileMgr?.DeleteProfile(game.Id);
            RefreshGames();
        }
    }
}
