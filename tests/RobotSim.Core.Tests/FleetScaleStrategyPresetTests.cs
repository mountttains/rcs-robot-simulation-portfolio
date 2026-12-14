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

    [Theory]
    [InlineData(20, 30, false)]
    [InlineData(30, 30, true)]
    [InlineData(31, 30, false)]
    [InlineData(40, 30, false)]
    [InlineData(40, 40, true)]
    public void TimeWindowLeaseRecommendation_UsesConfiguredFleetLimit(
        int robotCount,
        int maxRecommendedRobotCount,
        bool expected)
    {
        bool recommended =
            FleetScaleStrategyPresets.RecommendsTimeWindowLease(
                ShowcaseVenue.Default,
                robotCount,
                maxRecommendedRobotCount);

        Assert.Equal(expected, recommended);
    }

    [Fact]
    public void TimeWindowLeaseRecommendation_UsesVenueVerifiedLimit()
    {
        ShowcaseVenue warehouseA = ShowcaseVenue.Selectable.Single(
            venue => venue.Id == "warehouse-a");

        Assert.Equal(
            30,
            ShowcaseVenue.Default
                .RecommendedTimeWindowLeaseMaxRobotCount);
        Assert.Equal(
            30,
            ShowcaseVenue.Default
                .RecommendedTimeWindowLeaseMinRobotCount);
        Assert.Equal(
            20,
            warehouseA.RecommendedTimeWindowLeaseMaxRobotCount);
        Assert.Equal(
            20,
            warehouseA.RecommendedTimeWindowLeaseMinRobotCount);
        Assert.False(
            FleetScaleStrategyPresets.RecommendsTimeWindowLease(
                warehouseA,
                robotCount: 30,
                warehouseA.RecommendedTimeWindowLeaseMaxRobotCount));
        Assert.True(
            FleetScaleStrategyPresets.RecommendsTimeWindowLease(
                warehouseA,
                robotCount: 20,
                warehouseA.RecommendedTimeWindowLeaseMaxRobotCount));
    }
}
