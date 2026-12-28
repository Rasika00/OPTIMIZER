using Microsoft.Diagnostics.Tracing;
using Microsoft.Diagnostics.Tracing.Session;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.Telemetry;

/// <summary>
/// Measures real game frame times (Average FPS and 1% Low FPS) using kernel ETW DXGI Present events
/// (<c>Microsoft-Windows-DXGI</c> — the exact ETW telemetry provider PresentMon uses under the hood),
/// with zero Xbox Game Bar dependency and minimal CPU/RAM overhead.
/// Also evaluates session performance against the user's target FPS to drive automatic progressive tuning.
/// </summary>
public sealed class TelemetryMonitor : IDisposable
{
    // Microsoft-Windows-DXGI ETW Provider GUID (same kernel source as Intel PresentMon)
    private static readonly Guid DxgiProviderGuid = new("CA11C036-0102-4A2D-A6AD-F03CFED5D3C9");
    private const string SessionName = "OPTIMIZER-DXGI-Telemetry";

    private readonly object _lock = new();
    private readonly List<double> _frameTimesMs = new(capacity: 4096);

    private TraceEventSession? _session;
    private Task? _processingTask;
    private int _targetPid;
    private string _gameName = string.Empty;
    private DateTime _startedUtc;
    private double _lastPresentTimeMs = -1;
    private bool _disposed;

    public bool IsRunning => _session != null;

    public int TargetProcessId => Volatile.Read(ref _targetPid);

    public int CapturedFramesCount
    {
        get
        {
            lock (_lock)
                return _frameTimesMs.Count;
        }
    }

    /// <summary>
    /// Atomically retargets the active ETW session to a child or replacement game process
    /// (for example when a bootstrapper hands off to a <c>*-Win64-Shipping.exe</c> process)
    /// without restarting the kernel trace session.
    /// </summary>
    public void SwitchTargetProcess(int newProcessId, string? gameName = null)
    {
        if (_session == null)
        {
            string resolvedName;
            lock (_lock)
            {
                resolvedName = !string.IsNullOrWhiteSpace(gameName) ? gameName : _gameName;
            }
            StartForProcess(newProcessId, resolvedName);
            return;
        }

        lock (_lock)
        {
            Volatile.Write(ref _targetPid, newProcessId);
            if (!string.IsNullOrWhiteSpace(gameName))
                _gameName = gameName;
            _lastPresentTimeMs = -1;
        }
    }

    public void StartForProcess(int processId, string gameName)
    {
        StopAndSummarize();

        lock (_lock)
        {
            _frameTimesMs.Clear();
            Volatile.Write(ref _targetPid, processId);
            _gameName = gameName;
            _startedUtc = DateTime.UtcNow;
            _lastPresentTimeMs = -1;
        }

        try
        {
            // Clean up any stale session from a previous unexpected termination
            try
            {
                using var stale = TraceEventSession.GetActiveSession(SessionName);
                stale?.Stop();
            }
            catch { }

            var session = new TraceEventSession(SessionName)
            {
                StopOnDispose = true
            };

            // Event ID 42 = IDXGISwapChain::Present Start on Microsoft-Windows-DXGI
            session.EnableProvider(DxgiProviderGuid, TraceEventLevel.Informational, matchAnyKeywords: 0xFFFFFFFF);
            session.Source.Dynamic.All += OnDxgiEvent;

            _session = session;
            _processingTask = Task.Run(() =>
            {
                try { session.Source.Process(); }
                catch { /* Session stopped cleanly */ }
            });
        }
        catch
        {
            // If ETW cannot open (e.g. non-admin test run), continue gracefully with 0 frames
            _session = null;
        }
    }

    private void OnDxgiEvent(TraceEvent evt)
    {
        if (evt.ProcessID != Volatile.Read(ref _targetPid))
            return;

        // IDXGISwapChain::Present Start (Event ID 42) or Present1 Start (Event ID 55)
        int id = (int)evt.ID;
        if (id != 42 && id != 55 && !evt.EventName.Contains("Present/Start", StringComparison.OrdinalIgnoreCase))
            return;

        double nowMs = evt.TimeStampRelativeMSec;
        lock (_lock)
        {
            if (_lastPresentTimeMs >= 0)
            {
                double dt = nowMs - _lastPresentTimeMs;
                // Filter out pause menus / alt-tab stalls (> 500 ms) and duplicate events (< 1 ms)
                if (dt is >= 1.0 and <= 500.0)
                {
                    // Cap memory to last ~120,000 frames (~33 mins at 60 FPS, < 1 MB RAM)
                    if (_frameTimesMs.Count < 120_000)
                        _frameTimesMs.Add(dt);
                }
            }
            _lastPresentTimeMs = nowMs;
        }
    }

    public TelemetrySummary StopAndSummarize()
    {
        var session = _session;
        _session = null;

        if (session != null)
        {
            try { session.Stop(); } catch { }
            try { _processingTask?.Wait(TimeSpan.FromSeconds(2)); } catch { }
            try { session.Dispose(); } catch { }
        }
        _processingTask = null;

        double[] snapshot;
        string gameName;
        int pid;
        DateTime started;
        lock (_lock)
        {
            snapshot = _frameTimesMs.ToArray();
            gameName = _gameName;
            pid = _targetPid;
            started = _startedUtc;
        }

        var duration = started == default ? TimeSpan.Zero : DateTime.UtcNow - started;
        return ComputeSummary(gameName, pid, duration, snapshot);
    }

