using OPTIMIZER.Core.Optimization;
using OPTIMIZER.Core.System;

namespace OPTIMIZER.Tests.Optimization;

/// <summary>
/// Windows documents a higher EfficiencyClass as a faster, less power-efficient core, and only the
/// relative order is meaningful. Every place that splits P-cores from E-cores must follow that, so
/// a CPU that reports P-cores as class 1 and E-cores as class 0 steers games to the P-cores.
/// </summary>
public class EfficiencyClassTierTests
{
    [Theory]
    // Two classes: the higher is P, the lower is E.
    [InlineData(new byte[] { 0, 1 }, 1, CoreTier.Performance)]
    [InlineData(new byte[] { 0, 1 }, 0, CoreTier.Efficiency)]
    // Non-contiguous values compare by order only.
    [InlineData(new byte[] { 0, 3 }, 3, CoreTier.Performance)]
    [InlineData(new byte[] { 0, 3 }, 0, CoreTier.Efficiency)]
    // Three classes: highest P, lowest LP, middle E.
    [InlineData(new byte[] { 0, 1, 2 }, 2, CoreTier.Performance)]
    [InlineData(new byte[] { 0, 1, 2 }, 1, CoreTier.Efficiency)]
    [InlineData(new byte[] { 0, 1, 2 }, 0, CoreTier.LowPower)]
    // Four classes: everything between the ends is E.
    [InlineData(new byte[] { 0, 1, 2, 3 }, 2, CoreTier.Efficiency)]
    [InlineData(new byte[] { 0, 1, 2, 3 }, 1, CoreTier.Efficiency)]
    // One class is a non-hybrid CPU, whatever the value.
    [InlineData(new byte[] { 0 }, 0, CoreTier.Performance)]
    [InlineData(new byte[] { 1 }, 1, CoreTier.Performance)]
    public void ClassifyEfficiencyClass_IsRelativeToTheClassesPresent(byte[] classes, byte efficiencyClass, CoreTier expected)
    {
        Assert.Equal(expected, HybridCpuDetector.ClassifyEfficiencyClass(efficiencyClass, classes.ToHashSet()));
    }

    private static List<CpuCore> Cores(params byte[] classes) =>
        classes.Select((c, i) => new CpuCore
        {
            CpuSetId = (uint)(256 + i),
            LogicalProcessorIndex = (byte)i,
            EfficiencyClass = c
        }).ToList();

    private static List<NativeInterop.SYSTEM_CPU_SET_INFORMATION> CpuSets(params byte[] classes) =>
        classes.Select((c, i) => new NativeInterop.SYSTEM_CPU_SET_INFORMATION
        {
            Id = (uint)(256 + i),
            LogicalProcessorIndex = (byte)i,
            EfficiencyClass = c
        }).ToList();

    private static uint[] Ids(IEnumerable<CpuCore> cores) => cores.Select(c => c.CpuSetId).ToArray();

    // ── HybridCpuDetector topology ──────────────────────────────────────────

    [Theory]
    [InlineData(new byte[] { 1, 1, 0, 0 })]
    [InlineData(new byte[] { 0, 0, 1, 1 })]
    public void Topology_TwoClasses_HigherClassIsPerformance_InEitherOrder(byte[] classes)
    {
        var topology = new CpuTopology();
        HybridCpuDetector.AssignTiers(topology, Cores(classes));

        Assert.All(topology.PerformanceCores, c => Assert.Equal(1, c.EfficiencyClass));
        Assert.All(topology.EfficiencyCores, c => Assert.Equal(0, c.EfficiencyClass));
        Assert.Equal(2, topology.PerformanceCores.Count);
        Assert.Equal(2, topology.EfficiencyCores.Count);
        Assert.Empty(topology.LowPowerCores);
        Assert.True(topology.IsHybrid);
        Assert.False(topology.HasThreeTiers);
    }

    [Fact]
    public void Topology_ThreeClasses_LowestIsLowPower()
    {
        var topology = new CpuTopology();
        HybridCpuDetector.AssignTiers(topology, Cores(0, 2, 1, 2));

        Assert.Equal(new uint[] { 257, 259 }, Ids(topology.PerformanceCores));
        Assert.Equal(new uint[] { 258 }, Ids(topology.EfficiencyCores));
        Assert.Equal(new uint[] { 256 }, Ids(topology.LowPowerCores));
        Assert.True(topology.HasThreeTiers);
    }

    [Fact]
    public void Topology_NonContiguousClasses_HigherIsPerformance()
    {
        var topology = new CpuTopology();
        HybridCpuDetector.AssignTiers(topology, Cores(0, 3, 3, 0));

        Assert.Equal(new uint[] { 257, 258 }, Ids(topology.PerformanceCores));
        Assert.Equal(new uint[] { 256, 259 }, Ids(topology.EfficiencyCores));
        Assert.Empty(topology.LowPowerCores);
    }

    [Fact]
    public void Topology_SingleClass_AllPerformance_NotHybrid()
    {
        var topology = new CpuTopology();
        HybridCpuDetector.AssignTiers(topology, Cores(0, 0, 0, 0));

        Assert.Equal(new uint[] { 256, 257, 258, 259 }, Ids(topology.PerformanceCores));
        Assert.False(topology.IsHybrid);
    }

    // ── CpuSchedulingOptimizer split ────────────────────────────────────────

    [Theory]
    [InlineData(new byte[] { 1, 1, 0, 0 }, new uint[] { 256, 257 }, new uint[] { 258, 259 })]
    [InlineData(new byte[] { 0, 0, 1, 1 }, new uint[] { 258, 259 }, new uint[] { 256, 257 })]
    [InlineData(new byte[] { 0, 1, 2, 2 }, new uint[] { 258, 259 }, new uint[] { 256, 257 })]
    [InlineData(new byte[] { 3, 0, 3, 0 }, new uint[] { 256, 258 }, new uint[] { 257, 259 })]
    [InlineData(new byte[] { 0, 0, 0, 0 }, new uint[] { 256, 257, 258, 259 }, new uint[0])]
    public void SchedulingSplit_PerformanceIsTheHighestClass(byte[] classes, uint[] expectedP, uint[] expectedE)
    {
        var (pCores, eCores) = CpuSchedulingOptimizer.SplitPerformanceCores(CpuSets(classes));

        Assert.Equal(expectedP, pCores.Select(c => c.CpuSetId).ToArray());
        Assert.Equal(expectedE, eCores.Select(c => c.CpuSetId).ToArray());
    }
}
