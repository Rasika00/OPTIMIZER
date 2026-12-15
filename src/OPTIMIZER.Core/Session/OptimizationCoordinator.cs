using System.Diagnostics;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Hardware;
using OPTIMIZER.Core.Logging;
using OPTIMIZER.Core.Models;
using OPTIMIZER.Core.System;
using OPTIMIZER.Core.Telemetry;

namespace OPTIMIZER.Core.Session;

public sealed record LaunchSessionResult(
    bool Launched,
    string StatusMessage,
    IReadOnlyList<ConfigChangeRecord> AppliedConfigChanges,
    TelemetrySummary? Telemetry,
    AutoAdjustRecommendation? Recommendation);

/// <summary>
/// Orchestrates the complete One-Click Automatic Optimization workflow:
/// Backup & tune game configs -> Apply lightweight system boost -> Launch & raise game priority ->
/// Trim OPTIMIZER RAM footprint -> Measure real ETW DXGI FPS/1% Low -> Evaluate auto-adjust feedback ->
/// Revert power plan cleanly on exit.
/// </summary>
public sealed class OptimizationCoordinator : IDisposable
{
    public HardwareProfiler HardwareProfiler { get; }
    public GameConfigManager ConfigManager { get; }
    public SystemOptimizer SystemOptimizer { get; }
    public TelemetryMonitor TelemetryMonitor { get; }
    public ChangeLogger Logger => ConfigManager.Logger;

    public HardwareProfile Hardware { get; private set; }
    public bool IsGameRunning { get; private set; }
    public string? ActiveGameName { get; private set; }

    public event Action<string>? SessionStateChanged;

    public OptimizationCoordinator(string? dataDirectory = null, string? appBaseDirectory = null)
    {
        var logger = new ChangeLogger(dataDirectory);
        HardwareProfiler = new HardwareProfiler();
        ConfigManager = new GameConfigManager(logger, dataDirectory);
        SystemOptimizer = new SystemOptimizer(logger, appBaseDirectory);
        TelemetryMonitor = new TelemetryMonitor();
        Hardware = HardwareProfiler.ProfileSystem();
    }

    public HardwareProfile RefreshHardwareProfile()
    {
        Hardware = HardwareProfiler.ProfileSystem();
        return Hardware;
    }

    public IReadOnlyList<ConfigChangeRecord> ApplyConfigOnly(GameEntry game)
    {
        Logger.LogHeader($"Apply Optimization: {game.Name}");
        var plan = HardwareProfiler.BuildTuningPlan(
            Hardware, game.CurrentTier, game.TargetFps, game.CustomResolutionScalePercent);
        return ConfigManager.BackupAndApplyTuning(game, plan);
    }

    public (OptimizationTier NewTier, int NewScale, IReadOnlyList<ConfigChangeRecord> Changes) OptimizeDeeper(GameEntry game)
    {
        var currentPlan = HardwareProfiler.BuildTuningPlan(
            Hardware, game.CurrentTier, game.TargetFps, game.CustomResolutionScalePercent);

        var (nextTier, nextScale) = TelemetryMonitor.ComputeNextDeeperStep(
            game.CurrentTier, currentPlan.ResolutionScalePercent);

        game.CurrentTier = nextTier;
        game.CustomResolutionScalePercent = nextScale;

        Logger.LogHeader($"Optimize Deeper: {game.Name} -> {nextTier} ({nextScale}% scale)");
        var newPlan = HardwareProfiler.BuildTuningPlan(Hardware, nextTier, game.TargetFps, nextScale);
        var changes = ConfigManager.BackupAndApplyTuning(game, newPlan);

        return (nextTier, nextScale, changes);
    }

    public int RestoreDefaults(GameEntry game)
    {
        Logger.LogHeader($"Restore Defaults: {game.Name}");
        int restored = ConfigManager.RestoreDefaults(game);
        SystemOptimizer.RevertPowerPlan();
        game.CurrentTier = Hardware.RecommendedOptimizationTier;
        game.CustomResolutionScalePercent = null;
        return restored;
    }

    public async Task<LaunchSessionResult> OptimizeAndLaunchAsync(
        GameEntry game,
        AppPreferences prefs,
        Action<GameEntry>? onGameUpdated = null,
        CancellationToken cancellationToken = default)
    {
        if (IsGameRunning)
        {
            return new LaunchSessionResult(
                false,
                $"Another game session ({ActiveGameName}) is already running.",
                Array.Empty<ConfigChangeRecord>(),
                null,
                null);
        }

        if (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath))
        {
            return new LaunchSessionResult(
                false,
                $"Game executable not found: {game.ExecutablePath}",
                Array.Empty<ConfigChangeRecord>(),
                null,
                null);
        }

