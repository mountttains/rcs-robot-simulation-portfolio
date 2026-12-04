using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0029：比较退让后立即恢复与原阻塞关系屏障。</summary>
public sealed class PostRetreatBarrierExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 6000;
    private const int RobotCount = 20;
    private const int TaskCount = 40;

    [Fact]
    public void PostRetreatBarrier_ComparesDisabledAndBoundedWait()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        int[] seeds = { 20261201, 20261202, 20261203 };
        FleetTuningOptions baseline =
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 0,
            };
        FleetTuningOptions barrier =
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 300,
            };
        var comparisons = new List<(RunResult Baseline, RunResult Barrier)>();

        foreach (int seed in seeds)
        {
            RunResult without = Run(venue, seed, baseline);
            RunResult with = Run(venue, seed, barrier);
            comparisons.Add((without, with));
            output.WriteLine(
                $"POST-RETREAT-BARRIER,{venue.Id},{seed},disabled," +
                $"{without.Completed},{without.Failed},{without.WaitingTicks}," +
                $"{without.Recoveries},{without.AutoRetries},{without.Conflicts}");
            output.WriteLine(
                $"POST-RETREAT-BARRIER,{venue.Id},{seed},bounded-300," +
                $"{with.Completed},{with.Failed},{with.WaitingTicks}," +
                $"{with.Recoveries},{with.AutoRetries},{with.Conflicts}");
        }

        int improved = comparisons.Count(pair =>
            pair.Barrier.Completed > pair.Baseline.Completed);
        int regressed = comparisons.Count(pair =>
            pair.Barrier.Completed < pair.Baseline.Completed);
        output.WriteLine(
            $"POST-RETREAT-BARRIER-SUMMARY,pairs={comparisons.Count}," +
            $"improved={improved},regressed={regressed}," +
            $"tied={comparisons.Count - improved - regressed}");
        Assert.Contains(
            comparisons,
            pair => pair.Barrier.Recoveries != pair.Baseline.Recoveries);
        Assert.All(comparisons, pair =>
        {
            Assert.Equal(0, pair.Baseline.Conflicts);
            Assert.Equal(0, pair.Barrier.Conflicts);
        });
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int seed,
        FleetTuningOptions tuning)
    {
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning);
        var occupied = new HashSet<GridPosition>();
        for (int i = 0; i < RobotCount; i++)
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
        var tasks = new List<SortingTask>(TaskCount);
        for (int i = 0; i < TaskCount; i++)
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
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            fleet.DeadlockRecoveryCount,
            fleet.DeadlockAutoRetryCount,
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

    private sealed record RunResult(
        int Completed,
        int Failed,
        long WaitingTicks,
        int Recoveries,
        int AutoRetries,
        int Conflicts);
}
