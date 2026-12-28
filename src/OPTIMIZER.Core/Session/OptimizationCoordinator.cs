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
    AutoAdjustRecommendation? Recommendation,
    int? TrackedProcessId = null,
    string? LaunchMode = null);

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

    public static bool ShouldLaunchViaUri(GameEntry game, AppPreferences prefs) =>
        prefs.LaunchViaStoreClientWhenAvailable &&
        game.PreferLauncherUri &&
        !string.IsNullOrWhiteSpace(game.LaunchUri);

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

        bool useUri = ShouldLaunchViaUri(game, prefs);
        if (!useUri && (string.IsNullOrWhiteSpace(game.ExecutablePath) || !File.Exists(game.ExecutablePath)))
        {
            return new LaunchSessionResult(
                false,
                $"Game executable not found: {game.ExecutablePath}",
                Array.Empty<ConfigChangeRecord>(),
                null,
                null);
        }

        var launchMode = useUri ? $"{game.LauncherSource} URI" : "Direct Executable";
        Logger.LogHeader($"Optimize & Launch: {game.Name} ({game.CurrentTier}, Target {game.TargetFps} FPS, Mode: {launchMode})");

        // 1. Backup & apply game config tuning
        var plan = HardwareProfiler.BuildTuningPlan(
            Hardware, game.CurrentTier, game.TargetFps, game.CustomResolutionScalePercent);
        var configChanges = ConfigManager.BackupAndApplyTuning(game, plan);

        // 2. Apply lightweight pre-launch system boost (Power Plan + Game Mode + optional Magpie)
        SystemOptimizer.ApplyPreLaunchSystemBoost(prefs, game.EnableMagpieUpscaling);

        // 3. Snapshot pre-existing PIDs so child/store-launched process discovery ignores unrelated apps
        var baselinePids = GameProcessTracker.CaptureProcessIdSnapshot();

        // 4. Launch game via Store URI (Steam/Epic) or direct executable
        Process? trackedProc = null;
        int? launchedRootPid = null;
        try
        {
            if (useUri)
            {
                Logger.LogAction("LAUNCH", $"Starting '{game.Name}' via {game.LauncherSource} URI: {game.LaunchUri}");
                using var uriStub = Process.Start(new ProcessStartInfo
                {
                    FileName = game.LaunchUri!,
                    UseShellExecute = true
                });
            }
            else
            {
                Logger.LogAction("LAUNCH", $"Starting '{game.Name}' directly: {game.ExecutablePath}");
                var psi = new ProcessStartInfo
                {
                    FileName = game.ExecutablePath,
                    WorkingDirectory = Path.GetDirectoryName(game.ExecutablePath) ?? game.InstallDirectory,
                    UseShellExecute = true
                };
                trackedProc = Process.Start(psi);
                if (trackedProc != null)
                    launchedRootPid = trackedProc.Id;
            }
        }
        catch (Exception ex)
        {
            SystemOptimizer.RevertSystemBoost(prefs.MagpieAutoCloseOnExit);
            var target = useUri ? game.LaunchUri : game.ExecutablePath;
            Logger.LogAction("LAUNCH", $"Failed to launch '{target}': {ex.Message}");
            return new LaunchSessionResult(false, $"Failed to launch game: {ex.Message}", configChanges, null, null, null, launchMode);
        }

        IsGameRunning = true;
        ActiveGameName = game.Name;

        TelemetrySummary? summary = null;
        AutoAdjustRecommendation? recommendation = null;
        int? lastTrackedPid = launchedRootPid;

        try
        {
            // For URI launches (or shell launches returning null), wait for the real game process to spawn
            if (trackedProc == null)
            {
                int timeoutSeconds = Math.Clamp(prefs.ProcessDiscoveryTimeoutSeconds, 5, 120);
                SessionStateChanged?.Invoke($"Launching {game.Name} via {game.LauncherSource} — waiting for game process (up to {timeoutSeconds}s)...");

                trackedProc = await GameProcessTracker.WaitForGameProcessAsync(
                    game,
                    baselinePids,
                    TimeSpan.FromSeconds(timeoutSeconds),
                    launchedRootPid: null,
                    excludedPids: null,
                    cancellationToken).ConfigureAwait(false);

                if (trackedProc == null)
                {
                    Logger.LogAction("PROCESS", $"Timed out after {timeoutSeconds}s waiting for '{game.Name}' process after {launchMode} launch.");
                    return new LaunchSessionResult(
                        false,
                        $"Launched {game.Name} via {game.LauncherSource}, but no game process was detected within {timeoutSeconds}s. Power Plan restored.",
                        configChanges,
                        null,
                        null,
                        null,
                        launchMode);
                }

                launchedRootPid = trackedProc.Id;
                Logger.LogAction("PROCESS", $"Detected game process for '{game.Name}': {SafeGetProcessName(trackedProc, game.Name)} (PID {trackedProc.Id})");
            }

            var exitedPids = new HashSet<int>();
            bool telemetryStarted = false;

            while (trackedProc != null && !cancellationToken.IsCancellationRequested)
            {
                int currentPid = trackedProc.Id;
                lastTrackedPid = currentPid;
                string currentProcName = SafeGetProcessName(trackedProc, game.Name);
                var trackedSinceUtc = DateTime.UtcNow;

                // Brief settle window before priority boost & checking for immediate child spawns
                if (!trackedProc.HasExited)
                    await Task.Delay(1200, cancellationToken).ConfigureAwait(false);

                // If a bootstrapper already spawned the real binary (e.g. *-Win64-Shipping.exe), promote immediately
                if (!trackedProc.HasExited)
                {
                    var immediateChild = GameProcessTracker.TryFindBetterActiveProcess(
                        game, currentPid, baselinePids, launchedRootPid, exitedPids);
                    if (immediateChild != null)
                    {
                        var childName = SafeGetProcessName(immediateChild, game.Name);
                        Logger.LogAction("PROCESS", $"Promoted tracking: {currentProcName} (PID {currentPid}) -> {childName} (PID {immediateChild.Id})");
                        SafeDispose(trackedProc);
                        trackedProc = immediateChild;
                        currentPid = trackedProc.Id;
                        lastTrackedPid = currentPid;
                        currentProcName = childName;
                    }
                }

                if (prefs.BoostGamePriority && !trackedProc.HasExited)
                    SystemOptimizer.BoostGameProcess(trackedProc);

                // Attach or seamlessly retarget ETW DXGI frame-time telemetry (PresentMon kernel provider)
                if (!trackedProc.HasExited)
                {
                    if (!telemetryStarted)
                    {
                        TelemetryMonitor.StartForProcess(currentPid, game.Name);
                        telemetryStarted = true;
                    }
                    else if (TelemetryMonitor.TargetProcessId != currentPid)
                    {
                        TelemetryMonitor.SwitchTargetProcess(currentPid, game.Name);
                    }
                }

                SessionStateChanged?.Invoke($"Running {game.Name} ({currentProcName}, PID {currentPid}) — UI polling paused, telemetry active");

                // Trim OPTIMIZER's own RAM footprint (< 50 MB) while the game runs
                SystemOptimizer.TrimOwnMemoryFootprint();

                // Wait cleanly for exit with zero busy polling, plus a single one-shot 5s check for
                // launchers that stay open in the background while spawning the rendering child process.
                var exitTask = trackedProc.WaitForExitAsync(cancellationToken);
                using var checkCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var checkDelayTask = Task.Delay(TimeSpan.FromSeconds(5), checkCts.Token);
                var firstCompleted = await Task.WhenAny(exitTask, checkDelayTask).ConfigureAwait(false);

                if (firstCompleted == checkDelayTask && !exitTask.IsCompleted)
                {
                    var promoted = GameProcessTracker.TryFindBetterActiveProcess(
                        game, currentPid, baselinePids, launchedRootPid, exitedPids);
                    if (promoted != null && TelemetryMonitor.CapturedFramesCount == 0)
                    {
                        var promotedName = SafeGetProcessName(promoted, game.Name);
                        Logger.LogAction("PROCESS", $"Child game process spawned while {currentProcName} (PID {currentPid}) remained open -> tracking {promotedName} (PID {promoted.Id})");
                        SafeDispose(trackedProc);
                        trackedProc = promoted;
                        continue;
                    }

                    // No promotion needed — block cleanly with zero polling until game exits
                    await exitTask.ConfigureAwait(false);
                }
                else
                {
                    checkCts.Cancel();
                    await exitTask.ConfigureAwait(false);
                }

                exitedPids.Add(currentPid);
                var elapsed = DateTime.UtcNow - trackedSinceUtc;
                SafeDispose(trackedProc);
                trackedProc = null;

                // If the process ran briefly (< 20s) OR rendered 0 DXGI frames (e.g. bootstrapper,
                // anti-cheat stub, store DRM relaunch, or pre-game launcher window), check for handoff.
                bool likelyBootstrapper = elapsed < TimeSpan.FromSeconds(20) || TelemetryMonitor.CapturedFramesCount == 0;
                if (!likelyBootstrapper)
                    break;

                var handoffTimeout = elapsed < TimeSpan.FromSeconds(20)
                    ? TimeSpan.FromSeconds(8)
                    : TimeSpan.FromSeconds(4);

                SessionStateChanged?.Invoke($"Checking for child or relaunched process for {game.Name}...");
                var replacement = await GameProcessTracker.WaitForGameProcessAsync(
                    game,
                    baselinePids,
                    handoffTimeout,
                    launchedRootPid,
                    exitedPids,
                    cancellationToken).ConfigureAwait(false);

                if (replacement != null)
                {
                    var replacementName = SafeGetProcessName(replacement, game.Name);
                    Logger.LogAction("PROCESS", $"Handoff detected: {currentProcName} (PID {currentPid}) exited after {elapsed.TotalSeconds:F1}s -> now tracking {replacementName} (PID {replacement.Id})");
                    trackedProc = replacement;
                }
            }
        }
        catch (OperationCanceledException)
        {
            // App closing while game runs
        }
        finally
        {
            summary = TelemetryMonitor.StopAndSummarize();
            SystemOptimizer.RevertSystemBoost(prefs.MagpieAutoCloseOnExit);
            SafeDispose(trackedProc);

            IsGameRunning = false;
            ActiveGameName = null;
        }

        // 5. Evaluate real FPS / 1% Low telemetry feedback loop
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

        return new LaunchSessionResult(true, doneMsg, configChanges, summary, recommendation, lastTrackedPid, launchMode);
    }

    private static string SafeGetProcessName(Process proc, string fallback)
    {
        try { return proc.ProcessName; }
        catch { return fallback; }
    }

    private static void SafeDispose(Process? proc)
    {
        if (proc == null) return;
        try { proc.Dispose(); } catch { }
    }

    public void Dispose()
    {
        TelemetryMonitor.Dispose();
        SystemOptimizer.RevertSystemBoost(autoCloseMagpie: true);
    }
}
