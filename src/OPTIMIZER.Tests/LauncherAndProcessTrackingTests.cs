using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Models;
using OPTIMIZER.Core.Session;
using OPTIMIZER.Core.Telemetry;

namespace OPTIMIZER.Tests;

public sealed class LauncherAndProcessTrackingTests
{
    [Fact]
    public void BuildLaunchUris_BuildsSteamAndEpicUrisCorrectly()
    {
        Assert.Equal("steam://rungameid/1097840", GameLibraryScanner.BuildSteamLaunchUri("1097840"));
        Assert.Null(GameLibraryScanner.BuildSteamLaunchUri(""));

        var epicFull = GameLibraryScanner.BuildEpicLaunchUri("fn", "4fe75bbc5a674f4f9b356b5c90567da5", "Fortnite");
        Assert.Equal(
            "com.epicgames.launcher://apps/fn%3A4fe75bbc5a674f4f9b356b5c90567da5%3AFortnite?action=launch&silent=true",
            epicFull);

        var epicFallback = GameLibraryScanner.BuildEpicLaunchUri(null, null, "RocketLeague");
        Assert.Equal("com.epicgames.launcher://apps/RocketLeague?action=launch&silent=true", epicFallback);
        Assert.Null(GameLibraryScanner.BuildEpicLaunchUri(null, null, "  "));
    }

    [Fact]
    public void ShouldLaunchViaUri_RespectsGlobalAndPerGameSettings()
    {
        var game = new GameEntry
        {
            Name = "Gears 5",
            LauncherSource = "Steam",
            LaunchUri = "steam://rungameid/1097840",
            PreferLauncherUri = true
        };
        var prefs = new AppPreferences { LaunchViaStoreClientWhenAvailable = true };

        Assert.True(OptimizationCoordinator.ShouldLaunchViaUri(game, prefs));

        prefs.LaunchViaStoreClientWhenAvailable = false;
        Assert.False(OptimizationCoordinator.ShouldLaunchViaUri(game, prefs));

        prefs.LaunchViaStoreClientWhenAvailable = true;
        game.PreferLauncherUri = false;
        Assert.False(OptimizationCoordinator.ShouldLaunchViaUri(game, prefs));

        game.PreferLauncherUri = true;
        game.LaunchUri = null;
        Assert.False(OptimizationCoordinator.ShouldLaunchViaUri(game, prefs));
    }

    [Fact]
    public void SelectBestCandidate_PromotesUnrealShippingChildOverBootstrapperEvenWhileAlive()
    {
        var game = new GameEntry
        {
            Name = "MyUnrealGame",
            InstallDirectory = @"C:\Games\MyUnrealGame",
            ExecutablePath = @"C:\Games\MyUnrealGame\MyUnrealLauncher.exe"
        };

        var snapshot = new[]
        {
            new TrackedProcessInfo(1000, 500, "steam", @"C:\Program Files (x86)\Steam\steam.exe"),
            new TrackedProcessInfo(2000, 1000, "MyUnrealLauncher", @"C:\Games\MyUnrealGame\MyUnrealLauncher.exe", HasMainWindow: true),
            new TrackedProcessInfo(2050, 2000, "EasyAntiCheat_EOS", @"C:\Games\MyUnrealGame\EasyAntiCheat\EasyAntiCheat_EOS.exe"),
            new TrackedProcessInfo(2100, 2000, "MyUnrealGame-Win64-Shipping", @"C:\Games\MyUnrealGame\Binaries\Win64\MyUnrealGame-Win64-Shipping.exe", HasMainWindow: true)
        };

        var baseline = new HashSet<int> { 1000 };

        var best = GameProcessTracker.SelectBestCandidate(game, snapshot, baseline, launchedRootPid: 2000);
        Assert.NotNull(best);
        Assert.Equal(2100, best!.ProcessId);

        var promoted = GameProcessTracker.SelectBetterCandidateThanCurrent(
            game, snapshot, currentTrackedPid: 2000, baselinePids: baseline, launchedRootPid: 2000);
        Assert.NotNull(promoted);
        Assert.Equal(2100, promoted!.ProcessId);
    }

