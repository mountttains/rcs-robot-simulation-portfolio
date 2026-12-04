using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class SortingWesApplicationAdapterTests
{
    [Fact]
    public async Task ExecutionRejectedFailure_IsVisibleInWesTaskView()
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
            1.5,
            2.0,
            90.0));
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            executionPort: new RejectingExecutionPort());
        var adapter = new SortingWesApplicationAdapter(fleet, dispatcher, stations);

        WesCommandExecutionResult created = await adapter.CreateTaskAsync(
            new WesOutboxCommand(
                PrincipalId: "principal-a",
                Operation: WesOperation.CreateTask,
                RequestId: "R-1",
                ExternalTaskId: "W-1",
                PickupStationId: "P1",
                DropStationId: "D1",
                Priority: 50,
                Deadline: null,
                RequestedAt: DateTimeOffset.UtcNow,
                Metadata: new Dictionary<string, string>()));
        Assert.True(created.Accepted);

        fleet.Step();
        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        dispatcher.Step(fleetSnapshot.Robots, 0.05, fleetSnapshot.SimulatedSeconds);

        WesTaskView task = Assert.Single(adapter.CaptureSnapshot().Tasks);
        Assert.Equal("Failed", task.State);
        Assert.Equal("EXEC_REJECTED", task.FailureCode);
        Assert.Equal("注入拒绝", task.FailureDetail);
        SimulationFaultExternalTaskReference reference =
            Assert.Single(adapter.CaptureExternalTaskReferences());
        Assert.Equal(created.RcsTaskId, reference.RcsTaskId);
        Assert.Equal("W-1", reference.ExternalTaskId);
    }

    [Fact]
    public async Task DeviceExecutionFailure_IsVisibleWithoutChangingTaskTerminalState()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            devicePortFactory: robot => new RejectingDevicePort(robot));
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        var adapter = new SortingWesApplicationAdapter(fleet, dispatcher, stations);

        WesCommandExecutionResult created = await adapter.CreateTaskAsync(
            new WesOutboxCommand(
                PrincipalId: "principal-a",
                Operation: WesOperation.CreateTask,
                RequestId: "R-DEVICE",
                ExternalTaskId: "W-DEVICE",
                PickupStationId: "P1",
                DropStationId: "D1",
                Priority: 0,
                Deadline: null,
                RequestedAt: DateTimeOffset.UtcNow,
                Metadata: new Dictionary<string, string>()));
        Assert.True(created.Accepted);

        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        dispatcher.Step(fleetSnapshot.Robots, 0.05, fleetSnapshot.SimulatedSeconds);
        fleet.Step();
        fleetSnapshot = fleet.GetSnapshot();
        dispatcher.Step(
            fleetSnapshot.Robots,
            0.05,
            fleetSnapshot.SimulatedSeconds);

        WesTaskView task = Assert.Single(adapter.CaptureSnapshot().Tasks);
        Assert.NotEqual("Failed", task.State);
        Assert.Null(task.FailureCode);
        Assert.Equal("DEVICE_REJECTED", task.ExecutionFailureCode);
        Assert.False(string.IsNullOrWhiteSpace(task.ExecutionFailureDetail));
        Assert.Contains(
            dispatcher.GetTaskEvents(),
            taskEvent =>
                taskEvent.Kind == TaskEventKind.ExecutionFailure &&
                taskEvent.Code == "DEVICE_REJECTED");
    }

    private sealed class RejectingExecutionPort : ITaskExecutionCommandPort
    {
        public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff) =>
            TaskExecutionHandoffResult.Rejected("EXEC_REJECTED", "注入拒绝");
    }

    private sealed class RejectingDevicePort : IRobotDevicePort
    {
        private readonly SimulationDeviceAdapter _inner;

        public RejectingDevicePort(AgvRobot robot)
        {
            RobotId = robot.RobotId;
            _inner = new SimulationDeviceAdapter(robot);
        }

        public string RobotId { get; }

        public DeviceCommandResult TrySubmit(RobotCommand command) =>
            new(DeviceCommandAcceptance.Rejected, "注入设备拒绝");

        public DeviceRobotState CaptureState() => _inner.CaptureState();
    }
}
