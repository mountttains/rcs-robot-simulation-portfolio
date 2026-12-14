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

    [Fact]
    public void AutomaticPath_DeviceRejection_ConvergesToObservableLocalFailure()
    {
        var adapter = new FixedResultDevicePort(
            "R01",
            DeviceCommandAcceptance.Rejected);
        FleetSimulation fleet = CreateFleet(
            _ => adapter,
            ("R01", new GridPosition(5, 5)));
        fleet.SetGoal("R01", new GridPosition(5, 8));

        fleet.Step();

        AgvSnapshot failed = Assert.Single(fleet.GetSnapshot().Robots);
        Assert.Equal(DispatchState.ExecutionFailed, failed.State);
        Assert.Empty(failed.RemainingPath);
        Assert.Single(failed.ReservedPath!);
        Assert.NotNull(failed.ExecutionOutcome);
        Assert.Equal(
            PathExecutionOutcomeKind.Failed,
            failed.ExecutionOutcome!.Kind);
        Assert.Equal("DEVICE_REJECTED", failed.ExecutionOutcome.Code);
        Assert.False(string.IsNullOrWhiteSpace(failed.ExecutionOutcome.Reason));
        Assert.Equal(1, adapter.SubmissionCount);
        Assert.Equal(1, fleet.ExecutionFailureCount);
        Assert.Equal(0, fleet.ExecutionRetryCount);

        fleet.Step();

        Assert.Equal(1, adapter.SubmissionCount);
        Assert.Equal(
            DispatchState.ExecutionFailed,
            fleet.GetSnapshot().Robots[0].State);
    }

    [Fact]
    public void AutomaticPath_DeviceFailure_RetriesAfterConfiguredCooldown()
    {
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning: new FleetTuningOptions(FailedRetryCooldownTicks: 2),
            devicePortFactory: robot => new SequencedDevicePort(
                robot,
                DeviceCommandAcceptance.Rejected));
        GridPosition start = new(5, 5);
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        fleet.SetGoal("R01", new GridPosition(5, 8));

        fleet.Step();

        Assert.Equal(
            DispatchState.ExecutionFailed,
            fleet.GetSnapshot().Robots[0].State);

        AgvSnapshot final = fleet.GetSnapshot().Robots[0];
        for (int i = 0; i < 1000 && final.State != DispatchState.Arrived; i++)
        {
            fleet.Step();
            final = fleet.GetSnapshot().Robots[0];
        }

        Assert.Equal(DispatchState.Arrived, final.State);
        Assert.Equal(PathExecutionOutcomeKind.Arrived, final.ExecutionOutcome?.Kind);
        Assert.Equal(0, final.ExecutionRetryCount);
        Assert.Equal(1, fleet.ExecutionFailureCount);
        Assert.Equal(1, fleet.ExecutionRetryCount);
        var port = (SequencedDevicePort)fleet.GetDevicePort("R01");
        Assert.True(port.SubmissionCount >= 2);
    }

    [Fact]
    public void AutomaticPath_PersistentDeviceFailure_StopsAfterRetryLimit()
    {
        var adapter = new FixedResultDevicePort(
            "R01",
            DeviceCommandAcceptance.Unresponsive);
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning: new FleetTuningOptions(
                FailedRetryCooldownTicks: 1,
                MaxExecutionRetryAttempts: 1),
            devicePortFactory: _ => adapter);
        WorldPosition center = map.GetCellCenter(new GridPosition(5, 5));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        fleet.SetGoal("R01", new GridPosition(5, 8));

        for (int i = 0; i < 20; i++)
        {
            fleet.Step();
        }

        AgvSnapshot failed = fleet.GetSnapshot().Robots[0];
        Assert.Equal(DispatchState.ExecutionFailed, failed.State);
        Assert.Equal(1, failed.ExecutionRetryCount);
        Assert.Equal(
            "DEVICE_UNRESPONSIVE",
            failed.ExecutionOutcome?.Code);
        Assert.Equal(2, adapter.SubmissionCount);
        Assert.Equal(2, fleet.ExecutionFailureCount);
        Assert.Equal(1, fleet.ExecutionRetryCount);
    }

    [Fact]
    public void ManualDirect_DeviceRejection_ConvergesToObservableLocalFailure()
    {
        var adapter = new FixedResultDevicePort(
            "R01",
            DeviceCommandAcceptance.Disconnected);
        FleetSimulation fleet = CreateFleet(
            _ => adapter,
            ("R01", new GridPosition(5, 5)));
        Assert.True(
            fleet.StartManualDirectMove(
                "R01",
                new GridPosition(5, 9),
                out string? reason),
            reason);

        fleet.Step();

        AgvSnapshot failed = Assert.Single(fleet.GetSnapshot().Robots);
        Assert.Equal(DispatchState.ExecutionFailed, failed.State);
        Assert.Null(failed.ManualDirectTarget);
        Assert.Single(failed.ReservedPath!);
        Assert.Equal(
            PathExecutionOutcomeKind.Failed,
            failed.ExecutionOutcome!.Kind);
        Assert.Equal("DEVICE_DISCONNECTED", failed.ExecutionOutcome.Code);
        Assert.False(string.IsNullOrWhiteSpace(failed.ExecutionOutcome.Reason));
        Assert.Equal(1, adapter.SubmissionCount);
    }

    [Fact]
    public void ManualMove_DeviceRejection_IsVisibleWithoutEnteringFatalState()
    {
        var adapter = new FixedResultDevicePort(
            "R01",
            DeviceCommandAcceptance.Rejected);
        FleetSimulation fleet = CreateFleet(
            _ => adapter,
            ("R01", new GridPosition(5, 5)));

        Assert.False(fleet.PutManualCommand(
            "R01",
            new RobotCommand.Move(0.55)));

        AgvSnapshot robot = Assert.Single(fleet.GetSnapshot().Robots);
        Assert.Equal(DispatchState.Idle, robot.State);
        Assert.Equal(PathExecutionOutcomeKind.Rejected, robot.ExecutionOutcome?.Kind);
        Assert.Equal("DEVICE_REJECTED", robot.ExecutionOutcome?.Code);
        Assert.Single(robot.ReservedPath!);
        Assert.Contains(robot.Cell, robot.ReservedPath!);
        Assert.Equal(1, adapter.SubmissionCount);

        ObservedExecutionFailure observed = Assert.Single(
            new ExecutionFailureObserver().Observe(new[] { robot }));
        Assert.Equal("R01", observed.RobotId);
        Assert.Equal("DEVICE_REJECTED", observed.Outcome.Code);
    }

    [Fact]
    public void ManualForwardRun_DeviceTimeout_ReleasesRunAndPublishesRejection()
    {
        var adapter = new FixedResultDevicePort(
            "R01",
            DeviceCommandAcceptance.TimedOut);
        FleetSimulation fleet = CreateFleet(
            _ => adapter,
            ("R01", new GridPosition(5, 5)));

        Assert.False(fleet.PutManualForwardRun(
            "R01",
            maxDistanceMeters: 1.65,
            out double grantedMeters));

        AgvSnapshot robot = Assert.Single(fleet.GetSnapshot().Robots);
        Assert.Equal(0.0, grantedMeters);
        Assert.Equal(DispatchState.Idle, robot.State);
        Assert.False(robot.HasManualForwardLookahead);
        Assert.Equal(PathExecutionOutcomeKind.Rejected, robot.ExecutionOutcome?.Kind);
        Assert.Equal("DEVICE_TIMED_OUT", robot.ExecutionOutcome?.Code);
        Assert.Single(robot.ReservedPath!);
        Assert.Contains(robot.Cell, robot.ReservedPath!);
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
        public int SubmissionCount { get; private set; }

        public string RobotId { get; } = robotId;

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            SubmissionCount++;
            return new(acceptance, $"注入设备状态 {acceptance}");
        }

        public DeviceRobotState CaptureState() =>
            new(
                RobotId,
                new Pose2D(0.0, 0.0, 0.0),
                speedMps: 0.0,
                isIdle: true,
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
                speedMps: 0.0,
                isIdle: true,
                DeviceCommandAcceptance.Accepted);
    }

    private sealed class SequencedDevicePort : IRobotDevicePort
    {
        private readonly Queue<DeviceCommandAcceptance> _results;
        private readonly SimulationDeviceAdapter _inner;

        public SequencedDevicePort(
            AgvRobot robot,
            params DeviceCommandAcceptance[] results)
        {
            RobotId = robot.RobotId;
            _results = new Queue<DeviceCommandAcceptance>(results);
            _inner = new SimulationDeviceAdapter(robot);
        }

        public string RobotId { get; }

        public int SubmissionCount { get; private set; }

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            SubmissionCount++;
            DeviceCommandAcceptance acceptance = _results.Count > 0
                ? _results.Dequeue()
                : DeviceCommandAcceptance.Accepted;
            return acceptance == DeviceCommandAcceptance.Accepted
                ? _inner.TrySubmit(command)
                : new DeviceCommandResult(acceptance, "注入序列失败");
        }

        public DeviceRobotState CaptureState() => _inner.CaptureState();
    }
}
