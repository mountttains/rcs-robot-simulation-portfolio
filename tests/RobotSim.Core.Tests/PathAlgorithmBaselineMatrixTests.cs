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

/// <summary>EXP-0030：统一容量 1 基线下的路径决策消融矩阵。</summary>
public sealed class PathAlgorithmBaselineMatrixTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void AllVenues_ComparePathDecisionVariantsUnderFixedOperations()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "a-star-step",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(0, 0)),
            new(
                "a-star-turn",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 0)),
            new(
                "a-star-current",
                PathfindingAlgorithm.AStar,
                PathCostModel.PathCostWeights.Default),
            new(
                "dijkstra-current",
                PathfindingAlgorithm.Dijkstra,
                PathCostModel.PathCostWeights.Default),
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
                        foreach (Variant variant in variants)
                        {
                            RunResult result = Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                variant);
                            runs.Add(result);
                            output.WriteLine(
                                $"PATH-MATRIX,{result.VenueId},{result.RobotCount}," +
                                $"{result.TaskFlow},{result.Seed},{result.VariantId}," +
                                $"{result.Completed},{result.Failed},{result.Cancelled}," +
                                $"{result.WaitingTicks},{result.Rejections}," +
                                $"{result.Recoveries},{result.AutoRetries}," +
                                $"{result.Distance:0.###},{result.P95CompletionSeconds?.ToString("0.###") ?? "NA"}," +
                                $"{result.PlanMilliseconds:0.###},{result.PlanningCount}," +
                                $"{result.TurnDegrees:0.###},{result.Conflicts}");
                        }
                    }
                }
            }
        }

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        foreach (string variantId in variants
                     .Select(variant => variant.Id)
                     .Where(id => id != "a-star-current"))
        {
            var pairs = runs
                .GroupBy(run => (
                    run.VenueId,
                    run.RobotCount,
                    run.TaskFlow,
                    run.Seed))
                .Select(group => (
                    Baseline: group.Single(run =>
                        run.VariantId == "a-star-current"),
                    Candidate: group.Single(run =>
                        run.VariantId == variantId)))
                .ToArray();
            int improved = pairs.Count(pair =>
                pair.Candidate.Completed > pair.Baseline.Completed);
            int regressed = pairs.Count(pair =>
                pair.Candidate.Completed < pair.Baseline.Completed);
            int tied = pairs.Length - improved - regressed;
            output.WriteLine(
                $"PATH-MATRIX-SUMMARY,{variantId},pairs={pairs.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
                $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
                $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
                $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}");
        }
    }

    [Fact]
    public void AllVenues_ScanTurnWeightAgainstCurrentBaseline()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "a-star-current",
                PathfindingAlgorithm.AStar,
                PathCostModel.PathCostWeights.Default),
            new(
                "turn-25",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(25, 0)),
            new(
                "turn-50",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(50, 0)),
            new(
                "turn-75",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(75, 0)),
            new(
                "turn-100",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 0)),
            new(
                "turn-125",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(125, 0)),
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

        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));
        foreach (Variant variant in variants.Where(variant =>
                     variant.Id != "a-star-current"))
        {
            var pairs = runs
                .GroupBy(run => (
                    run.VenueId,
                    run.RobotCount,
                    run.TaskFlow,
                    run.Seed))
                .Select(group => (
                    Baseline: group.Single(run =>
                        run.VariantId == "a-star-current"),
                    Candidate: group.Single(run =>
                        run.VariantId == variant.Id)))
                .ToArray();
            int improved = pairs.Count(pair =>
                pair.Candidate.Completed > pair.Baseline.Completed);
            int regressed = pairs.Count(pair =>
                pair.Candidate.Completed < pair.Baseline.Completed);
            int tied = pairs.Length - improved - regressed;
            output.WriteLine(
                $"TURN-SCAN,{variant.Id},pairs={pairs.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
                $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
                $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
                $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
                $"turnDegreesDelta={pairs.Average(pair => pair.Candidate.TurnDegrees - pair.Baseline.TurnDegrees):0.###}");
            foreach (var regression in pairs
                         .Where(pair =>
                             pair.Candidate.Completed <
                             pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.TaskFlow, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"TURN-SCAN-REGRESSION,{variant.Id}," +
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

    [Fact]
    public void AllVenues_ScanEdgeWeightWithTurnWeightFixed()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "edge-200-current",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 200)),
            new(
                "edge-0",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 0)),
            new(
                "edge-50",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 50)),
            new(
                "edge-100",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 100)),
            new(
                "edge-150",
                PathfindingAlgorithm.AStar,
                new PathCostModel.PathCostWeights(100, 150)),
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

        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));
        foreach (Variant variant in variants.Where(variant =>
                     variant.Id != "edge-200-current"))
        {
            var pairs = runs
                .GroupBy(run => (
                    run.VenueId,
                    run.RobotCount,
                    run.TaskFlow,
                    run.Seed))
                .Select(group => (
                    Baseline: group.Single(run =>
                        run.VariantId == "edge-200-current"),
                    Candidate: group.Single(run =>
                        run.VariantId == variant.Id)))
                .ToArray();
            int improved = pairs.Count(pair =>
                pair.Candidate.Completed > pair.Baseline.Completed);
            int regressed = pairs.Count(pair =>
                pair.Candidate.Completed < pair.Baseline.Completed);
            int tied = pairs.Length - improved - regressed;
            output.WriteLine(
                $"EDGE-SCAN,{variant.Id},pairs={pairs.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
                $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
                $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
                $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
                $"turnDegreesDelta={pairs.Average(pair => pair.Candidate.TurnDegrees - pair.Baseline.TurnDegrees):0.###}");
            if (variant.Id != "edge-0")
            {
                foreach (var regression in pairs
                             .Where(pair =>
                                 pair.Candidate.Completed <
                                 pair.Baseline.Completed)
                             .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                             .ThenBy(pair => pair.Baseline.RobotCount)
                             .ThenBy(pair => pair.Baseline.TaskFlow, StringComparer.Ordinal)
                             .ThenBy(pair => pair.Baseline.Seed))
                {
                    output.WriteLine(
                        $"EDGE-SCAN-REGRESSION,{variant.Id}," +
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
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed,
        Variant variant)
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                TrafficAwarePlanning = false,
                PostRetreatBarrierTicks = 0,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning,
            new WeightedPathPlanner(variant));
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
        double[] cycleSeconds = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();
        return new RunResult(
            venue.Id,
            robotCount,
            taskFlow,
            seed,
            variant.Id,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            metrics.WaitingRobotTicks,
            metrics.ReservationRejectionCount,
            metrics.DeadlockRecoveryCount,
            metrics.DeadlockAutoRetryCount,
            metrics.TotalDrivingDistanceMeters,
            Percentile(cycleSeconds, 0.95),
            metrics.TotalPathPlanningMilliseconds,
            metrics.PathPlanningCount,
            metrics.TotalTurnDegrees,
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

    private sealed record Variant(
        string Id,
        PathfindingAlgorithm Algorithm,
        PathCostModel.PathCostWeights CostWeights);

    private sealed class WeightedPathPlanner(Variant variant) : IPathPlanner
    {
        public string AlgorithmId =>
            $"{variant.Id}(turn={variant.CostWeights.TurnWeight}," +
            $"edge={variant.CostWeights.EdgeWeight})";

        public PathResult Plan(PathPlanningRequest request) =>
            Pathfinder.FindPath(
                request with { CostWeights = variant.CostWeights },
                variant.Algorithm);
    }

    private sealed record RunResult(
        string VenueId,
        int RobotCount,
        string TaskFlow,
        int Seed,
        string VariantId,
        int Completed,
        int Failed,
        int Cancelled,
        long WaitingTicks,
        int Rejections,
        int Recoveries,
        int AutoRetries,
        double Distance,
        double? P95CompletionSeconds,
        double PlanMilliseconds,
        int PlanningCount,
        double TurnDegrees,
        int Conflicts);
}
