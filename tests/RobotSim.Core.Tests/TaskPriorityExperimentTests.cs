using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// 任务优先级策略的有限确定性对照实验。只改变优先级策略，其余输入保持一致。
/// </summary>
public sealed class TaskPriorityExperimentTests(ITestOutputHelper output)
{
    [Fact]
    public void FixedScenarios_CompareFifoAndHighestPriorityCandidates()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var records = new List<PriorityRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            new FifoTaskPriorityPolicy(),
                            "fifo"));
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            new HighestPriorityThenFifoTaskPriorityPolicy(),
                            "highest"));
                    }
                }
            }
        }

        foreach (PriorityRun record in records)
        {
            output.WriteLine(
                $"PRIORITY,{record.VenueId},{record.RobotCount},{record.TaskCount},{record.TaskFlow},{record.Seed}," +
                $"{record.Policy},{record.Completed},{record.Failed},{record.Cancelled}," +
                $"{record.HighPriorityCompleted}," +
                $"{record.HighPriorityP95Seconds?.ToString("0.###") ?? "NA"}," +
                $"{record.LowPriorityCompleted}," +
                $"{record.LowPriorityP95Seconds?.ToString("0.###") ?? "NA"}," +
                $"{record.DistanceMeters:0.###},{record.WaitingTicks},{record.Conflicts}");
        }

        var comparisons = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskFlow,
                record.Seed))
            .Select(group => (
                Fifo: group.Single(record => record.Policy == "fifo"),
                Highest: group.Single(record => record.Policy == "highest")))
            .ToArray();

        int improvedOverall = comparisons.Count(pair => pair.Highest.Completed > pair.Fifo.Completed);
        int regressedOverall = comparisons.Count(pair => pair.Highest.Completed < pair.Fifo.Completed);
        int tiedOverall = comparisons.Count(pair => pair.Highest.Completed == pair.Fifo.Completed);
        var latencyPairs = comparisons
            .Where(pair =>
                pair.Fifo.HighPriorityP95Seconds is not null &&
                pair.Highest.HighPriorityP95Seconds is not null)
            .ToArray();
        int improvedHighLatency = latencyPairs.Count(pair =>
            pair.Highest.HighPriorityP95Seconds < pair.Fifo.HighPriorityP95Seconds);
        int regressedHighLatency = latencyPairs.Count(pair =>
            pair.Highest.HighPriorityP95Seconds > pair.Fifo.HighPriorityP95Seconds);
        int tiedHighLatency = latencyPairs.Length - improvedHighLatency - regressedHighLatency;

        output.WriteLine(
            $"PRIORITY-SUMMARY,pairs={comparisons.Length},overallImproved={improvedOverall}," +
            $"overallRegressed={regressedOverall},overallTied={tiedOverall}," +
            $"latencyPairs={latencyPairs.Length},highLatencyImproved={improvedHighLatency}," +
            $"highLatencyRegressed={regressedHighLatency},highLatencyTied={tiedHighLatency}," +
            $"fifoCompleted={comparisons.Average(pair => pair.Fifo.Completed):0.###}," +
            $"highestCompleted={comparisons.Average(pair => pair.Highest.Completed):0.###}," +
            $"fifoHighP95={Average(latencyPairs.Select(pair => pair.Fifo.HighPriorityP95Seconds))?.ToString("0.###") ?? "NA"}," +
            $"highestHighP95={Average(latencyPairs.Select(pair => pair.Highest.HighPriorityP95Seconds))?.ToString("0.###") ?? "NA"}");

        foreach (var regression in comparisons
                     .Where(pair => pair.Highest.Completed < pair.Fifo.Completed)
                     .OrderBy(pair => pair.Fifo.VenueId, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Fifo.RobotCount)
                     .ThenBy(pair => pair.Fifo.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Fifo.Seed))
        {
            output.WriteLine(
                $"PRIORITY-REGRESSION,{regression.Fifo.VenueId}," +
                $"{regression.Fifo.RobotCount},{regression.Fifo.TaskFlow}," +
                $"{regression.Fifo.Seed},{regression.Fifo.Completed}," +
                $"{regression.Highest.Completed},{regression.Fifo.WaitingTicks}," +
                $"{regression.Highest.WaitingTicks}");
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * 2,
            records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.InRange(record.Completed + record.Failed + record.Cancelled, 0, record.TaskCount);
        });

        PriorityRun repeated = Run(
            venues[0],
            robotCounts[0],
            taskCount: Math.Min(8, robotCounts[0] * 2),
            taskFlow: "light",
            seeds[0],
            new HighestPriorityThenFifoTaskPriorityPolicy(),
            "highest");
        Assert.Equal(
            records.Single(record =>
                record.VenueId == venues[0].Id &&
                record.RobotCount == robotCounts[0] &&
                record.TaskFlow == "light" &&
                record.Seed == seeds[0] &&
                record.Policy == "highest"),
            repeated);
    }

    [Fact]
    public void FixedScenarios_ComparePriorityAgingCandidates()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, ITaskPriorityPolicy Policy)[]
        {
            ("fifo", new FifoTaskPriorityPolicy()),
            ("highest", new HighestPriorityThenFifoTaskPriorityPolicy()),
            ("aging-2", new AgingPriorityTaskPriorityPolicy(2.0)),
            ("aging-5", new AgingPriorityTaskPriorityPolicy(5.0)),
            ("aging-10", new AgingPriorityTaskPriorityPolicy(10.0)),
        };
        var records = new List<PriorityRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            records.Add(Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                variant.Policy,
                                variant.Name,
                                staggerSeconds: 5.0));
                        }
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskFlow,
                record.Seed))
            .ToArray();
        foreach (string policy in variants
                     .Skip(1)
                     .Select(variant => variant.Name))
        {
            var comparisons = groups.Select(group => (
                Fifo: group.Single(record => record.Policy == "fifo"),
                Variant: group.Single(record => record.Policy == policy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Fifo.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Fifo.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"PRIORITY-AGING-SUMMARY,{policy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"fifoCompleted={comparisons.Average(pair => pair.Fifo.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"fifoHighCompleted={comparisons.Sum(pair => pair.Fifo.HighPriorityCompleted)}," +
                $"variantHighCompleted={comparisons.Sum(pair => pair.Variant.HighPriorityCompleted)}," +
                $"fifoLowCompleted={comparisons.Sum(pair => pair.Fifo.LowPriorityCompleted)}," +
                $"variantLowCompleted={comparisons.Sum(pair => pair.Variant.LowPriorityCompleted)}," +
                $"fifoHighP95={Average(comparisons.Select(pair => pair.Fifo.HighPriorityP95Seconds)):0.###}," +
                $"variantHighP95={Average(comparisons.Select(pair => pair.Variant.HighPriorityP95Seconds)):0.###}," +
                $"fifoLowP95={Average(comparisons.Select(pair => pair.Fifo.LowPriorityP95Seconds)):0.###}," +
                $"variantLowP95={Average(comparisons.Select(pair => pair.Variant.LowPriorityP95Seconds)):0.###}," +
                $"fifoWaiting={comparisons.Sum(pair => pair.Fifo.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Fifo.Completed)
                         .OrderBy(pair => pair.Fifo.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Fifo.RobotCount)
                         .ThenBy(pair => pair.Fifo.TaskFlow, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Fifo.Seed))
            {
                output.WriteLine(
                    $"PRIORITY-AGING-REGRESSION,{policy}," +
                    $"{regression.Fifo.VenueId},{regression.Fifo.RobotCount}," +
                    $"{regression.Fifo.TaskFlow},{regression.Fifo.Seed}," +
                    $"{regression.Fifo.Completed},{regression.Variant.Completed}," +
                    $"{regression.Fifo.HighPriorityCompleted}," +
                    $"{regression.Variant.HighPriorityCompleted}," +
                    $"{regression.Fifo.LowPriorityCompleted}," +
                    $"{regression.Variant.LowPriorityCompleted}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    [Fact]
    public void FixedScenarios_CompareBeforePickupPreemption()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, ITaskPreemptionPolicy Policy)[]
        {
            ("highest-no-preempt", new NeverPreemptTaskPreemptionPolicy()),
            (
                "preempt-unbounded",
                new BeforePickupHigherPriorityTaskPreemptionPolicy()),
            (
                "preempt-bounded-3-30-10",
                new BoundedBeforePickupHigherPriorityTaskPreemptionPolicy(
                    maximumPreemptionsPerRobot: 3,
                    cooldownSeconds: 30.0,
                    minimumActiveSeconds: 10.0)),
            (
                "preempt-bounded-1-60-20",
                new BoundedBeforePickupHigherPriorityTaskPreemptionPolicy(
                    maximumPreemptionsPerRobot: 1,
                    cooldownSeconds: 60.0,
                    minimumActiveSeconds: 20.0)),
        };
        var records = new List<PriorityRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            records.Add(Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                new HighestPriorityThenFifoTaskPriorityPolicy(),
                                variant.Name,
                                staggerSeconds: 5.0,
                                preemptionPolicy: variant.Policy));
                        }
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskFlow,
                record.Seed))
            .ToArray();
        foreach (string policyName in variants
                     .Skip(1)
                     .Select(variant => variant.Name))
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record =>
                    record.Policy == "highest-no-preempt"),
                Preempt: group.Single(record =>
                    record.Policy == policyName)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Preempt.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Preempt.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"PREEMPT-SUMMARY,{policyName},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"preemptCompleted={comparisons.Average(pair => pair.Preempt.Completed):0.###}," +
                $"baselineHigh={comparisons.Sum(pair => pair.Baseline.HighPriorityCompleted)}," +
                $"preemptHigh={comparisons.Sum(pair => pair.Preempt.HighPriorityCompleted)}," +
                $"baselineLow={comparisons.Sum(pair => pair.Baseline.LowPriorityCompleted)}," +
                $"preemptLow={comparisons.Sum(pair => pair.Preempt.LowPriorityCompleted)}," +
                $"preemptions={comparisons.Sum(pair => pair.Preempt.PreemptionCount)}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"preemptWaiting={comparisons.Sum(pair => pair.Preempt.WaitingTicks)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"preemptDistance={comparisons.Average(pair => pair.Preempt.DistanceMeters):0.###}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Preempt.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.TaskFlow, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"PREEMPT-REGRESSION,{policyName}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount}," +
                    $"{regression.Baseline.TaskFlow}," +
                    $"{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed}," +
                    $"{regression.Preempt.Completed}," +
                    $"{regression.Baseline.HighPriorityCompleted}," +
                    $"{regression.Preempt.HighPriorityCompleted}," +
                    $"{regression.Preempt.PreemptionCount}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    private PriorityRun Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed,
        ITaskPriorityPolicy policy,
        string policyName,
        double? staggerSeconds = null,
        ITaskPreemptionPolicy? preemptionPolicy = null)
    {
        const double stepSeconds = 0.05;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds);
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

        var dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false),
            priorityPolicy: policy,
            preemptionPolicy: preemptionPolicy);
        IReadOnlyList<Station> pickups = venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops = venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(seed);
        TaskSpec[] specs = Enumerable.Range(0, taskCount)
            .Select(index => new TaskSpec(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                staggerSeconds is null
                    ? 0.0
                    : index * staggerSeconds.Value,
                index % 2 == 0 ? 100 : 10))
            .ToArray();
        var tasks = new List<SortingTask>(taskCount);
        int nextTaskIndex = 0;

        void ReleaseDueTasks(double nowSeconds)
        {
            if (staggerSeconds is null)
            {
                while (nextTaskIndex < specs.Length)
                {
                    TaskSpec spec = specs[nextTaskIndex++];
                    tasks.Add(dispatcher.CreateTask(
                        spec.PickupStationId,
                        spec.DropStationId,
                        spec.CreatedSeconds,
                        priority: spec.Priority));
                }

                return;
            }

            while (nextTaskIndex < specs.Length &&
                   specs[nextTaskIndex].CreatedSeconds <= nowSeconds)
            {
                TaskSpec spec = specs[nextTaskIndex++];
                tasks.Add(dispatcher.CreateTask(
                    spec.PickupStationId,
                    spec.DropStationId,
                    spec.CreatedSeconds,
                    priority: spec.Priority));
            }
        }

        ReleaseDueTasks(0.0);

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 4000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            ReleaseDueTasks(snapshot.SimulatedSeconds);
            dispatcher.Step(snapshot.Robots, stepSeconds, snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            if (nextTaskIndex == specs.Length && tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        double[] highCycles = CompletedCycles(tasks, task => task.Priority >= 75);
        double[] lowCycles = CompletedCycles(tasks, task => task.Priority <= 25);
        return new PriorityRun(
            venue.Id,
            robotCount,
            taskCount,
            taskFlow,
            seed,
            policyName,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            highCycles.Length,
            Percentile(highCycles, 0.95),
            lowCycles.Length,
            Percentile(lowCycles, 0.95),
            metrics.TotalDrivingDistanceMeters,
            metrics.WaitingRobotTicks,
            conflicts,
            dispatcher.PreemptionCount);
    }

    private static double[] CompletedCycles(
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

    private static double? Average(IEnumerable<double?> values)
    {
        double[] present = values
            .Where(value => value is not null)
            .Select(value => value!.Value)
            .ToArray();
        return present.Length == 0 ? null : present.Average();
    }

    private static GridPosition FindNextFree(GridMap map, HashSet<GridPosition> occupied)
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

    private sealed record PriorityRun(
        string VenueId,
        int RobotCount,
        int TaskCount,
        string TaskFlow,
        int Seed,
        string Policy,
        int Completed,
        int Failed,
        int Cancelled,
        int HighPriorityCompleted,
        double? HighPriorityP95Seconds,
        int LowPriorityCompleted,
        double? LowPriorityP95Seconds,
        double DistanceMeters,
        long WaitingTicks,
        int Conflicts,
        int PreemptionCount);

    private sealed record TaskSpec(
        string PickupStationId,
        string DropStationId,
        double CreatedSeconds,
        int Priority);
}
