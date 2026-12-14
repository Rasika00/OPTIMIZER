using System.IO;
using System.Linq;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Tests.TestHelpers;
using Xunit;

namespace OPTIMIZER.Tests.Config;

/// <summary>
/// Tests for the transactional <see cref="SettingsManager.Update"/> path that the DPC settings
/// migration (DpcFixEngine / DpcDoctorViewModel) relies on: a per-field load-mutate-save under the
/// shared lock that (a) never clobbers fields it did not touch and (b) lets a check-then-add run
/// idempotently. These run against an isolated settings.json via the internal path override and are
/// serialized with other config-state tests.
/// </summary>
[Collection("ConfigState")]
public class SettingsManagerUpdateTests
{
    [Fact]
    public void Update_PersistsMutation_WithoutClobberingOtherFields()
    {
        using var temp = new TempPath();
        SettingsManager.SettingsFilePathOverride = temp.GetFile("settings.json");
        try
        {
            // Seed an unrelated field that the Update below must NOT touch.
            SettingsManager.Save(new AppSettings { GlobalHotkeyBinding = "Ctrl+Alt+O" });

            SettingsManager.Update(s => s.DismissedTips.Add("tip1"));

            var reloaded = SettingsManager.Load();
            Assert.Equal("Ctrl+Alt+O", reloaded.GlobalHotkeyBinding);
            Assert.Contains("tip1", reloaded.DismissedTips);
        }
        finally
        {
            SettingsManager.SettingsFilePathOverride = null;
        }
    }

    [Fact]
    public void Update_CheckThenAdd_IsIdempotent()
    {
        using var temp = new TempPath();
        SettingsManager.SettingsFilePathOverride = temp.GetFile("settings.json");
        try
        {
            SettingsManager.Save(new AppSettings());

            for (int i = 0; i < 2; i++)
            {
                SettingsManager.Update(s => s.DismissedTips.Add("x"));
            }

            var reloaded = SettingsManager.Load();
            Assert.Single(reloaded.DismissedTips, t => t == "x");
        }
        finally
        {
            SettingsManager.SettingsFilePathOverride = null;
        }
    }

    [Fact]
    public void RecordFirstRunSkipped_EndsFirstRun_WithStartWithWindowsOff()
    {
        using var temp = new TempPath();
        var previous = SettingsManager.SettingsFilePathOverride;
        SettingsManager.SettingsFilePathOverride = temp.GetFile("settings.json");
        try
        {
            Assert.True(SettingsManager.IsFirstRun());

            SettingsManager.RecordFirstRunSkipped();

            Assert.False(SettingsManager.IsFirstRun());
            Assert.False(SettingsManager.Load().StartWithWindows);
        }
        finally
        {
            SettingsManager.SettingsFilePathOverride = previous;
        }
    }
}