        Logger.LogHeader($"Optimize & Launch: {game.Name} ({game.CurrentTier}, Target {game.TargetFps} FPS)");

        // 1. Backup & apply game config tuning
        var plan = HardwareProfiler.BuildTuningPlan(
            Hardware, game.CurrentTier, game.TargetFps, game.CustomResolutionScalePercent);
        var configChanges = ConfigManager.BackupAndApplyTuning(game, plan);

        // 2. Apply lightweight pre-launch system boost (Power Plan + Game Mode + optional Magpie)
        SystemOptimizer.ApplyPreLaunchSystemBoost(prefs, game.EnableMagpieUpscaling);

        // 3. Launch game process
        Process? gameProc = null;
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = game.ExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(game.ExecutablePath) ?? game.InstallDirectory,
                UseShellExecute = true
            };
            gameProc = Process.Start(psi);
        }
        catch (Exception ex)
        {
            SystemOptimizer.RevertSystemBoost(prefs.MagpieAutoCloseOnExit);
            Logger.LogAction("LAUNCH", $"Failed to launch '{game.ExecutablePath}': {ex.Message}");
            return new LaunchSessionResult(false, $"Failed to launch game: {ex.Message}", configChanges, null, null);
        }

        if (gameProc == null)
        {
            SystemOptimizer.RevertSystemBoost(prefs.MagpieAutoCloseOnExit);
            return new LaunchSessionResult(false, "Windows did not return a process handle for the launched game.", configChanges, null, null);
        }

        IsGameRunning = true;
        ActiveGameName = game.Name;
        SessionStateChanged?.Invoke($"Running {game.Name} — UI polling paused, telemetry active");

        TelemetrySummary? summary = null;
        AutoAdjustRecommendation? recommendation = null;

        try
        {
            // Give the game a moment to initialize before boosting priority & attaching ETW DXGI
            await Task.Delay(1500, cancellationToken).ConfigureAwait(false);

            if (prefs.BoostGamePriority && !gameProc.HasExited)
                SystemOptimizer.BoostGameProcess(gameProc);

            // Attach ETW DXGI frame-time telemetry (PresentMon kernel provider)
            if (!gameProc.HasExited)
                TelemetryMonitor.StartForProcess(gameProc.Id, game.Name);

            // Trim OPTIMIZER's own RAM footprint (< 50 MB) while the game runs
            SystemOptimizer.TrimOwnMemoryFootprint();

            // Wait cleanly for game exit with zero busy polling
            await gameProc.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // App closing while game runs
        }
        finally
        {
            summary = TelemetryMonitor.StopAndSummarize();
            SystemOptimizer.RevertSystemBoost(prefs.MagpieAutoCloseOnExit);
            try { gameProc.Dispose(); } catch { }

            IsGameRunning = false;
            ActiveGameName = null;
        }

        // 4. Evaluate real FPS / 1% Low telemetry feedback loop
        recommendation = TelemetryMonitor.EvaluateFeedback(
            summary,
            game.TargetFps,
            game.CurrentTier,
            plan.ResolutionScalePercent);

        game.LastAverageFps = summary.AverageFps;
        game.LastOnePercentLowFps = summary.OnePercentLowFps;
        game.LastPlayedUtc = DateTime.UtcNow;

        if (prefs.AutoStepDownOnLowFps && recommendation.ShouldStepDown)
        {
            game.CurrentTier = recommendation.RecommendedTier;
            game.CustomResolutionScalePercent = recommendation.RecommendedResolutionScale;
            Logger.LogAction(
                "AUTO-ADJUST",
                $"{game.Name}: Automatically stepped down to {game.CurrentTier} ({game.CustomResolutionScalePercent}% scale) for next launch.");
        }

        Logger.LogTelemetry(summary, recommendation);
        onGameUpdated?.Invoke(game);

        var doneMsg = summary.TotalFrames > 0
            ? $"Session ended: {summary.AverageFps:F1} FPS avg, {summary.OnePercentLowFps:F1} FPS 1% low. {recommendation.Reason}"
            : "Session ended and Windows Power Plan restored cleanly.";
        SessionStateChanged?.Invoke(doneMsg);

        return new LaunchSessionResult(true, doneMsg, configChanges, summary, recommendation);
    }

    public void Dispose()
    {
        TelemetryMonitor.Dispose();
        SystemOptimizer.RevertSystemBoost(autoCloseMagpie: true);
    }
}
