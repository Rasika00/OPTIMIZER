using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.Session;

public sealed record TrackedProcessInfo(
    int ProcessId,
    int ParentProcessId,
    string ProcessName,
    string? ExecutablePath,
    bool HasMainWindow = false);

/// <summary>
/// Discovers and tracks the real rendering game process across store launchers
/// (<c>steam://</c>, <c>com.epicgames.launcher://</c>), DRM self-restarts, anti-cheat stubs,
/// and multi-stage bootstrappers (e.g. <c>GameLauncher.exe</c> -> <c>Game-Win64-Shipping.exe</c>).
/// Uses native Win32 Toolhelp32 + <c>QueryFullProcessImageName</c> with zero WMI polling overhead.
/// </summary>
public sealed class GameProcessTracker
{
    private static readonly string[] HardIgnoredProcessKeywords =
    {
        "easyanticheat", "eac_", "battleye", "beservice", "bedaisy", "beclient",
        "crashreport", "crashhandler", "crashpad", "ue4prereq", "ueprereq",
        "vcredist", "dxsetup", "unins", "steamwebhelper", "steamservice",
        "epicgameslauncher", "epicwebhelper", "eosoverlay", "gameoverlayui",
        "ubisoftconnect", "uplay", "eadesktop", "eabackgroundservice",
        "originwebhelper", "galaxyclient", "gamingservices", "cefprocess",
        "webhelper", "webview"
    };

    private static readonly string[] HardIgnoredExactNames =
    {
        "steam", "origin", "upc", "magpie", "cmd", "powershell", "pwsh", "conhost",
        "werfault", "explorer", "svchost", "runtimebroker", "dllhost", "rundll32",
        "msiexec", "taskhostw", "searchhost", "shellexperiencehost"
    };

    private static readonly string[] BootstrapperKeywords =
    {
        "launcher", "bootstrap", "start_protected_game", "splash", "updater",
        "helper", "redist", "setup", "prereq"
    };

    /// <summary>
    /// Captures all currently running PIDs in ~1 ms without opening process handles.
    /// Used right before launching a game so pre-existing processes are excluded from discovery.
    /// </summary>
    public static HashSet<int> CaptureProcessIdSnapshot()
    {
        var pids = new HashSet<int>();
        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
            return pids;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    pids.Add((int)entry.th32ProcessID);
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return pids;
    }

    /// <summary>
    /// Captures running process parent/child relationships and resolves full executable paths
    /// only for processes not present in <paramref name="skipPathResolutionForPids"/> (plus any
    /// explicitly included PIDs) to minimize handle opens during startup discovery.
    /// </summary>
    public static IReadOnlyList<TrackedProcessInfo> CaptureRunningProcesses(
        IReadOnlySet<int>? skipPathResolutionForPids = null,
        params int[] alwaysIncludePids)
    {
        var results = new List<TrackedProcessInfo>();
        var includeSet = alwaysIncludePids.Length > 0 ? new HashSet<int>(alwaysIncludePids) : null;

        var snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snapshot == IntPtr.Zero || snapshot == InvalidHandleValue)
            return results;

        try
        {
            var entry = new PROCESSENTRY32 { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32>() };
            if (Process32First(snapshot, ref entry))
            {
                do
                {
                    int pid = (int)entry.th32ProcessID;
                    int ppid = (int)entry.th32ParentProcessID;
                    var rawName = entry.szExeFile ?? string.Empty;
                    var procName = Path.GetFileNameWithoutExtension(rawName);

                    bool shouldResolveDetails =
                        skipPathResolutionForPids == null ||
                        !skipPathResolutionForPids.Contains(pid) ||
                        (includeSet != null && includeSet.Contains(pid));

                    string? exePath = null;
                    bool hasMainWindow = false;
                    if (shouldResolveDetails && pid > 4)
                    {
                        exePath = TryQueryProcessImagePath(pid);
                        hasMainWindow = TryHasMainWindow(pid);
                    }

                    results.Add(new TrackedProcessInfo(pid, ppid, procName, exePath, hasMainWindow));
                }
                while (Process32Next(snapshot, ref entry));
            }
        }
        finally
        {
            CloseHandle(snapshot);
        }

