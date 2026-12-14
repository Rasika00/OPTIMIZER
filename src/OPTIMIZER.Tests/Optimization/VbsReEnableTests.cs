using OPTIMIZER.Core.Config;
using OPTIMIZER.Core.Optimization;
using Xunit;

namespace OPTIMIZER.Tests.Optimization;

/// <summary>
/// Re-enabling Memory Integrity reads both records an earlier version could have written: the
/// toggle's (flag plus RequirePlatformSecurityFeatures original) and the retired tweak's captured
/// originals. The registry and bcdedit steps are admin-only, so the decision and the record
/// clearing are tested on in-memory settings.
/// </summary>
public class VbsReEnableTests
{
    private static AppSettings Settings(bool toggle, bool? tweakByOPTIMIZER)
    {
        var settings = new AppSettings { VbsHvciDisabledByOPTIMIZER = toggle };
        if (tweakByOPTIMIZER is bool byOPTIMIZER)
        {
            settings.SystemTweaks = new SystemTweaksSettings();
            settings.SystemTweaks.AppliedTweaks["DisableMemoryIntegrity"] = new TweakState
            {
                IsAppliedByOPTIMIZER = byOPTIMIZER,
                OriginalValues = byOPTIMIZER ? """{"Enabled":1,"Vbs":1,"ReqFeatures":null}""" : null,
            };
        }
        return settings;
    }

    [Theory]
    [InlineData(true, null, true, false)]   // toggle record only
    [InlineData(false, true, false, true)]  // tweak record only: restore its originals, nothing else
    [InlineData(true, true, true, true)]    // both: toggle first, then the older tweak originals
    [InlineData(false, null, true, false)]  // nothing recorded: the user asked to turn it on
    [InlineData(false, false, true, false)] // tweak found it already off: not OPTIMIZER's change
    public void ReEnable_ReadsEitherRecord(bool toggle, bool? tweakByOPTIMIZER, bool turnOn, bool restoreTweak)
    {
        Assert.Equal((turnOn, restoreTweak), VbsHvciToggle.PlanReEnable(Settings(toggle, tweakByOPTIMIZER)));
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(false, true, true)]
    [InlineData(true, true, true)]
    [InlineData(false, null, false)]
    [InlineData(false, false, false)]
    public void DisabledByOPTIMIZER_WhenEitherRecordSaysSo(bool toggle, bool? tweakByOPTIMIZER, bool expected)
    {
        Assert.Equal(expected, VbsHvciToggle.IsDisabledByOPTIMIZER(Settings(toggle, tweakByOPTIMIZER)));
    }

    [Fact]
    public void ClearingTheRecords_KeepsEveryOtherTweakEntry()
    {
        var settings = Settings(toggle: true, tweakByOPTIMIZER: true);
        settings.VbsHvciOriginalRpsfExisted = true;
        settings.VbsHvciOriginalRpsfValue = 3;
        settings.VbsHvciDisabledAtUtc = DateTime.UtcNow;
        settings.SystemTweaks!.AppliedTweaks["DisableHags"] = new TweakState { IsAppliedByOPTIMIZER = true };

        VbsHvciToggle.ForgetToggleRecord(settings);
        VbsHvciToggle.ForgetTweakRecord(settings);

        Assert.False(settings.VbsHvciDisabledByOPTIMIZER);
        Assert.False(settings.VbsHvciOriginalRpsfExisted);
        Assert.Equal(0, settings.VbsHvciOriginalRpsfValue);
        Assert.Null(settings.VbsHvciDisabledAtUtc);
        Assert.Equal(["DisableHags"], settings.SystemTweaks.AppliedTweaks.Keys);
        Assert.False(VbsHvciToggle.IsDisabledByOPTIMIZER(settings));
    }
}
