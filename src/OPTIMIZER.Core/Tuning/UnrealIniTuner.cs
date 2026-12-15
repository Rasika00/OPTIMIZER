using System.Globalization;
using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Models;

namespace OPTIMIZER.Core.Tuning;

/// <summary>
/// Progressive Unreal Engine 4/5 configuration tuner supporting Balanced, Low,
/// Ultra-Low, and Potato tiers (beyond standard in-game menu limits).
/// Safely edits <c>GameUserSettings.ini</c> (both standard <c>/Script/Engine.GameUserSettings</c>
/// and game-specific subclasses like <c>/Script/GearGame.GearGameUserSettings</c>) and <c>Engine.ini</c>.
/// </summary>
public sealed class UnrealIniTuner
{
    public const string ScalabilitySection = "ScalabilityGroups";
    public const string DefaultUserSettingsSection = "/Script/Engine.GameUserSettings";
    public const string SystemSettingsSection = "SystemSettings";

    public IReadOnlyList<ConfigChangeRecord> ApplyTuning(string configDirectory, TuningPlan plan)
    {
        var allChanges = new List<ConfigChangeRecord>();

        var userSettingsPath = Path.Combine(configDirectory, "GameUserSettings.ini");
        if (File.Exists(userSettingsPath))
        {
            var doc = IniDocument.Load(userSettingsPath);
            var changes = ApplyToGameUserSettings(doc, userSettingsPath, plan);
            if (changes.Count > 0)
            {
                doc.SaveAtomically(userSettingsPath);
                allChanges.AddRange(changes);
            }
        }

        var engineIniPath = Path.Combine(configDirectory, "Engine.ini");
        if (File.Exists(engineIniPath) || plan.Tier >= OptimizationTier.UltraLow)
        {
            var doc = IniDocument.Load(engineIniPath);
            var changes = ApplyToEngineIni(doc, engineIniPath, plan);
            if (changes.Count > 0)
            {
                doc.SaveAtomically(engineIniPath);
                allChanges.AddRange(changes);
            }
        }

        return allChanges;
    }

    /// <summary>
    /// Applies scalability and resolution/FPS settings to an in-memory <c>GameUserSettings.ini</c> document.
    /// Pure & directly unit-testable without touching disk.
    /// </summary>
    public IReadOnlyList<ConfigChangeRecord> ApplyToGameUserSettings(IniDocument doc, string filePath, TuningPlan plan)
    {
        var changes = new List<ConfigChangeRecord>();
        var scaleStr = plan.ResolutionScalePercent.ToString("F6", CultureInfo.InvariantCulture);

        // 1. Core Unreal [ScalabilityGroups]
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.ResolutionQuality", scaleStr, changes);

        int baseLow = plan.Tier switch
        {
            OptimizationTier.Balanced => 2,
            OptimizationTier.Low => 1,
            _ => 0
        };

        SetAndRecord(doc, filePath, ScalabilitySection, "sg.ViewDistanceQuality", (plan.Tier >= OptimizationTier.UltraLow ? 0 : baseLow).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.AntiAliasingQuality", (plan.DisableAntiAliasing ? 0 : baseLow).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.ShadowQuality", (plan.DisableShadows ? 0 : baseLow).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.PostProcessQuality", (plan.DisablePostProcessing ? 0 : baseLow).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.FoliageQuality", (plan.DisableFoliage ? 0 : baseLow).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.EffectsQuality", (plan.Tier >= OptimizationTier.Low ? 0 : 1).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.TextureQuality", (plan.Tier >= OptimizationTier.UltraLow ? 0 : baseLow).ToString(), changes);
        SetAndRecord(doc, filePath, ScalabilitySection, "sg.ShadingQuality", (plan.Tier >= OptimizationTier.UltraLow ? 0 : baseLow).ToString(), changes);

        // 2. Extended Unreal scalability keys (e.g. Gears 5 / UE4/UE5 custom groups) — ONLY update if already present OR on UltraLow/Potato
        var extendedGpuKillers = new[]
        {
            "sg.VolumetricFogQuality",
            "sg.AmbientOcclusionQuality",
            "sg.ScreenSpaceReflectionsQuality",
            "sg.TessellationQuality",
            "sg.BloomQuality",
            "sg.DOFQuality",
            "sg.MotionBlurQuality",
            "sg.LightShaftQuality",
            "sg.LensFlareQuality",
            "sg.CapsuleShadowQuality",
            "sg.GrassDrawDistanceQuality",
            "sg.ConeStepMappingQuality",
            "sg.RefractionQuality",
            "sg.SubSurfaceScatteringQuality",
            "sg.WorldLODQuality",
            "sg.CharacterLODQuality",
            "sg.GlobalIlluminationQuality",
            "sg.ReflectionQuality"
        };

        foreach (var extKey in extendedGpuKillers)
        {
            bool exists = doc.GetValue(ScalabilitySection, extKey) != null;
            if (!exists)
                continue;

            int extVal = plan.Tier switch
            {
                OptimizationTier.Balanced => 1,
                OptimizationTier.Low => extKey.Contains("VolumetricFog") || extKey.Contains("MotionBlur") || extKey.Contains("Bloom") ? 0 : 1,
                _ => 0
            };
            SetAndRecord(doc, filePath, ScalabilitySection, extKey, extVal.ToString(), changes);
        }

        // 3. Target ALL GameUserSettings sections (handles both /Script/Engine.GameUserSettings and game subclasses like /Script/GearGame.GearGameUserSettings)
        var userSections = doc.GetSectionNames()
            .Where(s => s.EndsWith("GameUserSettings", StringComparison.OrdinalIgnoreCase))
            .ToList();

        if (userSections.Count == 0)
            userSections.Add(DefaultUserSettingsSection);

        // Prefer the subclass section when a game like Gears 5 stores its resolution/FPS keys there
        var primaryUserSection = userSections.FirstOrDefault(s => !string.Equals(s, DefaultUserSettingsSection, StringComparison.OrdinalIgnoreCase))
            ?? DefaultUserSettingsSection;

        var fpsStr = plan.TargetFps.ToString("F6", CultureInfo.InvariantCulture);
        SetAndRecord(doc, filePath, primaryUserSection, "bUseVSync", "False", changes);
        SetAndRecord(doc, filePath, primaryUserSection, "FrameRateLimit", fpsStr, changes);

        // Update game-specific resolution scale keys if present (e.g. Gears 5 uses GameResolutionScale & ResolutionScale)
        if (doc.GetValue(primaryUserSection, "GameResolutionScale") != null)
            SetAndRecord(doc, filePath, primaryUserSection, "GameResolutionScale", scaleStr, changes);
        if (doc.GetValue(primaryUserSection, "ResolutionScale") != null)
            SetAndRecord(doc, filePath, primaryUserSection, "ResolutionScale", scaleStr, changes);
        if (doc.GetValue(primaryUserSection, "bUseDynamicResolution") != null)
            SetAndRecord(doc, filePath, primaryUserSection, "bUseDynamicResolution", "True", changes);
        if (doc.GetValue(primaryUserSection, "MinimumFrameRate") != null)
            SetAndRecord(doc, filePath, primaryUserSection, "MinimumFrameRate", fpsStr, changes);

        // Lower render/display resolution on integrated / low VRAM GPUs in Ultra-Low / Potato tiers
        if (plan.TargetWidth.HasValue && plan.TargetHeight.HasValue)
        {
            SetAndRecord(doc, filePath, primaryUserSection, "ResolutionSizeX", plan.TargetWidth.Value.ToString(CultureInfo.InvariantCulture), changes);
            SetAndRecord(doc, filePath, primaryUserSection, "ResolutionSizeY", plan.TargetHeight.Value.ToString(CultureInfo.InvariantCulture), changes);
            if (doc.GetValue(primaryUserSection, "DesiredScreenWidth") != null)
                SetAndRecord(doc, filePath, primaryUserSection, "DesiredScreenWidth", plan.TargetWidth.Value.ToString(CultureInfo.InvariantCulture), changes);
            if (doc.GetValue(primaryUserSection, "DesiredScreenHeight") != null)
                SetAndRecord(doc, filePath, primaryUserSection, "DesiredScreenHeight", plan.TargetHeight.Value.ToString(CultureInfo.InvariantCulture), changes);
        }

        return changes;
    }

