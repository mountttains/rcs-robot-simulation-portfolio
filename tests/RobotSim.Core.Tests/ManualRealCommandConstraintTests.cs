using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>手动键控只能通过设备端口发送前进/转向两条真实命令。</summary>
public class ManualRealCommandConstraintTests
{
    [Fact]
    public void ForwardHold_SendsOneLongMoveThenZeroStop()
    {
        AgvRobot robot = CreateRobot(0.0);
        var port = new RecordingDevicePort(robot);
        FleetSimulation fleet = CreateFleet(port, robot);

        ManualCommandExecutionResult begin =
            fleet.TryBeginManualForwardHold("R01");
        Assert.True(begin.IsAccepted, begin.Detail);

        fleet.Step();
        Assert.True(fleet.RequestManualForwardBrake("R01"));

        Assert.Collection(
            port.Submitted,
            command =>
            {
                var move = Assert.IsType<RobotCommand.Move>(command);
                Assert.Equal(
                    ManualMotionCommandPolicy.HoldDistanceMeters,
                    move.DistanceMeters);
            },
            command =>
            {
                var move = Assert.IsType<RobotCommand.Move>(command);
                Assert.Equal(0.0, move.DistanceMeters);
            });
    }

    [Fact]
    public void TurnHold_SendsOneLongTurnThenZeroStop()
    {
        AgvRobot robot = CreateRobot(0.0);
        var port = new RecordingDevicePort(robot);
        FleetSimulation fleet = CreateFleet(port, robot);

        ManualCommandExecutionResult begin =
            fleet.TryBeginManualTurn("R01", 1);
        Assert.True(begin.IsAccepted, begin.Detail);

        fleet.Step();
        ManualCommandExecutionResult end =
            fleet.TryEndManualTurn("R01", out double turnedDegrees);

        Assert.True(end.IsAccepted, end.Detail);
        Assert.True(turnedDegrees > 0.0);
        Assert.Collection(
            port.Submitted,
            command =>
            {
                var turn = Assert.IsType<RobotCommand.Turn>(command);
                Assert.Equal(
                    ManualMotionCommandPolicy.HoldAngleDegrees,
                    turn.AngleDegrees);
            },
            command =>
            {
                var turn = Assert.IsType<RobotCommand.Turn>(command);
                Assert.Equal(0.0, turn.AngleDegrees);
            });
    }

    [Fact]
    public void ForwardHold_StopsBeforeOccupiedCellAndResumesAfterClear()
    {
        var map = PathfindingTestMaps.CreateEmpty();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 5));
        WorldPosition blockerCell = map.GetCellCenter(new GridPosition(10, 9));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        fleet.AddRobot(new AgvRobot(
            "BLOCK",
            new Pose2D(blockerCell.XMeters, blockerCell.YMeters, 0.0),
            1.5,
            2.0,
            90.0));

        Assert.True(fleet.TryBeginManualForwardHold("R01").IsAccepted);
        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
            AgvSnapshot probe = fleet.GetSnapshot().Robots.First(
                r => r.RobotId == "R01");
            if (probe.SpeedMps == 0.0 &&
                probe.State != DispatchState.Idle)
            {
                break;
            }
        }

        AgvSnapshot held = fleet.GetSnapshot().Robots.First(
            r => r.RobotId == "R01");
        Assert.Equal(new GridPosition(10, 8), held.Cell);
        Assert.True(fleet.HasManualForwardLookahead("R01"));

        Assert.True(fleet.RemoveRobot("BLOCK"));
        for (int i = 0; i < 500; i++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").Cell ==
                new GridPosition(10, 12))
            {
                break;
            }
        }

        AgvSnapshot resumed = fleet.GetSnapshot().Robots.First(
            r => r.RobotId == "R01");
        Assert.Equal(new GridPosition(10, 12), resumed.Cell);
    }

    [Fact]
    public void ForwardHold_ReleaseStopsAndShrinksReservation()
    {
        var map = PathfindingTestMaps.CreateEmpty();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 5));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            1.5,
            2.0,
            90.0));

        Assert.True(fleet.TryBeginManualForwardHold("R01").IsAccepted);
        for (int i = 0; i < 30; i++)
        {
            fleet.Step();
        }

        Assert.True(fleet.RequestManualForwardBrake("R01"));
        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots[0].State == DispatchState.Idle)
            {
                break;
            }
        }

        AgvSnapshot stopped = fleet.GetSnapshot().Robots[0];
        Assert.Equal(DispatchState.Idle, stopped.State);
        Assert.Equal(0.0, stopped.SpeedMps, precision: 9);
        Assert.Single(stopped.ReservedPath!);
        Assert.Contains(stopped.Cell, stopped.ReservedPath!);
    }

    private static FleetSimulation CreateFleet(
        IRobotDevicePort port,
        AgvRobot robot)
    {
        var map = PathfindingTestMaps.CreateEmpty();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            devicePortFactory: _ => port);
        fleet.AddRobot(robot);
        return fleet;
    }

    private static AgvRobot CreateRobot(double headingRadians)
    {
        var map = PathfindingTestMaps.CreateEmpty();
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 5));
        return new AgvRobot(
            "R01",
            new Pose2D(start.XMeters, start.YMeters, headingRadians),
            maxSpeedMps: 1.5,
            accelerationMps2: 2.0,
            angularSpeedDegPerSec: 90.0);
    }

    private sealed class RecordingDevicePort(AgvRobot robot)
        : IRobotDevicePort
    {
        private readonly SimulationDeviceAdapter _inner = new(robot);

        public string RobotId => _inner.RobotId;

        public List<RobotCommand> Submitted { get; } = new();

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            Submitted.Add(command);
            return _inner.TrySubmit(command);
        }

        public DeviceRobotState CaptureState() => _inner.CaptureState();
    }
}
