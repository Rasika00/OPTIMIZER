using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Hardware;
using OPTIMIZER.Core.Models;
using OPTIMIZER.Core.Tuning;

namespace OPTIMIZER.Tests;

public sealed class UnrealIniTunerTests
{
    private const string SampleGears5UserSettings = """
        [/Script/Engine.GameUserSettings]
        bUseDesiredScreenHeight=False

        [ScalabilityGroups]
        sg.ShadowQuality=2
        sg.VolumetricFogQuality=2
        sg.AmbientOcclusionQuality=2
        sg.ScreenSpaceReflectionsQuality=2
        sg.TessellationQuality=2
        sg.BloomQuality=2
        sg.PostProcessQuality=1
        sg.FoliageQuality=2
        sg.AntiAliasingQuality=2

        [/Script/GearGame.GearGameUserSettings]
        MasterVolume=0.850000
        GameResolutionScale=100.000000
        ResolutionScale=100.000000
        ResolutionSizeX=1920
        ResolutionSizeY=1080
        bUseVSync=True
        FrameRateLimit=0.000000
        SafeZones=(X=20.000000,Y=20.000000)
        """;

    [Fact]
    public void ApplyToGameUserSettings_UltraLowOnIntegratedGpu_TunesScalabilityAndSubclassSectionWhilePreservingAudio()
    {
        var hw = new HardwareProfile
        {
            GpuName = "Intel(R) Iris(R) Xe Graphics",
            IsIntegratedGpu = true,
            DedicatedVramGb = 0.13,
            TotalRamGb = 12.0,
            Tier = HardwareTier.IntegratedLowEnd
        };

        var plan = HardwareProfiler.BuildTuningPlan(hw, OptimizationTier.UltraLow, targetFps: 30);
        var doc = IniDocument.Parse(SampleGears5UserSettings);
        var tuner = new UnrealIniTuner();

        var changes = tuner.ApplyToGameUserSettings(doc, "GameUserSettings.ini", plan);

        Assert.NotEmpty(changes);
        Assert.Equal("0", doc.GetValue("ScalabilityGroups", "sg.ShadowQuality"));
        Assert.Equal("0", doc.GetValue("ScalabilityGroups", "sg.VolumetricFogQuality"));
        Assert.Equal("0", doc.GetValue("ScalabilityGroups", "sg.AmbientOcclusionQuality"));
        Assert.Equal("0", doc.GetValue("ScalabilityGroups", "sg.ScreenSpaceReflectionsQuality"));
        Assert.Equal("0", doc.GetValue("ScalabilityGroups", "sg.TessellationQuality"));
        Assert.Equal("0", doc.GetValue("ScalabilityGroups", "sg.FoliageQuality"));
        Assert.Equal("65.000000", doc.GetValue("ScalabilityGroups", "sg.ResolutionQuality"));

        // Subclass section updated properly
        const string gearsSec = "/Script/GearGame.GearGameUserSettings";
        Assert.Equal("65.000000", doc.GetValue(gearsSec, "GameResolutionScale"));
        Assert.Equal("65.000000", doc.GetValue(gearsSec, "ResolutionScale"));
        Assert.Equal("1280", doc.GetValue(gearsSec, "ResolutionSizeX"));
        Assert.Equal("720", doc.GetValue(gearsSec, "ResolutionSizeY"));
        Assert.Equal("30.000000", doc.GetValue(gearsSec, "FrameRateLimit"));
        Assert.Equal("False", doc.GetValue(gearsSec, "bUseVSync"));

        // Unrelated user preferences completely untouched
        Assert.Equal("0.850000", doc.GetValue(gearsSec, "MasterVolume"));
        Assert.Equal("(X=20.000000,Y=20.000000)", doc.GetValue(gearsSec, "SafeZones"));
    }

    [Fact]
    public void ApplyToEngineIni_PotatoTier_WritesUltraLowCvars()
    {
        var hw = new HardwareProfile { IsIntegratedGpu = true, DedicatedVramGb = 0.5, Tier = HardwareTier.IntegratedLowEnd };
        var plan = HardwareProfiler.BuildTuningPlan(hw, OptimizationTier.Potato, targetFps: 30);
        var doc = new IniDocument();
        var tuner = new UnrealIniTuner();

        var changes = tuner.ApplyToEngineIni(doc, "Engine.ini", plan);

        Assert.NotEmpty(changes);
        Assert.Equal("50", doc.GetValue("SystemSettings", "r.ScreenPercentage"));
        Assert.Equal("0", doc.GetValue("SystemSettings", "r.VolumetricFog"));
        Assert.Equal("0", doc.GetValue("SystemSettings", "r.BloomQuality"));
        Assert.Equal("0", doc.GetValue("SystemSettings", "r.ShadowQuality"));
        Assert.Equal("0", doc.GetValue("SystemSettings", "r.Fog"));
        Assert.Equal("0", doc.GetValue("SystemSettings", "r.DetailMode"));
    }
}
