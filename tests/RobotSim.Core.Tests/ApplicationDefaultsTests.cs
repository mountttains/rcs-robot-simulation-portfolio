using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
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
            nameof(BottleneckAwareTrafficScheduler),
            scenario.Fleet.TrafficSchedulerPolicyId);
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
                .AllowBoundedEventReplanDetour);
        Assert.Equal(
            2,
            snapshot.ExecutionProfile.FleetTuning
                .MaxEventReplansPerGoal);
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
    public void SortingApplication_FirstBusinessTickUsesPickupQueueCapacity()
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
        Assert.True(
            assigned >= 9,
            $"第三个上料口和每站 2 个队列格应至少允许 9 台车首拍获派，实际 {assigned}。");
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
}
