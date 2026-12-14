using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0037：每个自动目标的事件重规划次数预算。</summary>
public sealed class EventReplanBudgetExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void AllVenues_CompareEventReplanBudgetCandidates()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new("first-only", false, 60, 0),
            new("event-unlimited", true, 60, int.MaxValue),
            new("event-budget-1", true, 60, 1),
            new("event-budget-2", true, 60, 2),
            new("event-budget-4", true, 60, 4),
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

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        foreach (Variant variant in variants.Where(variant =>
                     variant.Id != "first-only"))
        {
            var pairs = runs
                .GroupBy(run => (
                    run.VenueId,
                    run.RobotCount,
                    run.TaskFlow,
                    run.Seed))
                .Select(group => (
                    Baseline: group.Single(run =>
                        run.VariantId == "first-only"),
                    Candidate: group.Single(run =>
                        run.VariantId == variant.Id)))
                .ToArray();
            int improved = pairs.Count(pair =>
                pair.Candidate.Completed > pair.Baseline.Completed);
            int regressed = pairs.Count(pair =>
                pair.Candidate.Completed < pair.Baseline.Completed);
            output.WriteLine(
                $"EVENT-REPLAN-BUDGET,{variant.Id},pairs={pairs.Length}," +
                $"improved={improved},regressed={regressed}," +
                $"tied={pairs.Length - improved - regressed}," +
                $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
                $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
                $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
                $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
                $"planCountDelta={pairs.Average(pair => pair.Candidate.PlanningCount - pair.Baseline.PlanningCount):0.###}," +
                $"recoveryDelta={pairs.Average(pair => pair.Candidate.Recoveries - pair.Baseline.Recoveries):0.###}");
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
                    $"EVENT-REPLAN-BUDGET-REGRESSION,{variant.Id}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount}," +
                    $"{regression.Baseline.TaskFlow}," +
                    $"{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed}," +
                    $"{regression.Candidate.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Candidate.WaitingTicks}," +
                    $"{regression.Baseline.PlanningCount}," +
                    $"{regression.Candidate.PlanningCount}");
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
                PostRetreatBarrierTicks = 0,
                EventDrivenReplanning = variant.EventDriven,
                EventReplanCooldownTicks = variant.Cooldown,
                MaxEventReplansPerGoal =
                    variant.MaxEventReplansPerGoal,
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
            variant.Id,
            tasks.Count(task => task.State == TaskState.Completed),
            metrics.WaitingRobotTicks,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalPathPlanningMilliseconds,
            metrics.PathPlanningCount,
            metrics.DeadlockRecoveryCount,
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

    private sealed record Variant(
        string Id,
        bool EventDriven,
        int Cooldown,
        int MaxEventReplansPerGoal);

    private sealed record RunResult(
        string VenueId,
        int RobotCount,
        string TaskFlow,
        int Seed,
        string VariantId,
        int Completed,
        long WaitingTicks,
        double Distance,
        double PlanMilliseconds,
        int PlanningCount,
        int Recoveries,
        int Conflicts);
}
