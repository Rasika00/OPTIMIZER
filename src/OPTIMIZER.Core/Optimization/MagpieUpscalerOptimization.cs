using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Profiles;
using OPTIMIZER.Core.System;
using Serilog;

namespace OPTIMIZER.Core.Optimization;

/// <summary>
/// Sidecar integration for the pre-compiled Magpie DirectX FSR upscaler.
/// Launches <c>tools/Magpie/Magpie.exe</c> minimized/in the background when a game with
/// Magpie FSR Upscaling enabled starts, and cleanly closes the process we launched when
/// the game exits (leaving any user-launched Magpie instance untouched).
/// Pure Core module with zero WPF dependencies.
/// </summary>
public class MagpieUpscalerOptimization : IOptimization
{
    public const string OptimizationId = "Magpie FSR Upscaler";
    public const string RelativeExecutablePath = @"tools\Magpie\Magpie.exe";

    private readonly string _baseDirectory;
    private readonly ILogger _logger;
    private Process? _launchedProcess;

    /// <summary>
    /// Creates a new <see cref="MagpieUpscalerOptimization"/> resolving binaries relative to
    /// <see cref="AppContext.BaseDirectory"/>.
    /// </summary>
    public MagpieUpscalerOptimization()
        : this(AppContext.BaseDirectory, SettingsManager.Logger)
    {
    }

    /// <summary>
    /// Internal constructor for tests and custom installation layouts.
    /// </summary>
    internal MagpieUpscalerOptimization(string baseDirectory, ILogger? logger = null)
    {
        _baseDirectory = string.IsNullOrWhiteSpace(baseDirectory)
            ? AppContext.BaseDirectory
            : baseDirectory;
        _logger = logger ?? SettingsManager.Logger;
    }

    // Test seams so lifecycle behavior can be verified without spawning real processes.
    internal Func<string, bool> FileExists { get; init; } = File.Exists;
    internal Func<bool> IsMagpieAlreadyRunning { get; init; } = CheckMagpieRunning;
    internal Func<string, bool, Process?> StartMagpie { get; init; } = LaunchMagpieProcess;
    internal Func<Process, bool> StopMagpie { get; init; } = CloseMagpieProcess;
    internal Func<AppSettings> LoadSettings { get; init; } = SettingsManager.Load;

    /// <inheritdoc />
    public string Name => OptimizationId;

    /// <inheritdoc />
    public string Description => "Auto-launches Magpie FSR upscaler in the background on game start and closes it on game exit";

    /// <inheritdoc />
    public bool IsApplied { get; private set; }

    /// <inheritdoc />
    public bool IsAvailable => FileExists(MagpieExecutablePath);

    /// <summary>
    /// Full resolved path to the bundled Magpie executable (<c>tools/Magpie/Magpie.exe</c>).
    /// </summary>
    public string MagpieExecutablePath => Path.Combine(_baseDirectory, RelativeExecutablePath);

    /// <summary>
    /// True if this optimization started the currently running Magpie process (and therefore
    /// owns closing it on revert). False if Magpie was already running before the game started.
    /// </summary>
    public bool StartedByUs { get; private set; }

    /// <summary>
    /// Checks whether any <c>Magpie</c> process is currently running on the system.
    /// </summary>
    public static bool IsRunning() => CheckMagpieRunning();

