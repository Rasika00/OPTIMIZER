using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Win32;
using OPTIMIZER.Core.Logging;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.System;

/// <summary>
/// Lightweight, safe Windows system optimizer with zero background polling loops.
/// Switches power plan (Ultimate -> High Performance -> Modern Standby Best Performance overlay),
/// enables Windows Game Mode, raises the game process to High priority (never Realtime) + HighQoS,
/// optionally manages the bundled Magpie FSR sidecar, trims OPTIMIZER's own memory footprint,
/// and cleanly restores the original Windows power plan on exit or Restore Defaults.
/// </summary>
public sealed class SystemOptimizer
{
    private static readonly Guid UltimatePerformanceGuid = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    private static readonly Guid HighPerformanceGuid = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    private static readonly Guid BestPerformanceOverlayGuid = new("ded574b5-45a0-4f42-8737-46345c09c238");

    private readonly ChangeLogger _logger;
    private readonly string _baseDirectory;

    private Guid? _originalPowerScheme;
    private Guid? _originalPowerOverlay;
    private Process? _launchedMagpie;

    public bool IsPowerPlanModified => _originalPowerScheme.HasValue || _originalPowerOverlay.HasValue;
    public string MagpieExecutablePath => Path.Combine(_baseDirectory, "tools", "Magpie", "Magpie.exe");
    public bool IsMagpieAvailable => File.Exists(MagpieExecutablePath);

