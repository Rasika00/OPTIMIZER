using System.Text.Json;
using System.Text.RegularExpressions;
using OPTIMIZER.Core.Detection;
using OPTIMIZER.Core.Logging;
using OPTIMIZER.Core.Models;
using OPTIMIZER.Core.Tuning;

namespace OPTIMIZER.Core.Config;

/// <summary>
/// Manages game registration, game-engine detection (prioritizing Unreal Engine 4/5),
/// automatic configuration file discovery, timestamped + original backups, progressive
/// tuning application, and one-click factory restore.
/// </summary>
public sealed class GameConfigManager
{
    private static readonly string[] UnrealConfigPlatformFolders =
    {
        "PC",
        "WindowsNoEditor",
        "Windows",
        "WinGDK",
        "WindowsClient",
        "UWP"
    };

    private static readonly string[] UnrealConfigFiles =
    {
        "GameUserSettings.ini",
        "Engine.ini",
        "Scalability.ini"
    };

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly string _dataDirectory;
    private readonly string _backupsRoot;
    private readonly string _gamesFilePath;
    private readonly string _prefsFilePath;
    private readonly ChangeLogger _logger;
    private readonly UnrealIniTuner _unrealTuner;

    public string BackupsDirectory => _backupsRoot;
    public ChangeLogger Logger => _logger;

    public GameConfigManager(ChangeLogger? logger = null, string? dataDirectory = null)
    {
        _dataDirectory = string.IsNullOrWhiteSpace(dataDirectory)
            ? ChangeLogger.GetDefaultDataDirectory()
            : dataDirectory;
        Directory.CreateDirectory(_dataDirectory);

        _backupsRoot = Path.Combine(_dataDirectory, "backups");
        Directory.CreateDirectory(_backupsRoot);

        _gamesFilePath = Path.Combine(_dataDirectory, "games.json");
        _prefsFilePath = Path.Combine(_dataDirectory, "preferences.json");
        _logger = logger ?? new ChangeLogger(_dataDirectory);
        _unrealTuner = new UnrealIniTuner();
    }

    // ── Library & Preferences Persistence ────────────────────────────────────

    public List<GameEntry> LoadGames()
    {
        try
        {
            if (!File.Exists(_gamesFilePath))
                return new List<GameEntry>();

            var games = JsonSerializer.Deserialize<List<GameEntry>>(File.ReadAllText(_gamesFilePath)) ?? new List<GameEntry>();
            foreach (var g in games)
                g.HasBackup = HasOriginalBackup(g.Id);
            return games;
        }
        catch
        {
            return new List<GameEntry>();
        }
    }

    public void SaveGames(IEnumerable<GameEntry> games)
    {
        var tmp = $"{_gamesFilePath}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(games, JsonOptions));
        if (File.Exists(_gamesFilePath))
            File.Replace(tmp, _gamesFilePath, null, true);
        else
            File.Move(tmp, _gamesFilePath);
    }

    public AppPreferences LoadPreferences()
    {
        try
        {
            if (!File.Exists(_prefsFilePath))
                return new AppPreferences();

            return JsonSerializer.Deserialize<AppPreferences>(File.ReadAllText(_prefsFilePath)) ?? new AppPreferences();
        }
        catch
        {
            return new AppPreferences();
        }
    }

    public void SavePreferences(AppPreferences prefs)
    {
        var tmp = $"{_prefsFilePath}.tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(prefs, JsonOptions));
        if (File.Exists(_prefsFilePath))
            File.Replace(tmp, _prefsFilePath, null, true);
        else
            File.Move(tmp, _prefsFilePath);
    }

    // ── Game Creation, Engine Detection & Config Discovery ───────────────────

