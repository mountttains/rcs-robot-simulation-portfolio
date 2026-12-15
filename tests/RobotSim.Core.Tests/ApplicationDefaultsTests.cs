using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class ApplicationDefaultsTests
{
    [Fact]
    public void SortingApplicationDefaults_UseTwentyRobotsMaxRotationAndAutoIssue()
    {
        AlgorithmProfile profile =
            AlgorithmProfile.SortingApplicationDefault;
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                profile);
        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(version: 1);

        Assert.Equal(20, SortingScenario.DefaultRobotCount);
        Assert.Equal(180.0, SortingScenario.DefaultAngularSpeedDegPerSec);
        Assert.True(snapshot.AutoIssueEnabled);
        Assert.Equal(
            nameof(NoReturnTaskReturnPolicy),
            snapshot.ExecutionProfile.TaskPolicies.ReturnPolicy);
        Assert.Equal(
            nameof(ReassignBeforePickupExecutionFailurePolicy),
            snapshot.ExecutionProfile.TaskPolicies.ExecutionFailurePolicy);
        Assert.Equal(
            nameof(
                LeastAssignedTrafficAwareIdleRobotAssignmentPolicy),
            snapshot.ExecutionProfile.TaskPolicies.AssignmentPolicy);
        Assert.Equal(
            nameof(FixedLaneTrafficScheduler),
            scenario.Fleet.TrafficSchedulerPolicyId);
        MapTrafficLayout expectedFixedLayout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);
        Assert.Equal(
            expectedFixedLayout.LayoutFingerprint,
            scenario.Fleet.TrafficLayoutFingerprint);
        Assert.Null(scenario.TimeWindowLeaseScheduler);
        Assert.True(
            snapshot.ExecutionProfile.FleetTuning.CooperativeEvacuation);
        Assert.False(
            snapshot.ExecutionProfile.FleetTuning
                .ResetRecoveryBudgetAfterFailure);
        Assert.Equal(
            60,
            snapshot.ExecutionProfile.FleetTuning
                .PostRetreatBarrierTicks);
        Assert.True(
            snapshot.ExecutionProfile.FleetTuning
                .AvoidDeadlockReentry);
        Assert.True(
            snapshot.ExecutionProfile.FleetTuning
                .EventDrivenReplanning);
        Assert.Equal(
            1,
            snapshot.ExecutionProfile.FleetTuning
                .MaxEventReplansPerGoal);
        Assert.Equal(
            EventReplanTrigger.Blocked,
            snapshot.ExecutionProfile.FleetTuning.EventReplanTrigger);
        Assert.True(
            ScenarioTuningOptions.Default.EnableBlockedEventReplanning);
        Assert.Equal(
            1,
            snapshot.ExecutionProfile.FleetTuning
                .SegmentReservationCells);
        Assert.Equal(
            FleetTuningOptions.DefaultPlannedRoutePenaltyHorizonCells,
            snapshot.ExecutionProfile.FleetTuning
                .PlannedRoutePenaltyHorizonCells);
        Assert.Equal(
            2,
            snapshot.ExecutionProfile.FleetTuning
                .MaxReservationCells);
        Assert.Equal(20, snapshot.Fleet.Robots.Count);
        Assert.All(
            scenario.Stations.GetByKind(StationKind.Pickup)
                .Concat(scenario.Stations.GetByKind(StationKind.Drop)),
            station => Assert.Equal(1.0, station.DwellSeconds));
        Assert.All(
            scenario.Fleet.CaptureRobotMotionConfigurations(),
            motion => Assert.Equal(
                180.0,
                motion.AngularSpeedDegPerSec));
        Assert.All(
            snapshot.Fleet.Robots,
            robot => Assert.True(
                robot.State == DispatchState.Idle ||
                robot.State == DispatchState.AwaitingReservation,
                $"默认装载后车辆 {robot.RobotId} 不应已开始运动。"));
    }

    [Fact]
    public void SortingApplication_FirstBusinessTickFillsDefaultTaskQueue()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);

        scenario.Step();

        int assigned = scenario.Dispatcher.Tasks.Count(task =>
            !task.IsTerminal &&
            task.AssignedRobotId is not null);
        int open = scenario.Dispatcher.Tasks.Count(task =>
            !task.IsTerminal);

        Assert.Equal(
            Math.Max(
                SortingScenario.MaxOpenTasks,
                SortingScenario.DefaultRobotCount *
                SortingScenario.QueueDepthPerRobot),
            open);
        // 上料侧提供 5×3 个槽位；10 个格口各有服务位 + 队列位，
        // 因此格口预占准入不再把首批并行度压到 10。
        Assert.Equal(15, assigned);
    }

    [Fact]
    public void SortingApplication_AppliesConfigurableCapacityAndTaskDepth()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    PickupServiceCapacity: 2,
                    DropServiceCapacity: 2,
                    TaskQueueDepthPerRobot: 3,
                    TrafficAwarePlanning: true,
                    UseHardTrafficBlockers: false,
                    RetreatIntoPeersPath: false,
                    AvoidDeadlockReentry: false,
                    CooperativeEvacuation: false,
                    ResetRecoveryBudgetAfterFailure: true,
                    EnablePathSmoothing: false,
                    RelayAfterDrop: true,
                    EnableGoalReleaseReplanning: false));

        Assert.All(
            scenario.Stations.GetByKind(StationKind.Pickup),
            station => Assert.Equal(2, station.ServiceCapacity));
        Assert.All(
            scenario.Stations.GetByKind(StationKind.Drop),
            station => Assert.Equal(2, station.ServiceCapacity));

        ExperimentTaskProfile taskProfile =
            scenario.CaptureRuntimeSnapshot(version: 1)
                .ExecutionProfile.Task;
        Assert.Equal(2, taskProfile.MinimumPickupServiceCapacity);
        Assert.Equal(2, taskProfile.MaximumPickupServiceCapacity);
        Assert.Equal(2, taskProfile.MinimumDropServiceCapacity);
        Assert.Equal(2, taskProfile.MaximumDropServiceCapacity);
        Assert.Equal(3, taskProfile.TaskQueueDepthPerRobot);
        Assert.Equal(
            SortingScenario.DefaultRobotCount * 3,
            taskProfile.MaxOpenTasks);
        FleetTuningOptions fleetTuning =
            scenario.Fleet.Tuning;
        Assert.True(fleetTuning.TrafficAwarePlanning);
        Assert.False(fleetTuning.UseHardTrafficBlockers);
        Assert.False(fleetTuning.RetreatIntoPeersPath);
        Assert.False(fleetTuning.AvoidDeadlockReentry);
        Assert.False(fleetTuning.CooperativeEvacuation);
        Assert.True(fleetTuning.ResetRecoveryBudgetAfterFailure);
        Assert.False(scenario.Fleet.EnablePathSmoothing);
        Assert.True(taskProfile.RelayAfterDrop);
        Assert.False(fleetTuning.EventDrivenReplanning);
        Assert.Equal(0, fleetTuning.MaxEventReplansPerGoal);
    }

    [Fact]
    public void SortingApplication_BlockedEventReplanningIsBoundedOncePerGoal()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableBlockedEventReplanning: true));

        FleetTuningOptions tuning = scenario.Fleet.Tuning;
        Assert.Equal(
            RobotDefaults.SimulationStepSeconds,
            scenario.Fleet.StepSeconds);
        Assert.True(tuning.EventDrivenReplanning);
        Assert.Equal(EventReplanTrigger.Blocked, tuning.EventReplanTrigger);
        Assert.Equal(1, tuning.MaxEventReplansPerGoal);
        Assert.Equal(5, tuning.EventReplanCooldownTicks);
        Assert.Equal(
            EventReplanReplacementPolicy.SkipUnchanged,
            tuning.EventReplanReplacementPolicy);
        Assert.Equal(
            EventReplanQualityPolicy.RequireLowerObjectiveCost,
            tuning.EventReplanQualityPolicy);
        Assert.True(tuning.AllowBoundedEventReplanDetour);
        Assert.True(tuning.WaitForShortBlockerBeforeDetour);
    }

    [Fact]
    public void SortingApplication_RejectsTwoEventReplanModesAtOnce()
    {
        Assert.Throws<ArgumentException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableGoalReleaseReplanning: true,
                    EnableBlockedEventReplanning: true)));
    }

    [Fact]
    public void SortingApplication_GoalReleaseRemainsSelectableAlone()
    {
        Assert.False(
            new ScenarioTuningOptions()
                .EnableBlockedEventReplanning);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableGoalReleaseReplanning: true));

        FleetTuningOptions tuning = scenario.Fleet.Tuning;
        Assert.True(tuning.EventDrivenReplanning);
        Assert.Equal(
            EventReplanTrigger.TargetGoalCellCleared,
            tuning.EventReplanTrigger);
        Assert.Equal(1, tuning.MaxEventReplansPerGoal);
        Assert.Equal(
            RobotDefaults.SimulationStepSeconds,
            scenario.Fleet.StepSeconds);
    }

    [Fact]
    public void SortingApplication_RejectsCapacityWithoutEnoughMapQueueCells()
    {
        Assert.Throws<ArgumentException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    DropServiceCapacity: 3)));
    }

    [Fact]
    public void SortingApplication_MaxOpenTasksOverrideAppliesBackpressure()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                maxOpenTasks: 7);

        scenario.Step();

        Assert.Equal(
            7,
            scenario.Dispatcher.Tasks.Count(task => !task.IsTerminal));
        Assert.Equal(
            7,
            scenario.CaptureRuntimeSnapshot(version: 1)
                .ExecutionProfile.Task.MaxOpenTasks);
    }

    [Theory]
    [InlineData("sorting-center", 30, 60)]
    [InlineData("warehouse-b", 40, 80)]
    [InlineData("warehouse-c", 40, 80)]
    public void GlobalTrafficPlanning_UsesDefaultTaskQueueDepth(
        string venueId,
        int robotCount,
        int expectedOpenTasks)
    {
        ShowcaseVenue venue = ShowcaseVenue.Selectable.Single(
            item => item.Id == venueId);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea);

        scenario.Step();

        Assert.Equal(
            expectedOpenTasks,
            scenario.Dispatcher.Tasks.Count(task => !task.IsTerminal));
    }

    [Fact]
    public void ToDropPaths_AvoidPickupServiceAndQueueCells()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);
        var pickupApproachCells =
            SortingDispatcher.CreatePickupApproachPenalties(
                scenario.Map,
                scenario.Stations)
                .Keys
                .ToHashSet();

        SortingRuntimeSnapshot? candidate = null;
        for (int tick = 0; tick < 1200 && candidate is null; tick++)
        {
            scenario.Step();
            SortingRuntimeSnapshot snapshot =
                scenario.CaptureRuntimeSnapshot(version: tick);
            if (snapshot.Tasks.Any(task =>
                    task.State == TaskState.ToDrop) &&
                snapshot.Fleet.Robots.Any(robot =>
                    robot.ReservedPath is { Count: > 1 }))
            {
                candidate = snapshot;
            }
        }

        Assert.NotNull(candidate);
        Assert.All(
            candidate.Tasks.Where(task =>
                task.State == TaskState.ToDrop &&
                task.AssignedRobotId is not null),
            task =>
            {
                AgvSnapshot robot = candidate.Fleet.Robots.Single(
                    item => string.Equals(
                        item.RobotId,
                        task.AssignedRobotId,
                        StringComparison.Ordinal));
                Assert.DoesNotContain(
                    robot.ReservedPath!.Skip(1),
                    pickupApproachCells.Contains);
            });
    }

    [Fact]
    public void SortingApplication_ExposesMaximumReservedPathCells()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);

        for (int tick = 0; tick < 100; tick++)
        {
            scenario.Step();
        }

        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(version: 1);

        Assert.True(
            snapshot.RuntimeMetrics.MaximumReservedPathCells > 1,
            "运行后应至少观察到超过当前格的预约路径。");
        Assert.Equal(
            snapshot.RuntimeMetrics.MaximumReservedPathCells,
            snapshot.Metrics.GetRequiredValue(
                MetricRegistry.MaximumReservedPathCellsId));
    }

    [Fact]
    public void SortingApplication_ThirtyRobotGrowth_DoesNotEscalateR04Detour()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea);
        for (int index = 0; index < 10; index++)
        {
            Assert.True(
                scenario.TryAddRobot(
                    out _,
                    out string? failureReason),
                failureReason);
        }

        GridPosition? previousGoal = null;
        IReadOnlyList<GridPosition> previousRoute = [];
        for (int tick = 0; tick < 700; tick++)
        {
            SortingRuntimeSnapshot snapshot =
                scenario.CaptureRuntimeSnapshot(version: tick);
            AgvSnapshot robot = snapshot.Fleet.Robots.Single(
                item => string.Equals(
                    item.RobotId,
                    "R04",
                    StringComparison.Ordinal));
            IReadOnlyList<GridPosition> route =
                robot.RemainingPath;
            if (previousGoal is { } goal &&
                robot.GoalCell == goal &&
                previousRoute.Count > 0 &&
                route.Count > previousRoute.Count + 1)
            {
                Assert.Fail(
                    $"R04 在 tick {tick} 从 {previousRoute.Count} 格路线扩展到 " +
                    $"{route.Count} 格，出现超出单次预算的事件绕行。" +
                    $"旧路线：{string.Join(" ", previousRoute)}；" +
                    $"新路线：{string.Join(" ", route)}");
            }

            previousGoal = robot.GoalCell;
            previousRoute = route.ToArray();
            scenario.Step();
        }
    }

    [Theory]
    [InlineData(8, nameof(AcyclicTrafficScheduler))]
    [InlineData(20, nameof(FixedLaneTrafficScheduler))]
    [InlineData(30, nameof(AcyclicTrafficScheduler))]
    [InlineData(40, nameof(AcyclicTrafficScheduler))]
    public void SortingApplication_WaitsForAlternatingFixedPresetAdmission(
        int robotCount,
        string expectedScheduler)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault);

        Assert.Equal(
            expectedScheduler,
            scenario.Fleet.TrafficSchedulerPolicyId);
    }

    [Fact]
    public void SortingApplication_ExplicitEnableUsesColumnAlternatingCandidate()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: true));

        Assert.Equal(
            nameof(FixedLaneTrafficScheduler),
            scenario.Fleet.TrafficSchedulerPolicyId);
        MapTrafficLayout expected =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);
        Assert.Equal(
            expected.LayoutFingerprint,
            scenario.Fleet.TrafficLayoutFingerprint);
    }

    [Fact]
    public void SortingApplication_ExplicitLeaseReplacesAutomaticFixedPreset()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: true));

        Assert.NotNull(
            scenario.TimeWindowLeaseScheduler);
        Assert.IsType<AcyclicTrafficScheduler>(
            scenario.TimeWindowLeaseScheduler!
                .InnerScheduler);
        Assert.Null(
            scenario.Fleet.TrafficLayoutFingerprint);
    }

    [Fact]
    public void FixedLanePresetCatalog_CarriesScaleAndEvidenceMetadata()
    {
        TrafficLayoutPreset? preset =
            TrafficLayoutPresetCatalog.Resolve(
                ShowcaseVenue.Default,
                robotCount: 20);

        Assert.NotNull(preset);
        TrafficLayoutPreset candidate =
            Assert.Single(TrafficLayoutPresetCatalog.All);
        Assert.True(candidate.AutomaticallyRecommended);
        Assert.Equal(
            ShowcaseFixedLaneLayouts.SortingCenterCandidateV5Id,
            candidate.PresetId);
        Assert.Equal(20, candidate.MinimumRobotCount);
        Assert.Equal(20, candidate.MaximumRobotCount);
        Assert.Equal("EXP-0110", candidate.EvidenceId);
        Assert.Null(
            TrafficLayoutPresetCatalog.Resolve(
                ShowcaseVenue.Default,
                robotCount: 40));
        Assert.Null(
            TrafficLayoutPresetCatalog.Resolve(
                ShowcaseVenue.Selectable.Single(venue =>
                    venue.Id == "warehouse-a"),
                robotCount: 20));
    }

    [Fact]
    public void ManualTrafficLaneDirections_CreateIndependentLayoutIdentity()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                scenarioTuning: new ScenarioTuningOptions(
                    ManualTrafficLaneDirections: new[]
                    {
                        new ManualTrafficLaneDirection(
                            FixedTrafficLaneAxis.Column,
                            2,
                            1),
                        new ManualTrafficLaneDirection(
                            FixedTrafficLaneAxis.Column,
                            5,
                            1),
                        new ManualTrafficLaneDirection(
                            FixedTrafficLaneAxis.Row,
                            6,
                            -1),
                    }));

        Assert.Equal(
            nameof(FixedLaneTrafficScheduler),
            scenario.Fleet.TrafficSchedulerPolicyId);
        Assert.NotNull(
            scenario.Fleet.TrafficLayoutFingerprint);
        Assert.NotEqual(
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default)
                .LayoutFingerprint,
            scenario.Fleet.TrafficLayoutFingerprint);
    }
}
