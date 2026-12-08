using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class TaskExecutionFailurePolicyTests
{
    [Fact]
    public void DefaultPolicy_PreservesTaskUntilTimeout()
    {
        RunResult result = Run(
            TaskExecutionFailurePolicyFactory.CreateDefault());

        Assert.Equal(TaskState.Failed, result.Task.State);
        Assert.Equal("TASK_NO_PROGRESS_TIMEOUT", result.Task.LastFailureCode);
        Assert.Equal(0, result.Task.ExecutionReassignmentCount);
    }

    [Fact]
    public void ReassignBeforePickup_CompletesTaskOnHealthyRobot()
    {
        RunResult result = Run(
            new ReassignBeforePickupExecutionFailurePolicy());

        Assert.True(
            result.Task.State == TaskState.Completed,
            $"任务状态={result.Task.State}，失败码={result.Task.LastFailureCode}，" +
            $"改派次数={result.Task.ExecutionReassignmentCount}，" +
            $"当前机器人={result.Task.AssignedRobotId}。");
        Assert.Equal(1, result.Task.ExecutionReassignmentCount);
        Assert.Null(result.Task.AssignedRobotId);
        Assert.Equal("DEVICE_REJECTED", result.Task.LastExecutionFailureCode);
    }

    [Fact]
    public void CandidatePolicy_DoesNotReassignAfterPickup()
    {
        var task = new SortingTask("T1", "P1", "D1", 0.0);
        TaskStateMachine.TryTransition(task, TaskState.Assigned, 1.0);
        TaskStateMachine.TryTransition(task, TaskState.ToPickup, 2.0);
        task.AssignedRobotId = "R01";
        TaskStateMachine.TryTransition(task, TaskState.Picking, 3.0);
        TaskStateMachine.TryTransition(task, TaskState.ToDrop, 4.0);
        var robot = new AgvSnapshot(
            "R01",
            default,
            DispatchState.ExecutionFailed,
            default,
            0.0,
            null,
            null,
            Array.Empty<GridPosition>(),
            ExecutionOutcome: new PathExecutionOutcome(
                PathExecutionOutcomeKind.Failed,
                default,
                "设备失败",
                1,
                "DEVICE_REJECTED"));
        var policy = new ReassignBeforePickupExecutionFailurePolicy();

        TaskExecutionFailureDisposition disposition = policy.Decide(
            new TaskExecutionFailureContext(
                task,
                robot,
                robot.ExecutionOutcome!));

        Assert.Equal(
            TaskExecutionFailureDisposition.WaitForTimeout,
            disposition);
    }

    [Fact]
    public void ReassignBeforePickup_WithoutAlternativeRobot_FailsWithStableTimeout()
    {
        RunResult result = Run(
            new ReassignBeforePickupExecutionFailurePolicy(),
            includeHealthyRobot: false);

        Assert.Equal(TaskState.Failed, result.Task.State);
        Assert.Equal("TASK_REASSIGNMENT_TIMEOUT", result.Task.LastFailureCode);
        Assert.Equal(1, result.Task.ExecutionReassignmentCount);
    }

    private static RunResult Run(
        ITaskExecutionFailurePolicy policy,
        bool includeHealthyRobot = true)
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning: new FleetTuningOptions(FailedRetryCooldownTicks: 0),
            devicePortFactory: robot =>
                robot.RobotId == "R01"
                    ? new AlwaysRejectingDevicePort(robot.RobotId)
                    : new SimulationDeviceAdapter(robot));
        AddRobot(fleet, map, "R01", new GridPosition(6, 6));
        if (includeHealthyRobot)
        {
            AddRobot(fleet, map, "R02", new GridPosition(20, 20));
        }
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            options: new DispatchOptions(
                NoProgressTimeoutSeconds: 3.0),
            executionFailurePolicy: policy);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        for (int i = 0; i < 5000 && !task.IsTerminal; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                0.05,
                snapshot.SimulatedSeconds);
        }

        return new RunResult(task);
    }

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string robotId,
        GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            robotId,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
    }

    private sealed record RunResult(SortingTask Task);

    private sealed class AlwaysRejectingDevicePort(string robotId)
        : IRobotDevicePort
    {
        public string RobotId { get; } = robotId;

        public DeviceCommandResult TrySubmit(RobotCommand command) =>
            new(DeviceCommandAcceptance.Rejected, "注入设备拒绝");

        public DeviceRobotState CaptureState() =>
            new(
                RobotId,
                default,
                0.0,
                true,
                DeviceCommandAcceptance.Rejected);
    }
}