    public GameEntry CreateFromExecutable(string executablePath, HardwareProfile hardware, string launcherSource = "Manual")
    {
        var fullPath = Path.GetFullPath(executablePath);
        var exeName = Path.GetFileNameWithoutExtension(fullPath);
        var installDir = Path.GetDirectoryName(fullPath) ?? string.Empty;

        // Derive friendly game name when exe lives under Binaries\Win64\Foo-Win64-Shipping.exe
        var friendlyName = DeriveFriendlyGameName(fullPath, exeName);
        var entry = new GameEntry
        {
            Id = GameLibraryScanner.GenerateId(launcherSource, fullPath),
            Name = friendlyName,
            ExecutablePath = fullPath,
            InstallDirectory = installDir,
            LauncherSource = launcherSource,
            CurrentTier = hardware.RecommendedOptimizationTier,
            TargetFps = hardware.RecommendedTargetFps
        };

        InspectGame(entry);
        return entry;
    }

    public void InspectGame(GameEntry game)
    {
        game.Engine = DetectEngine(game.ExecutablePath, game.InstallDirectory);

        var (configDir, files) = LocateConfigFiles(game);
        if (!string.IsNullOrWhiteSpace(configDir))
        {
            game.ConfigDirectory = configDir;
            game.DetectedConfigFiles = files;

            // If we found Unreal's GameUserSettings.ini / Scalability.ini, promote Unknown/Generic to UE4
            if (game.Engine is GameEngine.Unknown or GameEngine.Generic &&
                files.Any(f => Path.GetFileName(f).Equals("GameUserSettings.ini", StringComparison.OrdinalIgnoreCase)))
            {
                game.Engine = GameEngine.UnrealEngine4;
            }
        }

        game.HasBackup = HasOriginalBackup(game.Id);
    }

    public static GameEngine DetectEngine(string executablePath, string installDirectory)
    {
        try
        {
            var exeName = Path.GetFileName(executablePath ?? string.Empty);
            if (exeName.Contains("-Win64-Shipping", StringComparison.OrdinalIgnoreCase) ||
                exeName.Contains("-WinGDK-Shipping", StringComparison.OrdinalIgnoreCase))
            {
                return DetectUnrealVersion(installDirectory);
            }

            var probeDirs = CollectParentAndInstallDirs(executablePath ?? string.Empty, installDirectory ?? string.Empty);
            foreach (var dir in probeDirs)
            {
                if (!Directory.Exists(dir)) continue;

                // Unreal Engine signatures
                if (Directory.Exists(Path.Combine(dir, "Engine", "Binaries")) ||
                    Directory.Exists(Path.Combine(dir, "Engine", "Content")) ||
                    Directory.EnumerateFiles(dir, "*.uproject", SearchOption.TopDirectoryOnly).Any())
                {
                    return DetectUnrealVersion(dir);
                }

                // CryEngine signature (e.g. Sniper Ghost Warrior 3)
                if (File.Exists(Path.Combine(dir, "CrySystem.dll")) ||
                    File.Exists(Path.Combine(dir, "CryRenderD3D11.dll")) ||
                    Directory.Exists(Path.Combine(dir, "GameSDK")))
                {
                    return GameEngine.CryEngine;
                }

                // Unity signature
                if (File.Exists(Path.Combine(dir, "UnityPlayer.dll")) ||
                    Directory.EnumerateDirectories(dir, "*_Data", SearchOption.TopDirectoryOnly).Any())
                {
                    return GameEngine.Unity;
                }
            }
        }
        catch { }

        return GameEngine.Generic;
    }

