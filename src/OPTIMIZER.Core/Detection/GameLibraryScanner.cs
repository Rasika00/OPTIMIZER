using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.Detection;

/// <summary>
/// Fast, lightweight game scanner for Steam, Epic Games, and Xbox/Microsoft Store,
/// plus manual executable registration.
/// </summary>
public sealed class GameLibraryScanner
{
    private static readonly string[] IgnoredExeKeywords =
    {
        "unins", "setup", "redist", "vcredist", "dxsetup", "crashreport", "crashhandler",
        "easyanticheat", "battleye", "launcher", "updater", "helper", "benchmark"
    };

    private static readonly string[] IgnoredStoreNames =
    {
        "speedtest", "xbox", "gamingservices", "store", "calculator", "notepad", "paint",
        "photos", "clipchamp", "teams", "copilot", "whatsapp", "spotify", "netflix"
    };

    public static string GenerateId(string source, string key)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{source}:{key}".ToLowerInvariant()));
        var hex = Convert.ToHexString(hash)[..16].ToLowerInvariant();
        return $"{source.ToLowerInvariant()}_{hex}";
    }

    public static string? BuildSteamLaunchUri(string? appId) =>
        string.IsNullOrWhiteSpace(appId) ? null : $"steam://rungameid/{appId.Trim()}";

    public static string? BuildEpicLaunchUri(string? catalogNamespace, string? catalogItemId, string? appName)
    {
        if (!string.IsNullOrWhiteSpace(catalogNamespace) &&
            !string.IsNullOrWhiteSpace(catalogItemId) &&
            !string.IsNullOrWhiteSpace(appName))
        {
            var composite = $"{catalogNamespace.Trim()}:{catalogItemId.Trim()}:{appName.Trim()}";
            return $"com.epicgames.launcher://apps/{Uri.EscapeDataString(composite)}?action=launch&silent=true";
        }

        if (!string.IsNullOrWhiteSpace(appName))
            return $"com.epicgames.launcher://apps/{Uri.EscapeDataString(appName.Trim())}?action=launch&silent=true";

        return null;
    }

    public IReadOnlyList<GameEntry> ScanInstalledGames()
    {
        var results = new List<GameEntry>();
        var seenExe = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var game in ScanSteam().Concat(ScanEpic()).Concat(ScanXbox()))
        {
            var dedupKey = !string.IsNullOrWhiteSpace(game.ExecutablePath) ? game.ExecutablePath : game.Id;
            if (seenExe.Add(dedupKey))
                results.Add(game);
        }

        return results;
    }

    private static IEnumerable<GameEntry> ScanSteam()
    {
        var list = new List<GameEntry>();
        try
        {
            var steamPath = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null)?.ToString()
                         ?? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath", null)?.ToString();
            if (string.IsNullOrWhiteSpace(steamPath) || !Directory.Exists(steamPath))
                return list;

            var libraryPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { steamPath };
            var vdfPath = Path.Combine(steamPath, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdfPath))
            {
                var vdf = File.ReadAllText(vdfPath);
                foreach (Match m in Regex.Matches(vdf, "\"path\"\\s+\"([^\"]+)\""))
                {
                    var p = m.Groups[1].Value.Replace("\\\\", "\\");
                    if (Directory.Exists(p)) libraryPaths.Add(p);
                }
            }

            foreach (var lib in libraryPaths)
            {
                var steamApps = Path.Combine(lib, "steamapps");
                if (!Directory.Exists(steamApps)) continue;

                foreach (var acf in Directory.EnumerateFiles(steamApps, "appmanifest_*.acf"))
                {
                    try
                    {
                        var text = File.ReadAllText(acf);
                        var name = Regex.Match(text, "\"name\"\\s+\"([^\"]+)\"").Groups[1].Value;
                        var installDirName = Regex.Match(text, "\"installdir\"\\s+\"([^\"]+)\"").Groups[1].Value;
                        var appId = Regex.Match(text, "\"appid\"\\s+\"(\\d+)\"").Groups[1].Value;

                        if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installDirName))
                            continue;
                        if (name.Contains("Steamworks", StringComparison.OrdinalIgnoreCase) ||
                            name.Contains("Proton", StringComparison.OrdinalIgnoreCase))
                            continue;

                        var installDir = Path.Combine(steamApps, "common", installDirName);
                        if (!Directory.Exists(installDir)) continue;

                        var exe = FindPrimaryExecutable(installDir, name);
                        list.Add(new GameEntry
                        {
                            Id = GenerateId("Steam", appId),
                            Name = name,
                            InstallDirectory = installDir,
                            ExecutablePath = exe ?? string.Empty,
                            LauncherSource = "Steam",
                            LauncherAppId = string.IsNullOrWhiteSpace(appId) ? null : appId,
                            LaunchUri = BuildSteamLaunchUri(appId)
                        });
                    }
                    catch { }
                }
            }
        }
        catch { }

        return list;
    }

    private static IEnumerable<GameEntry> ScanEpic()
    {
        var list = new List<GameEntry>();
        try
        {
            var manifestsDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "Epic", "EpicGamesLauncher", "Data", "Manifests");
            if (!Directory.Exists(manifestsDir))
                return list;

            foreach (var file in Directory.EnumerateFiles(manifestsDir, "*.item"))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(file));
                    var root = doc.RootElement;
                    var name = root.TryGetProperty("DisplayName", out var n) ? n.GetString() : null;
                    var installLoc = root.TryGetProperty("InstallLocation", out var loc) ? loc.GetString() : null;
                    var launchExe = root.TryGetProperty("LaunchExecutable", out var exe) ? exe.GetString() : null;
                    var appName = root.TryGetProperty("AppName", out var id) ? id.GetString() : name;
                    var catalogNamespace = root.TryGetProperty("CatalogNamespace", out var ns) ? ns.GetString() : null;
                    var catalogItemId = root.TryGetProperty("CatalogItemId", out var item) ? item.GetString() : null;

                    if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(installLoc) || !Directory.Exists(installLoc))
                        continue;

                    var fullExe = !string.IsNullOrWhiteSpace(launchExe)
                        ? Path.Combine(installLoc, launchExe)
                        : FindPrimaryExecutable(installLoc, name);

                    list.Add(new GameEntry
                    {
                        Id = GenerateId("Epic", appName ?? name),
                        Name = name,
                        InstallDirectory = installLoc,
                        ExecutablePath = fullExe != null && File.Exists(fullExe) ? fullExe : string.Empty,
                        LauncherSource = "Epic",
                        LauncherAppId = appName,
                        LaunchUri = BuildEpicLaunchUri(catalogNamespace, catalogItemId, appName)
                    });
                }
                catch { }
            }
        }
        catch { }

        return list;
    }

    private static IEnumerable<GameEntry> ScanXbox()
    {
        var list = new List<GameEntry>();
        try
        {
            // Scan XboxGames folders on fixed drives (standard Xbox App / Game Pass location)
            foreach (var drive in DriveInfo.GetDrives().Where(d => d.IsReady && d.DriveType == DriveType.Fixed))
            {
                var xboxRoot = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
                if (!Directory.Exists(xboxRoot)) continue;

                foreach (var gameDir in Directory.EnumerateDirectories(xboxRoot))
                {
                    try
                    {
                        var contentDir = Path.Combine(gameDir, "Content");
                        var searchDir = Directory.Exists(contentDir) ? contentDir : gameDir;
                        var name = Path.GetFileName(gameDir);

                        if (IgnoredStoreNames.Any(ig => name.Contains(ig, StringComparison.OrdinalIgnoreCase)))
                            continue;

                        var exe = FindPrimaryExecutable(searchDir, name);
                        if (string.IsNullOrWhiteSpace(exe))
                            continue;

                        list.Add(new GameEntry
                        {
                            Id = GenerateId("Xbox", gameDir),
                            Name = name,
                            InstallDirectory = searchDir,
                            ExecutablePath = exe,
                            LauncherSource = "Xbox"
                        });
                    }
                    catch { }
                }
            }
        }
        catch { }

        return list;
    }

    private static string? FindPrimaryExecutable(string installDir, string gameName)
    {
        try
        {
            var candidates = new List<FileInfo>();
            EnumerateExecutablesSafe(installDir, depth: 0, maxDepth: 3, candidates);

            var filtered = candidates
                .Where(f => !IgnoredExeKeywords.Any(k => f.Name.Contains(k, StringComparison.OrdinalIgnoreCase)))
                .ToList();

            if (filtered.Count == 0)
                return null;

            // Prefer Unreal Win64-Shipping binaries or largest game executable
            var shipping = filtered.FirstOrDefault(f => f.Name.Contains("Win64-Shipping", StringComparison.OrdinalIgnoreCase));
            if (shipping != null)
                return shipping.FullName;

            var nameToken = Regex.Replace(gameName, "[^a-zA-Z0-9]", "");
            var nameMatch = filtered.FirstOrDefault(f =>
                nameToken.Length >= 3 &&
                Regex.Replace(Path.GetFileNameWithoutExtension(f.Name), "[^a-zA-Z0-9]", "")
                    .Contains(nameToken, StringComparison.OrdinalIgnoreCase));

            return (nameMatch ?? filtered.OrderByDescending(f => f.Length).First()).FullName;
        }
        catch
        {
            return null;
        }
    }

    private static void EnumerateExecutablesSafe(string dir, int depth, int maxDepth, List<FileInfo> results)
    {
        if (depth > maxDepth) return;
        try
        {
            foreach (var file in Directory.EnumerateFiles(dir, "*.exe"))
                results.Add(new FileInfo(file));

            foreach (var sub in Directory.EnumerateDirectories(dir))
                EnumerateExecutablesSafe(sub, depth + 1, maxDepth, results);
        }
        catch { }
    }
}