    /// <inheritdoc />
    public Task<bool> ApplyAsync(SystemStateSnapshot snapshot, GameProfile profile)
    {
        try
        {
            if (profile == null || !profile.EnableMagpieUpscaling)
            {
                _logger.Information("[MagpieUpscaler] Skipped: EnableMagpieUpscaling is off for profile '{Profile}'",
                    profile?.GameName ?? "unknown");
                return Task.FromResult(false);
            }

            if (IsMagpieAlreadyRunning())
            {
                _logger.Information("[MagpieUpscaler] Magpie.exe is already running; reusing existing instance without taking ownership");
                _launchedProcess = null;
                StartedByUs = false;
                IsApplied = true;
                return Task.FromResult(true);
            }

            var exePath = MagpieExecutablePath;
            if (!FileExists(exePath))
            {
                _logger.Warning("[MagpieUpscaler] Bundled Magpie.exe not found at {Path}", exePath);
                return Task.FromResult(false);
            }

            var settings = SafeLoadSettings();
            var launchMinimized = settings.MagpieLaunchMinimized;

            // Ensure Magpie's default profile uses AMD FSR + 3D Game Mode if still on out-of-the-box defaults.
            TryConfigureMagpieFsrDefaults();

            _logger.Information("[MagpieUpscaler] Launching Magpie from {Path} (minimized={Minimized})",
                exePath, launchMinimized);

            var process = StartMagpie(exePath, launchMinimized);
            if (process == null)
            {
                _logger.Warning("[MagpieUpscaler] Process.Start returned null for {Path}", exePath);
                return Task.FromResult(false);
            }

            _launchedProcess = process;
            StartedByUs = true;
            IsApplied = true;

            _logger.Information("[MagpieUpscaler] Magpie launched successfully (PID: {Pid})", TryGetPid(process));
            return Task.FromResult(true);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "[MagpieUpscaler] Failed to launch Magpie upscaler");
            return Task.FromResult(false);
        }
    }

    /// <inheritdoc />
    public Task<bool> RevertAsync(SystemStateSnapshot snapshot)
    {
        try
        {
            if (!IsApplied)
                return Task.FromResult(true);

            var settings = SafeLoadSettings();
            var process = _launchedProcess;
            var startedByUs = StartedByUs;

            _launchedProcess = null;
            StartedByUs = false;
            IsApplied = false;

            if (!startedByUs || process == null)
            {
                _logger.Information("[MagpieUpscaler] Leaving pre-existing Magpie instance running on revert");
                return Task.FromResult(true);
            }

            if (!settings.MagpieAutoCloseOnExit)
            {
                _logger.Information("[MagpieUpscaler] Auto-close disabled in settings; leaving Magpie running");
                SafeDispose(process);
                return Task.FromResult(true);
            }

            _logger.Information("[MagpieUpscaler] Closing Magpie process launched for this session (PID: {Pid})", TryGetPid(process));
            var closed = StopMagpie(process);
            SafeDispose(process);

            if (closed)
                _logger.Information("[MagpieUpscaler] Magpie closed cleanly");
            else
                _logger.Warning("[MagpieUpscaler] Magpie could not be closed cleanly");

            return Task.FromResult(closed);
        }
        catch (Exception ex)
        {
            _logger.Warning(ex, "[MagpieUpscaler] Error while reverting Magpie upscaler");
            _launchedProcess = null;
            StartedByUs = false;
            IsApplied = false;
            return Task.FromResult(false);
        }
    }

    private AppSettings SafeLoadSettings()
    {
        try
        {
            return LoadSettings() ?? new AppSettings();
        }
        catch
        {
            return new AppSettings();
        }
    }

    /// <summary>
    /// If Magpie's v5 config exists and its default profile is still on out-of-the-box Lanczos
    /// with 3D Game Mode disabled, switches it to AMD FSR + 3D Game Mode for lower latency and
    /// smoother frame pacing in 3D games. Best-effort and never throws.
    /// </summary>
    private void TryConfigureMagpieFsrDefaults()
    {
        try
        {
            var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (string.IsNullOrWhiteSpace(localAppData)) return;

            var configPath = Path.Combine(localAppData, "Magpie", "config", "v5", "config.json");
            if (!File.Exists(configPath)) return;

            var root = JsonNode.Parse(File.ReadAllText(configPath)) as JsonObject;
            if (root == null) return;

            var modes = root["scalingModes"] as JsonArray;
            var profiles = root["profiles"] as JsonArray;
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
            if (fsrIndex < 0) return;

            var defaultProfile = profiles[0] as JsonObject;
            if (defaultProfile == null) return;

            bool changed = false;
            if (defaultProfile["scalingMode"]?.GetValue<int>() == 0 && fsrIndex != 0)
            {
                defaultProfile["scalingMode"] = fsrIndex;
                changed = true;
            }
            if (defaultProfile["3DGameMode"]?.GetValue<bool>() == false)
            {
                defaultProfile["3DGameMode"] = true;
                changed = true;
            }

            if (changed)
            {
                var json = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
                File.WriteAllText(configPath, json);
                _logger.Information("[MagpieUpscaler] Updated Magpie default profile to AMD FSR (mode {Index}) with 3D Game Mode enabled", fsrIndex);
            }
        }
        catch (Exception ex)
        {
            _logger.Debug(ex, "[MagpieUpscaler] Could not update Magpie FSR defaults (non-fatal)");
        }
    }

    private static bool CheckMagpieRunning()
    {
        Process[]? processes = null;
        try
        {
            processes = Process.GetProcessesByName("Magpie");
            return processes.Length > 0;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (processes != null)
            {
                foreach (var p in processes)
                    SafeDispose(p);
            }
        }
    }

    private static Process? LaunchMagpieProcess(string exePath, bool launchMinimized)
    {
        var workingDir = Path.GetDirectoryName(exePath) ?? AppContext.BaseDirectory;
        var psi = new ProcessStartInfo
        {
            FileName = exePath,
            WorkingDirectory = workingDir,
            // Magpie supports "-t" to start directly into the system tray without showing its main window.
            Arguments = launchMinimized ? "-t" : string.Empty,
            WindowStyle = launchMinimized ? ProcessWindowStyle.Minimized : ProcessWindowStyle.Normal,
            UseShellExecute = false
        };

        return Process.Start(psi);
    }

    private static bool CloseMagpieProcess(Process process)
    {
        try
        {
            if (process.HasExited)
                return true;

            // Attempt graceful shutdown first so Magpie saves any shader cache / state cleanly.
            try
            {
                if (process.CloseMainWindow() && process.WaitForExit(2500))
                    return true;
            }
            catch
            {
                // Window handle may not exist when started minimized to tray (-t).
            }

            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit(3000);
            }

            return process.HasExited;
        }
        catch (InvalidOperationException)
        {
            // Already exited.
            return true;
        }
        catch
        {
            return false;
        }
    }

    private static int TryGetPid(Process process)
    {
        try { return process.Id; }
        catch { return -1; }
    }

    private static void SafeDispose(Process process)
    {
        try { process.Dispose(); }
        catch { }
    }
}
