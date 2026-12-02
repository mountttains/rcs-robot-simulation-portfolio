using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class SortingCommandServiceTests
{
    private const double StepSeconds = 0.05;

    [Fact]
    public void IssueTask_WithoutStations_ReturnsStableFailure()
    {
        (SortingCommandService commands, _, _) = CreateScenario(withStations: false);

        SortingCommandResult result = commands.TryIssueTask(0.0, out string? taskId);

        Assert.False(result.IsAccepted);
        Assert.Equal(SortingCommandFailure.MissingStations, result.Failure);
        Assert.Null(taskId);
    }

    [Fact]
    public void IssueTask_AlternatesPickupAndDropSelections()
    {
        (SortingCommandService commands, _, SortingDispatcher dispatcher) =
            CreateScenario(withStations: true);

        Assert.True(commands.TryIssueTask(0.0, out string? firstId).IsAccepted);
        Assert.True(commands.TryIssueTask(0.1, out string? secondId).IsAccepted);

        Assert.Equal("T0001", firstId);
        Assert.Equal("T0002", secondId);
        Assert.Equal("P1", dispatcher.Tasks[0].PickupStationId);
        Assert.Equal("D2", dispatcher.Tasks[0].DropStationId);
        Assert.Equal("P2", dispatcher.Tasks[1].PickupStationId);
        Assert.Equal("D1", dispatcher.Tasks[1].DropStationId);
    }

    [Fact]
    public void CancelTask_DistinguishesMissingAndTerminal()
    {
        (SortingCommandService commands, _, SortingDispatcher dispatcher) =
            CreateScenario(withStations: true);

        SortingCommandResult missing =
            commands.TryCancelTask("T9999", nowSeconds: 0.0);
        Assert.False(missing.IsAccepted);
        Assert.Equal(SortingCommandFailure.TaskNotFound, missing.Failure);

        commands.TryIssueTask(0.0, out string? taskId);
        Assert.True(commands.TryCancelTask(taskId!, nowSeconds: 0.0).IsAccepted);

        SortingCommandResult terminal =
            commands.TryCancelTask(taskId!, nowSeconds: 1.0);
        Assert.False(terminal.IsAccepted);
        Assert.Equal(SortingCommandFailure.TaskTerminal, terminal.Failure);
        Assert.Equal(TaskState.Cancelled, dispatcher.Tasks[0].State);
    }

    [Fact]
    public void ConfigureMotion_InvalidValue_DoesNotChangeRobot()
    {
        (SortingCommandService commands, FleetSimulation fleet, _) =
            CreateScenario(withStations: true);
        AgvRobot robot = fleet.Robots[0];
        double speed = robot.LinearMotion.MaxSpeedMps;
        double acceleration = robot.LinearMotion.AccelerationMps2;

        SortingCommandResult result = commands.TryConfigureMotion(-1.0, 2.0);

        Assert.False(result.IsAccepted);
        Assert.Equal(SortingCommandFailure.InvalidParameter, result.Failure);
        Assert.Equal(speed, robot.LinearMotion.MaxSpeedMps);
        Assert.Equal(acceleration, robot.LinearMotion.AccelerationMps2);
    }

    [Fact]
    public void ConfigureMotion_ValidValues_ApplyToAllRobots()
    {
        (SortingCommandService commands, FleetSimulation fleet, _) =
            CreateScenario(withStations: true);

        SortingCommandResult motion = commands.TryConfigureMotion(2.5, 3.5);
        SortingCommandResult rotation = commands.TryConfigureRotation(45.0);

        Assert.True(motion.IsAccepted);
        Assert.True(rotation.IsAccepted);
        Assert.All(
            fleet.Robots,
            robot =>
            {
                Assert.Equal(2.5, robot.LinearMotion.MaxSpeedMps);
                Assert.Equal(3.5, robot.LinearMotion.AccelerationMps2);
                Assert.Equal(45.0, robot.Rotation.AngularSpeedDegPerSec);
            });
    }

    private static (
        SortingCommandService Commands,
        FleetSimulation Fleet,
        SortingDispatcher Dispatcher) CreateScenario(bool withStations)
    {
        var map = new GridMap(30, 30, 0.55);
        StationMap stations = withStations
            ? new StationMap(new[]
            {
                Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
                Station.Create("P2", StationKind.Pickup, new GridPosition(5, 10)),
                Station.Create("D1", StationKind.Drop, new GridPosition(20, 20)),
                Station.Create("D2", StationKind.Drop, new GridPosition(20, 25)),
            })
            : new StationMap([]);

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        foreach (GridPosition cell in new[] { new GridPosition(10, 10), new GridPosition(10, 15) })
        {
            WorldPosition center = map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{fleet.Robots.Count + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        }

        var dispatcher = new SortingDispatcher(fleet, map, stations);
        return (new SortingCommandService(fleet, stations, dispatcher), fleet, dispatcher);
    }
}
