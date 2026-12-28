using System.Text.Json.Serialization;

namespace OPTIMIZER.Core.Models;

public enum HardwareTier
{
    IntegratedLowEnd = 0,
    LowEnd = 1,
    MidRange = 2,
    HighEnd = 3
}

public enum OptimizationTier
{
    Balanced = 0,
    Low = 1,
    UltraLow = 2,
    Potato = 3
}

public enum GameEngine
{
    Unknown = 0,
    UnrealEngine4 = 1,
    UnrealEngine5 = 2,
    Unity = 3,
    CryEngine = 4,
    Generic = 5
}

public sealed record HardwareProfile
{
    public string GpuName { get; init; } = "Unknown GPU";
    public uint GpuVendorId { get; init; }
    public bool IsIntegratedGpu { get; init; }
    public double DedicatedVramGb { get; init; }
    public double SharedMemoryGb { get; init; }

    public string CpuName { get; init; } = "Unknown CPU";
    public int PhysicalCores { get; init; }
    public int LogicalProcessors { get; init; }
    public int CpuMaxClockMhz { get; init; }

    public double TotalRamGb { get; init; }
    public double AvailableRamGb { get; init; }

    public bool IsGameModeEnabled { get; init; }
    public bool IsHagsSupported { get; init; }
    public bool IsHagsEnabled { get; init; }

    public HardwareTier Tier { get; init; }
    public OptimizationTier RecommendedOptimizationTier { get; init; }
    public int RecommendedTargetFps { get; init; } = 30;

    public string TierDisplayName => Tier switch
    {
        HardwareTier.IntegratedLowEnd => "Integrated / Low-End",
        HardwareTier.LowEnd => "Entry Discrete (Low-End)",
        HardwareTier.MidRange => "Mid-Range",
        HardwareTier.HighEnd => "High-End",
        _ => "Unknown"
    };
}

public sealed class GameEntry
{
    public string Id { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ExecutablePath { get; set; } = string.Empty;
    public string InstallDirectory { get; set; } = string.Empty;
    public string LauncherSource { get; set; } = "Manual";
    public string? LauncherAppId { get; set; }
    public string? LaunchUri { get; set; }
    public bool PreferLauncherUri { get; set; } = true;
    public GameEngine Engine { get; set; } = GameEngine.Unknown;

    public string? ConfigDirectory { get; set; }
    public List<string> DetectedConfigFiles { get; set; } = new();

    public OptimizationTier CurrentTier { get; set; } = OptimizationTier.Low;
    public int TargetFps { get; set; } = 30;
    public int? CustomResolutionScalePercent { get; set; }
    public bool EnableMagpieUpscaling { get; set; }
    public bool HasBackup { get; set; }

    public double LastAverageFps { get; set; }
    public double LastOnePercentLowFps { get; set; }
    public DateTime? LastPlayedUtc { get; set; }

    [JsonIgnore]
    public string ExecutableName => string.IsNullOrWhiteSpace(ExecutablePath)
        ? Name
        : Path.GetFileName(ExecutablePath);
}

public sealed record ConfigChangeRecord(
    string FilePath,
    string Section,
    string Key,
    string? OldValue,
    string NewValue);

public sealed record TuningPlan
{
    public OptimizationTier Tier { get; init; }
    public int TargetFps { get; init; }
    public int ResolutionScalePercent { get; init; }
    public int? TargetWidth { get; init; }
    public int? TargetHeight { get; init; }
    public bool DisableShadows { get; init; }
    public bool DisableFoliage { get; init; }
    public bool DisablePostProcessing { get; init; }
    public bool DisableAntiAliasing { get; init; }
    public bool DisableVolumetricFogAndBloom { get; init; }
    public bool UsePotatoOverrides { get; init; }
}

public sealed record TelemetrySummary
{
    public string GameName { get; init; } = string.Empty;
    public int ProcessId { get; init; }
    public TimeSpan Duration { get; init; }
    public int TotalFrames { get; init; }
    public double AverageFps { get; init; }
    public double OnePercentLowFps { get; init; }
    public double AverageFrameTimeMs { get; init; }
    public double FrameTimeStdDevMs { get; init; }
    public string TelemetrySource { get; init; } = "ETW DXGI";
    public DateTime CapturedUtc { get; init; } = DateTime.UtcNow;
}

public sealed record AutoAdjustRecommendation(
    bool ShouldStepDown,
    OptimizationTier RecommendedTier,
    int RecommendedResolutionScale,
    string Reason);

public sealed class AppPreferences
{
    public bool EnableWindowsGameMode { get; set; } = true;
    public bool SwitchPowerPlan { get; set; } = true;
    public bool BoostGamePriority { get; set; } = true;
    public bool AutoStepDownOnLowFps { get; set; } = true;
    public bool LaunchViaStoreClientWhenAvailable { get; set; } = true;
    public int ProcessDiscoveryTimeoutSeconds { get; set; } = 30;
    public int DefaultTargetFps { get; set; } = 30;
    public bool MagpieLaunchMinimized { get; set; } = true;
    public bool MagpieAutoCloseOnExit { get; set; } = true;
    public string ThemeName { get; set; } = "HydraHud";
}