    private static GameEngine DetectUnrealVersion(string rootDir)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(rootDir) || !Directory.Exists(rootDir))
                return GameEngine.UnrealEngine4;

            // UE5 uses UnrealEditor / UE5 / Lumen / Nanite binaries or *.ucas/*.utoc ZenStore packages
            if (Directory.EnumerateFiles(rootDir, "*.ucas", SearchOption.AllDirectories).Take(1).Any())
                return GameEngine.UnrealEngine5;
        }
        catch { }

        return GameEngine.UnrealEngine4;
    }

    public (string? ConfigDirectory, List<string> Files) LocateConfigFiles(GameEntry game)
    {
        var searchTokens = BuildSearchTokens(game);
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var documents = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

        // 1. Prioritize Unreal Engine Saved\Config\<Platform>\GameUserSettings.ini under %LOCALAPPDATA%
        if (!string.IsNullOrWhiteSpace(localAppData) && Directory.Exists(localAppData))
        {
            var foundUnreal = FindUnrealConfigInRoot(localAppData, searchTokens);
            if (foundUnreal.ConfigDirectory != null)
                return foundUnreal;
        }

        // 2. Check Documents\My Games\<Game>\ for Unreal or generic INI/JSON/XML configs
        var myGamesDir = Path.Combine(documents, "My Games");
        if (Directory.Exists(myGamesDir))
        {
            var foundUnrealDocs = FindUnrealConfigInRoot(myGamesDir, searchTokens);
            if (foundUnrealDocs.ConfigDirectory != null)
                return foundUnrealDocs;

            var foundGeneric = FindGenericConfigInRoot(myGamesDir, searchTokens);
            if (foundGeneric.ConfigDirectory != null)
                return foundGeneric;
        }

        // 3. Check %USERPROFILE%\Saved Games\<Game>\ (CryEngine / Bethesda / etc.)
        var savedGames = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Saved Games");
        if (Directory.Exists(savedGames))
        {
            var foundSaved = FindGenericConfigInRoot(savedGames, searchTokens);
            if (foundSaved.ConfigDirectory != null)
                return foundSaved;
        }

        return (null, new List<string>());
    }

    private static (string? ConfigDirectory, List<string> Files) FindUnrealConfigInRoot(string rootDir, List<string> tokens)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir))
            {
                var folderName = Path.GetFileName(dir);
                var normalizedFolder = NormalizeToken(folderName);
                if (!tokens.Any(t => normalizedFolder.Equals(t, StringComparison.OrdinalIgnoreCase) ||
                                     normalizedFolder.Contains(t, StringComparison.OrdinalIgnoreCase) ||
                                     (normalizedFolder.Length >= 4 && t.Contains(normalizedFolder, StringComparison.OrdinalIgnoreCase))))
                {
                    continue;
                }

                var savedConfig = Path.Combine(dir, "Saved", "Config");
                if (!Directory.Exists(savedConfig))
                    continue;

                foreach (var plat in UnrealConfigPlatformFolders)
                {
                    var candidateDir = Path.Combine(savedConfig, plat);
                    if (!Directory.Exists(candidateDir))
                        continue;

                    var matchedFiles = UnrealConfigFiles
                        .Select(f => Path.Combine(candidateDir, f))
                        .Where(File.Exists)
                        .ToList();

                    if (matchedFiles.Count > 0)
                        return (candidateDir, matchedFiles);
                }

                // Fallback: any subfolder inside Saved\Config containing GameUserSettings.ini
                foreach (var sub in Directory.EnumerateDirectories(savedConfig))
                {
                    var gus = Path.Combine(sub, "GameUserSettings.ini");
                    if (File.Exists(gus))
                    {
                        var matched = UnrealConfigFiles
                            .Select(f => Path.Combine(sub, f))
                            .Where(File.Exists)
                            .ToList();
                        return (sub, matched);
                    }
                }
            }
        }
        catch { }

        return (null, new List<string>());
    }

    private static (string? ConfigDirectory, List<string> Files) FindGenericConfigInRoot(string rootDir, List<string> tokens)
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(rootDir))
            {
                var normalizedFolder = NormalizeToken(Path.GetFileName(dir));
                if (!tokens.Any(t => normalizedFolder.Equals(t, StringComparison.OrdinalIgnoreCase) ||
                                     normalizedFolder.Contains(t, StringComparison.OrdinalIgnoreCase)))
                {
                    continue;
                }

                var configFiles = Directory.EnumerateFiles(dir, "*.*", SearchOption.TopDirectoryOnly)
                    .Where(f =>
                    {
                        var ext = Path.GetExtension(f).ToLowerInvariant();
                        return ext is ".ini" or ".cfg" or ".json" or ".xml";
                    })
                    .ToList();

                if (configFiles.Count > 0)
                    return (dir, configFiles);
            }
        }
        catch { }

        return (null, new List<string>());
    }

    // ── Backup, Apply Tuning & Restore Defaults ──────────────────────────────

    public IReadOnlyList<ConfigChangeRecord> BackupAndApplyTuning(GameEntry game, TuningPlan plan)
    {
        if (string.IsNullOrWhiteSpace(game.ConfigDirectory) || !Directory.Exists(game.ConfigDirectory))
        {
            InspectGame(game);
        }

        if (string.IsNullOrWhiteSpace(game.ConfigDirectory) || !Directory.Exists(game.ConfigDirectory))
        {
            _logger.LogAction("CONFIG", $"{game.Name}: No editable config directory found (system optimizations will still apply).");
            return Array.Empty<ConfigChangeRecord>();
        }

        // Always create a timestamped backup + preserve first-ever 'original' snapshot
        CreateBackup(game);

        if (game.Engine is GameEngine.UnrealEngine4 or GameEngine.UnrealEngine5 ||
            File.Exists(Path.Combine(game.ConfigDirectory, "GameUserSettings.ini")))
        {
            var changes = _unrealTuner.ApplyTuning(game.ConfigDirectory, plan);
            _logger.LogConfigChanges(game.Name, changes);
            return changes;
        }

        // Generic INI fallback (e.g. game.cfg / settings.ini)
        var genericChanges = ApplyGenericIniTuning(game, plan);
        _logger.LogConfigChanges(game.Name, genericChanges);
        return genericChanges;
    }

    private static IReadOnlyList<ConfigChangeRecord> ApplyGenericIniTuning(GameEntry game, TuningPlan plan)
    {
        var changes = new List<ConfigChangeRecord>();
        if (string.IsNullOrWhiteSpace(game.ConfigDirectory))
            return changes;

        foreach (var file in game.DetectedConfigFiles.Where(f => f.EndsWith(".ini", StringComparison.OrdinalIgnoreCase) && File.Exists(f)))
        {
            var doc = IniDocument.Load(file);
            bool modified = false;
            foreach (var sec in doc.GetSectionNames())
            {
                if (doc.GetValue(sec, "VSync") != null)
                {
                    var old = doc.SetValue(sec, "VSync", "0");
                    if (old != "0") { changes.Add(new(file, sec, "VSync", old, "0")); modified = true; }
                }
                if (plan.DisableShadows && doc.GetValue(sec, "Shadows") != null)
                {
                    var old = doc.SetValue(sec, "Shadows", "0");
                    if (old != "0") { changes.Add(new(file, sec, "Shadows", old, "0")); modified = true; }
                }
            }

            if (modified)
                doc.SaveAtomically(file);
        }

        return changes;
    }

    public string CreateBackup(GameEntry game)
    {
        var gameBackupRoot = Path.Combine(_backupsRoot, SanitizeId(game.Id));
        var originalDir = Path.Combine(gameBackupRoot, "original");
        var timestampDir = Path.Combine(gameBackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss"));

        Directory.CreateDirectory(timestampDir);

        var filesToBackup = CollectFilesToBackup(game);
        bool createdOriginal = !Directory.Exists(originalDir);
        if (createdOriginal)
            Directory.CreateDirectory(originalDir);

        var manifest = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var srcFile in filesToBackup)
        {
            if (!File.Exists(srcFile)) continue;
            var fileName = Path.GetFileName(srcFile);
            File.Copy(srcFile, Path.Combine(timestampDir, fileName), overwrite: true);

            if (createdOriginal)
                File.Copy(srcFile, Path.Combine(originalDir, fileName), overwrite: false);

            manifest[fileName] = srcFile;
        }

        File.WriteAllText(Path.Combine(timestampDir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOptions));
        if (createdOriginal)
            File.WriteAllText(Path.Combine(originalDir, "manifest.json"), JsonSerializer.Serialize(manifest, JsonOptions));

        game.HasBackup = true;
        _logger.LogAction("BACKUP", $"Created config backup for '{game.Name}' ({manifest.Count} file(s)) at {timestampDir}");
        return timestampDir;
    }

    public bool HasOriginalBackup(string gameId)
    {
        var originalManifest = Path.Combine(_backupsRoot, SanitizeId(gameId), "original", "manifest.json");
        return File.Exists(originalManifest);
    }

    public int RestoreDefaults(GameEntry game)
    {
        var originalDir = Path.Combine(_backupsRoot, SanitizeId(game.Id), "original");
        var manifestPath = Path.Combine(originalDir, "manifest.json");
        if (!File.Exists(manifestPath))
        {
            _logger.LogAction("RESTORE", $"{game.Name}: No original backup found to restore.");
            return 0;
        }

        var manifest = JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(manifestPath))
                       ?? new Dictionary<string, string>();

        int restored = 0;
        foreach (var (fileName, originalTargetPath) in manifest)
        {
            var backupFile = Path.Combine(originalDir, fileName);
            if (!File.Exists(backupFile)) continue;

            var targetDir = Path.GetDirectoryName(originalTargetPath);
            if (!string.IsNullOrWhiteSpace(targetDir))
                Directory.CreateDirectory(targetDir);

            File.Copy(backupFile, originalTargetPath, overwrite: true);
            restored++;
            _logger.LogAction("RESTORE", $"Restored original '{fileName}' -> {originalTargetPath}");
        }

        game.CustomResolutionScalePercent = null;
        return restored;
    }

    // ── Helpers ──────────────────────────────────────────────────────────────

    private static List<string> CollectFilesToBackup(GameEntry game)
    {
        var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in game.DetectedConfigFiles.Where(File.Exists))
            files.Add(f);

        if (!string.IsNullOrWhiteSpace(game.ConfigDirectory) && Directory.Exists(game.ConfigDirectory))
        {
            foreach (var name in UnrealConfigFiles)
            {
                var p = Path.Combine(game.ConfigDirectory, name);
                if (File.Exists(p))
                    files.Add(p);
            }
        }

        return files.ToList();
    }

    private static List<string> CollectParentAndInstallDirs(string executablePath, string installDirectory)
    {
        var dirs = new List<string>();
        if (!string.IsNullOrWhiteSpace(installDirectory))
            dirs.Add(installDirectory);

        var cur = Path.GetDirectoryName(executablePath);
        for (int i = 0; i < 4 && !string.IsNullOrWhiteSpace(cur); i++)
        {
            if (!dirs.Contains(cur, StringComparer.OrdinalIgnoreCase))
                dirs.Add(cur);
            cur = Path.GetDirectoryName(cur);
        }

        return dirs;
    }

    private static List<string> BuildSearchTokens(GameEntry game)
    {
        var tokens = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void Add(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return;
            var cleaned = Regex.Replace(raw, "-Win64-Shipping|-WinGDK-Shipping|-Win32-Shipping", "", RegexOptions.IgnoreCase);
            var norm = NormalizeToken(cleaned);
            if (norm.Length >= 3)
                tokens.Add(norm);
        }

        Add(game.Name);
        Add(Path.GetFileNameWithoutExtension(game.ExecutablePath));
        Add(Path.GetFileName(game.InstallDirectory));

        var parent = Path.GetDirectoryName(game.InstallDirectory);
        if (!string.IsNullOrWhiteSpace(parent))
            Add(Path.GetFileName(parent));

        return tokens.ToList();
    }

    private static string DeriveFriendlyGameName(string fullPath, string exeName)
    {
        var cleaned = Regex.Replace(exeName, "-Win64-Shipping|-WinGDK-Shipping|-Win32-Shipping", "", RegexOptions.IgnoreCase).Trim();
        return string.IsNullOrWhiteSpace(cleaned) ? exeName : cleaned;
    }

    private static string NormalizeToken(string input) =>
        Regex.Replace(input, "[^a-zA-Z0-9]", "");

    private static string SanitizeId(string id)
    {
        var s = id;
        foreach (var c in Path.GetInvalidFileNameChars())
            s = s.Replace(c, '_');
        return string.IsNullOrWhiteSpace(s) ? "unknown" : s;
    }
}
