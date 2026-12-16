using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class DynamicTrafficBatchProgressionExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter20_DesignPilot_ComparesDynamicBatchSingleHotspot()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(seed, enabled: false, ticks: 1000);
            RunResult dynamicBatch = Run(seed, enabled: true, ticks: 1000);
            Write("baseline", baseline);
            Write("dynamic-batch", dynamicBatch);
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, dynamicBatch.Conflicts);
            Assert.Equal(0, baseline.Confirmed);
            Assert.True(dynamicBatch.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_DesignSteadyState_ComparesDynamicBatchSingleHotspot()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(seed, enabled: false, ticks: 6000);
            RunResult dynamicBatch = Run(seed, enabled: true, ticks: 6000);
            Write("baseline", baseline);
            Write("dynamic-batch", dynamicBatch);
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, dynamicBatch.Conflicts);
            Assert.Equal(0, baseline.Confirmed);
            Assert.True(dynamicBatch.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_IndependentPilot_ComparesDynamicBatchSingleHotspot()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(seed, enabled: false, ticks: 1000);
            RunResult dynamicBatch = Run(seed, enabled: true, ticks: 1000);
            Write("baseline", baseline);
            Write("dynamic-batch", dynamicBatch);
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, dynamicBatch.Conflicts);
            Assert.True(dynamicBatch.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_IndependentSteadyState_ComparesDynamicBatchSingleHotspot()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(seed, enabled: false, ticks: 6000);
            RunResult dynamicBatch = Run(seed, enabled: true, ticks: 6000);
            Write("baseline", baseline);
            Write("dynamic-batch", dynamicBatch);
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, dynamicBatch.Conflicts);
            Assert.True(dynamicBatch.Confirmed > 0);
        }
    }

    [Theory]
    [InlineData(30)]
    [InlineData(40)]
    public void SortingCenterScale_DesignSteadyState_ComparesDynamicBatchSingleHotspot(
        int robotCount)
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline =
                Run(seed, enabled: false, ticks: 6000, robotCount);
            RunResult dynamicBatch =
                Run(seed, enabled: true, ticks: 6000, robotCount);
            Write("baseline", baseline);
            Write("dynamic-batch", dynamicBatch);
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, dynamicBatch.Conflicts);
            if (robotCount is >= 20 and <= 30)
            {
                Assert.True(dynamicBatch.Confirmed > 0);
            }
            else
            {
                Assert.Equal(0, dynamicBatch.Confirmed);
            }
        }
    }

    [Fact]
    public void SortingCenter30_IndependentSteadyState_ComparesDynamicBatchSingleHotspot()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline =
                Run(seed, enabled: false, ticks: 6000, robotCount: 30);
            RunResult dynamicBatch =
                Run(seed, enabled: true, ticks: 6000, robotCount: 30);
            Write("baseline", baseline);
            Write("dynamic-batch", dynamicBatch);
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, dynamicBatch.Conflicts);
            Assert.True(dynamicBatch.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter40_DirectionStable_DesignSteadyState()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult fixedDirection = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                preserveDirectionWhileMultipleMembers: true);
            Write("baseline", baseline, "EXP0131");
            Write("stable-direction", fixedDirection, "EXP0131");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, fixedDirection.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_EntryDrainBeforeFlip_DesignSteadyState()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult drained = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                deferDirectionFlipUntilEntryDrain: true);
            Write("baseline", baseline, "EXP0132");
            Write("drained-flip", drained, "EXP0132");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, drained.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_RevokeBlockedPreEntry_DesignSteadyState()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult revoked = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                deferDirectionFlipUntilEntryDrain: true,
                revokeBlockedPreEntryOnDirectionChange: true);
            Write("baseline", baseline, "EXP0133");
            Write("revoke-pre-entry", revoked, "EXP0133");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, revoked.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_LimitPreEntryToOutsidePrefix_DesignSteadyState()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult limited = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                limitPreEntryReservationToOutsidePrefix: true);
            Write("baseline", baseline, "EXP0134");
            Write("outside-prefix", limited, "EXP0134");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, limited.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_PreEntryDirectionClaim_DesignSteadyState()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult claimed = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                registerPreEntryDirectionClaim: true);
            Write("baseline", baseline, "EXP0137");
            Write("direction-claim", claimed, "EXP0137");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, claimed.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_PrioritizeEntryClaim_DesignSteadyState()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult prioritized = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                registerPreEntryDirectionClaim: true,
                prioritizeEntryDirectionClaims: true);
            Write("baseline", baseline, "EXP0136");
            Write("prioritized-claim", prioritized, "EXP0136");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, prioritized.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_PreEntryDirectionClaim_IndependentSteadyState()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult claimed = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                registerPreEntryDirectionClaim: true);
            Write("baseline", baseline, "EXP0137");
            Write("direction-claim", claimed, "EXP0137");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, claimed.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter20_AlternateHotspot_ComparesProductionCorridor()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                useProductionGray: true);
            RunResult alternate = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 3, 4, 5 });
            Write("production-r14-16", production, "EXP0147");
            Write("alternate-r3-5", alternate, "EXP0147");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, alternate.Conflicts);
            Assert.True(alternate.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_AlternateHotspot_Independent()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                useProductionGray: true);
            RunResult alternate = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 3, 4, 5 });
            Write("production-r14-16", production, "EXP0148");
            Write("alternate-r3-5", alternate, "EXP0148");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, alternate.Conflicts);
            Assert.True(alternate.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_LowerHotspot_ComparesEfficiencyProduction()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 3, 4, 5 });
            RunResult lower = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 19, 20, 21, 22 });
            Write("production-r3-5", production, "EXP0154");
            Write("lower-r19-22", lower, "EXP0154");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, lower.Conflicts);
            Assert.True(lower.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_R3To5DirectionClaim_DesignAndIndependent()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            RunResult claimed = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 3, 4, 5 },
                registerPreEntryDirectionClaim: true);
            Write("r3-5-direction-claim", claimed, "EXP0155");
            Assert.Equal(0, claimed.Conflicts);
            Assert.True(claimed.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_FinalHotspot_ComparesEfficiencyProduction()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 3, 4, 5 });
            RunResult final = Run(
                seed,
                enabled: true,
                ticks: 6000,
                corridorRows: new[] { 25, 26 });
            Write("production-r3-5", production, "EXP0156");
            Write("final-r25-26", final, "EXP0156");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, final.Conflicts);
            Assert.True(final.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter30_HotspotEfficiency_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                useProductionGray: true);
            RunResult upper = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 3, 4, 5 });
            Write("production-r14-16", production, "EXP0157");
            Write("candidate-r3-5", upper, "EXP0157");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, upper.Conflicts);
            Assert.True(upper.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter30_LowerHotspot_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                useProductionGray: true);
            RunResult lower = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 19, 20, 21, 22 });
            Write("production-r14-16", production, "EXP0158");
            Write("candidate-r19-22", lower, "EXP0158");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, lower.Conflicts);
            Assert.True(lower.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter30_LowerHotspot_Independent()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                useProductionGray: true);
            RunResult lower = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 19, 20, 21, 22 });
            Write("production-r14-16", production, "EXP0159");
            Write("candidate-r19-22", lower, "EXP0159");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, lower.Conflicts);
            Assert.True(lower.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter30_LowerHotspot_WithDirectionClaim()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            RunResult claimed = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true);
            Write("r19-22-direction-claim", claimed, "EXP0160");
            Assert.Equal(0, claimed.Conflicts);
            Assert.True(claimed.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter30_ProductionHotspot_WithDirectionClaim()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            RunResult claimed = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 14, 15, 16 },
                registerPreEntryDirectionClaim: true);
            Write("r14-16-direction-claim", claimed, "EXP0161");
            Assert.Equal(0, claimed.Conflicts);
            Assert.True(claimed.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter40_LowerHotspotWithClaim_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                useFortyProductionGray: true);
            RunResult lower = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true);
            Write("production-r14-claim", production, "EXP0162");
            Write("candidate-r19-claim", lower, "EXP0162");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, lower.Conflicts);
            Assert.True(lower.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter40_LowerHotspotWithClaim_Independent()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                useFortyProductionGray: true);
            RunResult lower = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true);
            Write("production-r14-claim", production, "EXP0163");
            Write("candidate-r19-claim", lower, "EXP0163");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, lower.Conflicts);
            Assert.True(lower.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter40_FinalHotspotWithClaim_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true);
            RunResult final = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                allow40: true,
                corridorRows: new[] { 25, 26 },
                registerPreEntryDirectionClaim: true);
            Write("production-r19-claim", production, "EXP0164");
            Write("final-r25-claim", final, "EXP0164");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, final.Conflicts);
            Assert.True(final.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter30_LowerHotspot_LongRun12000()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult legacy = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 30,
                corridorRows: new[] { 14, 15, 16 });
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 30,
                corridorRows: new[] { 19, 20, 21, 22 });
            Write("legacy-r14", legacy, "EXP0165");
            Write("production-r19", production, "EXP0165");
            Assert.Equal(0, legacy.Conflicts);
            Assert.Equal(0, production.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_EfficiencyHotspot_LongRun12000()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult legacy = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 40,
                allow40: true,
                corridorRows: new[] { 14, 15, 16 },
                registerPreEntryDirectionClaim: true);
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 40,
                allow40: true,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true);
            Write("legacy-r14-claim", legacy, "EXP0166");
            Write("production-r19-claim", production, "EXP0166");
            Assert.Equal(0, legacy.Conflicts);
            Assert.Equal(0, production.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyHotspot_LongRun12000()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult legacy = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 20,
                corridorRows: new[] { 14, 15, 16 });
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 20,
                corridorRows: new[] { 3, 4, 5 });
            Write("legacy-r14", legacy, "EXP0167");
            Write("production-r3", production, "EXP0167");
            Assert.Equal(0, legacy.Conflicts);
            Assert.Equal(0, production.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter50_LowerHotspotWithClaim_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 50,
                allow40: true);
            RunResult candidate = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 50);
            Write("baseline", baseline, "EXP0168");
            Write("r19-claim", candidate, "EXP0168");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, candidate.Conflicts);
            Assert.True(candidate.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter50_LowerHotspotWithClaimAndLeafWaiterShrink_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 50,
                allow40: true);
            RunResult claimed = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 50);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0186");
            Write("r19-claim", claimed, "EXP0186");
            Write("r19-claim-leaf-shrink", leaf, "EXP0186");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, claimed.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter50_LowerHotspotWithClaimAndLeafWaiterShrink_Independent()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 50,
                allow40: true);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0187");
            Write("r19-claim-leaf-shrink", leaf, "EXP0187");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter50_LowerHotspotWithClaimAndLeafWaiterShrink_DesignedLongRun()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 12000,
                robotCount: 50,
                allow40: true);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 50,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0188");
            Write("r19-claim-leaf-shrink", leaf, "EXP0188");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter50_LowerHotspotWithClaimAndLeafWaiterShrink_IndependentLongRun()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 12000,
                robotCount: 50,
                allow40: true);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 50,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0189");
            Write("r19-claim-leaf-shrink", leaf, "EXP0189");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter60_LowerHotspotWithClaimAndLeafWaiterShrink_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 60,
                allow40: true);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0192");
            Write("r19-claim-leaf-shrink", leaf, "EXP0192");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter60_LowerHotspotWithClaimAndLeafWaiterShrink_Independent()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 60,
                allow40: true);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0193");
            Write("r19-claim-leaf-shrink", leaf, "EXP0193");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter60_LeafShrinkBlockerProgress_DesignAndIndependent()
    {
        foreach (int seed in new[]
                 {
                     20261290,
                     20261291,
                     20261292,
                     20261293,
                     20261294,
                     20261295,
                 })
        {
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            RunResult blockerProgress = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true,
                blockerNotWaitingOnlyBlockedRequesterTailShrink: true);
            Write("leaf-waiter-shrink", leaf, "EXP0197");
            Write("blocker-progress-shrink", blockerProgress, "EXP0197");
            Assert.Equal(0, leaf.Conflicts);
            Assert.Equal(0, blockerProgress.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter60_BlockerProgressShrink_DesignedLongRun()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 12000,
                robotCount: 60,
                allow40: true);
            RunResult candidate = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true,
                blockerNotWaitingOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0198");
            Write("blocker-progress-shrink", candidate, "EXP0198");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, candidate.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter60_BlockerProgressShrink_IndependentLongRun()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 12000,
                robotCount: 60,
                allow40: true);
            RunResult candidate = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true,
                blockerNotWaitingOnlyBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0199");
            Write("blocker-progress-shrink", candidate, "EXP0199");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, candidate.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter60_LeafShrinkReciprocalBlocker_DesignAndIndependent()
    {
        foreach (int seed in new[]
                 {
                     20261290,
                     20261291,
                     20261292,
                     20261293,
                     20261294,
                     20261295,
                 })
        {
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            RunResult reciprocal = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true,
                allowReciprocalBlockerTailShrink: true);
            Write("leaf-waiter-shrink", leaf, "EXP0200");
            Write("reciprocal-blocker-shrink", reciprocal, "EXP0200");
            Assert.Equal(0, leaf.Conflicts);
            Assert.Equal(0, reciprocal.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter60_ReciprocalBlockerShrink_DesignedLongRun()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 12000,
                robotCount: 60,
                allow40: true);
            RunResult reciprocal = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true,
                allowReciprocalBlockerTailShrink: true);
            Write("baseline", baseline, "EXP0201");
            Write("reciprocal-blocker-shrink", reciprocal, "EXP0201");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, reciprocal.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter60_ReciprocalBlockerShrink_IndependentLongRun()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 12000,
                robotCount: 60,
                allow40: true);
            RunResult reciprocal = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: 60,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true,
                allowReciprocalBlockerTailShrink: true);
            Write("baseline", baseline, "EXP0202");
            Write("reciprocal-blocker-shrink", reciprocal, "EXP0202");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, reciprocal.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter30_EfficiencyTailShrink_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 19, 20, 21, 22 },
                maximumRobotCount: 30);
            RunResult shrink = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 30,
                corridorRows: new[] { 19, 20, 21, 22 },
                maximumRobotCount: 30,
                enableBlockedRequesterTailShrink: true);
            Write("production-r19", production, "EXP0176");
            Write("r19-tail-shrink", shrink, "EXP0176");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, shrink.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter40_EfficiencyTailShrink_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 40);
            RunResult shrink = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: true,
                maximumRobotCount: 40,
                enableBlockedRequesterTailShrink: true);
            Write("production-r19-claim", production, "EXP0177");
            Write("r19-claim-tail-shrink", shrink, "EXP0177");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, shrink.Conflicts);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0178-30")]
    [InlineData(40, true, "EXP0178-40")]
    public void SortingCenter_EfficiencyTailShrinkApprovedSegmentGuard_Design(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult shrink = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true);
            RunResult guarded = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true,
                preserveApprovedSegmentDuringTailShrink: true);
            Write("tail-shrink", shrink, experimentCode);
            Write("approved-segment-guard", guarded, experimentCode);
            Assert.Equal(0, shrink.Conflicts);
            Assert.Equal(0, guarded.Conflicts);
            Assert.True(guarded.ShrinkSuppressed > 0);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0179-30")]
    [InlineData(40, true, "EXP0179-40")]
    public void SortingCenter_EfficiencyRouteAwareTailTrim_Design(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount);
            RunResult trim = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true,
                routeAwareBlockedRequesterTailTrim: true);
            Write("production", production, experimentCode);
            Write("route-aware-tail-trim", trim, experimentCode);
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, trim.Conflicts);
            Assert.True(trim.ShrinkGranted > 0);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0180-30")]
    [InlineData(40, true, "EXP0180-40")]
    public void SortingCenter_EfficiencyLeafWaiterTailShrink_Design(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("production", production, experimentCode);
            Write("leaf-waiter-tail-shrink", leaf, experimentCode);
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0181-30")]
    [InlineData(40, true, "EXP0181-40")]
    public void SortingCenter_EfficiencyLeafWaiterTailShrink_Independent(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("production", production, experimentCode);
            Write("leaf-waiter-tail-shrink", leaf, experimentCode);
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0182-30")]
    [InlineData(40, true, "EXP0182-40")]
    public void SortingCenter_EfficiencyLeafWaiterTailShrink_DesignedLongRun(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("production", production, experimentCode);
            Write("leaf-waiter-tail-shrink", leaf, experimentCode);
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0183-30")]
    [InlineData(40, true, "EXP0183-40")]
    public void SortingCenter_EfficiencyLeafWaiterTailShrink_IndependentLongRun(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount);
            RunResult leaf = Run(
                seed,
                enabled: true,
                ticks: 12000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true,
                leafWaiterOnlyBlockedRequesterTailShrink: true);
            Write("production", production, experimentCode);
            Write("leaf-waiter-tail-shrink", leaf, experimentCode);
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, leaf.Conflicts);
            Assert.True(leaf.ShrinkGranted > 0);
        }
    }

    [Theory]
    [InlineData(30, false, "EXP0184-30")]
    [InlineData(40, true, "EXP0184-40")]
    public void SortingCenter_EfficiencyLeafWaiterTailShrink_OneDeviceRejectionRecovers(
        int robotCount,
        bool registerPreEntryDirectionClaim,
        string experimentCode)
    {
        RunResult result = Run(
            seed: 20261290,
            enabled: true,
            ticks: 6000,
            robotCount: robotCount,
            injectDeviceFailure: true,
            corridorRows: new[] { 19, 20, 21, 22 },
            registerPreEntryDirectionClaim:
                registerPreEntryDirectionClaim,
            maximumRobotCount: robotCount,
            enableBlockedRequesterTailShrink: true,
            leafWaiterOnlyBlockedRequesterTailShrink: true);

        Write("one-device-rejection", result, experimentCode);
        Assert.Equal(1, result.InjectedFaults);
        Assert.True(result.ExecutionFailures > 0);
        Assert.True(result.ShrinkGranted > 0);
        Assert.Equal(0, result.Conflicts);
    }

    [Theory]
    [InlineData(30, "EXP0185-30")]
    [InlineData(40, "EXP0185-40")]
    public void SortingCenter_EfficiencyLeafWaiterShrink_ProductionResolver(
        int robotCount,
        string experimentCode)
    {
        foreach (int seed in new[]
                 {
                     20261290,
                     20261291,
                     20261292,
                     20261293,
                     20261294,
                     20261295,
                 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                corridorRows: new[] { 19, 20, 21, 22 },
                registerPreEntryDirectionClaim: robotCount == 40,
                maximumRobotCount: robotCount);
            RunResult gray = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: robotCount,
                useLeafWaiterShrinkProductionGray: true,
                corridorRows: new[] { 19, 20, 21, 22 },
                maximumRobotCount: robotCount,
                enableBlockedRequesterTailShrink: true);
            Write("production", production, experimentCode);
            Write("leaf-gray-resolver", gray, experimentCode);
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, gray.Conflicts);
            Assert.True(gray.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter50_EfficiencyLeafWaiterShrink_ProductionResolver()
    {
        foreach (int seed in new[]
                 {
                     20261290,
                     20261291,
                     20261292,
                     20261293,
                     20261294,
                     20261295,
                 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 50,
                allow40: true);
            RunResult gray = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                useLeafWaiterShrinkProductionGray: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0190");
            Write("fifty-leaf-gray-resolver", gray, "EXP0190");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, gray.Conflicts);
            Assert.True(gray.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter50_TwoDomainComposite_Design()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                useLeafWaiterShrinkProductionGray: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true);
            RunResult composite = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                maximumRobotCount: 50,
                useCompositeFiftyPilot: true);
            Write("single-r19-production", production, "EXP0196");
            Write("composite-r3-r19", composite, "EXP0196");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, composite.Conflicts);
            Assert.True(composite.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter50_LeafShrinkReciprocalBlocker_DesignAndIndependent()
    {
        foreach (int seed in new[]
                 {
                     20261290,
                     20261291,
                     20261292,
                     20261293,
                     20261294,
                     20261295,
                 })
        {
            RunResult production = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                useLeafWaiterShrinkProductionGray: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true);
            RunResult reciprocal = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 50,
                useLeafWaiterShrinkProductionGray: true,
                maximumRobotCount: 50,
                enableBlockedRequesterTailShrink: true,
                allowReciprocalBlockerTailShrink: true);
            Write("production-leaf", production, "EXP0205");
            Write("reciprocal-blocker", reciprocal, "EXP0205");
            Assert.Equal(0, production.Conflicts);
            Assert.Equal(0, reciprocal.Conflicts);
        }
    }

    [Fact]
    public void SortingCenter50_EfficiencyLeafWaiterShrink_OneDeviceRejectionRecovers()
    {
        RunResult result = Run(
            seed: 20261290,
            enabled: true,
            ticks: 6000,
            robotCount: 50,
            injectDeviceFailure: true,
            useLeafWaiterShrinkProductionGray: true,
            maximumRobotCount: 50,
            enableBlockedRequesterTailShrink: true);

        Write("one-device-rejection", result, "EXP0191");
        Assert.Equal(1, result.InjectedFaults);
        Assert.True(result.ExecutionFailures > 0);
        Assert.True(result.ShrinkGranted > 0);
        Assert.Equal(0, result.Conflicts);
    }

    [Fact]
    public void SortingCenter60_ReciprocalBlockerShrink_ProductionResolver()
    {
        foreach (int seed in new[]
                 {
                     20261290,
                     20261291,
                     20261292,
                     20261293,
                     20261294,
                     20261295,
                 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 60,
                allow40: true);
            RunResult gray = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 60,
                useLeafWaiterShrinkProductionGray: true,
                maximumRobotCount: 60,
                enableBlockedRequesterTailShrink: true);
            Write("baseline", baseline, "EXP0203");
            Write("sixty-reciprocal-gray-resolver", gray, "EXP0203");
            Assert.Equal(0, baseline.Conflicts);
            Assert.Equal(0, gray.Conflicts);
            Assert.True(gray.ShrinkGranted > 0);
        }
    }

    [Fact]
    public void SortingCenter60_ReciprocalBlockerShrink_OneDeviceRejectionRecovers()
    {
        RunResult result = Run(
            seed: 20261290,
            enabled: true,
            ticks: 6000,
            robotCount: 60,
            injectDeviceFailure: true,
            useLeafWaiterShrinkProductionGray: true,
            maximumRobotCount: 60,
            enableBlockedRequesterTailShrink: true);

        Write("one-device-rejection", result, "EXP0204");
        Assert.Equal(1, result.InjectedFaults);
        Assert.True(result.ExecutionFailures > 0);
        Assert.True(result.ShrinkGranted > 0);
        Assert.Equal(0, result.Conflicts);
    }

    [Fact]
    public void SortingCenter40_DirectionClaim_OneDeviceRejectionRecovers()
    {
        RunResult result = Run(
            20261290,
            enabled: true,
            ticks: 6000,
            robotCount: 40,
            injectDeviceFailure: true,
            allow40: true,
            registerPreEntryDirectionClaim: true);
        Write("direction-claim-fault", result, "EXP0138");

        Assert.Equal(0, result.Conflicts);
        Assert.True(result.InjectedFaults > 0);
        Assert.True(result.ExecutionFailures > 0);
        Assert.True(result.Confirmed > 0);
    }

    [Fact]
    public void EfficiencyProductionHotspots_OneDeviceRejectionRecovers()
    {
        foreach ((int robots, int[] rows, bool claim) in new[]
                 {
                     (20, new[] { 3, 4, 5 }, false),
                     (30, new[] { 19, 20, 21, 22 }, false),
                     (40, new[] { 19, 20, 21, 22 }, true),
                 })
        {
            RunResult result = Run(
                20261290,
                enabled: true,
                ticks: 6000,
                robotCount: robots,
                injectDeviceFailure: true,
                corridorRows: rows,
                registerPreEntryDirectionClaim: claim,
                maximumRobotCount: robots);
            Write(
                $"efficiency-fault-{robots}",
                result,
                "EXP0169");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.InjectedFaults > 0);
            Assert.True(result.ExecutionFailures > 0);
            Assert.True(result.Confirmed > 0);
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyTailShrink_OneDeviceRejectionRecovers()
    {
        RunResult result = Run(
            20261290,
            enabled: true,
            ticks: 6000,
            robotCount: 20,
            injectDeviceFailure: true,
            corridorRows: new[] { 3, 4, 5 },
            maximumRobotCount: 20,
            enableBlockedRequesterTailShrink: true);
        Write("efficiency-tail-shrink-fault", result, "EXP0175");

        Assert.Equal(0, result.Conflicts);
        Assert.True(result.InjectedFaults > 0);
        Assert.True(result.ExecutionFailures > 0);
        Assert.True(result.Confirmed > 0);
    }

    [Fact]
    public void SortingCenter20_DynamicBatch_OneDeviceRejectionRecovers()
    {
        RunResult result = Run(
            20261290,
            enabled: true,
            ticks: 1000,
            injectDeviceFailure: true);
        Write("dynamic-batch-fault", result);

        Assert.Equal(0, result.Conflicts);
        Assert.True(result.InjectedFaults > 0);
        Assert.True(result.ExecutionFailures > 0);
        Assert.True(result.Confirmed > 0);
        Assert.True(result.Completed > 0);
    }

    [Theory]
    [InlineData(20)]
    [InlineData(30)]
    public void ProductionGrayConfiguration_EngagesOnlyDeclaredWindow(
        int robotCount)
    {
        RunResult baseline = Run(
            20261290,
            enabled: false,
            ticks: 6000,
            robotCount);
        RunResult gray = Run(
            20261290,
            enabled: true,
            ticks: 6000,
            robotCount,
            useProductionGray: true);
        Write("gray-production", gray);

        Assert.Equal(0, gray.Conflicts);
        Assert.True(gray.Confirmed > 0);
        Assert.Equal(baseline.Completed, gray.Completed);
        Assert.Equal(baseline.Failed, gray.Failed);
        Assert.True(
            gray.WaitingRobotTicks <= baseline.WaitingRobotTicks,
            $"动态批次等待不得回退：baseline={baseline.WaitingRobotTicks}," +
            $"gray={gray.WaitingRobotTicks}。");
        Assert.Equal(baseline.Recoveries, gray.Recoveries);
    }

    [Fact]
    public void ProductionGrayWindow_AllDeclaredScenarios_NoRegression()
    {
        foreach (int robotCount in new[] { 20, 30 })
        {
            foreach (int seed in new[]
                     {
                         20261290,
                         20261291,
                         20261292,
                         20261293,
                         20261294,
                         20261295,
                     })
            {
                RunResult baseline = Run(
                    seed,
                    enabled: false,
                    ticks: 6000,
                    robotCount);
                RunResult gray = Run(
                    seed,
                    enabled: true,
                    ticks: 6000,
                    robotCount,
                    useProductionGray: true);
                Write("gray-production-window", gray);

                Assert.Equal(0, gray.Conflicts);
                Assert.True(gray.Confirmed > 0);
                Assert.True(
                    gray.Completed >= baseline.Completed,
                    $"{robotCount}/{seed}: completed");
                Assert.True(
                    gray.Failed <= baseline.Failed,
                    $"{robotCount}/{seed}: failed");
                Assert.True(
                    gray.WaitingRobotTicks
                        <= baseline.WaitingRobotTicks,
                    $"{robotCount}/{seed}: wait");
                Assert.True(
                    gray.Recoveries <= baseline.Recoveries,
                    $"{robotCount}/{seed}: recovery");
            }
        }
    }

    [Fact]
    public void ProductionFortyGrayConfiguration_MatchesDesignEvidence()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult gray = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                useFortyProductionGray: true);
            Write("baseline", baseline, "EXP0139");
            Write("forty-production-gray", gray, "EXP0139");
            Assert.Equal(baseline.Completed, gray.Completed);
            Assert.Equal(baseline.Failed, gray.Failed);
            Assert.Equal(
                baseline.WaitingRobotTicks,
                gray.WaitingRobotTicks);
            Assert.Equal(baseline.Recoveries, gray.Recoveries);
            Assert.Equal(0, gray.Conflicts);
            Assert.True(gray.Confirmed > 0);
        }
    }

    [Fact]
    public void ProductionFortyGrayConfiguration_IndependentSteadyState()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            RunResult baseline = Run(
                seed,
                enabled: false,
                ticks: 6000,
                robotCount: 40,
                allow40: true);
            RunResult gray = Run(
                seed,
                enabled: true,
                ticks: 6000,
                robotCount: 40,
                useFortyProductionGray: true);
            Write("baseline", baseline, "EXP0140");
            Write("forty-production-gray", gray, "EXP0140");
            Assert.Equal(baseline.Completed, gray.Completed);
            Assert.Equal(baseline.Failed, gray.Failed);
            Assert.Equal(
                baseline.WaitingRobotTicks,
                gray.WaitingRobotTicks);
            Assert.Equal(baseline.Recoveries, gray.Recoveries);
            Assert.Equal(0, gray.Conflicts);
            Assert.True(gray.Confirmed > 0);
        }
    }

    private void Write(
        string arm,
        RunResult result,
        string experimentCode = "EXP0117") =>
        output.WriteLine(
            $"{experimentCode}|{arm}|{result.Robots}|{result.Seed}|{result.Ticks}|" +
            $"{result.Completed}|{result.Failed}|" +
            $"{result.WaitingRobotTicks}|{result.Recoveries}|" +
            $"{result.Conflicts}|{result.Members}|{result.Approved}|" +
            $"{result.BatchDeferred}|{result.Confirmed}|" +
            $"{result.RecoveryBypass}|{result.ExecutionFailures}|" +
            $"{result.InjectedFaults}|" +
            $"reason={result.Reason.Replace(',', ':')}|" +
            $"finalMembers={result.FinalMembers}|" +
            $"failedTasks={result.FailedTasks}|" +
            $"shrinkSuppressed={result.ShrinkSuppressed}|" +
            $"shrinkGranted={result.ShrinkGranted}|" +
            $"releasedTailCells={result.ReleasedTailCells}");

    private static RunResult Run(
        int seed,
        bool enabled,
        int ticks,
        int robotCount = 20,
        bool injectDeviceFailure = false,
        bool useProductionGray = false,
        bool useFortyProductionGray = false,
        bool useLeafWaiterShrinkProductionGray = false,
        bool allow40 = false,
        bool preserveDirectionWhileMultipleMembers = false,
        bool deferDirectionFlipUntilEntryDrain = false,
        bool revokeBlockedPreEntryOnDirectionChange = false,
        bool limitPreEntryReservationToOutsidePrefix = false,
        bool registerPreEntryDirectionClaim = false,
        bool prioritizeEntryDirectionClaims = false,
        int[]? corridorRows = null,
        int? maximumRobotCount = null,
        bool enableBlockedRequesterTailShrink = false,
        bool preserveApprovedSegmentDuringTailShrink = false,
        bool routeAwareBlockedRequesterTailTrim = false,
        bool leafWaiterOnlyBlockedRequesterTailShrink = false,
        bool useCompositeFiftyPilot = false,
        bool blockerNotWaitingOnlyBlockedRequesterTailShrink = false,
        bool allowReciprocalBlockerTailShrink = false)
    {
        GridPosition[] corridor = (corridorRows ??
                new[] { 14, 15, 16 })
            .Select(row => new GridPosition(row, 3))
            .ToArray();
        GridMap map = ShowcaseVenue.Default.Map;
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            exits[cell] = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
        }
        DynamicTrafficBatchProgressionOptions? options = enabled
            ? useLeafWaiterShrinkProductionGray
                ? robotCount switch
                {
                    30 => DynamicTrafficBatchGrayRollout
                        .ResolveThirtyEfficiencyLeafWaiterShrink(
                            requested: true,
                            ShowcaseVenue.Default,
                            robotCount)
                        ?? throw new InvalidOperationException(
                            "30车叶等待者灰度配置未解析。"),
                    40 => DynamicTrafficBatchGrayRollout
                        .ResolveFortyEfficiencyLeafWaiterShrink(
                            requested: true,
                            ShowcaseVenue.Default,
                            robotCount)
                        ?? throw new InvalidOperationException(
                            "40车叶等待者灰度配置未解析。"),
                    50 => DynamicTrafficBatchGrayRollout
                        .ResolveFiftyEfficiencyLeafWaiterShrink(
                            requested: true,
                            ShowcaseVenue.Default,
                            robotCount)
                        ?? throw new InvalidOperationException(
                            "50车叶等待者灰度配置未解析。"),
                    60 => DynamicTrafficBatchGrayRollout
                        .ResolveSixtyEfficiencyReciprocalBlockerShrink(
                            requested: true,
                            ShowcaseVenue.Default,
                            robotCount)
                        ?? throw new InvalidOperationException(
                            "60车互等阻塞方灰度配置未解析。"),
                    _ => throw new InvalidOperationException(
                        "叶等待者灰度仅允许分拣中心30/40/50/60车。"),
                }
            : useFortyProductionGray
                ? DynamicTrafficBatchGrayRollout.ResolveFortyRobot(
                        requested: true,
                        ShowcaseVenue.Default,
                        robotCount)
                    ?? throw new InvalidOperationException(
                        "40车生产灰度配置未解析。")
            : useProductionGray
                ? DynamicTrafficBatchGrayRollout.Resolve(
                        requested: true,
                        ShowcaseVenue.Default)
                    ?? throw new InvalidOperationException(
                        "生产灰度配置未解析。")
                : new DynamicTrafficBatchProgressionOptions(
                Enabled: true,
                BatchId: "pilot-r14-16",
                OrderedProgressionCells: corridor,
                EntryCells: corridor.ToHashSet(),
                Exits: exits,
                MinimumRobotCount: 20,
                MaximumRobotCount: maximumRobotCount ??
                    (allow40 ? 40 : 30),
                ApplicableVenueIds: new HashSet<string>(
                    StringComparer.Ordinal)
                {
                    ShowcaseVenue.Default.Id,
                },
                PreserveDirectionWhileMultipleMembers:
                    preserveDirectionWhileMultipleMembers,
                DeferDirectionFlipUntilEntryDrain:
                    deferDirectionFlipUntilEntryDrain,
                RevokeBlockedPreEntryOnDirectionChange:
                    revokeBlockedPreEntryOnDirectionChange,
                LimitPreEntryReservationToOutsidePrefix:
                    limitPreEntryReservationToOutsidePrefix,
                RegisterPreEntryDirectionClaim:
                    registerPreEntryDirectionClaim,
                PrioritizeEntryDirectionClaims:
                    prioritizeEntryDirectionClaims,
                PreserveApprovedSegmentDuringBlockedRequesterTailShrink:
                    preserveApprovedSegmentDuringTailShrink,
                RouteAwareBlockedRequesterTailTrim:
                    routeAwareBlockedRequesterTailTrim,
                BlockedRequesterTailShrinkOnlyForLeafWaiter:
                    leafWaiterOnlyBlockedRequesterTailShrink,
                BlockedRequesterTailShrinkOnlyWhenBlockerNotWaiting:
                    blockerNotWaitingOnlyBlockedRequesterTailShrink,
                BlockedRequesterTailShrinkAllowReciprocalBlocker:
                    allowReciprocalBlockerTailShrink)
            : null;
        IReadOnlyList<DynamicTrafficBatchProgressionOptions>?
            compositeOptions =
                useCompositeFiftyPilot
                && enabled
                ? DynamicTrafficBatchGrayRollout
                    .ResolveFiftyTwoDomainPilot(
                        requested: true,
                        ShowcaseVenue.Default,
                        robotCount)
                    ?? throw new InvalidOperationException(
                        "50车双域试点配置未解析。")
                : null;
        if (allowReciprocalBlockerTailShrink
            && options is not null)
        {
            options = options with
            {
                BlockedRequesterTailShrinkAllowReciprocalBlocker =
                    true,
            };
        }
        var injection = new OneShotFaultState();
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                devicePortFactory: injectDeviceFailure
                    ? robot => new OneShotCorridorFaultPort(
                        robot,
                        injection,
                        map,
                        corridor.Min(cell => cell.Row),
                        corridor.Max(cell => cell.Row))
                    : null,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                fleetTuning:
                    FleetTuningOptions.IntersectionAwareFallback with
                    {
                        PrioritizeEntryDirectionClaims =
                            prioritizeEntryDirectionClaims,
                    },
                trafficScheduler: new CompositeTrafficScheduler(
                    new (int StartRow, int Count)[]
                    {
                        (3, 3),
                        (14, 3),
                        (19, 4),
                        (25, 2),
                    }
                        .Select(item =>
                            (ITrafficScheduler)
                            new CorridorAdmissionTrafficScheduler(
                                Enumerable.Range(item.StartRow, item.Count)
                                    .Select(row =>
                                        new GridPosition(row, 3))
                                    .ToArray(),
                                maxVehiclesInside: 4))
                        .ToArray()),
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    EnableBlockedRequesterTailShrink:
                        enableBlockedRequesterTailShrink,
                    DynamicTrafficBatchProgression:
                        compositeOptions is null ? options : null,
                    CompositeDynamicTrafficBatchProgression:
                        compositeOptions));
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < ticks; tick++)
        {
            scenario.Step();
            conflicts += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
        }

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        IReadOnlyList<SortingTask> tasks =
            scenario.Dispatcher.Tasks;
        IEnumerable<DynamicTrafficBatchMemberSnapshot> members =
            scenario.DynamicTrafficBatchPolicy is { } single
                ? single.Contract.CaptureMembers()
                : scenario.CompositeDynamicTrafficBatchPolicy?
                    .DomainPolicies
                    .SelectMany(policy =>
                        policy.Contract.CaptureMembers())
                ?? [];
        string finalMembers = string.Join(
            ";",
            members.Select(member =>
                $"{member.RobotId}@{member.CurrentCell}:" +
                $"{member.State}->{member.PendingTargetCell}"));
        string failedTasks = string.Join(
            ";",
            tasks.Where(task => task.State == TaskState.Failed)
                .Select(task =>
                    $"{task.TaskId}@{task.FinishedSeconds}:" +
                    $"{task.LastFailureCode}"));
        var result = new RunResult(
            robotCount,
            seed,
            ticks,
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.DynamicTrafficBatchMemberCount,
            metrics.DynamicTrafficBatchApprovedSegmentCount,
            metrics.DynamicTrafficBatchDeferralCount,
            metrics.DynamicTrafficBatchConfirmedProgressCount,
            metrics.DynamicTrafficBatchRecoveryBypassCount,
            conflicts,
            metrics.DynamicTrafficBatchLastDeferralReason
                ?? string.Empty,
            finalMembers,
            failedTasks,
            metrics.ExecutionFailureCount,
            injection.Count,
            metrics.BlockedRequesterTailShrinkSuppressedCount,
            metrics.BlockedRequesterTailShrunkCount,
            metrics.BlockedRequesterReleasedTailCellCount);
        Assert.Equal(0, conflicts);
        return result;
    }

    private sealed record RunResult(
        int Robots,
        int Seed,
        int Ticks,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        int Members,
        int Approved,
        long BatchDeferred,
        long Confirmed,
        int RecoveryBypass,
        int Conflicts,
        string Reason,
        string FinalMembers,
        string FailedTasks,
        long ExecutionFailures,
        int InjectedFaults,
        long ShrinkSuppressed,
        long ShrinkGranted,
        long ReleasedTailCells);

    private sealed class OneShotFaultState
    {
        public int Count { get; private set; }

        public bool TryConsume()
        {
            if (Count > 0)
            {
                return false;
            }
            Count++;
            return true;
        }
    }

    private sealed class OneShotCorridorFaultPort(
        AgvRobot robot,
        OneShotFaultState state,
        GridMap map,
        int minimumRow,
        int maximumRow)
        : IRobotDevicePort, IDisposable
    {
        private readonly SimulationDeviceAdapter _inner = new(robot);
        public string RobotId => robot.RobotId;

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            if (map.TryGetCell(
                    new WorldPosition(
                        robot.Pose.XMeters,
                        robot.Pose.YMeters),
                    out GridPosition cell)
                && cell.Row >= minimumRow
                && cell.Row <= maximumRow
                && cell.Column == 3
                && state.TryConsume())
            {
                return new DeviceCommandResult(
                    DeviceCommandAcceptance.Rejected,
                    "EXP-0117场景级单次设备拒绝注入");
            }
            return _inner.TrySubmit(command);
        }

        public DeviceRobotState CaptureState() => _inner.CaptureState();

        public void Dispose() => _inner.Dispose();
    }
}