    /// <summary>
    /// Applies Unreal Engine <c>[SystemSettings]</c> CVars in <c>Engine.ini</c> to push GPU load
    /// below what in-game menus allow (eliminating volumetric fog, bloom, SSR, heavy shadows, etc.).
    /// </summary>
    public IReadOnlyList<ConfigChangeRecord> ApplyToEngineIni(IniDocument doc, string filePath, TuningPlan plan)
    {
        var changes = new List<ConfigChangeRecord>();

        SetAndRecord(doc, filePath, SystemSettingsSection, "r.ScreenPercentage", plan.ResolutionScalePercent.ToString(CultureInfo.InvariantCulture), changes);
        SetAndRecord(doc, filePath, SystemSettingsSection, "r.MotionBlurQuality", "0", changes);

        if (plan.DisableVolumetricFogAndBloom)
        {
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.BloomQuality", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.VolumetricFog", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.LensFlareQuality", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.DepthOfFieldQuality", "0", changes);
        }

        if (plan.DisablePostProcessing)
        {
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.AmbientOcclusionLevels", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.SSR.Quality", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.LightShaftQuality", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.PostProcessAAQuality", "0", changes);
        }

        if (plan.DisableShadows)
        {
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.ShadowQuality", plan.UsePotatoOverrides ? "0" : "1", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.Shadow.MaxResolution", plan.UsePotatoOverrides ? "128" : "256", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.Shadow.CSM.MaxCascades", "1", changes);
        }

        if (plan.UsePotatoOverrides)
        {
            // Ultra-Low / Potato deep overrides for integrated GPUs & sub-2GB VRAM
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.Fog", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.DetailMode", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.MaterialQualityLevel", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.MaxAnisotropy", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.RefractionQuality", "0", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.TranslucencyLightingVolumeDim", "16", changes);
            SetAndRecord(doc, filePath, SystemSettingsSection, "r.EmitterSpawnRateScale", "0.25", changes);
        }

        return changes;
    }

    private static void SetAndRecord(
        IniDocument doc,
        string filePath,
        string section,
        string key,
        string newValue,
        List<ConfigChangeRecord> changes)
    {
        var existing = doc.GetValue(section, key);
        if (string.Equals(existing, newValue, StringComparison.Ordinal))
            return;

        var old = doc.SetValue(section, key, newValue);
        changes.Add(new ConfigChangeRecord(filePath, section, key, old, newValue));
    }
}
