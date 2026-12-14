using System;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Journal;
using OPTIMIZER.Core.Monitoring;
using OPTIMIZER.Core.Optimization;
using OPTIMIZER.Core.Profiles;
using OPTIMIZER.Core.System;
using Serilog;

namespace OPTIMIZER.App.Services;

/// <summary>
/// Creates and wires all core services for OPTIMIZER during startup.
/// </summary>
public static class ServiceFactory
{
    public static AppSettings CreateAll(ServiceRegistry services, Action<string> writeDiag)
    {
        writeDiag("Loading settings...");
        var settings = SettingsManager.Load();
        Log.Information("OPTIMIZER by HMR Priyanath started (Admin: true)");

        StartupManager.ReconcileAtLaunch(settings, null);

        // Crash recovery for any unfinished previous session
        services.Journal = new JournalManager();
        try
        {
            services.StartupRecovery = StartupRecovery.Run(
                services.Journal, JournalTrust.Check, new WatchdogRevertEngine(Log.Logger), Log.Logger);
        }
        catch (Exception ex)
        {
            Log.Error(ex, "Startup recovery failed");
        }

        // Lightweight hardware scan
        try
        {
            var hwScanner = new HardwareScanner();
            hwScanner.DetectHardwareQuick();
            services.HardwareScan = hwScanner.Result;
        }
        catch (Exception ex)
        {
            Log.Warning(ex, "Quick hardware detection failed");
        }

        // Optimization modules + Magpie FSR sidecar
        services.MagpieUpscaler = new MagpieUpscalerOptimization();
        services.Optimizations = new IOptimization[]
        {
            new ServiceSuppressor(),
            new PowerPlanSwitcher(),
            new TimerResolutionManager(),
            new ProcessPriorityBooster(),
            new HybridCpuDetector(),
            new EfficiencyModeController(),
            new CpuSchedulingOptimizer(),
            services.MagpieUpscaler
        };

        services.Engine = new OptimizationEngine(services.Optimizations);
        services.ProfileMgr = new ProfileManager();

        var scanners = new ILibraryScanner[]
        {
            new SteamLibraryScanner(),
            new EpicLibraryScanner(),
            new GogLibraryScanner(),
            new XboxLibraryScanner()
        };

        services.Detector = new GameDetector(scanners);
        var store = new KnownGamesStore();

        services.Orchestrator = new DetectionOrchestrator(
            services.Detector, services.Engine, store, scanners, services.ProfileMgr, services.HardwareScan);

        services.PerfMon = new SystemPerformanceMonitor();
        writeDiag("Core services wired OK");

        return settings;
    }
}
