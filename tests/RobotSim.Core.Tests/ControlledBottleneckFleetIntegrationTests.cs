using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class ControlledBottleneckFleetIntegrationTests
{
    [Fact]
    public void RetainedAtomicEpoch_StopInsideReleasesExitButKeepsCurrentCell()
    {
        (FleetSimulation fleet, AtomicEpochBottleneckTrafficScheduler scheduler) =
            CreateRetainedFleet(out GridPosition exit);
        using (fleet)
        {
            AgvSnapshot inside = AdvanceUntilInside(
                fleet,
                scheduler);
            Assert.Contains(exit, inside.ReservedPath!);

            fleet.StopRobot("F1");

            FleetSnapshot stopped = fleet.GetSnapshot();
            AgvSnapshot robot = Assert.Single(stopped.Robots);
            Assert.Equal(
                new[] { robot.Cell },
                robot.ReservedPath);
            Assert.Equal(DispatchState.Idle, robot.State);
            Assert.Empty(
                new InvariantSupervisor().Check(stopped));
        }
    }

    [Fact]
    public void RetainedAtomicEpoch_ReplanInsideShrinksToCurrentBeforeContractExit()
    {
        (FleetSimulation fleet, AtomicEpochBottleneckTrafficScheduler scheduler) =
            CreateRetainedFleet(out GridPosition exit);
        using (fleet)
        {
            AgvSnapshot inside = AdvanceUntilInside(
                fleet,
                scheduler);
            Assert.Contains(exit, inside.ReservedPath!);

            fleet.SetGoal("F1", inside.Cell);

            FleetSnapshot replanned = fleet.GetSnapshot();
            AgvSnapshot robot = Assert.Single(replanned.Robots);
            Assert.Equal(
                new[] { robot.Cell },
                robot.ReservedPath);
            Assert.Equal(inside.Cell, robot.Cell);
            Assert.Empty(
                new InvariantSupervisor().Check(replanned));
        }
    }

    [Fact]
    public void RetainedAtomicEpoch_KeepsExitAcrossRollingExecutionWindow()
    {
        var map = new GridMap(7, 7, 1.0);
        var holding = new GridPosition(3, 1);
        var exit = new GridPosition(3, 5);
        var scheduler = new AtomicEpochBottleneckTrafficScheduler(
            new[]
            {
                new GridPosition(3, 2),
                new GridPosition(3, 3),
                new GridPosition(3, 4),
            },
            new HashSet<GridPosition> { holding },
            retainExitReservation: true);
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            robotTaskPresence: _ => true,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficScheduler: scheduler);
        AddRobot(
            fleet,
            map,
            "F1",
            new GridPosition(3, 0),
            0.0);
        fleet.SetGoal("F1", exit);
        var supervisor = new InvariantSupervisor();
        AgvSnapshot? inside = null;
        int conflicts = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            conflicts += supervisor.Check(snapshot).Count;
            AgvSnapshot robot = Assert.Single(snapshot.Robots);
            if (robot.Cell.Column is >= 2 and <= 4)
            {
                inside = robot;
                break;
            }
        }

        Assert.NotNull(inside);
        Assert.Equal(1, scheduler.RetainedAdmissionCount);
        Assert.Contains(exit, inside.Value.ReservedPath!);
        Assert.Equal(0, conflicts);
    }

    [Fact]
    public void AtomicEpoch_RevokesExpiredUnenteredMemberAtFleetBoundary()
    {
        var map = new GridMap(7, 7, 1.0);
        var holding = new GridPosition(3, 1);
        var scheduler = new AtomicEpochBottleneckTrafficScheduler(
            new[]
            {
                new GridPosition(3, 2),
                new GridPosition(3, 3),
                new GridPosition(3, 4),
            },
            new HashSet<GridPosition> { holding },
            new EpochBottleneckOptions(
                EpochTicks: 20,
                MaxVehiclesPerEpoch: 1,
                UnenteredAdmissionTimeoutTicks: 20));
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            robotTaskPresence: _ => true,
            trafficScheduler: scheduler);
        AddRobot(
            fleet,
            map,
            "F1",
            new GridPosition(3, 0),
            0.0,
            maxSpeedMps: 1.0,
            accelerationMps2: 0.05);
        fleet.SetGoal("F1", new GridPosition(3, 5));

        for (int tick = 0;
             tick < 3000 && scheduler.AdmittedCount == 0;
             tick++)
        {
            fleet.Step();
        }
        Assert.Equal(1, scheduler.AdmittedCount);

        for (int tick = 0;
             tick < 60
             && scheduler.RevokedExpiredUnenteredCount == 0;
             tick++)
        {
            fleet.Step();
        }

        AgvSnapshot robot = Assert.Single(
            fleet.GetSnapshot().Robots);
        IReadOnlyList<InvariantViolation> violations =
            new InvariantSupervisor().Check(
                fleet.GetSnapshot());
        Assert.Equal(
            1,
            scheduler.RevokedExpiredUnenteredCount);
        Assert.Equal(0, scheduler.CaptureSnapshot().AdmittedInside);
        Assert.Equal(holding, robot.Cell);
        Assert.Equal(
            new[] { holding },
            robot.ReservedPath);
        Assert.Equal(
            DispatchState.AwaitingReservation,
            robot.State);
        Assert.Empty(violations);
    }

    [Fact]
    public void OppositeRobots_CrossControlledCorridorWithoutSimultaneousEntry()
    {
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < 7; row++)
        {
            obstacles.Add(new GridPosition(row, 2));
            obstacles.Add(new GridPosition(row, 4));
        }
        obstacles.Remove(new GridPosition(0, 2));
        obstacles.Remove(new GridPosition(1, 2));
        obstacles.Remove(new GridPosition(5, 4));
        obstacles.Remove(new GridPosition(6, 4));
        var map = new GridMap(7, 7, 1.0, obstacles);
        var inner = new CorridorAdmissionTrafficScheduler(
            Enumerable.Range(1, 5)
                .Select(row => new GridPosition(row, 3))
                .ToArray(),
            maxVehiclesInside: 1);
        var scheduler = new ControlledBottleneckTrafficScheduler(
            inner,
            new Dictionary<
                GridPosition,
                BottleneckAppointmentDirection>
            {
                [new GridPosition(1, 2)] =
                    BottleneckAppointmentDirection.Forward,
                [new GridPosition(5, 4)] =
                    BottleneckAppointmentDirection.Reverse,
            },
            new BottleneckAppointmentOptions(
                SlotTicks: 10,
                SlotsPerDirectionTurn: 1,
                MaxPendingPerDirection: 4,
                MissCooldownTicks: 5));
        using var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            robotTaskPresence: _ => true,
            trafficScheduler: scheduler);
        AddRobot(fleet, map, "F", new GridPosition(1, 1), 0.0);
        AddRobot(fleet, map, "R", new GridPosition(5, 5), Math.PI);
        fleet.SetGoal("F", new GridPosition(6, 5));
        fleet.SetGoal("R", new GridPosition(0, 1));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        int ticks = 0;
        for (; ticks < 4000; ticks++)
        {
            fleet.Step();
            conflicts += supervisor.Check(
                fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        ControlledBottleneckRuntimeSnapshot bottleneck =
            scheduler.CaptureSnapshot();
        Assert.Equal(0, conflicts);
        Assert.True(
            ticks < 4000,
            $"ticks={ticks}; bottleneck={bottleneck}; " +
            $"robots={string.Join(",", final.Robots.Select(robot => $"{robot.RobotId}:{robot.State}@{robot.Cell}"))}");
        Assert.All(
            final.Robots,
            robot => Assert.Equal(
                DispatchState.Arrived,
                robot.State));
        Assert.Equal(2, bottleneck.PermittedCount);
        Assert.Equal(0, bottleneck.ExpiredCount);
        Assert.True(bottleneck.DirectionSwitchCount >= 1);
        Assert.Equal(0, bottleneck.PendingCount);
        Assert.Equal(0, bottleneck.ScheduledCount);
    }

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string robotId,
        GridPosition cell,
        double heading,
        double maxSpeedMps = 3.0,
        double accelerationMps2 = 6.0)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            robotId,
            new Pose2D(
                center.XMeters,
                center.YMeters,
                heading),
            maxSpeedMps,
            accelerationMps2,
            360.0));
    }

    private static (
        FleetSimulation Fleet,
        AtomicEpochBottleneckTrafficScheduler Scheduler)
        CreateRetainedFleet(out GridPosition exit)
    {
        var map = new GridMap(7, 7, 1.0);
        var holding = new GridPosition(3, 1);
        exit = new GridPosition(3, 5);
        var scheduler = new AtomicEpochBottleneckTrafficScheduler(
            new[]
            {
                new GridPosition(3, 2),
                new GridPosition(3, 3),
                new GridPosition(3, 4),
            },
            new HashSet<GridPosition> { holding },
            retainExitReservation: true);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            robotTaskPresence: _ => true,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficScheduler: scheduler);
        AddRobot(
            fleet,
            map,
            "F1",
            new GridPosition(3, 0),
            0.0);
        fleet.SetGoal("F1", exit);
        return (fleet, scheduler);
    }

    private static AgvSnapshot AdvanceUntilInside(
        FleetSimulation fleet,
        AtomicEpochBottleneckTrafficScheduler scheduler)
    {
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            AgvSnapshot robot = Assert.Single(
                fleet.GetSnapshot().Robots);
            if (robot.Cell.Column is >= 2 and <= 4)
            {
                Assert.Equal(1, scheduler.RetainedAdmissionCount);
                return robot;
            }
        }
        throw new Xunit.Sdk.XunitException(
            "机器人未进入强保留控制域。");
    }
}
