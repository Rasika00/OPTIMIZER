using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Hardware;
using OPTIMIZER.Core.Logging;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Tests;

public sealed class GameConfigManagerTests
{
    [Fact]
    public void BackupApplyAndRestoreDefaults_RestoresExactOriginalConfigAndLogsEveryChange()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "optimizer_cfgmgr_test_" + Guid.NewGuid().ToString("N"));
        var dataDir = Path.Combine(tempRoot, "data");
        var gameConfigDir = Path.Combine(tempRoot, "GameConfig");
        Directory.CreateDirectory(gameConfigDir);

        try
        {
            const string originalIni = "[ScalabilityGroups]\r\nsg.ShadowQuality=3\r\nsg.ResolutionQuality=100.000000\r\n";
            var gusPath = Path.Combine(gameConfigDir, "GameUserSettings.ini");
            File.WriteAllText(gusPath, originalIni);

            var logger = new ChangeLogger(dataDir);
            var mgr = new GameConfigManager(logger, dataDir);

            var game = new GameEntry
            {
                Id = "manual_testgame",
                Name = "TestUnrealGame",
                Engine = GameEngine.UnrealEngine4,
                ConfigDirectory = gameConfigDir,
                DetectedConfigFiles = new List<string> { gusPath }
            };

            var hw = new HardwareProfile { IsIntegratedGpu = true, DedicatedVramGb = 0.25, Tier = HardwareTier.IntegratedLowEnd };
            var plan = HardwareProfiler.BuildTuningPlan(hw, OptimizationTier.UltraLow, 30);

            // Apply tuning -> creates backup + edits file + logs changes
            var changes = mgr.BackupAndApplyTuning(game, plan);
            Assert.NotEmpty(changes);
            Assert.True(game.HasBackup);
            Assert.NotEqual(originalIni, File.ReadAllText(gusPath));

            var logText = logger.ReadRecent();
            Assert.Contains("sg.ShadowQuality: 3 -> 0", logText);
            Assert.Contains("[BACKUP]", logText);

            // Restore defaults -> restores byte-for-byte original file
            int restoredCount = mgr.RestoreDefaults(game);
            Assert.Equal(1, restoredCount);
            Assert.Equal(originalIni, File.ReadAllText(gusPath));
            Assert.Contains("[RESTORE]", logger.ReadRecent());
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void DetectEngine_IdentifiesUnreal4Unreal5CryEngineAndUnity()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "optimizer_eng_test_" + Guid.NewGuid().ToString("N"));
        try
        {
            var ue4Dir = Path.Combine(tempRoot, "UE4Game");
            Directory.CreateDirectory(Path.Combine(ue4Dir, "Engine", "Binaries"));
            Assert.Equal(GameEngine.UnrealEngine4, GameConfigManager.DetectEngine(Path.Combine(ue4Dir, "MyGame-Win64-Shipping.exe"), ue4Dir));

            var ue5Dir = Path.Combine(tempRoot, "UE5Game");
            Directory.CreateDirectory(Path.Combine(ue5Dir, "Engine", "Binaries"));
            File.WriteAllText(Path.Combine(ue5Dir, "pakchunk0.ucas"), "stub");
            Assert.Equal(GameEngine.UnrealEngine5, GameConfigManager.DetectEngine(Path.Combine(ue5Dir, "MyGame-Win64-Shipping.exe"), ue5Dir));

            var cryDir = Path.Combine(tempRoot, "CryGame");
            Directory.CreateDirectory(cryDir);
            File.WriteAllText(Path.Combine(cryDir, "CrySystem.dll"), "stub");
            Assert.Equal(GameEngine.CryEngine, GameConfigManager.DetectEngine(Path.Combine(cryDir, "SGW3.exe"), cryDir));

            var unityDir = Path.Combine(tempRoot, "UnityGame");
            Directory.CreateDirectory(unityDir);
            File.WriteAllText(Path.Combine(unityDir, "UnityPlayer.dll"), "stub");
            Assert.Equal(GameEngine.Unity, GameConfigManager.DetectEngine(Path.Combine(unityDir, "Game.exe"), unityDir));
        }
        finally
        {
            if (Directory.Exists(tempRoot))
                Directory.Delete(tempRoot, recursive: true);
        }
    }
}
