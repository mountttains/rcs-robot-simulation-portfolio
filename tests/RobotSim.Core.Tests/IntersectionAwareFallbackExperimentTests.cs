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
/// EXP-0049：路口保护区滚动预约相对历史效率优先配置的固定场景对照。
/// </summary>
public sealed class IntersectionAwareFallbackExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter_ComparesFullSegmentAndProtectedFallback()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        int[] seeds =
        {
            20261201,
            20261202,
            20261203,
            20261204,
            20261205,
            20261206,
            20261207,
            20261208,
            20261209,
            20261210,
        };
        var variants = new[]
        {
            ("full-segment", FleetTuningOptions.EfficiencyFirst),
            (
                "prefix-min2",
                FleetTuningOptions.IntersectionAwareFallback),
            (
                "prefix-min4",
                FleetTuningOptions.IntersectionAwareFallback with
                {
                    BlockedSegmentFallbackMinDistanceCells = 4,
                }),
            (
                "prefix-min5",
                FleetTuningOptions.IntersectionAwareFallback with
                {
                    BlockedSegmentFallbackMinDistanceCells = 5,
                }),
            (
                "prefix-min6",
                FleetTuningOptions.IntersectionAwareFallback with
                {
                    BlockedSegmentFallbackMinDistanceCells = 6,
                }),
        };
        var records = new List<RunRecord>();

        foreach (int seed in seeds)
        {
            foreach ((string name, FleetTuningOptions tuning) in variants)
            {
                RunRecord record = Run(
                    venue,
                    seed,
                    robotCount: 20,
                    taskCount: 40,
                    tickLimit: 6000,
                    name,
                    tuning);
                records.Add(record);
                output.WriteLine(
                    $"ROLLING,{record.VenueId},{record.Seed},{record.Variant}," +
                    $"{record.Completed},{record.Failed},{record.Cancelled}," +
                    $"{record.WaitingTicks},{record.Recoveries}," +
                    $"{record.AutoRetries},{record.ReservationRejections}," +
                    $"{record.EventAttempts},{record.EventInstalled}," +
                    $"{record.Conflicts}");
            }
        }

        Assert.Equal(seeds.Length * variants.Length, records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
        Assert.All(records, record =>
            Assert.InRange(
                record.Completed + record.Failed + record.Cancelled,
                0,
                record.TaskCount));
    }

    [Fact]
    public void NamedVenues_CompareSelectedFallbackAcrossFleetSizes()
    {
        string[] venueIds =
        {
            "sorting-center",
            "gateway",
            "rack-aisle",
            "loop",
        };
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new[]
        {
            ("full-segment", FleetTuningOptions.EfficiencyFirst),
            (
                "prefix-min2",
                FleetTuningOptions.IntersectionAwareFallback),
        };
        var records = new List<RunRecord>();

        foreach (string venueId in venueIds)
        {
            ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(venueId);
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach ((string name, FleetTuningOptions tuning) in
                             variants)
                    {
                        RunRecord record = Run(
                            venue,
                            seed,
                            robotCount,
                            taskCount,
                            tickLimit: 4000,
                            name,
                            tuning);
                        records.Add(record);
                        output.WriteLine(
                            $"ROLLING-MATRIX,{record.VenueId}," +
                            $"{record.RobotCount},{record.Seed}," +
                            $"{record.Variant},{record.Completed}," +
                            $"{record.Failed},{record.WaitingTicks}," +
                            $"{record.Recoveries}," +
                            $"{record.ReservationRejections}," +
                            $"{record.EventAttempts}," +
                            $"{record.EventInstalled}," +
                            $"{record.Conflicts}");
                    }
                }
            }
        }

        var comparisons = records
            .GroupBy(record =>
                (record.VenueId, record.RobotCount, record.Seed))
            .Select(group => (
                VenueId: group.Key.VenueId,
                Full: group.Single(record =>
                    record.Variant == "full-segment").Completed,
                Fallback: group.Single(record =>
                    record.Variant == "prefix-min2").Completed))
            .ToArray();
        foreach (var venueGroup in comparisons.GroupBy(item =>
                     item.VenueId))
        {
            int improved = venueGroup.Count(item =>
                item.Fallback > item.Full);
            int regressed = venueGroup.Count(item =>
                item.Fallback < item.Full);
            int tied = venueGroup.Count() - improved - regressed;
            output.WriteLine(
                $"ROLLING-SUMMARY,{venueGroup.Key},pairs={venueGroup.Count()}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"full={venueGroup.Sum(item => item.Full)}," +
                $"fallback={venueGroup.Sum(item => item.Fallback)}");
        }

        Assert.Equal(
            venueIds.Length * robotCounts.Length *
            seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    private static RunRecord Run(
        ShowcaseVenue venue,
        int seed,
        int robotCount,
        int taskCount,
        int tickLimit,
        string variant,
        FleetTuningOptions tuning)
    {
        const double stepSeconds = 0.05;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            tuning);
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
            taskCount,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.DeadlockAutoRetryCount,
            metrics.ReservationRejectionCount,
            metrics.EventReplanAttemptCount,
            metrics.EventReplanInstalledCount,
            conflicts);
    }

    private static GridPosition FindNextFree(
        GridMap map,
        IReadOnlySet<GridPosition> occupied)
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

        throw new InvalidOperationException("场景中没有可用的机器人起始格。");
    }

    private sealed record RunRecord(
        string VenueId,
        int Seed,
        int RobotCount,
        string Variant,
        int TaskCount,
        int Completed,
        int Failed,
        int Cancelled,
        long WaitingTicks,
        int Recoveries,
        int AutoRetries,
        int ReservationRejections,
        int EventAttempts,
        int EventInstalled,
        int Conflicts);
}
