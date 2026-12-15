using System.Text;
using OPTIMIZER.Core.Config;

namespace OPTIMIZER.Tests;

public sealed class IniDocumentTests
{
    [Fact]
    public void ParseAndSerialize_PreservesCommentsBlankLinesDuplicateKeysAndMalformedLinesLosslessly()
    {
        const string original =
            "; Unreal Engine config header\r\n" +
            "# Hash comment preserved\r\n" +
            "\r\n" +
            "[/Script/Engine.Engine]\r\n" +
            "+ActiveGameNameRedirects=(OldGameName=\"TP_Blank\",NewGameName=\"/Script/MyGame\")\r\n" +
            "+ActiveGameNameRedirects=(OldGameName=\"/Script/TP_Blank\",NewGameName=\"/Script/MyGame\")\r\n" +
            "NonKeyValueLinePreservedVerbatim\r\n" +
            "\r\n" +
            "[ScalabilityGroups]\r\n" +
            "sg.ShadowQuality=2\r\n" +
            "sg.ResolutionQuality = 100.000000\r\n";

        var doc = IniDocument.Parse(original);
        var roundTripped = doc.Serialize();

        Assert.Equal(original, roundTripped);
        Assert.Equal(2, doc.GetAllValues("/Script/Engine.Engine", "+ActiveGameNameRedirects").Count);
        Assert.Equal("2", doc.GetValue("ScalabilityGroups", "sg.ShadowQuality"));
        Assert.Equal("100.000000", doc.GetValue("ScalabilityGroups", "sg.ResolutionQuality"));
    }

    [Fact]
    public void SetValue_UpdatesInPlaceAndCreatesMissingSectionWithoutTouchingOtherKeys()
    {
        const string original =
            "[ScalabilityGroups]\r\n" +
            "; Keep this comment\r\n" +
            "sg.ShadowQuality=3\r\n" +
            "sg.TextureQuality=2\r\n";

        var doc = IniDocument.Parse(original);

        var oldShadow = doc.SetValue("ScalabilityGroups", "sg.ShadowQuality", "0");
        var oldFoliage = doc.SetValue("ScalabilityGroups", "sg.FoliageQuality", "0");
        var oldCvar = doc.SetValue("SystemSettings", "r.VolumetricFog", "0");

        Assert.Equal("3", oldShadow);
        Assert.Null(oldFoliage);
        Assert.Null(oldCvar);

        var result = doc.Serialize();
        Assert.Contains("; Keep this comment", result);
        Assert.Contains("sg.ShadowQuality=0", result);
        Assert.Contains("sg.TextureQuality=2", result);
        Assert.Contains("sg.FoliageQuality=0", result);
        Assert.Contains("[SystemSettings]\r\nr.VolumetricFog=0", result);
    }

    [Fact]
    public void SaveAtomically_WritesUtf8WithoutBomAndLeavesNoTempFile()
    {
        var tempDir = Path.Combine(Path.GetTempPath(), "optimizer_ini_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var iniPath = Path.Combine(tempDir, "GameUserSettings.ini");
            var doc = IniDocument.Parse("[ScalabilityGroups]\r\nsg.ShadowQuality=2\r\n");
            doc.SetValue("ScalabilityGroups", "sg.ShadowQuality", "0");
            doc.SaveAtomically(iniPath);

            var bytes = File.ReadAllBytes(iniPath);
            // Verify NO UTF-8 BOM (0xEF 0xBB 0xBF)
            Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
            Assert.Empty(Directory.GetFiles(tempDir, "*.tmp"));

            var reloaded = IniDocument.Load(iniPath);
            Assert.Equal("0", reloaded.GetValue("ScalabilityGroups", "sg.ShadowQuality"));
        }
        finally
        {
            Directory.Delete(tempDir, recursive: true);
        }
    }
}
