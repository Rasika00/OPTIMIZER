using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Journal;
using OPTIMIZER.Core.Monitoring;
using OPTIMIZER.Core.Optimization;
using OPTIMIZER.Core.Profiles;

namespace OPTIMIZER.App.Services;

public class ServiceRegistry
{
    public DetectionOrchestrator? Orchestrator { get; set; }
    public OptimizationEngine? Engine { get; set; }
    public GameDetector? Detector { get; set; }
    public ProfileManager? ProfileMgr { get; set; }
    public IOptimization[]? Optimizations { get; set; }
    public MagpieUpscalerOptimization? MagpieUpscaler { get; set; }
    public SystemPerformanceMonitor? PerfMon { get; set; }
    public HardwareScanResult? HardwareScan { get; set; }
    public StartupRecoveryResult? StartupRecovery { get; set; }
    public JournalManager? Journal { get; set; }
}
