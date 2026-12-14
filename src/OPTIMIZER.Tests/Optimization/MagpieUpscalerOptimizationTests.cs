using System.Diagnostics;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Optimization;
using OPTIMIZER.Core.Profiles;
using OPTIMIZER.Core.System;
using Xunit;

namespace OPTIMIZER.Tests.Optimization;

/// <summary>
/// Unit tests for <see cref="MagpieUpscalerOptimization"/> covering sidecar launch,
/// already-running detection, clean revert shutdown, missing executable handling,
/// and independent per-game System Boost vs Magpie FSR toggles.
/// </summary>
public class MagpieUpscalerOptimizationTests
{
    [Fact]
    public async Task ApplyAsync_WhenNotRunning_LaunchesMinimizedAndClosesOnRevert()
    {
        bool launched = false;
        bool launchedMinimized = false;
        bool closed = false;

        var opt = new MagpieUpscalerOptimization(@"C:\FakeApp")
        {
            FileExists = _ => true,
            IsMagpieAlreadyRunning = () => false,
            LoadSettings = () => new AppSettings { MagpieLaunchMinimized = true, MagpieAutoCloseOnExit = true },
            StartMagpie = (path, minimized) =>
            {
                launched = true;
                launchedMinimized = minimized;
                return new Process();
            },
            StopMagpie = _ =>
            {
                closed = true;
                return true;
            }
        };

        var profile = new GameProfile { GameName = "Cyberpunk 2077", EnableMagpieUpscaling = true };
        var snapshot = new SystemStateSnapshot();

        Assert.True(opt.IsAvailable);
        Assert.True(await opt.ApplyAsync(snapshot, profile));
        Assert.True(launched);
        Assert.True(launchedMinimized);
        Assert.True(opt.IsApplied);
        Assert.True(opt.StartedByUs);

        Assert.True(await opt.RevertAsync(snapshot));
        Assert.True(closed);
        Assert.False(opt.IsApplied);
        Assert.False(opt.StartedByUs);
    }

    [Fact]
    public async Task ApplyAsync_WhenAlreadyRunning_ReusesInstanceAndDoesNotCloseOnRevert()
    {
        bool launched = false;
        bool closed = false;

        var opt = new MagpieUpscalerOptimization(@"C:\FakeApp")
        {
            FileExists = _ => true,
            IsMagpieAlreadyRunning = () => true,
            StartMagpie = (_, _) => { launched = true; return new Process(); },
            StopMagpie = _ => { closed = true; return true; }
        };

        var profile = new GameProfile { GameName = "Elden Ring", EnableMagpieUpscaling = true };
        var snapshot = new SystemStateSnapshot();

        Assert.True(await opt.ApplyAsync(snapshot, profile));
        Assert.False(launched);
        Assert.True(opt.IsApplied);
        Assert.False(opt.StartedByUs);

        Assert.True(await opt.RevertAsync(snapshot));
        Assert.False(closed);
        Assert.False(opt.IsApplied);
    }

    [Fact]
    public async Task ApplyAsync_WhenExecutableMissing_ReturnsFalseWithoutThrowing()
    {
        var opt = new MagpieUpscalerOptimization(@"C:\MissingApp")
        {
            FileExists = _ => false,
            IsMagpieAlreadyRunning = () => false
        };

        var profile = new GameProfile { GameName = "Test Game", EnableMagpieUpscaling = true };
        var snapshot = new SystemStateSnapshot();

        Assert.False(opt.IsAvailable);
        Assert.False(await opt.ApplyAsync(snapshot, profile));
        Assert.False(opt.IsApplied);
    }

    [Fact]
    public async Task RevertAsync_WhenAutoCloseDisabled_LeavesMagpieRunning()
    {
        bool closed = false;

        var opt = new MagpieUpscalerOptimization(@"C:\FakeApp")
        {
            FileExists = _ => true,
            IsMagpieAlreadyRunning = () => false,
            LoadSettings = () => new AppSettings { MagpieLaunchMinimized = true, MagpieAutoCloseOnExit = false },
            StartMagpie = (_, _) => new Process(),
            StopMagpie = _ => { closed = true; return true; }
        };

        var profile = new GameProfile { GameName = "Test Game", EnableMagpieUpscaling = true };
        var snapshot = new SystemStateSnapshot();

        Assert.True(await opt.ApplyAsync(snapshot, profile));
        Assert.True(await opt.RevertAsync(snapshot));
        Assert.False(closed);
        Assert.False(opt.IsApplied);
    }

    [Fact]
    public void GameProfile_SystemBoostAndMagpieUpscaling_ToggleIndependently()
    {
        var magpieOnly = new GameProfile
        {
            EnableSystemBoost = false,
            EnableMagpieUpscaling = true,
            SwitchPowerPlan = true,
            BoostProcessPriority = true,
            SuppressServices = true
        };

        Assert.True(magpieOnly.IsOptimizationEnabled(MagpieUpscalerOptimization.OptimizationId));
        Assert.False(magpieOnly.IsOptimizationEnabled(PowerPlanSwitcher.OptimizationId));
        Assert.False(magpieOnly.IsOptimizationEnabled(ProcessPriorityBooster.OptimizationId));
        Assert.False(magpieOnly.IsOptimizationEnabled(ServiceSuppressor.OptimizationId));

        var systemOnly = new GameProfile
        {
            EnableSystemBoost = true,
            EnableMagpieUpscaling = false,
            SwitchPowerPlan = true,
            BoostProcessPriority = true,
            SuppressServices = true
        };

        Assert.False(systemOnly.IsOptimizationEnabled(MagpieUpscalerOptimization.OptimizationId));
        Assert.True(systemOnly.IsOptimizationEnabled(PowerPlanSwitcher.OptimizationId));
        Assert.True(systemOnly.IsOptimizationEnabled(ProcessPriorityBooster.OptimizationId));
        Assert.True(systemOnly.IsOptimizationEnabled(ServiceSuppressor.OptimizationId));
    }
}
