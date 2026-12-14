using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0019 的有限任务优先级受害者策略实验。</summary>
public sealed class DeadlockVictimTaskPriorityExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void FixedScenarios_ComparePriorityAwareVictimPolicies()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, IDeadlockVictimPolicy? Policy)[]
        {
            ("longest-waiting", null),
            ("lowest-task-priority", new LowestTaskPriorityVictimPolicy()),
            (
                "priority-then-risk",
                new PriorityThenPostRetreatRiskPolicy()),
        };
        var records = new List<PriorityVictimRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            variant.Name,
                            variant.Policy));
                    }
                }
            }
        }

        foreach (PriorityVictimRun record in records)
        {
            output.WriteLine(
                $"TASK-VICTIM,{record.VenueId},{record.RobotCount}," +
                $"{record.TaskCount},{record.Seed},{record.Strategy}," +
                $"{record.Completed},{record.Failed},{record.Cancelled},{record.Pending}," +
                $"{record.HighCompleted},{record.HighP95Seconds?.ToString("0.###") ?? "NA"}," +
                $"{record.LowCompleted},{record.LowP95Seconds?.ToString("0.###") ?? "NA"}," +
                $"{record.WaitingTicks},{record.Recoveries},{record.AutoRetries}," +
                $"{record.DistanceMeters:0.###},{record.Requests},{record.Conflicts}");
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "lowest-task-priority",
                     "priority-then-risk",
                 })
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variant: group.Single(record => record.Strategy == strategy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            int highImproved = comparisons.Count(pair =>
                pair.Variant.HighCompleted > pair.Baseline.HighCompleted);
            int highRegressed = comparisons.Count(pair =>
                pair.Variant.HighCompleted < pair.Baseline.HighCompleted);
            int highTied = comparisons.Length - highImproved - highRegressed;
            output.WriteLine(
                $"TASK-VICTIM-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"highImproved={highImproved},highRegressed={highRegressed}," +
                $"highTied={highTied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineHigh={comparisons.Sum(pair => pair.Baseline.HighCompleted)}," +
                $"variantHigh={comparisons.Sum(pair => pair.Variant.HighCompleted)}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselinePending={comparisons.Sum(pair => pair.Baseline.Pending)}," +
                $"variantPending={comparisons.Sum(pair => pair.Variant.Pending)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineAutoRetries={comparisons.Sum(pair => pair.Baseline.AutoRetries)}," +
                $"variantAutoRetries={comparisons.Sum(pair => pair.Variant.AutoRetries)}," +
                $"baselineRequests={comparisons.Sum(pair => pair.Baseline.Requests)}," +
                $"variantRequests={comparisons.Sum(pair => pair.Variant.Requests)}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed ||
                             pair.Variant.HighCompleted < pair.Baseline.HighCompleted)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"TASK-VICTIM-REGRESSION,{strategy}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.HighCompleted}," +
                    $"{regression.Variant.HighCompleted}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.InRange(
                record.Completed + record.Failed + record.Cancelled + record.Pending,
                0,
                record.TaskCount);
        });

        PriorityVictimRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(8, robotCounts[0] * 2),
            seeds[0],
            "priority-then-risk",
            new PriorityThenPostRetreatRiskPolicy());
        PriorityVictimRun original = records.Single(record =>
            record.VenueId == venues[0].Id &&
            record.RobotCount == robotCounts[0] &&
            record.Seed == seeds[0] &&
            record.Strategy == "priority-then-risk");
        Assert.Equal(original, repeated);
    }

    private static PriorityVictimRun Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        string strategy,
        IDeadlockVictimPolicy? candidatePolicy)
    {
        const double stepSeconds = 0.05;
        SortingDispatcher? dispatcher = null;
        CountingVictimPolicy policy =
            candidatePolicy is IPostRetreatRiskAwareDeadlockVictimPolicy
                ? new PostRetreatRiskCountingVictimPolicy(candidatePolicy)
                : new CountingVictimPolicy(candidatePolicy);
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            FleetTuningOptions.EfficiencyFirst,
            deadlockVictimPolicy: policy,
            robotTaskPriority: robotId =>
                dispatcher?.GetAssignedTaskPriority(robotId) ?? 0);

        var occupied = new HashSet<GridPosition>();
        foreach (GridPosition cell in venue.StandbyCells.Take(robotCount))
        {
            occupied.Add(cell);
        }

        for (int i = 0; i < robotCount; i++)
        {
            GridPosition cell = i < venue.StandbyCells.Count
                ? venue.StandbyCells[i]
                : FindNextFree(venue.Map, occupied);
            occupied.Add(cell);
            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                2.0,
                90.0));
        }

        dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false));
        IReadOnlyList<Station> pickups = venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops = venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(seed);
        var tasks = new List<SortingTask>(taskCount);
        for (int i = 0; i < taskCount; i++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0,
                priority: i % 2 == 0 ? 100 : 10));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 4000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, stepSeconds, snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        double[] highCycles = Cycles(tasks, task => task.Priority >= 75);
        double[] lowCycles = Cycles(tasks, task => task.Priority <= 25);
        return new PriorityVictimRun(
            venue.Id,
            robotCount,
            taskCount,
            seed,
            strategy,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            tasks.Count(task => !task.IsTerminal),
            highCycles.Length,
            Percentile(highCycles, 0.95),
            lowCycles.Length,
            Percentile(lowCycles, 0.95),
            metrics.WaitingRobotTicks,
            fleet.DeadlockRecoveryCount,
            fleet.DeadlockAutoRetryCount,
            metrics.TotalDrivingDistanceMeters,
            policy.RequestCount,
            conflicts);
    }

    private static double[] Cycles(
        IEnumerable<SortingTask> tasks,
        Func<SortingTask, bool> predicate) =>
        tasks
            .Where(task => task.State == TaskState.Completed && predicate(task))
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();

    private static double? Percentile(double[] values, double percentile)
    {
        if (values.Length == 0)
        {
            return null;
        }

        double[] ordered = values.OrderBy(value => value).ToArray();
        int index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return ordered[Math.Clamp(index, 0, ordered.Length - 1)];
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

        throw new InvalidOperationException("地图没有足够空闲格。");
    }

    private sealed class LowestTaskPriorityVictimPolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.TaskPriority)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class PriorityThenPostRetreatRiskPolicy
        : IPostRetreatRiskAwareDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.TaskPriority)
                    .ThenBy(candidate => candidate.PostRetreatPlanningFailed)
                    .ThenBy(candidate => candidate.PostRetreatPathOverlapCells)
                    .ThenBy(candidate => candidate.PostRetreatReentryPressure)
                    .ThenBy(candidate => candidate.PostRetreatPathCost)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private class CountingVictimPolicy(
        IDeadlockVictimPolicy? candidatePolicy = null)
        : IDeadlockVictimPolicy
    {
        public int RequestCount { get; private set; }

        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request)
        {
            RequestCount++;
            return candidatePolicy is null
                ? DeadlockRecoveryPolicy.SelectVictim(
                    request.Candidates,
                    request.Rule,
                    request.Random)
                : candidatePolicy.SelectVictim(request);
        }
    }

    private sealed class PostRetreatRiskCountingVictimPolicy(
        IDeadlockVictimPolicy candidatePolicy)
        : CountingVictimPolicy(candidatePolicy),
          IPostRetreatRiskAwareDeadlockVictimPolicy
    {
    }

    private sealed record PriorityVictimRun(
        string VenueId,
        int RobotCount,
        int TaskCount,
        int Seed,
        string Strategy,
        int Completed,
        int Failed,
        int Cancelled,
        int Pending,
        int HighCompleted,
        double? HighP95Seconds,
        int LowCompleted,
        double? LowP95Seconds,
        long WaitingTicks,
        int Recoveries,
        int AutoRetries,
        double DistanceMeters,
        int Requests,
        int Conflicts);
}
