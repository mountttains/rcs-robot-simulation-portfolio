using RobotSim.Core.Map;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class TrafficSchedulingTests
{
    [Fact]
    public void BottleneckScheduler_DefersLowerPriorityOverlappingClaim()
    {
        var scheduler = new BottleneckAwareTrafficScheduler();
        var request = new TrafficSchedulingRequest(
            tick: 20,
            new[]
            {
                Robot(
                    "R01",
                    new GridPosition(1, 1),
                    segment: new[]
                    {
                        new GridPosition(1, 1),
                        new GridPosition(1, 2),
                    },
                    waitingSince: 5),
                Robot(
                    "R02",
                    new GridPosition(2, 1),
                    segment: new[]
                    {
                        new GridPosition(2, 1),
                        new GridPosition(2, 2),
                        new GridPosition(1, 2),
                    },
                    waitingSince: 10),
            });

        TrafficSchedulingPlan plan = scheduler.Schedule(request);
        TrafficSchedulingPlan repeated = scheduler.Schedule(request);

        Assert.Equal(
            new[] { "R01", "R02" },
            plan.Decisions.Select(decision => decision.RobotId));
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            plan.Decisions[0].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            plan.Decisions[1].Action);
        Assert.Equal(
            plan.Decisions,
            repeated.Decisions);
    }

    [Fact]
    public void BottleneckScheduler_AllowsNonOverlappingClaims()
    {
        var scheduler = new BottleneckAwareTrafficScheduler();
        var request = new TrafficSchedulingRequest(
            tick: 10,
            new[]
            {
                Robot(
                    "R01",
                    new GridPosition(1, 1),
                    segment: new[]
                    {
                        new GridPosition(1, 1),
                        new GridPosition(1, 2),
                    }),
                Robot(
                    "R02",
                    new GridPosition(5, 5),
                    segment: new[]
                    {
                        new GridPosition(5, 5),
                        new GridPosition(5, 6),
                    }),
            });

        TrafficSchedulingPlan plan = scheduler.Schedule(request);

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
    }

    [Fact]
    public void BottleneckScheduler_DefersOnlyWhenPathIsNotReady()
    {
        var scheduler = new BottleneckAwareTrafficScheduler();
        var request = new TrafficSchedulingRequest(
            tick: 7,
            new[]
            {
                Robot(
                    "R01",
                    new GridPosition(1, 1),
                    segment: null,
                    hasActivePath: false),
                Robot(
                    "R02",
                    new GridPosition(2, 2),
                    segment: null,
                    hasActivePath: true),
            });

        TrafficSchedulingPlan plan = scheduler.Schedule(request);
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R02"].Action);
    }

    [Fact]
    public void Plan_RejectsMissingRobotDecision()
    {
        TrafficSchedulingRobotContext robot = Robot(
            "R01",
            new GridPosition(1, 1),
            segment: null,
            hasActivePath: false);
        var request = new TrafficSchedulingRequest(
            tick: 1,
            new[] { robot });
        var plan = new TrafficSchedulingPlan(
            Array.Empty<TrafficSchedulingDecision>());

        Assert.Throws<InvalidOperationException>(
            () => plan.ValidateFor(request));
    }

    [Fact]
    public void LoadBalancedScheduler_SelectsRouteThatReducesFleetOverlap()
    {
        var scheduler = new LoadBalancedTrafficScheduler(
            conflictPenaltySecondsPerOverlapCell: 3.0,
            maximumDetourSeconds: 2.0,
            minimumOverlapReductionCells: 2);
        var request = new TrafficSchedulingRequest(
            tick: 10,
            new[]
            {
                RobotWithPaths(
                    "R01",
                    new GridPosition(5, 1),
                    new GridPosition[]
                    {
                        new(5, 1),
                        new(5, 2),
                        new(5, 3),
                        new(5, 4),
                    }),
                RobotWithPaths(
                    "R02",
                    new GridPosition(6, 1),
                    new GridPosition[]
                    {
                        new(6, 1),
                        new(5, 2),
                        new(5, 3),
                        new(5, 4),
                    },
                    plainSeconds: 4.0,
                    balancedCells: new GridPosition[]
                    {
                        new(6, 1),
                        new(7, 1),
                        new(7, 2),
                        new(7, 3),
                        new(7, 4),
                        new(5, 4),
                    },
                    balancedSeconds: 5.5),
            });

        TrafficSchedulingPlan plan = scheduler.Schedule(request);
        TrafficSchedulingDecision decision = plan.Decisions.Single(item =>
            item.RobotId == "R02");

        Assert.Equal(1, decision.SelectedRouteIndex);
        Assert.Equal(TrafficSchedulingAction.Proceed, decision.Action);
    }

    [Fact]
    public void SequentialScheduler_PreservesFirstCandidate()
    {
        var request = new TrafficSchedulingRequest(
            tick: 10,
            new[]
            {
                RobotWithPaths(
                    "R01",
                    new GridPosition(1, 1),
                    new GridPosition[]
                    {
                        new(1, 1),
                        new(1, 2),
                    },
                    balancedCells: new GridPosition[]
                    {
                        new(1, 1),
                        new(2, 1),
                        new(2, 2),
                    }),
            });

        TrafficSchedulingDecision decision =
            new SequentialTrafficScheduler()
                .Schedule(request)
                .Decisions
                .Single();

        Assert.Equal(0, decision.SelectedRouteIndex);
    }

    [Fact]
    public void Fleet_GlobalDeferPlansPathWithoutAddingReservation()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var start = new GridPosition(5, 5);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            trafficScheduler: new AlwaysDeferTrafficScheduler());
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            2.0,
            4.0,
            90.0));
        fleet.SetGoal("R01", new GridPosition(5, 9));

        fleet.Step();

        Assert.Equal(
            new[] { start },
            fleet.Traffic.GetHeldCells("R01"));
        AgvSnapshot snapshot = Assert.Single(
            fleet.GetSnapshot().Robots);
        Assert.Equal(DispatchState.AwaitingReservation, snapshot.State);
        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        Assert.Equal(1, metrics.TrafficSchedulingDeferredCount);
        Assert.Equal(1, metrics.TrafficSchedulingDeferredRobotTicks);
        Assert.Equal(
            nameof(AlwaysDeferTrafficScheduler),
            fleet.TrafficSchedulerPolicyId);
    }

    [Fact]
    public void Fleet_RouteAllocatingScheduler_InstallsSelectedCandidate()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var start = new GridPosition(5, 5);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            trafficScheduler: new FirstRouteTrafficScheduler());
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            2.0,
            4.0,
            90.0));
        fleet.SetGoal("R01", new GridPosition(5, 9));

        fleet.Step();

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        Assert.True(metrics.TrafficRouteCandidatePlanningCount >= 1);
        Assert.Equal(1, metrics.TrafficRouteAllocatedCount);
        Assert.NotEqual(
            DispatchState.AwaitingReservation,
            fleet.GetSnapshot().Robots[0].State);
    }

    [Fact]
    public void SortingCenter_GlobalScheduler_MaintainsFleetInvariants()
    {
        ShowcaseVenue venue =
            ShowcaseVenue.FindByIdOrFirst("sorting-center");
        int robotCount = 5;
        const double stepSeconds = 0.05;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            FleetTuningOptions.IntersectionAwareFallback);
        var occupied = new HashSet<GridPosition>();
        for (int index = 0; index < robotCount; index++)
        {
            GridPosition cell = index < venue.StandbyCells.Count
                ? venue.StandbyCells[index]
                : FindNextFree(venue.Map, occupied);
            occupied.Add(cell);
            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{index + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                accelerationMps2: 2.0,
                angularSpeedDegPerSec: 90.0));
        }

        var dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false));
        IReadOnlyList<Station> pickups =
            venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(20261201);
        for (int index = 0; index < robotCount * 2; index++)
        {
            dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0);
        }

        var supervisor = new InvariantSupervisor();
        for (int tick = 0; tick < 4000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                stepSeconds,
                snapshot.SimulatedSeconds);
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(snapshot);
            Assert.True(
                violations.Count == 0,
                $"tick={snapshot.TickCount} " +
                string.Join(
                    " | ",
                    violations.Select(violation =>
                        $"{violation.Code}: {violation.Message}")));
        }
    }

    private static TrafficSchedulingRobotContext Robot(
        string robotId,
        GridPosition currentCell,
        IReadOnlyList<GridPosition>? segment,
        bool hasActivePath = true,
        long waitingSince = -1) =>
        new(
            robotId,
            currentCell,
            isTrafficDecisionCandidate: true,
            hasActivePath,
            needsReservationRequest: segment is not null,
            segment,
            new[] { currentCell },
            waitingSince,
            taskPriority: 0,
            remainingPathCellCount: 4);

    private static TrafficSchedulingRobotContext RobotWithPaths(
        string robotId,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> remainingPath,
        double plainSeconds = 4.0,
        IReadOnlyList<GridPosition>? balancedCells = null,
        double balancedSeconds = 5.0)
    {
        var candidates = new List<TrafficRouteCandidate>
        {
            new(
                "plain",
                "test",
                remainingPath,
                turnCount: 0,
                estimatedTravelSeconds: plainSeconds),
        };
        if (balancedCells is not null)
        {
            candidates.Add(new TrafficRouteCandidate(
                "load-balanced",
                "test",
                balancedCells,
                turnCount: 0,
                estimatedTravelSeconds: balancedSeconds));
        }

        return new TrafficSchedulingRobotContext(
            robotId,
            currentCell,
            isTrafficDecisionCandidate: true,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { currentCell },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: candidates[0].Cells.Count - 1,
            routeCandidates: candidates);
    }

    private static GridPosition FindNextFree(
        GridMap map,
        HashSet<GridPosition> occupied)
    {
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell) && !occupied.Contains(cell))
                {
                    return cell;
                }
            }
        }

        throw new InvalidOperationException(
            "场景中没有可用的机器人起始格。");
    }

    private sealed class AlwaysDeferTrafficScheduler
        : ITrafficScheduler,
          ITrafficSchedulerIdentity
    {
        public string PolicyId => nameof(AlwaysDeferTrafficScheduler);

        public TrafficSchedulingPlan Schedule(
            TrafficSchedulingRequest request) =>
            new(request.Robots
                .Select(robot => new TrafficSchedulingDecision(
                    robot.RobotId,
                    robot.IsTrafficDecisionCandidate
                        ? TrafficSchedulingAction.DeferReservation
                        : TrafficSchedulingAction.Proceed,
                    robot.IsTrafficDecisionCandidate
                        ? "test-defer"
                        : "test-pass"))
                .ToArray());
    }

    private sealed class FirstRouteTrafficScheduler
        : ITrafficScheduler,
          ITrafficSchedulerIdentity
    {
        public string PolicyId => nameof(FirstRouteTrafficScheduler);

        public bool AllocatesRoutes => true;

        public TrafficSchedulingPlan Schedule(
            TrafficSchedulingRequest request) =>
            new(request.Robots
                .Select(robot => new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "test-route",
                    robot.RouteCandidates.Count > 0 ? 0 : -1))
                .ToArray());
    }
}