    [Fact]
    public void SelectBestCandidate_FindsRealGameAfterBootstrapperExitsOrSteamUriLaunch()
    {
        var game = new GameEntry
        {
            Name = "Cyberpunk 2077",
            InstallDirectory = @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077",
            ExecutablePath = @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe",
            LauncherSource = "Steam",
            LaunchUri = "steam://rungameid/1091500"
        };

        var snapshot = new[]
        {
            new TrackedProcessInfo(900, 100, "steam", @"C:\Program Files (x86)\Steam\steam.exe"),
            new TrackedProcessInfo(901, 900, "steamwebhelper", @"C:\Program Files (x86)\Steam\bin\cef\steamwebhelper.exe"),
            new TrackedProcessInfo(3000, 900, "CrashReporter", @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\CrashReporter.exe"),
            new TrackedProcessInfo(3100, 900, "Cyberpunk2077", @"D:\SteamLibrary\steamapps\common\Cyberpunk 2077\bin\x64\Cyberpunk2077.exe", HasMainWindow: true)
        };

        var baseline = new HashSet<int> { 900, 901 };

        // Steam URI launch has no launchedRootPid
        var best = GameProcessTracker.SelectBestCandidate(game, snapshot, baseline, launchedRootPid: null);
        Assert.NotNull(best);
        Assert.Equal(3100, best!.ProcessId);
    }

    [Fact]
    public void SelectBestCandidate_IgnoresAntiCheatStoreClientsAndUnrelatedPrefixDirectories()
    {
        var game = new GameEntry
        {
            Name = "Doom",
            InstallDirectory = @"C:\Games\Doom",
            ExecutablePath = @"C:\Games\Doom\Doom.exe"
        };

        var snapshot = new[]
        {
            // Similar directory prefix that must NOT match C:\Games\Doom\
            new TrackedProcessInfo(4001, 100, "DoomEternal", @"C:\Games\DoomEternal\DoomEternal.exe", HasMainWindow: true),
            new TrackedProcessInfo(4002, 100, "EasyAntiCheat", @"C:\Games\Doom\EasyAntiCheat.exe"),
            new TrackedProcessInfo(4003, 100, "BEService", @"C:\Games\Doom\BattlEye\BEService.exe"),
            new TrackedProcessInfo(4004, 100, "EpicGamesLauncher", @"C:\Program Files\Epic\EpicGamesLauncher.exe")
        };

        var best = GameProcessTracker.SelectBestCandidate(game, snapshot, baselinePids: new HashSet<int>());
        Assert.Null(best);
    }

    [Fact]
    public void SelectBestCandidate_DoesNotFalseIgnoreGamesWithOriginInTitle()
    {
        var game = new GameEntry
        {
            Name = "Assassins Creed Origins",
            InstallDirectory = @"D:\Games\ACOrigins",
            ExecutablePath = @"D:\Games\ACOrigins\ACOrigins.exe"
        };

        var snapshot = new[]
        {
            new TrackedProcessInfo(5001, 100, "Origin", @"C:\Program Files\Origin\Origin.exe"),
            new TrackedProcessInfo(5002, 5001, "ACOrigins", @"D:\Games\ACOrigins\ACOrigins.exe", HasMainWindow: true)
        };

        var best = GameProcessTracker.SelectBestCandidate(game, snapshot, baselinePids: new HashSet<int> { 5001 });
        Assert.NotNull(best);
        Assert.Equal(5002, best!.ProcessId);
    }

    [Fact]
    public void SelectBestCandidate_RespectsExcludedExitedPidsDuringHandoff()
    {
        var game = new GameEntry
        {
            Name = "TestGame",
            InstallDirectory = @"C:\Games\TestGame",
            ExecutablePath = @"C:\Games\TestGame\TestGame.exe"
        };

        var snapshot = new[]
        {
            new TrackedProcessInfo(6001, 100, "TestGame", @"C:\Games\TestGame\TestGame.exe"),
            new TrackedProcessInfo(6002, 6001, "TestGame", @"C:\Games\TestGame\TestGame.exe", HasMainWindow: true)
        };

        var excluded = new HashSet<int> { 6001 };
        var handoff = GameProcessTracker.SelectBestCandidate(
            game, snapshot, baselinePids: new HashSet<int>(), launchedRootPid: 6001, excludedPids: excluded);

        Assert.NotNull(handoff);
        Assert.Equal(6002, handoff!.ProcessId);
    }

    [Fact]
    public void TelemetryMonitor_SwitchTargetProcess_UpdatesTargetPidCleanly()
    {
        using var monitor = new TelemetryMonitor();
        monitor.SwitchTargetProcess(12345, "TestGame");
        Assert.Equal(12345, monitor.TargetProcessId);

        monitor.SwitchTargetProcess(67890, "TestGame");
        Assert.Equal(67890, monitor.TargetProcessId);
    }
}
