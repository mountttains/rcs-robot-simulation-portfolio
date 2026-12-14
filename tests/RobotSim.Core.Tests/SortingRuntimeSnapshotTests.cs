using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class SortingRuntimeSnapshotTests
{
    [Fact]
    public void Capture_ContainsFleetTasksMetricsAndVersion()
    {
        (FleetSimulation fleet, SortingDispatcher dispatcher) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        SortingRuntimeSnapshot snapshot =
            SortingRuntimeSnapshot.Capture(
                7,
                fleet,
                dispatcher,
                autoIssueEnabled: true,
                ExperimentRecordExporterTests.CreateProfile());

        Assert.Equal(7, snapshot.Version);
        Assert.Single(snapshot.Fleet.Robots);
        SortingTaskSnapshot taskView = Assert.Single(snapshot.Tasks);
        Assert.Equal(task.TaskId, taskView.TaskId);
        Assert.Equal(TaskState.Created, taskView.State);
        Assert.Equal(0, snapshot.Throughput.CompletedTasks);
        Assert.True(snapshot.AutoIssueEnabled);
        Assert.Equal("Dijkstra", snapshot.ExecutionProfile.PathPlanner);
        Assert.Equal(
            dispatcher.TaskPolicies,
            snapshot.ExecutionProfile.TaskPolicies);
        Assert.Equal(
            nameof(NearestIdleRobotAssignmentPolicy),
            snapshot.ExecutionProfile.TaskPolicies.AssignmentPolicy);
        Assert.Equal(
            nameof(DefaultTaskReturnPolicy),
            snapshot.ExecutionProfile.TaskPolicies.ReturnPolicy);
        Assert.Equal(
            nameof(FifoTaskPriorityPolicy),
            snapshot.ExecutionProfile.TaskPolicies.PriorityPolicy);
        Assert.Equal(
            nameof(NeverPreemptTaskPreemptionPolicy),
            snapshot.ExecutionProfile.TaskPolicies.PreemptionPolicy);
        Assert.Equal(
            nameof(PreserveTaskExecutionFailurePolicy),
            snapshot.ExecutionProfile.TaskPolicies.ExecutionFailurePolicy);
        Assert.Equal(MetricRegistry.SchemaVersion, snapshot.Metrics.SchemaVersion);
        Assert.Equal((long)7, snapshot.Metrics.SampleSequence);
        Assert.Equal(snapshot.Fleet.TickCount, snapshot.Metrics.SampleTick);
        Assert.Equal(
            snapshot.Fleet.SimulatedSeconds,
            snapshot.Metrics.SampleSimTime,
            precision: 9);
        Assert.Equal(
            0.0,
            snapshot.Metrics.GetRequiredValue(MetricRegistry.CompletedTasksId));
    }

    [Fact]
    public void Capture_DoesNotExposeMutableTaskInstances()
    {
        (FleetSimulation fleet, SortingDispatcher dispatcher) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingRuntimeSnapshot before =
            SortingRuntimeSnapshot.Capture(
                1,
                fleet,
                dispatcher,
                autoIssueEnabled: false,
                ExperimentRecordExporterTests.CreateProfile());

        Assert.True(dispatcher.CancelTask(task.TaskId, 1.0));

        Assert.Equal(TaskState.Cancelled, task.State);
        Assert.NotNull(task.FinishedSeconds);
        Assert.Equal(TaskState.Created, before.Tasks[0].State);
        Assert.Null(before.Tasks[0].FinishedSeconds);
    }

    [Fact]
    public void Capture_PropagatesStructuredExecutionFailure()
    {
        var rejecting = new RejectingExecutionPort();
        (FleetSimulation fleet, SortingDispatcher dispatcher) =
            CreateScenario(rejecting);
        dispatcher.CreateTask("P1", "D1", 0.0);

        fleet.Step();
        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        dispatcher.Step(
            fleetSnapshot.Robots,
            0.05,
            fleetSnapshot.SimulatedSeconds);

        SortingRuntimeSnapshot snapshot =
            SortingRuntimeSnapshot.Capture(
                1,
                fleet,
                dispatcher,
                autoIssueEnabled: false,
                ExperimentRecordExporterTests.CreateProfile());

        SortingTaskSnapshot task = Assert.Single(snapshot.Tasks);
        Assert.Equal(TaskState.Failed, task.State);
        Assert.Equal("EXEC_REJECTED", task.FailureCode);
        Assert.Equal("注入拒绝", task.FailureDetail);
    }

    private static (FleetSimulation Fleet, SortingDispatcher Dispatcher) CreateScenario(
        ITaskExecutionCommandPort? executionPort = null)
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        return (
            fleet,
            new SortingDispatcher(
                fleet,
                map,
                stations,
                executionPort: executionPort));
    }

    private sealed class RejectingExecutionPort : ITaskExecutionCommandPort
    {
        public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff) =>
            TaskExecutionHandoffResult.Rejected("EXEC_REJECTED", "注入拒绝");
    }
}
