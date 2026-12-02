using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class TaskExecutionHandoffTests
{
    [Fact]
    public void Assignment_HandsOffImmutableTaskPhaseToExecutionPort()
    {
        Scenario scenario = CreateScenario();
        var recording = new RecordingExecutionPort(scenario.Fleet);
        var dispatcher = new SortingDispatcher(
            scenario.Fleet,
            scenario.Map,
            scenario.Stations,
            executionPort: recording);
        var task = dispatcher.CreateTask("P1", "D1", 0.0);

        Advance(dispatcher, scenario.Fleet);

        TaskExecutionHandoff handoff = Assert.Single(recording.Handoffs);
        Assert.Equal(task.TaskId, handoff.TaskId);
        Assert.Equal("R01", handoff.RobotId);
        Assert.Equal(new GridPosition(5, 5), handoff.GoalCell);
        Assert.Equal(TaskExecutionPhase.ToPickup, handoff.Phase);
    }

    [Fact]
    public void PortForwarding_PreservesFleetMovementSequence()
    {
        Scenario baseline = CreateScenario();
        Scenario recorded = CreateScenario();
        var baselineDispatcher = new SortingDispatcher(
            baseline.Fleet,
            baseline.Map,
            baseline.Stations);
        var recording = new RecordingExecutionPort(recorded.Fleet);
        var recordedDispatcher = new SortingDispatcher(
            recorded.Fleet,
            recorded.Map,
            recorded.Stations,
            executionPort: recording);
        baselineDispatcher.CreateTask("P1", "D1", 0.0);
        recordedDispatcher.CreateTask("P1", "D1", 0.0);

        for (int i = 0; i < 300; i++)
        {
            Step(baselineDispatcher, baseline.Fleet);
            Step(recordedDispatcher, recorded.Fleet);
        }

        AgvSnapshot expected = Assert.Single(baseline.Fleet.GetSnapshot().Robots);
        AgvSnapshot actual = Assert.Single(recorded.Fleet.GetSnapshot().Robots);
        Assert.Equal(expected.Cell, actual.Cell);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.GoalCell, actual.GoalCell);
        Assert.Equal(expected.RemainingPath, actual.RemainingPath);
        Assert.NotEmpty(recording.Handoffs);
    }

    [Fact]
    public void CancelHandsOffParkTargetBeforeTaskBecomesTerminal()
    {
        Scenario scenario = CreateScenario();
        var recording = new RecordingExecutionPort(scenario.Fleet);
        var dispatcher = new SortingDispatcher(
            scenario.Fleet,
            scenario.Map,
            scenario.Stations,
            executionPort: recording);
        var task = dispatcher.CreateTask("P1", "D1", 0.0);
        Advance(dispatcher, scenario.Fleet);
        AgvSnapshot robot = Assert.Single(scenario.Fleet.GetSnapshot().Robots);

        Assert.True(dispatcher.CancelTask(task.TaskId, 1.0, new[] { robot }));

        TaskExecutionHandoff handoff = recording.Handoffs[^1];
        Assert.Equal(TaskExecutionPhase.Park, handoff.Phase);
        Assert.Equal(robot.Cell, handoff.GoalCell);
        Assert.Equal(task.TaskId, handoff.TaskId);
    }

    private static Scenario CreateScenario()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 10)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        return new Scenario(map, stations, fleet);
    }

    private static void Advance(SortingDispatcher dispatcher, FleetSimulation fleet)
    {
        fleet.Step();
        FleetSnapshot snapshot = fleet.GetSnapshot();
        dispatcher.Step(snapshot.Robots, 0.05, snapshot.SimulatedSeconds);
    }

    private static void Step(SortingDispatcher dispatcher, FleetSimulation fleet) =>
        Advance(dispatcher, fleet);

    private sealed record Scenario(
        GridMap Map,
        StationMap Stations,
        FleetSimulation Fleet);

    private sealed class RecordingExecutionPort(FleetSimulation fleet) : ITaskExecutionCommandPort
    {
        private readonly FleetTaskExecutionPort _inner = new(fleet);

        public List<TaskExecutionHandoff> Handoffs { get; } = new();

        public void Handoff(TaskExecutionHandoff handoff)
        {
            Handoffs.Add(handoff);
            _inner.Handoff(handoff);
        }
    }
}
