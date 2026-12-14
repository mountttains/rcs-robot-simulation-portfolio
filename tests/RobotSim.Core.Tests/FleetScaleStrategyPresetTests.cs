using RobotSim.Core.Algorithms;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public sealed class FleetScaleStrategyPresetTests
{
    [Fact]
    public void SortingCenter_DenseFleet_UsesTrafficSoftPreset()
    {
        FleetTuningOptions baseline =
            FleetTuningOptions.IntersectionAwareFallback;

        FleetScaleStrategyResolution resolution =
            FleetScaleStrategyPresets.Resolve(
                ShowcaseVenue.Default,
                robotCount: 30,
                baseline,
                enabled: true,
                denseFleetThreshold: 30);

        Assert.Equal(
            FleetScaleStrategyPresets.SortingDensePresetId,
            resolution.PresetId);
        Assert.False(resolution.Tuning.TrafficAwarePlanning);
        Assert.Equal(
            baseline.UseHardTrafficBlockers,
            resolution.Tuning.UseHardTrafficBlockers);
        Assert.Equal(
            baseline.AvoidDeadlockReentry,
            resolution.Tuning.AvoidDeadlockReentry);
    }

    [Fact]
    public void BelowDenseThreshold_KeepsBalancedPreset()
    {
        FleetScaleStrategyResolution resolution =
            FleetScaleStrategyPresets.Resolve(
                ShowcaseVenue.Default,
                robotCount: 20,
                FleetTuningOptions.IntersectionAwareFallback,
                enabled: true,
                denseFleetThreshold: 30);

        Assert.Equal(
            FleetScaleStrategyPresets.BalancedPresetId,
            resolution.PresetId);
        Assert.True(resolution.Tuning.TrafficAwarePlanning);
    }

    [Fact]
    public void ExplicitScenarioSwitch_OverridesDenseFleetPreset()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                scenarioTuning: new ScenarioTuningOptions(
                    TrafficAwarePlanning: true));

        Assert.True(scenario.Fleet.Tuning.TrafficAwarePlanning);
        Assert.Equal(
            FleetScaleStrategyPresets.ExplicitOverridePresetId,
            scenario.FleetScaleStrategyPresetId);
    }

    [Fact]
    public void ApplicationDefault_KeepsBalancedStrategyForDenseFleet()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea);

        Assert.True(scenario.Fleet.Tuning.TrafficAwarePlanning);
        Assert.Equal(
            FleetScaleStrategyPresets.BalancedPresetId,
            scenario.FleetScaleStrategyPresetId);
    }
}
