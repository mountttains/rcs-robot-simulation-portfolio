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

/// <summary>EXP-0032：按动态拥堵上下文在 EdgeWeight 100/200 间切换。</summary>
public sealed class AdaptiveEdgeCostExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void AllVenues_CompareStaticAndAdaptiveEdgeWeights()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new("edge-200", PlannerMode.Fixed200, Threshold: 0),
            new("edge-100", PlannerMode.Fixed100, Threshold: 0),
            new("adaptive-4", PlannerMode.Adaptive, Threshold: 4),
            new("adaptive-12", PlannerMode.Adaptive, Threshold: 12),
        };
        List<RunResult> runs = RunMatrix(
            ShowcaseVenue.All.ToArray(),
            robotCounts,
            seeds,
            variants);

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));
        WriteComparisons("ADAPTIVE-EDGE", runs, variants);
    }

    [Fact]
    public void LoopDense_ExtendedSeeds_CompareAdaptiveEdgeWeights()
    {
        ShowcaseVenue loop = ShowcaseVenue.FindByIdOrFirst("loop");
        int[] robotCounts = { 8, 20 };
        int[] seeds = Enumerable.Range(1, 20)
            .Select(index => 20261200 + index)
            .ToArray();
        Variant[] variants =
        {
            new("edge-200", PlannerMode.Fixed200, Threshold: 0),
            new("edge-100", PlannerMode.Fixed100, Threshold: 0),
            new("adaptive-4", PlannerMode.Adaptive, Threshold: 4),
            new("adaptive-12", PlannerMode.Adaptive, Threshold: 12),
        };
        List<RunResult> runs = RunMatrix(
            new[] { loop },
            robotCounts,
            seeds,
            variants,
            includeLight: false);

        Assert.Equal(
            robotCounts.Length * seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));
        WriteComparisons("LOOP-EXTENDED", runs, variants);
    }

    private List<RunResult> RunMatrix(
        IReadOnlyList<ShowcaseVenue> venues,
        IReadOnlyList<int> robotCounts,
        IReadOnlyList<int> seeds,
        IReadOnlyList<Variant> variants,
        bool includeLight = true,
        bool includeDense = true)
    {
        var runs = new List<RunResult>();
        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                var flows = new List<(int TaskCount, string TaskFlow)>();
                if (includeLight)
                {
                    flows.Add((lightTaskCount, "light"));
                }

                if (includeDense)
                {
                    flows.Add((denseTaskCount, "dense"));
                }

                foreach ((int taskCount, string taskFlow) in flows)
                {
                    foreach (int seed in seeds)
                    {
                        foreach (Variant variant in variants)
                        {
                            runs.Add(Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                variant));
                        }
                    }
                }
            }
        }

        return runs;
    }

    private void WriteComparisons(
        string prefix,
        IReadOnlyList<RunResult> runs,
        IReadOnlyList<Variant> variants)
    {
        foreach (Variant variant in variants.Where(variant =>
                     variant.Id != "edge-200"))
        {
            var pairs = runs
                .GroupBy(run => (
                    run.VenueId,
                    run.RobotCount,
                    run.TaskFlow,
                    run.Seed))
                .Select(group => (
                    Baseline: group.Single(run =>
                        run.VariantId == "edge-200"),
                    Candidate: group.Single(run =>
                        run.VariantId == variant.Id)))
                .ToArray();
            int improved = pairs.Count(pair =>
                pair.Candidate.Completed > pair.Baseline.Completed);
            int regressed = pairs.Count(pair =>
                pair.Candidate.Completed < pair.Baseline.Completed);
            int tied = pairs.Length - improved - regressed;
            output.WriteLine(
                $"{prefix},{variant.Id},pairs={pairs.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
                $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
                $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
                $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
                $"adaptivePlans={pairs.Sum(pair => pair.Candidate.AdaptivePlanCount)}");
            foreach (var regression in pairs
                         .Where(pair =>
                             pair.Candidate.Completed <
                             pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"{prefix}-REGRESSION,{variant.Id}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount}," +
                    $"{regression.Baseline.TaskFlow}," +
                    $"{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed}," +
                    $"{regression.Candidate.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Candidate.WaitingTicks}");
            }
        }
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed,
        Variant variant)
    {
        var planner = new AdaptiveEdgePlanner(variant);
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                TrafficAwarePlanning = true,
                PostRetreatBarrierTicks = 0,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning,
            planner);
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
            variant.Id,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalPathPlanningMilliseconds,
            planner.AdaptivePlanCount,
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

        throw new InvalidOperationException("地图没有足够空闲格。");
    }

    private enum PlannerMode
    {
        Fixed100,
        Fixed200,
        Adaptive,
    }

    private sealed record Variant(
        string Id,
        PlannerMode Mode,
        int Threshold);

    private sealed class AdaptiveEdgePlanner(Variant variant) : IPathPlanner
    {
        public int AdaptivePlanCount { get; private set; }

        public string AlgorithmId =>
            variant.Mode == PlannerMode.Adaptive
                ? $"AStarAdaptiveEdge(variant={variant.Id},threshold={variant.Threshold})"
                : $"AStarEdge({variant.Id})";

        public PathResult Plan(PathPlanningRequest request)
        {
            int congestionCells =
                (request.BlockedCells?.Count ?? 0) +
                (request.CellPenalties?.Count ?? 0);
            int edgeWeight = variant.Mode switch
            {
                PlannerMode.Fixed100 => 100,
                PlannerMode.Fixed200 => 200,
                PlannerMode.Adaptive when congestionCells < variant.Threshold =>
                    100,
                PlannerMode.Adaptive => 200,
                _ => throw new InvalidOperationException("未知路径贴边策略。"),
            };
            if (variant.Mode == PlannerMode.Adaptive &&
                edgeWeight == 100)
            {
                AdaptivePlanCount++;
            }

            return Pathfinder.FindPath(
                request with
                {
                    CostWeights = new PathCostModel.PathCostWeights(
                        TurnWeight: 100,
                        EdgeWeight: edgeWeight),
                },
                PathfindingAlgorithm.AStar);
        }
    }

    private sealed record RunResult(
        string VenueId,
        int RobotCount,
        string TaskFlow,
        int Seed,
        string VariantId,
        int Completed,
        int Failed,
        long WaitingTicks,
        double Distance,
        double PlanMilliseconds,
        int AdaptivePlanCount,
        int Conflicts);
}