    /// <summary>
    /// Pure calculation of Average FPS, 1% Low FPS (from 99th-percentile frame time),
    /// average frametime, and frametime standard deviation. Directly unit-testable.
    /// </summary>
    public static TelemetrySummary ComputeSummary(
        string gameName,
        int processId,
        TimeSpan duration,
        IReadOnlyList<double> frameTimesMs)
    {
        if (frameTimesMs.Count == 0)
        {
            return new TelemetrySummary
            {
                GameName = gameName,
                ProcessId = processId,
                Duration = duration,
                TotalFrames = 0,
                AverageFps = 0,
                OnePercentLowFps = 0,
                AverageFrameTimeMs = 0,
                FrameTimeStdDevMs = 0
            };
        }

        double sum = 0;
        for (int i = 0; i < frameTimesMs.Count; i++)
            sum += frameTimesMs[i];

        double avgMs = sum / frameTimesMs.Count;
        double avgFps = avgMs > 0 ? 1000.0 / avgMs : 0;

        double varianceSum = 0;
        for (int i = 0; i < frameTimesMs.Count; i++)
        {
            double diff = frameTimesMs[i] - avgMs;
            varianceSum += diff * diff;
        }
        double stdDevMs = Math.Sqrt(varianceSum / frameTimesMs.Count);

        // 1% Low FPS: average of the slowest 1% of frames
        var sorted = frameTimesMs.OrderByDescending(x => x).ToArray();
        int worstCount = Math.Max(1, (int)Math.Ceiling(sorted.Length * 0.01));
        double worstSum = 0;
        for (int i = 0; i < worstCount; i++)
            worstSum += sorted[i];
        double onePercentLowMs = worstSum / worstCount;
        double onePercentLowFps = onePercentLowMs > 0 ? 1000.0 / onePercentLowMs : 0;

        return new TelemetrySummary
        {
            GameName = gameName,
            ProcessId = processId,
            Duration = duration,
            TotalFrames = frameTimesMs.Count,
            AverageFps = Math.Round(avgFps, 1),
            OnePercentLowFps = Math.Round(onePercentLowFps, 1),
            AverageFrameTimeMs = Math.Round(avgMs, 2),
            FrameTimeStdDevMs = Math.Round(stdDevMs, 2)
        };
    }

    /// <summary>
    /// Performance Feedback Loop: compares real measured Average FPS and 1% Low FPS
    /// against the user's target FPS and recommends stepping down to the next deeper
    /// optimization tier (or dropping internal resolution scale by another 10%) if lagging/stuttering.
    /// </summary>
    public static AutoAdjustRecommendation EvaluateFeedback(
        TelemetrySummary summary,
        int targetFps,
        OptimizationTier currentTier,
        int currentResolutionScale)
    {
        if (summary.TotalFrames < 60)
        {
            return new AutoAdjustRecommendation(
                ShouldStepDown: false,
                RecommendedTier: currentTier,
                RecommendedResolutionScale: currentResolutionScale,
                Reason: "Not enough frames captured yet (play for at least a few seconds).");
        }

        bool belowAvgTarget = summary.AverageFps < targetFps * 0.90;
        bool heavyStutter = summary.OnePercentLowFps < targetFps * 0.65;

        if (!belowAvgTarget && !heavyStutter)
        {
            return new AutoAdjustRecommendation(
                ShouldStepDown: false,
                RecommendedTier: currentTier,
                RecommendedResolutionScale: currentResolutionScale,
                Reason: $"Smooth! Hit target ({summary.AverageFps:F1} FPS avg, {summary.OnePercentLowFps:F1} FPS 1% low vs {targetFps} FPS target).");
        }

        var (nextTier, nextScale) = ComputeNextDeeperStep(currentTier, currentResolutionScale);
        bool canGoDeeper = nextTier != currentTier || nextScale < currentResolutionScale;

        string issue = belowAvgTarget && heavyStutter
            ? $"Average ({summary.AverageFps:F1} FPS) & 1% Lows ({summary.OnePercentLowFps:F1} FPS) below {targetFps} FPS target"
            : belowAvgTarget
                ? $"Average FPS ({summary.AverageFps:F1}) below {targetFps} FPS target"
                : $"Stuttering detected (1% Low = {summary.OnePercentLowFps:F1} FPS vs {targetFps} FPS target)";

        if (!canGoDeeper)
        {
            return new AutoAdjustRecommendation(
                ShouldStepDown: false,
                RecommendedTier: currentTier,
                RecommendedResolutionScale: currentResolutionScale,
                Reason: $"{issue}. Already at maximum Potato optimization (50% scale).");
        }

        return new AutoAdjustRecommendation(
            ShouldStepDown: true,
            RecommendedTier: nextTier,
            RecommendedResolutionScale: nextScale,
            Reason: $"{issue} -> Stepping down to {nextTier} ({nextScale}% resolution scale).");
    }

    public static (OptimizationTier NextTier, int NextScale) ComputeNextDeeperStep(
        OptimizationTier currentTier,
        int currentResolutionScale)
    {
        if (currentTier < OptimizationTier.Potato)
        {
            var nextTier = currentTier + 1;
            int nextScale = nextTier switch
            {
                OptimizationTier.Low => Math.Min(currentResolutionScale, 80),
                OptimizationTier.UltraLow => Math.Min(currentResolutionScale, 65),
                OptimizationTier.Potato => Math.Min(currentResolutionScale, 50),
                _ => currentResolutionScale
            };
            return (nextTier, Math.Max(50, nextScale));
        }

        int steppedScale = Math.Max(50, currentResolutionScale - 10);
        return (OptimizationTier.Potato, steppedScale);
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopAndSummarize();
    }
}
