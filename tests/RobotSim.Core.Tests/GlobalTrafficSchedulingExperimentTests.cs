using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public class GlobalTrafficSchedulingExperimentTests
{
    private readonly ITestOutputHelper _output;

    public GlobalTrafficSchedulingExperimentTests(
        ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void BottleneckScheduler_CompareSequentialBaseline()
    {
        string[] venueIds =
        {
            "sorting-center",
            "gateway",
            "rack-aisle",
            "loop",
        };
        int[] robotCounts = { 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, Func<ITrafficScheduler> Create)[]
        {
            (
                "sequential",
                () => new SequentialTrafficScheduler()),
            (
                "bottleneck",
                () => new BottleneckAwareTrafficScheduler()),
            (
                "priority-order",
                () => new PriorityOrderTrafficScheduler()),
            (
                "shortest-remaining",
                () => new OrderingOnlyScheduler(
                    OrderingRule.ShortestRemaining)),
            (
                "longest-remaining",
                () => new OrderingOnlyScheduler(
                    OrderingRule.LongestRemaining)),
            (
                "priority-shortest",
                () => new OrderingOnlyScheduler(
                    OrderingRule.PriorityThenShortest)),
            (
                "wait-shortest",
                () => new OrderingOnlyScheduler(
                    OrderingRule.WaitThenShortest)),
            (
                "route-safe-0-5",
                () => new LoadBalancedTrafficScheduler(
                    3.0,
                    maximumDetourSeconds: 0.0,
                    minimumOverlapReductionCells: 5)),
            (
                "route-safe-0.5-5",
                () => new LoadBalancedTrafficScheduler(
                    3.0,
                    maximumDetourSeconds: 0.5,
                    minimumOverlapReductionCells: 5)),
            (
                "route-safe-1-5",
                () => new LoadBalancedTrafficScheduler(
                    3.0,
                    maximumDetourSeconds: 1.0,
                    minimumOverlapReductionCells: 5)),
            (
                "route-safe-2-5",
                () => new LoadBalancedTrafficScheduler(
                    3.0,
                    maximumDetourSeconds: 2.0,
                    minimumOverlapReductionCells: 5)),
        };
        var records = new List<RunRecord>();

        foreach (string venueId in venueIds)
        {
            ShowcaseVenue venue =
                ShowcaseVenue.FindByIdOrFirst(venueId);
            foreach (int robotCount in robotCounts)
            {
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        RunRecord record = Run(
                            venue,
                            seed,
                            robotCount,
                            robotCount * 2,
                            tickLimit: 4000,
                            variant.Name,
                            variant.Create());
                        records.Add(record);
                        _output.WriteLine(
                            $"GLOBAL-TRAF,{record.VenueId}," +
                            $"{record.RobotCount},{record.Seed}," +
                            $"{record.Variant},{record.Completed}," +
                            $"{record.Failed},{record.WaitingTicks}," +
                            $"{record.DistanceMeters:0.000}," +
                            $"{record.TurnDegrees:0.000}," +
                            $"{record.DeferredDecisionCount}," +
                            $"{record.DeferredRobotTicks}," +
                            $"{record.Conflicts}");
                    }
                }
            }
        }

        foreach (var group in records
                     .GroupBy(record =>
                         (record.VenueId, record.RobotCount, record.Seed))
                     .OrderBy(group => group.Key.VenueId,
                         StringComparer.Ordinal)
                     .ThenBy(group => group.Key.RobotCount)
                     .ThenBy(group => group.Key.Seed))
        {
            RunRecord sequential = group.Single(record =>
                record.Variant == "sequential");
            RunRecord bottleneck = group.Single(record =>
                record.Variant == "bottleneck");
            RunRecord priority = group.Single(record =>
                record.Variant == "priority-order");
            int direction = bottleneck.Completed.CompareTo(
                sequential.Completed);
            _output.WriteLine(
                $"GLOBAL-PAIR,{group.Key.VenueId}," +
                $"{group.Key.RobotCount},{group.Key.Seed}," +
                $"completedDelta={bottleneck.Completed - sequential.Completed}," +
                $"direction={direction}," +
                $"waitingDelta={bottleneck.WaitingTicks - sequential.WaitingTicks}," +
                $"distanceDelta={bottleneck.DistanceMeters - sequential.DistanceMeters:0.000}," +
                $"priorityCompletedDelta={priority.Completed - sequential.Completed}," +
                $"priorityWaitingDelta={priority.WaitingTicks - sequential.WaitingTicks}");
        }

        foreach (string variant in variants
                     .Select(item => item.Name)
                     .Where(name => name != "sequential"))
        {
            int improved = 0;
            int regressed = 0;
            int tied = 0;
            int completedDelta = 0;
            long waitingDelta = 0;
            foreach (var group in records.GroupBy(record =>
                         (record.VenueId, record.RobotCount, record.Seed)))
            {
                RunRecord baseline = group.Single(record =>
                    record.Variant == "sequential");
                RunRecord candidate = group.Single(record =>
                    record.Variant == variant);
                int delta = candidate.Completed - baseline.Completed;
                completedDelta += delta;
                waitingDelta +=
                    candidate.WaitingTicks - baseline.WaitingTicks;
                if (delta > 0)
                {
                    improved++;
                }
                else if (delta < 0)
                {
                    regressed++;
                }
                else
                {
                    tied++;
                }
            }

            _output.WriteLine(
                $"GLOBAL-SUMMARY,{variant},improved={improved}," +
                $"regressed={regressed},tied={tied}," +
                $"completedDelta={completedDelta}," +
                $"waitingDelta={waitingDelta}");
        }

        Assert.Equal(
            venueIds.Length *
            robotCounts.Length *
            seeds.Length *
            variants.Length,
            records.Count);
        Assert.All(
            records,
            record => Assert.Equal(0, record.Conflicts));
    }

    private static RunRecord Run(
        ShowcaseVenue venue,
        int seed,
        int robotCount,
        int taskCount,
        int tickLimit,
        string variant,
        ITrafficScheduler scheduler)
    {
        const double stepSeconds = 0.05;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            FleetTuningOptions.IntersectionAwareFallback,
            trafficScheduler: scheduler);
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
        var random = new Random(seed);
        var tasks = new List<SortingTask>(taskCount);
        for (int index = 0; index < taskCount; index++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < tickLimit; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                stepSeconds,
                snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        return new RunRecord(
            venue.Id,
            seed,
            robotCount,
            variant,
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            tasks.Count(task =>
                task.State == TaskState.Cancelled),
            metrics.WaitingRobotTicks,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalTurnDegrees,
            metrics.TrafficSchedulingDeferredCount,
            metrics.TrafficSchedulingDeferredRobotTicks,
            conflicts);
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

    private sealed record RunRecord(
        string VenueId,
        int Seed,
        int RobotCount,
        string Variant,
        int Completed,
        int Failed,
        int Cancelled,
        long WaitingTicks,
        double DistanceMeters,
        double TurnDegrees,
        int DeferredDecisionCount,
        long DeferredRobotTicks,
        int Conflicts);

    private enum OrderingRule
    {
        ShortestRemaining,
        LongestRemaining,
        PriorityThenShortest,
        WaitThenShortest,
    }

    private sealed class OrderingOnlyScheduler
        : ITrafficScheduler,
          ITrafficSchedulerIdentity
    {
        private readonly OrderingRule _rule;

        public OrderingOnlyScheduler(OrderingRule rule)
        {
            _rule = rule;
        }

        public string PolicyId => $"test-{_rule}";

        public TrafficSchedulingPlan Schedule(
            TrafficSchedulingRequest request)
        {
            TrafficSchedulingDecision[] active = request.Robots
                .Where(robot =>
                    !robot.IsTrafficDecisionCandidate ||
                    robot.IsTrafficDecisionCandidate &&
                    !robot.NeedsReservationRequest &&
                    robot.HasActivePath)
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .Select(robot => new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    "active"))
                .ToArray();
            IEnumerable<TrafficSchedulingRobotContext> claims =
                request.Robots.Where(robot =>
                    robot.IsTrafficDecisionCandidate &&
                    robot.NeedsReservationRequest);
            claims = _rule switch
            {
                OrderingRule.ShortestRemaining => claims
                    .OrderBy(robot => robot.RemainingPathCellCount)
                    .ThenBy(robot => robot.RobotId, StringComparer.Ordinal),
                OrderingRule.LongestRemaining => claims
                    .OrderByDescending(robot =>
                        robot.RemainingPathCellCount)
                    .ThenBy(robot => robot.RobotId, StringComparer.Ordinal),
                OrderingRule.PriorityThenShortest => claims
                    .OrderByDescending(robot => robot.TaskPriority)
                    .ThenBy(robot => robot.RemainingPathCellCount)
                    .ThenBy(robot => robot.RobotId, StringComparer.Ordinal),
                OrderingRule.WaitThenShortest => claims
                    .OrderByDescending(robot =>
                        robot.SchedulingWaitSinceTick >= 0
                            ? request.Tick -
                              robot.SchedulingWaitSinceTick
                            : 0)
                    .ThenBy(robot => robot.RemainingPathCellCount)
                    .ThenBy(robot => robot.RobotId, StringComparer.Ordinal),
                _ => throw new ArgumentOutOfRangeException(),
            };
            TrafficSchedulingDecision[] orderedClaims = claims
                .Select(robot => new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    _rule.ToString()))
                .ToArray();
            TrafficSchedulingDecision[] preparing = request.Robots
                .Where(robot =>
                    robot.IsTrafficDecisionCandidate &&
                    !robot.NeedsReservationRequest &&
                    !robot.HasActivePath)
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .Select(robot => new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.DeferReservation,
                    "path-not-ready"))
                .ToArray();
            return new TrafficSchedulingPlan(
                active.Concat(orderedClaims).Concat(preparing).ToArray());
        }
    }
}
