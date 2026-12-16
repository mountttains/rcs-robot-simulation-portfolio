using RobotSim.Core.Algorithms;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionCompositionTests
{
    [Fact]
    public void DefaultSortingScenario_DoesNotEnableExemption()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);

        Assert.Equal(
            nameof(FixedLaneTrafficScheduler),
            scenario.Fleet.TrafficSchedulerPolicyId);
    }

    [Fact]
    public void ExplicitCandidate_IsAssembledAndVisibleInPolicyIdentity()
    {
        var options = new FixedLaneExemptionOptions(
            Enabled: true,
            MaxConsecutiveReverseCells: 2,
            ActivationFailureCooldownTicks: 35);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    FixedLaneExemption: options));

        Assert.Contains(
            "exemption=max2;cooldown35",
            scenario.Fleet.TrafficSchedulerPolicyId,
            StringComparison.Ordinal);
        FixedLaneExemptionRuntimeSnapshot? exemption =
            scenario.CaptureRuntimeSnapshot(version: 1)
                .FixedLaneExemptions;
        Assert.NotNull(exemption);
        Assert.True(exemption.Enabled);
        Assert.Equal(2, exemption.MaxReverseCells);
        Assert.Equal(
            35,
            exemption.ActivationFailureCooldownTicks);
        Assert.Equal(0, exemption.GrantedCount);
    }

    [Fact]
    public void ExplicitCandidate_RequiresFixedLaneComposition()
    {
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(() =>
                ScenarioCompositionRoot.CreateSortingScenario(
                    ShowcaseVenue.Default,
                    SortingScenario.DefaultRobotCount,
                    SortingScenario.DefaultAccelerationMps2,
                    SortingScenario.DefaultAngularSpeedDegPerSec,
                    AlgorithmProfile.SortingApplicationDefault,
                    scenarioTuning: new ScenarioTuningOptions(
                        EnableFixedLaneTraffic: false,
                        FixedLaneExemption:
                            FixedLaneExemptionOptions.Candidate)));

        Assert.Contains(
            "固定车道有限反向豁免",
            exception.Message,
            StringComparison.Ordinal);
    }
}
