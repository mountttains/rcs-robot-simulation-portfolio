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
/// EXP-0028：比较单槽上料站与带显式站外队列的上料站。
/// </summary>
public sealed class PickupCapacityAdmissionExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 6000;
    private const int RobotCount = 20;
    private const int TaskCount = 40;

    [Fact]
    public void SingleSlotPickupAdmission_KeepsOneActiveWithoutConflicts()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        int[] seeds = { 20261201, 20261202, 20261203 };

        foreach (int seed in seeds)
        {
            RunResult singleSlot = Run(venue, seed, 1);
            output.WriteLine(
                $"PICKUP-QUEUE,{venue.Id},{seed},single-slot," +
                $"{singleSlot.Completed},{singleSlot.Failed},{singleSlot.Cancelled}," +
                $"{singleSlot.P95CompletionSeconds?.ToString("0.###") ?? "NA"}," +
                $"{singleSlot.WaitingRobotTicks},{singleSlot.Recoveries}," +
                $"{singleSlot.AutoRetries},{singleSlot.MaxActiveAtPickup}," +
                $"{singleSlot.Conflicts}");
            Assert.Equal(0, singleSlot.Conflicts);
            Assert.Equal(1, singleSlot.MaxActiveAtPickup);
        }
    }

    [Fact]
    public void ExplicitQueueSensitivity_ComparesOneTwoThree()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        int[] seeds = { 20261201, 20261202, 20261203 };
        int[] capacities = { 1, 2, 3 };

        foreach (int seed in seeds)
        {
            foreach (int capacity in capacities)
            {
                RunResult result = Run(venue, seed, capacity);
                output.WriteLine(
                    $"PICKUP-QUEUE-SENSITIVITY,{venue.Id},{seed},{capacity}," +
                    $"{result.Completed},{result.Failed},{result.Cancelled}," +
                    $"{result.P95CompletionSeconds?.ToString("0.###") ?? "NA"}," +
                    $"{result.WaitingRobotTicks},{result.Recoveries}," +
                    $"{result.AutoRetries},{result.MaxActiveAtPickup}," +
                    $"{result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.InRange(
                    result.MaxActiveAtPickup,
                    0,
                    capacity);
            }
        }
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int seed,
        int pickupCapacity)
    {
        StationMap stations = CreateStations(venue, pickupCapacity);
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            FleetTuningOptions.EfficiencyFirst);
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
            stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false));

        IReadOnlyList<Station> pickups =
            stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            stations.GetByKind(StationKind.Drop);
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
        int maxActiveAtPickup = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                StepSeconds,
                snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            maxActiveAtPickup = Math.Max(
                maxActiveAtPickup,
                MaxActiveAtAnyPickup(tasks));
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
        return new RunResult(
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            Percentile(cycles, 0.95),
            metrics.WaitingRobotTicks,
            fleet.DeadlockRecoveryCount,
            fleet.DeadlockAutoRetryCount,
            maxActiveAtPickup,
            conflicts);
    }

    private static StationMap CreateStations(
        ShowcaseVenue venue,
        int pickupCapacity)
    {
        var usedQueueCells = new HashSet<GridPosition>();
        var stationCells = venue.Stations.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        var queueCells =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                StringComparer.Ordinal);
        var stations = new List<Station>(
            venue.Stations.Stations.Count);
        foreach (Station station in venue.Stations.Stations)
        {
            bool isPickup = station.Kind == StationKind.Pickup;
            int capacity = isPickup
                ? pickupCapacity
                : station.ServiceCapacity;
            stations.Add(Station.Create(
                station.Id,
                station.Kind,
                station.Cell,
                station.DwellSeconds,
                capacity));
            if (!isPickup)
            {
                IReadOnlyList<GridPosition> existingQueue =
                    venue.Stations.GetQueueCells(station.Id);
                if (existingQueue.Count > 0)
                {
                    queueCells[station.Id] = existingQueue;
                    usedQueueCells.UnionWith(existingQueue);
                }
                continue;
            }
            if (capacity == 1)
            {
                continue;
            }

            GridPosition[] queue = PickupQueueCandidates(station)
                .Where(cell =>
                    venue.Map.IsWalkable(cell) &&
                    !stationCells.Contains(cell) &&
                    usedQueueCells.Add(cell))
                .Take(capacity - 1)
                .ToArray();
            if (queue.Length != capacity - 1)
            {
                throw new InvalidOperationException(
                    $"站点 {station.Id} 无法找到足够的队列格。");
            }

            queueCells[station.Id] = queue;
        }

        return new StationMap(stations, queueCells);
    }

    private static IEnumerable<GridPosition> PickupQueueCandidates(
        Station station)
    {
        for (int distance = 1; distance <= 6; distance++)
        {
            yield return new GridPosition(
                station.Cell.Row,
                station.Cell.Column - distance);
            yield return new GridPosition(
                station.Cell.Row,
                station.Cell.Column + distance);
            yield return new GridPosition(
                station.Cell.Row - distance,
                station.Cell.Column);
            yield return new GridPosition(
                station.Cell.Row + distance,
                station.Cell.Column);
        }
    }

    private static int MaxActiveAtAnyPickup(
        IReadOnlyList<SortingTask> tasks) =>
        tasks
            .Where(task =>
                task.AssignedRobotId is not null &&
                task.State is TaskState.ToPickup or TaskState.Picking)
            .GroupBy(task => task.PickupStationId, StringComparer.Ordinal)
            .Select(group => group.Count())
            .DefaultIfEmpty(0)
            .Max();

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

    private sealed record RunResult(
        int Completed,
        int Failed,
        int Cancelled,
        double? P95CompletionSeconds,
        long WaitingRobotTicks,
        int Recoveries,
        int AutoRetries,
        int MaxActiveAtPickup,
        int Conflicts);
}