    public SystemOptimizer(ChangeLogger logger, string? baseDirectory = null)
    {
        _logger = logger;
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory) ? AppContext.BaseDirectory : baseDirectory;
    }

    public void ApplyPreLaunchSystemBoost(AppPreferences prefs, bool enableMagpieForGame)
    {
        if (prefs.SwitchPowerPlan)
            SwitchToHighPerformancePower();

        if (prefs.EnableWindowsGameMode)
            EnsureWindowsGameModeEnabled();

        if (enableMagpieForGame)
            EnsureMagpieStarted(prefs.MagpieLaunchMinimized);
    }

    /// <summary>
    /// Raises the running game process to <see cref="ProcessPriorityClass.High"/> (never Realtime)
    /// and disables Windows power throttling (HighQoS) so the game gets consistent CPU scheduling.
    /// </summary>
    public bool BoostGameProcess(Process gameProcess)
    {
        try
        {
            if (gameProcess.HasExited)
                return false;

            if (gameProcess.PriorityClass != ProcessPriorityClass.High)
            {
                var prev = gameProcess.PriorityClass;
                gameProcess.PriorityClass = ProcessPriorityClass.High;
                _logger.LogAction("SYSTEM", $"Process priority for {gameProcess.ProcessName} (PID {gameProcess.Id}): {prev} -> High");
            }

            if (TryDisablePowerThrottling(gameProcess.Id))
            {
                _logger.LogAction("SYSTEM", $"Disabled Windows power throttling (HighQoS) for {gameProcess.ProcessName} (PID {gameProcess.Id})");
            }

            return true;
        }
        catch (Exception ex)
        {
            _logger.LogAction("SYSTEM", $"Could not boost process priority (likely anti-cheat protected): {ex.Message}");
            return false;
        }
    }

    public void RevertSystemBoost(bool autoCloseMagpie = true)
    {
        RevertPowerPlan();

        if (autoCloseMagpie)
            StopManagedMagpie();
    }

    public void RevertPowerPlan()
    {
        try
        {
            if (_originalPowerScheme.HasValue)
            {
                var orig = _originalPowerScheme.Value;
                uint rc = PowerSetActiveScheme(IntPtr.Zero, ref orig);
                _originalPowerScheme = null;
                _logger.LogAction("POWER", rc == 0
                    ? $"Restored original Windows Power Plan ({orig})"
                    : $"Failed to restore Windows Power Plan ({orig}), rc={rc}");
            }

            if (_originalPowerOverlay.HasValue)
            {
                var origOverlay = _originalPowerOverlay.Value;
                uint rc = PowerSetActiveOverlayScheme(origOverlay);
                _originalPowerOverlay = null;
                _logger.LogAction("POWER", rc == 0
                    ? $"Restored original Modern Standby Power Mode ({origOverlay})"
                    : $"Failed to restore Modern Standby Power Mode ({origOverlay}), rc={rc}");
            }
        }
        catch (Exception ex)
        {
            _logger.LogAction("POWER", $"Power plan revert error: {ex.Message}");
        }
    }

    /// <summary>
    /// Trims OPTIMIZER's own managed heap and Windows working set so its RAM footprint stays well under 50 MB while gaming.
    /// </summary>
    public static void TrimOwnMemoryFootprint()
    {
        try
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, new IntPtr(-1), new IntPtr(-1));
        }
        catch { }
    }

    public static double GetOwnWorkingSetMb()
    {
        try
        {
            using var p = Process.GetCurrentProcess();
            p.Refresh();
            return Math.Round(p.WorkingSet64 / (1024.0 * 1024.0), 1);
        }
        catch
        {
            return 0;
        }
    }

    // ── Power Plan & Game Mode ───────────────────────────────────────────────

    private void SwitchToHighPerformancePower()
    {
        try
        {
            if (IsPowerPlanModified)
                return;

            if (PowerGetActiveScheme(IntPtr.Zero, out var activePtr) == 0 && activePtr != IntPtr.Zero)
            {
                Guid currentScheme;
                try { currentScheme = Marshal.PtrToStructure<Guid>(activePtr); }
                finally { LocalFree(activePtr); }

                Guid? targetScheme = SchemeExists(UltimatePerformanceGuid)
                    ? UltimatePerformanceGuid
                    : SchemeExists(HighPerformanceGuid)
                        ? HighPerformanceGuid
                        : null;

                if (targetScheme.HasValue && targetScheme.Value != currentScheme)
                {
                    var target = targetScheme.Value;
                    if (PowerSetActiveScheme(IntPtr.Zero, ref target) == 0)
                    {
                        _originalPowerScheme = currentScheme;
                        var label = target == UltimatePerformanceGuid ? "Ultimate Performance" : "High Performance";
                        _logger.LogAction("POWER", $"Switched Power Plan to {label} ({target}) from {currentScheme}");
                        return;
                    }
                }
            }

            // Modern Standby fallback (Windows 10/11 laptops with only Balanced scheme)
            if (PowerGetActualOverlayScheme(out var activeOverlay) == 0 && activeOverlay != BestPerformanceOverlayGuid)
            {
                if (PowerSetActiveOverlayScheme(BestPerformanceOverlayGuid) == 0)
                {
                    _originalPowerOverlay = activeOverlay;
                    _logger.LogAction("POWER", $"Switched Modern Standby Power Mode to Best Performance (previous: {activeOverlay})");
                }
            }
            else
            {
                _logger.LogAction("POWER", "Power Mode is already at Best Performance / High Performance.");
            }
        }
        catch (Exception ex)
        {
            _logger.LogAction("POWER", $"Power plan switch skipped: {ex.Message}");
        }
    }

    private void EnsureWindowsGameModeEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\GameBar");
            if (key == null) return;

            var current = key.GetValue("AutoGameModeEnabled");
            if (current is not int intVal || intVal != 1)
            {
                key.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
                _logger.LogAction("SYSTEM", "Enabled Windows Game Mode (AutoGameModeEnabled = 1)");
            }
        }
        catch (Exception ex)
        {
            _logger.LogAction("SYSTEM", $"Could not update Windows Game Mode registry setting: {ex.Message}");
        }
    }

    // ── Optional Bundled Magpie FSR Sidecar ──────────────────────────────────

    private void EnsureMagpieStarted(bool minimized)
    {
        try
        {
            if (Process.GetProcessesByName("Magpie").Length > 0)
            {
                _logger.LogAction("MAGPIE", "Magpie.exe is already running; reusing existing instance.");
                return;
            }

            if (!IsMagpieAvailable)
            {
                _logger.LogAction("MAGPIE", $"Bundled Magpie.exe not found at {MagpieExecutablePath}");
                return;
            }

            TryConfigureMagpieFsrDefaults();

            var psi = new ProcessStartInfo
            {
                FileName = MagpieExecutablePath,
                WorkingDirectory = Path.GetDirectoryName(MagpieExecutablePath) ?? _baseDirectory,
                Arguments = minimized ? "-t" : string.Empty,
                WindowStyle = minimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
                UseShellExecute = false
            };

            _launchedMagpie = Process.Start(psi);
            if (_launchedMagpie != null)
                _logger.LogAction("MAGPIE", $"Launched Magpie FSR sidecar (PID {_launchedMagpie.Id}, minimized={minimized})");
        }
        catch (Exception ex)
        {
            _logger.LogAction("MAGPIE", $"Failed to launch Magpie sidecar: {ex.Message}");
        }
    }

    private void StopManagedMagpie()
    {
        var proc = _launchedMagpie;
        _launchedMagpie = null;
        if (proc == null) return;

        try
        {
            if (!proc.HasExited)
            {
                try { proc.CloseMainWindow(); } catch { }
                if (!proc.WaitForExit(2000))
                {
                    proc.Kill(entireProcessTree: true);
                    proc.WaitForExit(2000);
                }
            }
            _logger.LogAction("MAGPIE", "Closed managed Magpie sidecar cleanly.");
        }
        catch { }
        finally
        {
            try { proc.Dispose(); } catch { }
        }
    }

    private void TryConfigureMagpieFsrDefaults()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var configPath = Path.Combine(localAppData, "Magpie", "config", "v5", "config.json");
            if (!File.Exists(configPath)) return;

            var root = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            var modes = root?["scalingModes"] as JsonArray;
            var profiles = root?["profiles"] as JsonArray;
            if (modes == null || profiles == null || profiles.Count == 0) return;

            int fsrIndex = -1;
            for (int i = 0; i < modes.Count; i++)
            {
                if (string.Equals(modes[i]?["name"]?.GetValue<string>(), "FSR", StringComparison.OrdinalIgnoreCase))
                {
                    fsrIndex = i;
                    break;
                }
            }

            if (fsrIndex >= 0 && profiles[0] is JsonObject def)
            {
                bool changed = false;
                if (def["scalingMode"]?.GetValue<int>() == 0 && fsrIndex != 0) { def["scalingMode"] = fsrIndex; changed = true; }
                if (def["3DGameMode"]?.GetValue<bool>() == false) { def["3DGameMode"] = true; changed = true; }
                if (changed)
                {
                    File.WriteAllText(configPath, root!.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                    _logger.LogAction("MAGPIE", "Configured Magpie default profile to AMD FSR + 3D Game Mode.");
                }
            }
        }
        catch { }
    }

    // ── Win32 Interop ────────────────────────────────────────────────────────

    private static bool SchemeExists(Guid target)
    {
        for (uint idx = 0; ; idx++)
        {
            var listed = Guid.Empty;
            uint size = (uint)Marshal.SizeOf<Guid>();
            if (PowerEnumerate(IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 16, idx, ref listed, ref size) != 0)
                return false;
            if (listed == target)
                return true;
        }
    }

    private static bool TryDisablePowerThrottling(int pid)
    {
        var handle = OpenProcess(0x0200 /* PROCESS_SET_INFORMATION */, false, pid);
        if (handle == IntPtr.Zero) return false;
        try
        {
            var state = new PROCESS_POWER_THROTTLING_STATE
            {
                Version = 1,
                ControlMask = 1, // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                StateMask = 0    // Disable power throttling (HighQoS)
            };
            int size = Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>();
            var ptr = Marshal.AllocHGlobal(size);
            try
            {
                Marshal.StructureToPtr(state, ptr, false);
                return SetProcessInformation(handle, 4 /* ProcessPowerThrottling */, ptr, (uint)size);
            }
            finally
            {
                Marshal.FreeHGlobal(ptr);
            }
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(IntPtr userRootPowerKey, out IntPtr activePolicyGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(IntPtr userRootPowerKey, ref Guid schemeGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerEnumerate(
        IntPtr rootPowerKey, IntPtr schemeGuid, IntPtr subGroupOfPowerSettingsGuid,
        uint accessFlags, uint index, ref Guid buffer, ref uint bufferSize);

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActualOverlayScheme(out Guid actualOverlayGuid);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveOverlayScheme(Guid overlaySchemeGuid);

    [DllImport("kernel32.dll")]
    private static extern IntPtr LocalFree(IntPtr hMem);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, IntPtr info, uint length);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessWorkingSetSize(IntPtr process, IntPtr minimumWorkingSetSize, IntPtr maximumWorkingSetSize);
}
