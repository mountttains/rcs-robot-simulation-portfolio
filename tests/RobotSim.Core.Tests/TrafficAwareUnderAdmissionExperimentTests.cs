using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0033：容量 1 基线下复验交通感知首次规划。</summary>
public sealed class TrafficAwareUnderAdmissionExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void AllVenues_CompareTrafficAwarePlanningUnderCapacityOne()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var runs = new List<RunResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (lightTaskCount, "light"),
                             (denseTaskCount, "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: false));
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: true));
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * 2,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        var pairs = runs
            .GroupBy(run => (
                run.VenueId,
                run.RobotCount,
                run.TaskFlow,
                run.Seed))
            .Select(group => (
                Baseline: group.Single(run => !run.TrafficAware),
                Aware: group.Single(run => run.TrafficAware)))
            .ToArray();
        int improved = pairs.Count(pair =>
            pair.Aware.Completed > pair.Baseline.Completed);
        int regressed = pairs.Count(pair =>
            pair.Aware.Completed < pair.Baseline.Completed);
        int tied = pairs.Length - improved - regressed;

        output.WriteLine(
            $"TRAFFIC-AWARE-ADMISSION,pairs={pairs.Length}," +
            $"improved={improved},regressed={regressed},tied={tied}," +
            $"completedDelta={pairs.Average(pair => pair.Aware.Completed - pair.Baseline.Completed):0.###}," +
            $"waitingDelta={pairs.Average(pair => pair.Aware.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
            $"distanceDelta={pairs.Average(pair => pair.Aware.Distance - pair.Baseline.Distance):0.###}," +
            $"planMsDelta={pairs.Average(pair => pair.Aware.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
            $"fallbacks={pairs.Sum(pair => pair.Aware.TrafficAwareFallbacks)}");

        foreach (var regression in pairs
                     .Where(pair =>
                         pair.Aware.Completed < pair.Baseline.Completed)
                     .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Baseline.RobotCount)
                     .ThenBy(pair => pair.Baseline.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Baseline.Seed))
        {
            output.WriteLine(
                $"TRAFFIC-AWARE-ADMISSION-REGRESSION," +
                $"{regression.Baseline.VenueId}," +
                $"{regression.Baseline.RobotCount}," +
                $"{regression.Baseline.TaskFlow}," +
                $"{regression.Baseline.Seed}," +
                $"{regression.Baseline.Completed}," +
                $"{regression.Aware.Completed}," +
                $"{regression.Baseline.WaitingTicks}," +
                $"{regression.Aware.WaitingTicks}," +
                $"{regression.Baseline.TrafficAwareFallbacks}," +
                $"{regression.Aware.TrafficAwareFallbacks}," +
                $"{regression.Baseline.PlanningCount}," +
                $"{regression.Aware.PlanningCount}," +
                $"{regression.Baseline.Rejections}," +
                $"{regression.Aware.Rejections}," +
                $"{regression.Baseline.Recoveries}," +
                $"{regression.Aware.Recoveries}," +
                $"{regression.Baseline.AutoRetries}," +
                $"{regression.Aware.AutoRetries}");
        }
    }

    [Fact]
    public void AllVenues_ScanPlannedRoutePenaltyUnderCapacityOne()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        int[] penalties =
        {
            PathCostModel.StepWeight / 20,
            PathCostModel.StepWeight / 10,
            PathCostModel.StepWeight * 3 / 20,
            PathCostModel.StepWeight / 5,
        };
        var runs = new List<RunResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (lightTaskCount, "light"),
                             (denseTaskCount, "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (int penalty in penalties)
                        {
                            runs.Add(Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                trafficAware: true,
                                penalty));
                        }
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * penalties.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        int baselinePenalty = PathCostModel.StepWeight / 10;
        foreach (int penalty in penalties.Where(value => value != baselinePenalty))
        {
            var pairs = runs
                .GroupBy(run => (
                    run.VenueId,
                    run.RobotCount,
                    run.TaskFlow,
                    run.Seed))
                .Select(group => (
                    Baseline: group.Single(run =>
                        run.PlannedRouteCellPenalty == baselinePenalty),
                    Candidate: group.Single(run =>
                        run.PlannedRouteCellPenalty == penalty)))
                .ToArray();
            int improved = pairs.Count(pair =>
                pair.Candidate.Completed > pair.Baseline.Completed);
            int regressed = pairs.Count(pair =>
                pair.Candidate.Completed < pair.Baseline.Completed);
            int tied = pairs.Length - improved - regressed;
            output.WriteLine(
                $"TRAFFIC-PENALTY-SCAN,{penalty},pairs={pairs.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
                $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
                $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
                $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
                $"fallbacks={pairs.Sum(pair => pair.Candidate.TrafficAwareFallbacks)}");
        }
    }

    [Fact]
    public void AllVenues_CompareSoftOnlyAndHardTrafficContext()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var runs = new List<RunResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (lightTaskCount, "light"),
                             (denseTaskCount, "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: false));
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: true,
                            useHardTrafficBlockers: false));
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: true,
                            useHardTrafficBlockers: true));
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * 3,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        WriteAwarenessComparison(
            "TRAFFIC-SOFT-VS-OFF",
            runs,
            baseline: run => !run.TrafficAware,
            candidate: run => run.TrafficAware && !run.UseHardTrafficBlockers);
        WriteAwarenessComparison(
            "TRAFFIC-HARD-VS-OFF",
            runs,
            baseline: run => !run.TrafficAware,
            candidate: run => run.TrafficAware && run.UseHardTrafficBlockers);
        WriteAwarenessComparison(
            "TRAFFIC-SOFT-VS-HARD",
            runs,
            baseline: run => run.TrafficAware && run.UseHardTrafficBlockers,
            candidate: run => run.TrafficAware && !run.UseHardTrafficBlockers);
    }

    [Fact]
    public void ExtendedSeeds_CompareSoftAndHardTrafficContexts()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = Enumerable.Range(1, 10)
            .Select(index => 20261200 + index)
            .ToArray();
        var runs = new List<RunResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (lightTaskCount, "light"),
                             (denseTaskCount, "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: false));
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: true,
                            useHardTrafficBlockers: false));
                        runs.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            taskFlow,
                            seed,
                            trafficAware: true,
                            useHardTrafficBlockers: true));
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * 3,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));
        WriteAwarenessComparison(
            "TRAFFIC-EXTENDED-SOFT-VS-OFF",
            runs,
            baseline: run => !run.TrafficAware,
            candidate: run => run.TrafficAware && !run.UseHardTrafficBlockers);
        WriteAwarenessComparison(
            "TRAFFIC-EXTENDED-HARD-VS-OFF",
            runs,
            baseline: run => !run.TrafficAware,
            candidate: run => run.TrafficAware && run.UseHardTrafficBlockers);
        WriteAwarenessComparison(
            "TRAFFIC-EXTENDED-SOFT-VS-HARD",
            runs,
            baseline: run => run.TrafficAware && run.UseHardTrafficBlockers,
            candidate: run => run.TrafficAware && !run.UseHardTrafficBlockers);
    }

    [Fact]
    public void AllVenues_CompareSelectiveHardTrafficBlockers()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        int[] hardLimits = { 4, 8, 16 };
        var variants = new List<(
            bool TrafficAware,
            bool UseHard,
            int Limit)>
        {
            (false, true, int.MaxValue),
            (true, false, int.MaxValue),
            (true, true, int.MaxValue),
        };
        variants.AddRange(hardLimits.Select(limit =>
            (true, true, limit)));
        var runs = new List<RunResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (lightTaskCount, "light"),
                             (denseTaskCount, "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            runs.Add(Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                variant.TrafficAware,
                                useHardTrafficBlockers: variant.UseHard,
                                maxHardTrafficBlockerCells: variant.Limit));
                        }
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Count,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));
        Func<RunResult, bool> off = run => !run.TrafficAware;
        Func<RunResult, bool> soft = run =>
            run.TrafficAware && !run.UseHardTrafficBlockers;
        Func<RunResult, bool> hard = run =>
            run.TrafficAware &&
            run.UseHardTrafficBlockers &&
            run.MaxHardTrafficBlockerCells == int.MaxValue;
        WriteAwarenessComparison(
            "SELECTIVE-HARD-SOFT-VS-OFF",
            runs,
            off,
            soft);
        WriteAwarenessComparison(
            "SELECTIVE-HARD-CURRENT-VS-OFF",
            runs,
            off,
            hard);
        foreach (int limit in hardLimits)
        {
            Func<RunResult, bool> candidate = run =>
                run.TrafficAware &&
                run.UseHardTrafficBlockers &&
                run.MaxHardTrafficBlockerCells == limit;
            WriteAwarenessComparison(
                $"SELECTIVE-HARD-{limit}-VS-OFF",
                runs,
                off,
                candidate);
            WriteAwarenessComparison(
                $"SELECTIVE-HARD-{limit}-VS-CURRENT",
                runs,
                hard,
                candidate);
        }
    }

    private void WriteAwarenessComparison(
        string prefix,
        IReadOnlyList<RunResult> runs,
        Func<RunResult, bool> baseline,
        Func<RunResult, bool> candidate)
    {
        var pairs = runs
            .GroupBy(run => (
                run.VenueId,
                run.RobotCount,
                run.TaskFlow,
                run.Seed))
            .Select(group => (
                Baseline: group.Single(baseline),
                Candidate: group.Single(candidate)))
            .ToArray();
        int improved = pairs.Count(pair =>
            pair.Candidate.Completed > pair.Baseline.Completed);
        int regressed = pairs.Count(pair =>
            pair.Candidate.Completed < pair.Baseline.Completed);
        output.WriteLine(
            $"{prefix},pairs={pairs.Length}," +
            $"improved={improved},regressed={regressed}," +
            $"tied={pairs.Length - improved - regressed}," +
            $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
            $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
            $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
            $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
            $"fallbacks={pairs.Sum(pair => pair.Candidate.TrafficAwareFallbacks)}");
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed,
        bool trafficAware,
        int? plannedRouteCellPenalty = null,
        bool useHardTrafficBlockers = true,
        int maxHardTrafficBlockerCells =
            FleetTuningOptions.DefaultMaxHardTrafficBlockerCells)
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                TrafficAwarePlanning = trafficAware,
                PostRetreatBarrierTicks = 0,
                PlannedRouteCellPenalty =
                    plannedRouteCellPenalty ??
                    FleetTuningOptions.DefaultPlannedRouteCellPenalty,
                UseHardTrafficBlockers = useHardTrafficBlockers,
                MaxHardTrafficBlockerCells =
                    maxHardTrafficBlockerCells,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning);
        var occupied = new HashSet<GridPosition>();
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
                RelayAfterDrop: false));
        IReadOnlyList<Station> pickups =
            venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(seed);
        var tasks = new List<SortingTask>(taskCount);
        for (int i = 0; i < taskCount; i++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                StepSeconds,
                snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        return new RunResult(
            venue.Id,
            robotCount,
            taskFlow,
            seed,
            trafficAware,
            useHardTrafficBlockers,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            metrics.WaitingRobotTicks,
            metrics.ReservationRejectionCount,
            metrics.DeadlockRecoveryCount,
            metrics.DeadlockAutoRetryCount,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalPathPlanningMilliseconds,
            metrics.TrafficAwarePlanningFallbackCount,
            plannedRouteCellPenalty ??
                FleetTuningOptions.DefaultPlannedRouteCellPenalty,
            metrics.PathPlanningCount,
            conflicts,
            maxHardTrafficBlockerCells);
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

    private sealed record RunResult(
        string VenueId,
        int RobotCount,
        string TaskFlow,
        int Seed,
        bool TrafficAware,
        bool UseHardTrafficBlockers,
        int Completed,
        int Failed,
        int Cancelled,
        long WaitingTicks,
        int Rejections,
        int Recoveries,
        int AutoRetries,
        double Distance,
        double PlanMilliseconds,
        int TrafficAwareFallbacks,
        int PlannedRouteCellPenalty,
        int PlanningCount,
        int Conflicts,
        int MaxHardTrafficBlockerCells =
            FleetTuningOptions.DefaultMaxHardTrafficBlockerCells);
}
