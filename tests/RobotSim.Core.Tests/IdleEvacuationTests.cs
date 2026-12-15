using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class IdleEvacuationTests
{
    private const double StepSeconds = 0.05;

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet)
        CreateScenario(
            DispatchOptions options,
            Station[]? extraStations = null)
    {
        var map = new GridMap(30, 30, 0.55);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            FleetTuningOptions.IntersectionAwareFallback);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(
            new AgvRobot(
                "R01",
                new Pose2D(start.XMeters, start.YMeters, 0.0),
                3.0,
                6.0,
                360.0));

        var stations = new List<Station>
        {
            Station.Create(
                "P1",
                StationKind.Pickup,
                new GridPosition(5, 5)),
            Station.Create(
                "D1",
                StationKind.Drop,
                new GridPosition(5, 15)),
        };
        if (extraStations is not null)
        {
            stations.AddRange(extraStations);
        }

        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            new StationMap(stations),
            options,
            returnPolicy: new NoReturnTaskReturnPolicy());
        return (dispatcher, fleet);
    }

    private static void Run(
        SortingDispatcher dispatcher,
        FleetSimulation fleet,
        int ticks)
    {
        for (int tick = 0; tick < ticks; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                StepSeconds,
                snapshot.SimulatedSeconds);
        }
    }

    [Fact]
    public void CompletedRobot_LeavesDropCell_AfterGracePeriod()
    {
        GridPosition standby = new(20, 20);
        (SortingDispatcher dispatcher, FleetSimulation fleet) =
            CreateScenario(
                new DispatchOptions(
                    StandbyCells: new[] { standby },
                    EnableIdleEvacuation: true,
                    IdleEvacuationDelayTicks: 20));

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        int completionTick = -1;
        for (int tick = 0; tick < 3000 && !task.IsTerminal; tick++)
        {
            Run(dispatcher, fleet, 1);
            if (task.IsTerminal)
            {
                completionTick = tick;
            }
        }

        Assert.True(task.IsTerminal);
        Assert.Equal(
            new GridPosition(5, 15),
            fleet.GetSnapshot().Robots[0].Cell);

        Run(dispatcher, fleet, 1200);

        Assert.Equal(standby, fleet.GetSnapshot().Robots[0].Cell);
        Assert.True(fleet.TickCount > completionTick);
    }

    [Fact]
    public void ImmediateNextTask_WinsOverEvacuation()
    {
        GridPosition standby = new(20, 20);
        (SortingDispatcher dispatcher, FleetSimulation fleet) =
            CreateScenario(
                new DispatchOptions(
                    StandbyCells: new[] { standby },
                    EnableIdleEvacuation: true,
                    IdleEvacuationDelayTicks: 0),
                new[]
                {
                    Station.Create(
                        "P2",
                        StationKind.Pickup,
                        new GridPosition(25, 5)),
                    Station.Create(
                        "D2",
                        StationKind.Drop,
                        new GridPosition(25, 15)),
                });

        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);
        SortingTask second = dispatcher.CreateTask("P2", "D2", 0.0);
        for (int tick = 0; tick < 3000 && !first.IsTerminal; tick++)
        {
            Run(dispatcher, fleet, 1);
        }

        Assert.True(first.IsTerminal);
        Run(dispatcher, fleet, 2);

        Assert.Equal(TaskState.ToPickup, second.State);
        Assert.Equal("R01", second.AssignedRobotId);
        Assert.NotEqual(standby, fleet.GetSnapshot().Robots[0].GoalCell);
    }

    [Fact]
    public void DisabledEvacuation_KeepsLegacyInPlaceCompletion()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) =
            CreateScenario(
                new DispatchOptions(
                    StandbyCells: new[] { new GridPosition(20, 20) },
                    EnableIdleEvacuation: false,
                    IdleEvacuationDelayTicks: 0));

        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        for (int tick = 0; tick < 3000 && !task.IsTerminal; tick++)
        {
            Run(dispatcher, fleet, 1);
        }
        Run(dispatcher, fleet, 1200);

        Assert.True(task.IsTerminal);
        Assert.Equal(
            new GridPosition(5, 15),
            fleet.GetSnapshot().Robots[0].Cell);
    }

    [Fact]
    public void OffsetServiceCell_IsRecognizedAsStationForEvacuation()
    {
        var map = new GridMap(
            30,
            30,
            0.55,
            new[] { new GridPosition(5, 15) });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            FleetTuningOptions.IntersectionAwareFallback);
        WorldPosition start = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(
            new AgvRobot(
                "R01",
                new Pose2D(start.XMeters, start.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        GridPosition standby = new(20, 20);
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            new StationMap(new[]
            {
                Station.Create(
                    "P1",
                    StationKind.Pickup,
                    new GridPosition(5, 5)),
                Station.Create(
                    "D1",
                    StationKind.Drop,
                    new GridPosition(5, 15)),
            }),
            new DispatchOptions(
                StandbyCells: new[] { standby },
                EnableIdleEvacuation: true,
                IdleEvacuationDelayTicks: 0),
            returnPolicy: new NoReturnTaskReturnPolicy());
        GridPosition serviceCell = StationServiceCell.Resolve(
            map,
            Station.Create(
                "D1",
                StationKind.Drop,
                new GridPosition(5, 15)));
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        for (int tick = 0; tick < 3000 && !task.IsTerminal; tick++)
        {
            Run(dispatcher, fleet, 1);
        }
        Run(dispatcher, fleet, 1200);

        Assert.True(dispatcher.IdleEvacuationAcceptedCount > 0);
        Assert.NotEqual(serviceCell, fleet.GetSnapshot().Robots[0].Cell);
        Assert.Equal(standby, fleet.GetSnapshot().Robots[0].Cell);
    }

    [Fact]
    public void InvalidDelayOrBufferRadius_IsRejectedAtAssembly()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreateScenario(new DispatchOptions(
                IdleEvacuationDelayTicks: 601)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            CreateScenario(new DispatchOptions(
                IdleEvacuationBufferRadiusCells: 0)));
    }
}
