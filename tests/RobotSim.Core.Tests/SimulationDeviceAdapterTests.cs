using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class SimulationDeviceAdapterTests
{
    [Fact]
    public void SimulationAdapter_SubmitsCommandAndReturnsValueSnapshot()
    {
        AgvRobot robot = CreateRobot("R01", new GridPosition(5, 5));
        var adapter = new SimulationDeviceAdapter(robot);

        DeviceCommandResult result = adapter.TrySubmit(new RobotCommand.Move(0.55));
        robot.Advance(0.1);
        DeviceRobotState state = adapter.CaptureState();

        Assert.True(result.IsAccepted);
        Assert.Equal("R01", state.RobotId);
        Assert.True(state.SpeedMps > 0.0);
        Assert.False(state.IsIdle);
        Assert.Equal(robot.Pose, state.Pose);
    }

    [Fact]
    public void SimulationAdapter_RejectsNullWithoutThrowing()
    {
        var adapter = new SimulationDeviceAdapter(
            CreateRobot("R01", new GridPosition(5, 5)));

        DeviceCommandResult result = adapter.TrySubmit(null!);

        Assert.Equal(DeviceCommandAcceptance.Rejected, result.Acceptance);
        Assert.False(string.IsNullOrWhiteSpace(result.Reason));
    }

    [Theory]
    [InlineData(DeviceCommandAcceptance.Rejected)]
    [InlineData(DeviceCommandAcceptance.TimedOut)]
    [InlineData(DeviceCommandAcceptance.Disconnected)]
    [InlineData(DeviceCommandAcceptance.Unresponsive)]
    public void DeviceFailure_DoesNotStopHostTicks(
        DeviceCommandAcceptance acceptance)
    {
        var adapter = new FixedResultDevicePort("R01", acceptance);
        FleetSimulation fleet = CreateFleet(
            _ => adapter,
            ("R01", new GridPosition(5, 5)));
        using var host = new SimulationHost(fleet, 0.05, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.Snapshot is not null, TimeSpan.FromSeconds(2)));

        host.Post(engine => engine.SetGoal("R01", new GridPosition(5, 8)));
        long before = host.TotalSteps;

        Assert.True(
            SpinWait.SpinUntil(
                () => host.TotalSteps >= before + 3,
                TimeSpan.FromSeconds(2)),
            $"设备状态 {acceptance} 阻止了 SIM tick。");
        Assert.Equal(SimulationRunState.Running, host.RunState);
        Assert.Null(host.Fault);
        Assert.Null(host.InvariantViolation);
    }

    [Fact]
    public void Fleet_UsesInjectedDeviceAdapterForRobotCommands()
    {
        var adapter = new RecordingDevicePort("R01");
        FleetSimulation fleet = CreateFleet(
            _ => adapter,
            ("R01", new GridPosition(5, 5)));

        fleet.SetGoal("R01", new GridPosition(5, 7));
        fleet.Step();

        Assert.True(adapter.Submitted.Count > 0);
        Assert.Same(adapter, fleet.GetDevicePort("R01"));
    }

    private static FleetSimulation CreateFleet(
        Func<AgvRobot, IRobotDevicePort> adapterFactory,
        params (string Id, GridPosition Start)[] robots)
    {
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            devicePortFactory: adapterFactory);
        foreach ((string id, GridPosition start) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                1.5,
                2.0,
                90.0));
        }

        return fleet;
    }

    private static AgvRobot CreateRobot(string id, GridPosition cell)
    {
        var map = new GridMap(10, 10, 0.55);
        WorldPosition center = map.GetCellCenter(cell);
        return new AgvRobot(
            id,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0);
    }

    private sealed class FixedResultDevicePort(
        string robotId,
        DeviceCommandAcceptance acceptance) : IRobotDevicePort
    {
        public string RobotId { get; } = robotId;

        public DeviceCommandResult TrySubmit(RobotCommand command) =>
            new(acceptance, $"注入设备状态 {acceptance}");

        public DeviceRobotState CaptureState() =>
            new(
                RobotId,
                new Pose2D(0.0, 0.0, 0.0),
                SpeedMps: 0.0,
                IsIdle: true,
                acceptance);
    }

    private sealed class RecordingDevicePort(string robotId) : IRobotDevicePort
    {
        public string RobotId { get; } = robotId;

        public List<RobotCommand> Submitted { get; } = new();

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            Submitted.Add(command);
            return DeviceCommandResult.Accepted;
        }

        public DeviceRobotState CaptureState() =>
            new(
                RobotId,
                new Pose2D(0.0, 0.0, 0.0),
                SpeedMps: 0.0,
                IsIdle: true,
                DeviceCommandAcceptance.Accepted);
    }
}
