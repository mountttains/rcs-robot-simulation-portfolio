using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0007 的有限死锁阈值敏感性探针。</summary>
public sealed class DeadlockThresholdExperimentTests(ITestOutputHelper output)
{
    [Fact]
    public void FixedTwentyRobotScenario_ComparesDeadlockThresholdAlternatives()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Family, string Name, FleetTuningOptions Tuning)[]
        {
            ("base", "efficiency-first", FleetTuningOptions.EfficiencyFirst),
            ("max-recovery", "2", FleetTuningOptions.EfficiencyFirst with { MaxRecoveryAttempts = 2 }),
            ("max-recovery", "4", FleetTuningOptions.EfficiencyFirst with { MaxRecoveryAttempts = 4 }),
            ("cooldown", "0", FleetTuningOptions.EfficiencyFirst with { RetreatCooldownTicks = 0 }),
            ("cooldown", "80", FleetTuningOptions.EfficiencyFirst with { RetreatCooldownTicks = 80 }),
            ("deadlock-stall", "150", FleetTuningOptions.EfficiencyFirst with { DeadlockStallTicks = 150 }),
            ("deadlock-stall", "600", FleetTuningOptions.EfficiencyFirst with { DeadlockStallTicks = 600 }),
            ("blocked-stall", "150", FleetTuningOptions.EfficiencyFirst with { BlockedStallTicks = 150 }),
            ("blocked-stall", "600", FleetTuningOptions.EfficiencyFirst with { BlockedStallTicks = 600 }),
        };
        var records = new List<ThresholdRun>();

        foreach (int seed in seeds)
        {
            foreach (var variant in variants)
            {
                ThresholdRun record = Run(
                    venue,
                    seed,
                    robotCount: 20,
                    taskCount: 40,
                    tickLimit: 6000,
                    variant.Family,
                    variant.Name,
                    variant.Tuning);
                records.Add(record);
                output.WriteLine(
                    $"THRESHOLD,{record.VenueId},{record.Seed},{record.Family},{record.Value}," +
                    $"{record.Completed},{record.Failed},{record.Cancelled}," +
                    $"{record.P95CompletionSeconds?.ToString("0.###") ?? "NA"}," +
                    $"{record.WaitingTicks},{record.Recoveries},{record.AutoRetries},{record.Conflicts}");
            }

            ThresholdRun baseline = records.Last(record =>
                record.Seed == seed &&
                record.Family == "base");
            output.WriteLine(
                $"THRESHOLD-BASE,{baseline.VenueId},{baseline.Seed}," +
                $"{baseline.Completed},{baseline.Failed},{baseline.WaitingTicks}," +
                $"{baseline.Recoveries},{baseline.AutoRetries}");
        }

        Assert.Equal(seeds.Length * variants.Length, records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.InRange(record.Completed + record.Failed + record.Cancelled, 0, record.TaskCount);
        });
    }

    [Fact]
    public void BlockedStallThreshold_SensitivityAcrossNamedVenuesAndFleetSizes()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        int[] thresholds = { 150, 300, 600 };
        var records = new List<ThresholdRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (int threshold in thresholds)
                    {
                        FleetTuningOptions tuning = FleetTuningOptions.EfficiencyFirst with
                        {
                            BlockedStallTicks = threshold,
                        };
                        ThresholdRun record = Run(
                            venue,
                            seed,
                            robotCount,
                            taskCount,
                            tickLimit: 4000,
                            "blocked-stall-all",
                            threshold.ToString(),
                            tuning);
                        records.Add(record);
                        output.WriteLine(
                            $"BLOCKED-STALL,{record.VenueId},{record.RobotCount}," +
                            $"{record.TaskCount},{record.Seed},{record.Value}," +
                            $"{record.Completed},{record.Failed},{record.Cancelled}," +
                            $"{record.WaitingTicks},{record.Recoveries},{record.AutoRetries}," +
                            $"{record.Conflicts}");
                    }
                }
            }
        }

        var comparisons = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .Select(group => (
                Low: group.Single(record => record.Value == "150"),
                Base: group.Single(record => record.Value == "300"),
                High: group.Single(record => record.Value == "600")))
            .ToArray();

        foreach (string threshold in new[] { "low", "high" })
        {
            int improved = comparisons.Count(pair =>
                (threshold == "low" ? pair.Low.Completed : pair.High.Completed) >
                pair.Base.Completed);
            int regressed = comparisons.Count(pair =>
                (threshold == "low" ? pair.Low.Completed : pair.High.Completed) <
                pair.Base.Completed);
            int tied = comparisons.Length - improved - regressed;
            double averageWaitingDelta = comparisons.Average(pair =>
                (threshold == "low" ? pair.Low.WaitingTicks : pair.High.WaitingTicks) -
                pair.Base.WaitingTicks);
            output.WriteLine(
                $"BLOCKED-STALL-SUMMARY,threshold={threshold},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"averageWaitingDelta={averageWaitingDelta:0.###}");
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * thresholds.Length,
            records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.InRange(record.Completed + record.Failed + record.Cancelled, 0, record.TaskCount);
        });
    }

    private static ThresholdRun Run(
        ShowcaseVenue venue,
        int seed,
        int robotCount,
        int taskCount,
        int tickLimit,
        string family,
        string value,
        FleetTuningOptions tuning)
    {
        const double stepSeconds = 0.05;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            tuning);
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
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < tickLimit; tick++)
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
        double[] cycles = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();
        return new ThresholdRun(
            venue.Id,
            seed,
            robotCount,
            family,
            value,
            taskCount,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            Percentile(cycles, 0.95),
            metrics.WaitingRobotTicks,
            fleet.DeadlockRecoveryCount,
            fleet.DeadlockAutoRetryCount,
            conflicts);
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

    private sealed record ThresholdRun(
        string VenueId,
        int Seed,
        int RobotCount,
        string Family,
        string Value,
        int TaskCount,
        int Completed,
        int Failed,
        int Cancelled,
        double? P95CompletionSeconds,
        long WaitingTicks,
        int Recoveries,
        int AutoRetries,
        int Conflicts);
}