        return results;
    }

    /// <summary>
    /// Pure, unit-testable process scoring engine that picks the real game rendering process
    /// from a snapshot of running processes while ignoring anti-cheat, crash reporters,
    /// store clients, and deprioritizing bootstrapper launchers when a real game binary is alive.
    /// </summary>
    public static TrackedProcessInfo? SelectBestCandidate(
        GameEntry game,
        IReadOnlyCollection<TrackedProcessInfo> snapshot,
        IReadOnlySet<int>? baselinePids = null,
        int? launchedRootPid = null,
        int? currentTrackedPid = null,
        IReadOnlySet<int>? excludedPids = null)
    {
        var scored = ScoreCandidates(game, snapshot, baselinePids, launchedRootPid, currentTrackedPid, excludedPids);
        return scored.Count > 0 ? scored[0].Process : null;
    }

    /// <summary>
    /// Evaluates whether a newly discovered candidate process should replace the currently
    /// tracked process (e.g. when a bootstrapper spawns a <c>*-Win64-Shipping.exe</c> child).
    /// </summary>
    public static TrackedProcessInfo? SelectBetterCandidateThanCurrent(
        GameEntry game,
        IReadOnlyCollection<TrackedProcessInfo> snapshot,
        int currentTrackedPid,
        IReadOnlySet<int>? baselinePids = null,
        int? launchedRootPid = null,
        IReadOnlySet<int>? excludedPids = null)
    {
        var scored = ScoreCandidates(game, snapshot, baselinePids, launchedRootPid, currentTrackedPid, excludedPids);
        if (scored.Count == 0)
            return null;

        var top = scored[0];
        if (top.Process.ProcessId == currentTrackedPid)
            return null;

        var currentEntry = scored.FirstOrDefault(s => s.Process.ProcessId == currentTrackedPid);
        if (currentEntry.Process == null)
            return top.Process;

        return top.Score > currentEntry.Score ? top.Process : null;
    }

    /// <summary>
    /// Waits up to <paramref name="timeout"/> for the real game process to appear after a store URI
    /// launch or bootstrapper handoff. Uses lightweight 350 ms checks only during discovery, then
    /// returns a <see cref="Process"/> handle so callers can block with zero polling on WaitForExitAsync.
    /// </summary>
    public static async Task<Process?> WaitForGameProcessAsync(
        GameEntry game,
        IReadOnlySet<int> baselinePids,
        TimeSpan timeout,
        int? launchedRootPid = null,
        IReadOnlySet<int>? excludedPids = null,
        CancellationToken cancellationToken = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        int selfPid = Environment.ProcessId;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var alwaysInclude = launchedRootPid.HasValue ? new[] { launchedRootPid.Value } : Array.Empty<int>();
            var snapshot = CaptureRunningProcesses(baselinePids, alwaysInclude);
            var best = SelectBestCandidate(
                game,
                snapshot,
                baselinePids,
                launchedRootPid,
                currentTrackedPid: null,
                excludedPids: excludedPids);

            if (best != null && best.ProcessId != selfPid)
            {
                var proc = TryGetProcessById(best.ProcessId);
                if (proc != null)
                    return proc;
            }

            var remaining = deadline - DateTime.UtcNow;
            if (remaining <= TimeSpan.Zero)
                return null;

            var delay = remaining < TimeSpan.FromMilliseconds(350)
                ? remaining
                : TimeSpan.FromMilliseconds(350);
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Performs a single point-in-time check to see if a higher-priority child or sibling binary
    /// (such as an Unreal <c>*-Win64-Shipping.exe</c>) has spawned while the initial process is still open.
    /// </summary>
    public static Process? TryFindBetterActiveProcess(
        GameEntry game,
        int currentTrackedPid,
        IReadOnlySet<int> baselinePids,
        int? launchedRootPid = null,
        IReadOnlySet<int>? excludedPids = null)
    {
        var alwaysInclude = launchedRootPid.HasValue && launchedRootPid.Value != currentTrackedPid
            ? new[] { currentTrackedPid, launchedRootPid.Value }
            : new[] { currentTrackedPid };

        var snapshot = CaptureRunningProcesses(baselinePids, alwaysInclude);
        var better = SelectBetterCandidateThanCurrent(
            game,
            snapshot,
            currentTrackedPid,
            baselinePids,
            launchedRootPid,
            excludedPids);

        if (better == null || better.ProcessId == Environment.ProcessId)
            return null;

        return TryGetProcessById(better.ProcessId);
    }

    // ── Scoring & Matching Internals ─────────────────────────────────────────

    private static List<(TrackedProcessInfo Process, int Score)> ScoreCandidates(
        GameEntry game,
        IReadOnlyCollection<TrackedProcessInfo> snapshot,
        IReadOnlySet<int>? baselinePids,
        int? launchedRootPid,
        int? currentTrackedPid,
        IReadOnlySet<int>? excludedPids)
    {
        var descendants = BuildDescendantSet(snapshot, launchedRootPid, currentTrackedPid);
        var targetExePath = NormalizePath(game.ExecutablePath);
        var targetExeName = !string.IsNullOrWhiteSpace(game.ExecutablePath)
            ? Path.GetFileNameWithoutExtension(game.ExecutablePath)
            : string.Empty;

        var installRoots = CollectSearchDirectories(game);
        int selfPid = Environment.ProcessId;
        var scored = new List<(TrackedProcessInfo Process, int Score)>();

        foreach (var proc in snapshot)
        {
            if (proc.ProcessId <= 4 || proc.ProcessId == selfPid)
                continue;

            if (excludedPids != null && excludedPids.Contains(proc.ProcessId))
                continue;

            bool isLaunchedRoot = launchedRootPid.HasValue && proc.ProcessId == launchedRootPid.Value;
            bool isCurrentTracked = currentTrackedPid.HasValue && proc.ProcessId == currentTrackedPid.Value;

            if (baselinePids != null && baselinePids.Contains(proc.ProcessId) && !isLaunchedRoot && !isCurrentTracked)
                continue;

            if (IsHardIgnoredProcess(proc.ProcessName, proc.ExecutablePath))
                continue;

            var normalizedProcPath = NormalizePath(proc.ExecutablePath);
            bool isExactExe = !string.IsNullOrWhiteSpace(targetExePath) &&
                              string.Equals(normalizedProcPath, targetExePath, StringComparison.OrdinalIgnoreCase);

            bool isSameExeName = !string.IsNullOrWhiteSpace(targetExeName) &&
                                 string.Equals(proc.ProcessName, targetExeName, StringComparison.OrdinalIgnoreCase);

            bool isInInstallDir = !string.IsNullOrWhiteSpace(normalizedProcPath) &&
                                  installRoots.Any(root => IsPathInsideDirectory(normalizedProcPath, root));

            bool isDescendant = descendants.Contains(proc.ProcessId);

            if (!isExactExe && !isSameExeName && !isInInstallDir && !isDescendant && !isLaunchedRoot && !isCurrentTracked)
                continue;

            int score = 0;

            if (IsUnrealShippingBinary(proc.ProcessName))
                score += 500;

            if (isExactExe)
                score += 400;

            if (isInInstallDir)
                score += 250;

            if (isDescendant)
                score += 200;

            if (isSameExeName)
                score += 150;

            if (proc.HasMainWindow)
                score += 100;

            if (IsBootstrapperProcess(proc.ProcessName))
                score -= 350;

            // Keep slight stability bonus for current/launched process only when not a bootstrapper
            if ((isLaunchedRoot || isCurrentTracked) && !IsBootstrapperProcess(proc.ProcessName))
                score += 25;

            scored.Add((proc, score));
        }

        scored.Sort((a, b) =>
        {
            int cmp = b.Score.CompareTo(a.Score);
            if (cmp != 0) return cmp;
            return b.Process.ProcessId.CompareTo(a.Process.ProcessId);
        });

        return scored;
    }

    private static HashSet<int> BuildDescendantSet(
        IReadOnlyCollection<TrackedProcessInfo> snapshot,
        int? launchedRootPid,
        int? currentTrackedPid)
    {
        var result = new HashSet<int>();
        if (!launchedRootPid.HasValue && !currentTrackedPid.HasValue)
            return result;

        var childrenByParent = new Dictionary<int, List<int>>();
        foreach (var proc in snapshot)
        {
            if (proc.ParentProcessId <= 0 || proc.ParentProcessId == proc.ProcessId)
                continue;

            if (!childrenByParent.TryGetValue(proc.ParentProcessId, out var list))
            {
                list = new List<int>();
                childrenByParent[proc.ParentProcessId] = list;
            }
            list.Add(proc.ProcessId);
        }

        var queue = new Queue<int>();
        if (launchedRootPid.HasValue) queue.Enqueue(launchedRootPid.Value);
        if (currentTrackedPid.HasValue && currentTrackedPid != launchedRootPid) queue.Enqueue(currentTrackedPid.Value);

        while (queue.Count > 0)
        {
            int parent = queue.Dequeue();
            if (!childrenByParent.TryGetValue(parent, out var children))
                continue;

            foreach (int child in children)
            {
                if (result.Add(child))
                    queue.Enqueue(child);
            }
        }

        return result;
    }

    private static List<string> CollectSearchDirectories(GameEntry game)
    {
        var dirs = new List<string>();
        void AddDir(string? path)
        {
            var norm = NormalizeDirectory(path);
            if (!string.IsNullOrWhiteSpace(norm) && !dirs.Contains(norm, StringComparer.OrdinalIgnoreCase))
                dirs.Add(norm);
        }

        AddDir(game.InstallDirectory);

        if (!string.IsNullOrWhiteSpace(game.ExecutablePath))
        {
            var exeDir = Path.GetDirectoryName(game.ExecutablePath);
            AddDir(exeDir);

            // Handle games registered directly via Binaries\Win64\Foo-Win64-Shipping.exe
            if (!string.IsNullOrWhiteSpace(exeDir))
            {
                var parent = Path.GetDirectoryName(exeDir);
                if (!string.IsNullOrWhiteSpace(parent) &&
                    string.Equals(Path.GetFileName(parent), "Binaries", StringComparison.OrdinalIgnoreCase))
                {
                    AddDir(Path.GetDirectoryName(parent));
                }
            }
        }

        return dirs;
    }

    internal static bool IsPathInsideDirectory(string fullPath, string directoryWithTrailingSeparator)
    {
        if (string.IsNullOrWhiteSpace(fullPath) || string.IsNullOrWhiteSpace(directoryWithTrailingSeparator))
            return false;

        return fullPath.StartsWith(directoryWithTrailingSeparator, StringComparison.OrdinalIgnoreCase);
    }

    private static string NormalizePath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return string.Empty;

        try
        {
            return Path.GetFullPath(path.Trim());
        }
        catch
        {
            return path.Trim();
        }
    }

    private static string NormalizeDirectory(string? dir)
    {
        var norm = NormalizePath(dir);
        if (string.IsNullOrWhiteSpace(norm))
            return string.Empty;

        return norm.EndsWith(Path.DirectorySeparatorChar)
            ? norm
            : norm + Path.DirectorySeparatorChar;
    }

    private static bool IsUnrealShippingBinary(string processName) =>
        processName.Contains("Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
        processName.Contains("WinGDK-Shipping", StringComparison.OrdinalIgnoreCase) ||
        processName.Contains("Win32-Shipping", StringComparison.OrdinalIgnoreCase);

    private static bool IsBootstrapperProcess(string processName) =>
        BootstrapperKeywords.Any(k => processName.Contains(k, StringComparison.OrdinalIgnoreCase));

    private static bool IsHardIgnoredProcess(string processName, string? exePath)
    {
        if (string.IsNullOrWhiteSpace(processName))
            return true;

        if (HardIgnoredExactNames.Any(n => string.Equals(processName, n, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (HardIgnoredProcessKeywords.Any(k => processName.Contains(k, StringComparison.OrdinalIgnoreCase)))
            return true;

        if (!string.IsNullOrWhiteSpace(exePath))
        {
            var fileName = Path.GetFileNameWithoutExtension(exePath);
            if (HardIgnoredProcessKeywords.Any(k => fileName.Contains(k, StringComparison.OrdinalIgnoreCase)))
                return true;
        }

        return false;
    }

    private static Process? TryGetProcessById(int pid)
    {
        try
        {
            var proc = Process.GetProcessById(pid);
            if (proc.HasExited)
            {
                proc.Dispose();
                return null;
            }
            return proc;
        }
        catch
        {
            return null;
        }
    }

    private static bool TryHasMainWindow(int pid)
    {
        try
        {
            using var proc = Process.GetProcessById(pid);
            return proc.MainWindowHandle != IntPtr.Zero;
        }
        catch
        {
            return false;
        }
    }

    private static string? TryQueryProcessImagePath(int pid)
    {
        var handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (handle == IntPtr.Zero)
            return null;

        try
        {
            var sb = new StringBuilder(1024);
            int size = sb.Capacity;
            return QueryFullProcessImageName(handle, 0, sb, ref size) ? sb.ToString(0, size) : null;
        }
        catch
        {
            return null;
        }
        finally
        {
            CloseHandle(handle);
        }
    }

    // ── Win32 Interop ────────────────────────────────────────────────────────

    private const uint TH32CS_SNAPPROCESS = 0x00000002;
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
    private static readonly IntPtr InvalidHandleValue = new(-1);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        public uint dwSize;
        public uint cntUsage;
        public uint th32ProcessID;
        public IntPtr th32DefaultHeapID;
        public uint th32ModuleID;
        public uint cntThreads;
        public uint th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
        public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, int processId);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseHandle(IntPtr hObject);
}
