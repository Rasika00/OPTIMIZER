using OPTIMIZER.Core.Hardware;
using OPTIMIZER.Core.Models;
using OPTIMIZER.Core.Telemetry;

namespace OPTIMIZER.Tests;

public sealed class HardwareProfilerAndTelemetryTests
{
    [Fact]
    public void ClassifyTier_ClassifiesIntegratedLowMidAndHighEndAccurately()
    {
        Assert.Equal(HardwareTier.IntegratedLowEnd, HardwareProfiler.ClassifyTier(true, 0.13, 12, 5, 4));
        Assert.Equal(HardwareTier.LowEnd, HardwareProfiler.ClassifyTier(false, 4.0, 16, 8, 6));
        Assert.Equal(HardwareTier.MidRange, HardwareProfiler.ClassifyTier(false, 6.0, 16, 8, 6));
        Assert.Equal(HardwareTier.HighEnd, HardwareProfiler.ClassifyTier(false, 12.0, 32, 20, 8));
    }

    [Fact]
    public void ComputeSummary_CalculatesAccurateAverageFpsAndOnePercentLow()
    {
        // 99 smooth 16.67ms frames (~60 FPS) + 1 hitch frame of 100ms (10 FPS)
        var frames = Enumerable.Repeat(16.6667, 99).Concat(new[] { 100.0 }).ToList();
        var summary = TelemetryMonitor.ComputeSummary("Gears5", 1234, TimeSpan.FromSeconds(2), frames);

        Assert.Equal(100, summary.TotalFrames);
        Assert.InRange(summary.AverageFps, 56.0, 58.0);
        Assert.Equal(10.0, summary.OnePercentLowFps);
    }

    [Fact]
    public void EvaluateFeedback_StepsDownWhenBelowTargetOrStuttering_AndStaysWhenSmooth()
    {
        // Lagging at 20 FPS when target is 30 FPS -> step down Low -> UltraLow (65%)
        var lagging = new TelemetrySummary { GameName = "Gears5", TotalFrames = 300, AverageFps = 20.5, OnePercentLowFps = 12.0 };
        var rec1 = TelemetryMonitor.EvaluateFeedback(lagging, targetFps: 30, OptimizationTier.Low, 80);
        Assert.True(rec1.ShouldStepDown);
        Assert.Equal(OptimizationTier.UltraLow, rec1.RecommendedTier);
        Assert.Equal(65, rec1.RecommendedResolutionScale);

        // Stuttering (avg 32 FPS ok, but 1% low is 14 FPS < 65% of 30) -> step down UltraLow -> Potato (50%)
        var stuttering = new TelemetrySummary { GameName = "Gears5", TotalFrames = 300, AverageFps = 32.0, OnePercentLowFps = 14.0 };
        var rec2 = TelemetryMonitor.EvaluateFeedback(stuttering, targetFps: 30, OptimizationTier.UltraLow, 65);
        Assert.True(rec2.ShouldStepDown);
        Assert.Equal(OptimizationTier.Potato, rec2.RecommendedTier);
        Assert.Equal(50, rec2.RecommendedResolutionScale);

        // Smooth 31 FPS avg, 27 FPS 1% low -> keep current settings
        var smooth = new TelemetrySummary { GameName = "Gears5", TotalFrames = 300, AverageFps = 31.0, OnePercentLowFps = 27.0 };
        var rec3 = TelemetryMonitor.EvaluateFeedback(smooth, targetFps: 30, OptimizationTier.UltraLow, 65);
        Assert.False(rec3.ShouldStepDown);
    }
}
