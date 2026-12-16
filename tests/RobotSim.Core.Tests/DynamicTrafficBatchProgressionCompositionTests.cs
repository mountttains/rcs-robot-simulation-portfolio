using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class DynamicTrafficBatchProgressionCompositionTests
{
    [Fact]
    public void DefaultScenario_DoesNotAssembleDynamicBatchPolicy()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 2,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false));

        Assert.Null(scenario.DynamicTrafficBatchPolicy);
        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        Assert.False(metrics.DynamicTrafficBatchEnabled);
        Assert.Null(metrics.DynamicTrafficBatchLastDeferralReason);
        Assert.Equal(0, metrics.DynamicTrafficBatchMemberCount);
        Assert.Equal(
            0,
            metrics.DynamicTrafficBatchConfirmedProgressCount);
    }

    [Fact]
    public void ExplicitOptions_AssemblePolicyAndExposeMechanismCounters()
    {
        DynamicTrafficBatchProgressionOptions options =
            CreateOptions(enabled: true);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 2,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    DynamicTrafficBatchProgression: options));

        Assert.NotNull(scenario.DynamicTrafficBatchPolicy);
        Assert.Contains(
            nameof(DynamicTrafficBatchProgressionTrafficPolicy),
            scenario.Fleet.TrafficPolicyId);
        scenario.Step();
        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy!.Contract.MemberCount,
            metrics.DynamicTrafficBatchMemberCount);
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy.Contract.EntryClaimCount,
            metrics.DynamicTrafficBatchEntryClaimCount);
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy.ApprovedSegmentCount,
            metrics.DynamicTrafficBatchApprovedSegmentCount);
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy.BatchDeferralCount,
            metrics.DynamicTrafficBatchDeferralCount);
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy.ConfirmedProgressCount,
            metrics.DynamicTrafficBatchConfirmedProgressCount);
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy.RecoveryBypassCount,
            metrics.DynamicTrafficBatchRecoveryBypassCount);
        Assert.True(metrics.DynamicTrafficBatchEnabled);
        Assert.Equal(
            scenario.DynamicTrafficBatchPolicy.LastBatchDeferralReason,
            metrics.DynamicTrafficBatchLastDeferralReason);
        Assert.True(scenario.DisableDynamicTrafficBatch());
        FleetRuntimeMetrics rolledBack =
            scenario.Fleet.GetRuntimeMetrics();
        Assert.False(rolledBack.DynamicTrafficBatchEnabled);
        Assert.True(rolledBack.DynamicTrafficBatchRollbackApplied);
        Assert.Equal(
            "dynamic-batch-disabled-for-rollback",
            rolledBack.DynamicTrafficBatchLastLifecycleReason);
    }

    [Fact]
    public void ExplicitOptions_RejectCombinationWithLeaseOrFixedLane()
    {
        DynamicTrafficBatchProgressionOptions options =
            CreateOptions(enabled: true);

        Assert.Throws<InvalidOperationException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 2,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true,
                    EnableFixedLaneTraffic: false,
                    DynamicTrafficBatchProgression: options)));
        Assert.Throws<InvalidOperationException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 2,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: false,
                    EnableFixedLaneTraffic: true,
                    DynamicTrafficBatchProgression: options)));
    }

    [Fact]
    public void DeclaredScaleRange_AssemblesInsideAndFallsBackOutside()
    {
        DynamicTrafficBatchProgressionOptions options =
            CreateOptions(
                enabled: true,
                minimumRobotCount: 2,
                maximumRobotCount: 2);
        using SortingScenario inside =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 2,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    DynamicTrafficBatchProgression: options));
        using SortingScenario outside =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 3,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    DynamicTrafficBatchProgression: options));

        Assert.NotNull(inside.DynamicTrafficBatchPolicy);
        Assert.Null(outside.DynamicTrafficBatchPolicy);
        Assert.True(
            inside.Fleet.GetRuntimeMetrics()
                .DynamicTrafficBatchEnabled);
        Assert.False(
            outside.Fleet.GetRuntimeMetrics()
                .DynamicTrafficBatchEnabled);
        Assert.False(outside.DisableDynamicTrafficBatch());
        outside.Step();
        Assert.Equal(
            0,
            outside.Fleet.GetRuntimeMetrics()
                .DynamicTrafficBatchConfirmedProgressCount);
    }

    [Fact]
    public void GrayRollout_IsExplicitAndLimitedToSortingCenter20To30()
    {
        Assert.True(
            DynamicTrafficBatchGrayRollout.IsEnabledByArguments([]));
        Assert.True(
            DynamicTrafficBatchGrayRollout.IsEnabledByArguments(
                [DynamicTrafficBatchGrayRollout.CommandLineSwitch]));
        Assert.False(
            DynamicTrafficBatchGrayRollout.IsEnabledByArguments(
                [DynamicTrafficBatchGrayRollout.DisableCommandLineSwitch]));
        Assert.Null(DynamicTrafficBatchGrayRollout.Resolve(
            requested: false,
            ShowcaseVenue.Default));
        DynamicTrafficBatchProgressionOptions options =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout.Resolve(
                    requested: true,
                    ShowcaseVenue.Default));

        Assert.True(options.Enabled);
        Assert.True(options.AppliesTo(ShowcaseVenue.Default.Id, 20));
        Assert.True(options.AppliesTo(ShowcaseVenue.Default.Id, 30));
        Assert.False(options.AppliesTo(ShowcaseVenue.Default.Id, 19));
        Assert.False(options.AppliesTo(ShowcaseVenue.Default.Id, 40));
        Assert.Null(DynamicTrafficBatchGrayRollout.Resolve(
            requested: true,
            ShowcaseVenue.All.First(venue =>
                venue.Id == "gateway")));
    }

    [Fact]
    public void FortyRobotGrayRollout_DefaultsOnAndUsesExactScale()
    {
        Assert.True(
            DynamicTrafficBatchGrayRollout
                .IsFortyRobotEnabledByArguments([]));
        Assert.True(
            DynamicTrafficBatchGrayRollout
                .IsFortyRobotEnabledByArguments([]));
        Assert.False(
            DynamicTrafficBatchGrayRollout
                .IsFortyRobotEnabledByArguments(
                    [
                        DynamicTrafficBatchGrayRollout
                            .FortyRobotCommandLineSwitch,
                        DynamicTrafficBatchGrayRollout
                            .DisableFortyRobotCommandLineSwitch,
                    ]));
        DynamicTrafficBatchProgressionOptions options =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout.ResolveFortyRobot(
                    requested: true,
                    ShowcaseVenue.Default,
                    robotCount: 40));

        Assert.True(options.Enabled);
        Assert.True(options.RegisterPreEntryDirectionClaim);
        Assert.True(options.AppliesTo(ShowcaseVenue.Default.Id, 40));
        Assert.False(options.AppliesTo(ShowcaseVenue.Default.Id, 39));
        Assert.False(options.AppliesTo(ShowcaseVenue.Default.Id, 41));
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveFortyRobot(
            requested: false,
            ShowcaseVenue.Default,
            robotCount: 40));
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveFortyRobot(
            requested: true,
            ShowcaseVenue.Default,
            robotCount: 39));
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveFortyRobot(
            requested: true,
            ShowcaseVenue.Default,
            robotCount: 41));
    }

    [Fact]
    public void TwentyRobotEfficiencyRollout_UsesR3To5OnlyAtScale20()
    {
        DynamicTrafficBatchProgressionOptions options =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout.ResolveTwentyRobot(
                    requested: true,
                    ShowcaseVenue.Default,
                    robotCount: 20));

        Assert.Equal("gray-sorting-center-20-r3-5", options.BatchId);
        Assert.Equal(
            new[] { 3, 4, 5 },
            options.OrderedProgressionCells!
                .Select(cell => cell.Row)
                .ToArray());
        Assert.Equal(3, options.OrderedProgressionCells![0].Column);
        Assert.Equal(20, options.MinimumRobotCount);
        Assert.Equal(20, options.MaximumRobotCount);
        Assert.False(options.RegisterPreEntryDirectionClaim);
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveTwentyRobot(
            requested: true,
            ShowcaseVenue.Default,
            robotCount: 30));
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveTwentyRobot(
            requested: true,
            ShowcaseVenue.Default,
            robotCount: 19));
        Assert.True(
            DynamicTrafficBatchGrayRollout
                .UsesBlockedRequesterTailShrink(
                    ShowcaseVenue.Default,
                    20));
        Assert.False(
            DynamicTrafficBatchGrayRollout
                .UsesBlockedRequesterTailShrink(
                    ShowcaseVenue.Default,
                    30));
    }

    [Fact]
    public void FortyRobotEfficiencyRollout_UsesR19To22WithClaim()
    {
        DynamicTrafficBatchProgressionOptions options =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout.ResolveFortyEfficiency(
                    requested: true,
                    ShowcaseVenue.Default,
                    robotCount: 40));

        Assert.Equal(
            "gray-sorting-center-40-r19-22-claim",
            options.BatchId);
        Assert.Equal(
            new[] { 19, 20, 21, 22 },
            options.OrderedProgressionCells!
                .Select(cell => cell.Row)
                .ToArray());
        Assert.True(options.RegisterPreEntryDirectionClaim);
        Assert.True(options.AppliesTo(ShowcaseVenue.Default.Id, 40));
        Assert.False(options.AppliesTo(ShowcaseVenue.Default.Id, 30));
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveFortyEfficiency(
            requested: true,
            ShowcaseVenue.Default,
            robotCount: 41));
    }

    [Fact]
    public void ThirtyRobotEfficiencyRollout_UsesR19To22WithoutClaim()
    {
        DynamicTrafficBatchProgressionOptions options =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout.ResolveThirtyEfficiency(
                    requested: true,
                    ShowcaseVenue.Default,
                    robotCount: 30));

        Assert.Equal(
            "gray-sorting-center-30-r19-22",
            options.BatchId);
        Assert.Equal(
            new[] { 19, 20, 21, 22 },
            options.OrderedProgressionCells!
                .Select(cell => cell.Row)
                .ToArray());
        Assert.False(options.RegisterPreEntryDirectionClaim);
        Assert.True(options.AppliesTo(ShowcaseVenue.Default.Id, 30));
        Assert.False(options.AppliesTo(ShowcaseVenue.Default.Id, 40));
        Assert.Null(DynamicTrafficBatchGrayRollout.ResolveThirtyEfficiency(
            requested: true,
            ShowcaseVenue.Default,
            robotCount: 29));
    }

    [Fact]
    public void LeafWaiterShrinkGray_IsExplicitAndScopedToThirtyAndForty()
    {
        DynamicTrafficBatchProgressionOptions thirty =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout
                    .ResolveThirtyEfficiencyLeafWaiterShrink(
                        requested: true,
                        ShowcaseVenue.Default,
                        robotCount: 30));
        DynamicTrafficBatchProgressionOptions forty =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout
                    .ResolveFortyEfficiencyLeafWaiterShrink(
                        requested: true,
                        ShowcaseVenue.Default,
                        robotCount: 40));
        DynamicTrafficBatchProgressionOptions fifty =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout
                    .ResolveFiftyEfficiencyLeafWaiterShrink(
                        requested: true,
                        ShowcaseVenue.Default,
                        robotCount: 50));
        DynamicTrafficBatchProgressionOptions sixty =
            Assert.IsType<DynamicTrafficBatchProgressionOptions>(
                DynamicTrafficBatchGrayRollout
                    .ResolveSixtyEfficiencyReciprocalBlockerShrink(
                        requested: true,
                        ShowcaseVenue.Default,
                        robotCount: 60));

        Assert.True(
            thirty.BlockedRequesterTailShrinkOnlyForLeafWaiter);
        Assert.True(
            forty.BlockedRequesterTailShrinkOnlyForLeafWaiter);
        Assert.True(forty.RegisterPreEntryDirectionClaim);
        Assert.True(
            fifty.BlockedRequesterTailShrinkOnlyForLeafWaiter);
        Assert.True(fifty.RegisterPreEntryDirectionClaim);
        Assert.True(
            sixty.BlockedRequesterTailShrinkOnlyForLeafWaiter);
        Assert.True(
            sixty.BlockedRequesterTailShrinkAllowReciprocalBlocker);
        Assert.True(sixty.RegisterPreEntryDirectionClaim);
        Assert.True(fifty.AppliesTo(ShowcaseVenue.Default.Id, 50));
        Assert.False(fifty.AppliesTo(ShowcaseVenue.Default.Id, 40));
        Assert.Null(DynamicTrafficBatchGrayRollout
            .ResolveThirtyEfficiencyLeafWaiterShrink(
                requested: false,
                ShowcaseVenue.Default,
                robotCount: 30));
        Assert.Null(DynamicTrafficBatchGrayRollout
            .ResolveFortyEfficiencyLeafWaiterShrink(
                requested: true,
                ShowcaseVenue.Default,
                robotCount: 30));
        Assert.Null(DynamicTrafficBatchGrayRollout
            .ResolveFiftyEfficiencyLeafWaiterShrink(
                requested: true,
                ShowcaseVenue.Default,
                robotCount: 40));
        Assert.Null(DynamicTrafficBatchGrayRollout
            .ResolveSixtyEfficiencyReciprocalBlockerShrink(
                requested: true,
                ShowcaseVenue.Default,
                robotCount: 50));
        Assert.True(
            DynamicTrafficBatchGrayRollout
                .IsLeafWaiterShrinkEnabledByArguments(
                    Array.Empty<string>()));
        Assert.True(
            DynamicTrafficBatchGrayRollout
                .IsLeafWaiterShrinkEnabledByArguments(
                    new[]
                    {
                        DynamicTrafficBatchGrayRollout
                            .LeafWaiterShrinkGrayCommandLineSwitch,
                    }));
        Assert.False(
            DynamicTrafficBatchGrayRollout
                .IsLeafWaiterShrinkEnabledByArguments(
                    new[]
                    {
                        DynamicTrafficBatchGrayRollout
                            .LeafWaiterShrinkGrayCommandLineSwitch,
                        DynamicTrafficBatchGrayRollout
                            .DisableLeafWaiterShrinkGrayCommandLineSwitch,
                    }));
    }

    [Fact]
    public void GrayGuard_AutomaticallyRollsBackOnSupervisorViolation()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 2,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    DynamicTrafficBatchProgression:
                        CreateOptions(enabled: true)));
        FleetSnapshot original = scenario.Fleet.GetSnapshot();
        FleetSnapshot invalid = original with
        {
            Robots = new[]
            {
                original.Robots[0],
                original.Robots[0],
            },
        };

        Assert.True(scenario.GuardDynamicTrafficBatch(invalid));

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        Assert.False(metrics.DynamicTrafficBatchEnabled);
        Assert.True(metrics.DynamicTrafficBatchRollbackApplied);
        Assert.StartsWith(
            "gray-auto-rollback:",
            metrics.DynamicTrafficBatchLastLifecycleReason);
    }

    [Fact]
    public void CompositeGrayGuard_RollsBackAllDomainsAndReportsReason()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    CompositeDynamicTrafficBatchProgression:
                        new[]
                        {
                            CreateOptions(
                                enabled: true,
                                minimumRobotCount: 20,
                                maximumRobotCount: 20,
                                batchId: "composite-a",
                                corridor: new[]
                                {
                                    new GridPosition(3, 3),
                                    new GridPosition(4, 3),
                                }),
                            CreateOptions(
                                enabled: true,
                                minimumRobotCount: 20,
                                maximumRobotCount: 20,
                                batchId: "composite-b",
                                corridor: new[]
                                {
                                    new GridPosition(19, 3),
                                    new GridPosition(20, 3),
                                }),
                        }));
        CompositeDynamicTrafficBatchProgressionTrafficPolicy
            composite = Assert.IsType<
                CompositeDynamicTrafficBatchProgressionTrafficPolicy>(
                    scenario.CompositeDynamicTrafficBatchPolicy);
        Assert.Null(scenario.DynamicTrafficBatchPolicy);
        long revision = composite.Revision;
        int holdingCount = composite.HoldingCount;
        FleetSnapshot original = scenario.Fleet.GetSnapshot();
        FleetSnapshot invalid = original with
        {
            Robots = new[]
            {
                original.Robots[0],
                original.Robots[0],
            },
        };

        Assert.True(scenario.GuardDynamicTrafficBatch(invalid));

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        Assert.False(metrics.DynamicTrafficBatchEnabled);
        Assert.True(metrics.DynamicTrafficBatchRollbackApplied);
        Assert.StartsWith(
            "gray-auto-rollback:",
            metrics.DynamicTrafficBatchLastLifecycleReason);
        Assert.False(composite.IsEnabled);
        Assert.True(composite.RollbackApplied);
        Assert.All(
            composite.DomainPolicies,
            policy => Assert.True(policy.RollbackApplied));
        Assert.Equal(revision, composite.Revision);
        Assert.Equal(holdingCount, composite.HoldingCount);
        Assert.False(scenario.DisableDynamicTrafficBatch());
    }

    private static DynamicTrafficBatchProgressionOptions CreateOptions(
        bool enabled,
        int minimumRobotCount = 0,
        int maximumRobotCount = int.MaxValue,
        string batchId = "composition-test",
        GridPosition[]? corridor = null)
    {
        GridMap map = ShowcaseVenue.Default.Map;
        corridor ??= new[]
        {
            new GridPosition(3, 3),
            new GridPosition(4, 3),
        };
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
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: enabled,
            BatchId: batchId,
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: minimumRobotCount,
            MaximumRobotCount: maximumRobotCount);
    }
}
