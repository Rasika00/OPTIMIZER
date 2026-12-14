using System;
using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.System;

namespace OPTIMIZER.App.Services;

public sealed class EventSubscriptions
{
    public EventHandler<GameDetectedEventArgs>? MonitorPauseGameStarted { get; init; }
    public EventHandler? MonitorResumeAllGamesStopped { get; init; }
    public EventHandler<ProcessSpawnedEventArgs>? MarkDirtyHandler { get; init; }
}

public static class EventWiringHelper
{
    public static EventSubscriptions WireAll(ServiceRegistry services)
    {
        EventHandler<GameDetectedEventArgs>? monitorPauseGameStarted = null;
        EventHandler? monitorResumeAllGamesStopped = null;
        EventHandler<ProcessSpawnedEventArgs>? markDirtyHandler = null;

        if (services.Detector != null)
        {
            markDirtyHandler = (_, _) => ProcessSnapshotService.MarkDirty();
            services.Detector.ProcessSpawned += markDirtyHandler;

            monitorPauseGameStarted = (_, _) => services.PerfMon?.Pause();
            monitorResumeAllGamesStopped = (_, _) => services.PerfMon?.Resume();
            services.Detector.GameStarted += monitorPauseGameStarted;
            services.Detector.AllGamesStopped += monitorResumeAllGamesStopped;
        }

        return new EventSubscriptions
        {
            MonitorPauseGameStarted = monitorPauseGameStarted,
            MonitorResumeAllGamesStopped = monitorResumeAllGamesStopped,
            MarkDirtyHandler = markDirtyHandler
        };
    }

    public static void UnwireAll(ServiceRegistry services, EventSubscriptions? subs)
    {
        if (services.Detector == null || subs == null) return;

        if (subs.MonitorPauseGameStarted != null) services.Detector.GameStarted -= subs.MonitorPauseGameStarted;
        if (subs.MonitorResumeAllGamesStopped != null) services.Detector.AllGamesStopped -= subs.MonitorResumeAllGamesStopped;
        if (subs.MarkDirtyHandler != null) services.Detector.ProcessSpawned -= subs.MarkDirtyHandler;
    }
}
