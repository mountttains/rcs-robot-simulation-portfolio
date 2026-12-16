using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class TrafficBatchProgressionShadowTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(2, 2),
        new(2, 3),
        new(2, 4),
        new(2, 5),
    };

    [Fact]
    public void Shadow_ReplaysObservedMovesWithoutOwningOrReleasingCells()
    {
        TrafficBatchProgressionShadowObserver observer = CreateObserver();

        observer.Observe(Tick(
            1,
            Observed("R1", Corridor[0], "R1")));
        observer.Observe(Tick(
            2,
            Observed("R1", Corridor[1], "R1")));
        observer.Observe(Tick(
            3,
            Observed("R1", Corridor[2], "R1")));
        observer.Observe(Tick(
            4,
            Observed("R1", Corridor[3], "R1")));
        observer.Observe(Tick(
            5,
            Observed("R1", new GridPosition(2, 6), "R1")));

        TrafficBatchShadowSnapshot snapshot = observer.CaptureSnapshot();
        Assert.Equal(1, snapshot.JoinedCount);
        Assert.Equal(4, snapshot.ProposedCount);
        Assert.Equal(4, snapshot.CommittedCount);
        Assert.Equal(1, snapshot.ExitedCount);
        Assert.Equal(0, snapshot.DivergenceCount);
        Assert.Equal(0, snapshot.OwnerMismatchCount);
        Assert.Equal(0, snapshot.Scopes.Single().MemberCount);
    }

    [Fact]
    public void Shadow_ReportsOwnerMismatchAndAbortsOnlyShadowProposal()
    {
        TrafficBatchProgressionShadowObserver observer = CreateObserver();
        observer.Observe(Tick(1, Observed("R1", Corridor[0], "R1")));

        observer.Observe(Tick(
            2,
            Observed("R1", Corridor[1], "OTHER")));

        TrafficBatchShadowSnapshot snapshot = observer.CaptureSnapshot();
        Assert.Equal(1, snapshot.DivergenceCount);
        Assert.Equal(1, snapshot.OwnerMismatchCount);
        Assert.Contains("TRAF owner=OTHER", snapshot.LastDivergence);
        Assert.Equal(
            Corridor[0],
            snapshot.Scopes.Single().Members.Single().CurrentCell);
    }

    [Fact]
    public void Shadow_TreatsUnconfiguredExitAsDivergenceWithoutThrowing()
    {
        TrafficBatchProgressionShadowObserver observer = CreateObserver();
        observer.Observe(Tick(1, Observed("R1", Corridor[0], "R1")));
        observer.Observe(Tick(2, Observed("R1", Corridor[1], "R1")));
        observer.Observe(Tick(3, Observed("R1", Corridor[2], "R1")));
        observer.Observe(Tick(4, Observed("R1", Corridor[3], "R1")));

        observer.Observe(Tick(
            5,
            Observed("R1", new GridPosition(3, 5), "R1")));

        TrafficBatchShadowSnapshot snapshot = observer.CaptureSnapshot();
        Assert.Equal(1, snapshot.DivergenceCount);
        Assert.Contains("TargetNotAllowed", snapshot.LastDivergence);
    }

    [Fact]
    public void FleetWithShadow_ProducesIdenticalProductionTrace()
    {
        (List<string> baseline,
            TrafficBatchShadowSnapshot noShadow) = RunFleet(observer: null);
        var observer = CreateObserver();
        (List<string> observed, TrafficBatchShadowSnapshot shadow) =
            RunFleet(observer);

        Assert.Equal(baseline, observed);
        Assert.Equal(0, noShadow.CommittedCount);
        Assert.True(shadow.CommittedCount > 0);
        Assert.True(shadow.ExitedCount > 0);
        Assert.Equal(0, shadow.DivergenceCount);
        Assert.Equal(0, shadow.OwnerMismatchCount);
    }

    [Fact]
    public void ThrowingShadow_IsIsolatedFromProductionStep()
    {
        var observer = new ThrowingObserver();
        using FleetSimulation fleet = CreateFleet(observer, out _);

        fleet.Step();

        Assert.Equal(1, fleet.TickCount);
        Assert.Equal(1, fleet.TrafficBatchShadowObserverFailureCount);
    }

    [Fact]
    public void TwoRobotFollowingTrace_IsUnchangedWithZeroShadowDivergence()
    {
        (List<string> baseline, _) = RunTwoRobotFleet(observer: null);
        var observer = new TrafficBatchProgressionShadowObserver(
            new[]
            {
                new TrafficBatchShadowDefinition(
                    "platoon",
                    Enumerable.Range(2, 6)
                        .Select(column => new GridPosition(2, column))
                        .ToArray(),
                    Enumerable.Range(2, 6)
                        .Select(column => new GridPosition(2, column))
                        .ToHashSet(),
                    new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
                    {
                        [new GridPosition(2, 7)] =
                            new HashSet<GridPosition>
                            {
                                new(2, 8),
                                new(3, 7),
                            },
                    }),
            });
        (List<string> observed, TrafficBatchShadowSnapshot shadow) =
            RunTwoRobotFleet(observer);

        Assert.Equal(baseline, observed);
        Assert.Equal(2, shadow.JoinedCount);
        Assert.True(shadow.CommittedCount > 0);
        Assert.Equal(0, shadow.DivergenceCount);
        Assert.Equal(0, shadow.OwnerMismatchCount);
    }

    private static (List<string> Trace, TrafficBatchShadowSnapshot Shadow)
        RunFleet(TrafficBatchProgressionShadowObserver? observer)
    {
        using FleetSimulation fleet = CreateFleet(observer, out AgvRobot robot);
        var trace = new List<string>();
        for (int tick = 0;
             tick < 1000
             && fleet.GetSnapshot().Robots.Single().State
                 != DispatchState.Arrived;
             tick++)
        {
            fleet.Step();
            AgvSnapshot snapshot =
                Assert.Single(fleet.GetSnapshot().Robots);
            trace.Add(
                $"{fleet.TickCount}|{snapshot.RobotId}|" +
                $"{snapshot.Cell}|{snapshot.State}|" +
                $"{snapshot.Pose.XMeters:R}|{snapshot.Pose.YMeters:R}|" +
                $"{snapshot.SpeedMps:R}|" +
                $"{fleet.Traffic.Revision}|" +
                $"{string.Join(",", fleet.Traffic.GetHeldCells(robot.RobotId))}");
        }
        Assert.Equal(
            DispatchState.Arrived,
            fleet.GetSnapshot().Robots.Single().State);
        return (
            trace,
            observer?.CaptureSnapshot()
                ?? new TrafficBatchShadowSnapshot(
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    null,
                    null,
                    Array.Empty<TrafficBatchShadowScopeSnapshot>()));
    }

    private static FleetSimulation CreateFleet(
        ITrafficBatchProgressionShadowObserver? observer,
        out AgvRobot robot)
    {
        var map = new GridMap(7, 8, 1.0);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            trafficBatchShadowObserver: observer);
        WorldPosition startCenter = map.GetCellCenter(new GridPosition(2, 0));
        robot = new AgvRobot(
            "R1",
            new Pose2D(
                startCenter.XMeters,
                startCenter.YMeters,
                0.0),
            3.0,
            6.0,
            360.0);
        fleet.AddRobot(robot);
        fleet.SetGoal("R1", new GridPosition(2, 6));
        return fleet;
    }

    private static (List<string> Trace, TrafficBatchShadowSnapshot Shadow)
        RunTwoRobotFleet(TrafficBatchProgressionShadowObserver? observer)
    {
        var map = new GridMap(7, 10, 1.0);
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            trafficScheduler: new AcyclicTrafficScheduler(int.MaxValue),
            trafficBatchShadowObserver: observer);
        foreach ((string id, int column) in new[]
                 {
                     ("R1", 0),
                     ("R2", 4),
                 })
        {
            WorldPosition center =
                map.GetCellCenter(new GridPosition(2, column));
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(
                    center.XMeters,
                    center.YMeters,
                    0.0),
                3.0,
                6.0,
                360.0));
            fleet.SetGoal(
                id,
                string.Equals(id, "R2", StringComparison.Ordinal)
                    ? new GridPosition(2, 8)
                    : new GridPosition(3, 7));
        }

        var trace = new List<string>();
        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            trace.Add(
                $"{fleet.TickCount}|{fleet.Traffic.Revision}|" +
                string.Join(";", snapshot.Robots.Select(robot =>
                    $"{robot.RobotId}:{robot.Cell}:{robot.State}:" +
                    $"{robot.Pose.XMeters:R}:{robot.SpeedMps:R}:" +
                    $"{string.Join(",", fleet.Traffic.GetHeldCells(robot.RobotId))}")));
        }
        return (
            trace,
            observer?.CaptureSnapshot()
                ?? new TrafficBatchShadowSnapshot(
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    0,
                    null,
                    null,
                    Array.Empty<TrafficBatchShadowScopeSnapshot>()));
    }

    private static TrafficBatchProgressionShadowObserver CreateObserver() =>
        new(new[]
        {
            new TrafficBatchShadowDefinition(
                "batch",
                Corridor,
                new HashSet<GridPosition> { Corridor[0] },
                new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
                {
                    [Corridor[^1]] =
                        new HashSet<GridPosition> { new(2, 6) },
                }),
        });

    private static TrafficBatchShadowTick Tick(
        long tick,
        params TrafficBatchObservedRobot[] robots) =>
        new(tick, robots);

    private static TrafficBatchObservedRobot Observed(
        string robotId,
        GridPosition cell,
        string? owner) =>
        new(robotId, cell, owner, HasValidCell: true);

    private sealed class ThrowingObserver :
        ITrafficBatchProgressionShadowObserver
    {
        public void Observe(TrafficBatchShadowTick tick) =>
            throw new InvalidOperationException("injected shadow failure");
    }
}
