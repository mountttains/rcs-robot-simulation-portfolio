using RobotSim.Core.Algorithms;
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

/// <summary>
/// 固定场景下比较上料口与格口的容量 2/3 组合。
/// </summary>
public sealed class StationCapacitySensitivityExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 6000;
    private const int RobotCount = 20;
    private const int TaskCount = 40;

    [Fact]
    public void SortingCenter_TwentyRobots_ComparesStationCapacityTwoAndThree()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds =
        {
            20261214,
            20261215,
            20261216,
            20261217,
            20261218,
        };
        CapacityArm[] arms =
        [
            new("pickup2-drop2", PickupCapacity: 2, DropCapacity: 2),
            new("pickup3-drop2", PickupCapacity: 3, DropCapacity: 2),
            new("pickup2-drop3", PickupCapacity: 2, DropCapacity: 3),
            new("pickup3-drop3", PickupCapacity: 3, DropCapacity: 3),
        ];
        var results = new List<CapacityResult>();

        foreach (int seed in seeds)
        {
            foreach (CapacityArm arm in arms)
            {
                CapacityResult result = Run(venue, seed, arm);
                results.Add(result);
                output.WriteLine(
                    $"STATION-CAPACITY,{venue.Id},{seed},{arm.Name}," +
                    $"{result.FirstAssigned},{result.Completed},{result.Failed}," +
                    $"{result.ThroughputPerMinute:0.###}," +
                    $"{result.P95CycleSeconds?.ToString("0.###") ?? "NA"}," +
                    $"{result.WaitingRobotTicks},{result.Recoveries}," +
                    $"{result.MaxActivePickup},{result.MaxActiveDrop}," +
                    $"{result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.InRange(
                    result.MaxActivePickup,
                    0,
                    arm.PickupCapacity);
                Assert.InRange(
                    result.MaxActiveDrop,
                    0,
                    arm.DropCapacity);
            }
        }

        foreach (CapacityArm arm in arms)
        {
            CapacityResult[] armResults = results
                .Where(result => result.Arm == arm.Name)
                .ToArray();
            output.WriteLine(
                $"STATION-CAPACITY-SUMMARY,{arm.Name}," +
                $"completed={armResults.Average(result => result.Completed):0.###}," +
                $"throughput={armResults.Average(result => result.ThroughputPerMinute):0.###}," +
                $"p95={armResults.Average(result => result.P95CycleSeconds ?? 0.0):0.###}," +
                $"wait={armResults.Average(result => result.WaitingRobotTicks):0.###}," +
                $"recovery={armResults.Average(result => result.Recoveries):0.###}," +
                $"first={armResults.Average(result => result.FirstAssigned):0.###}");
        }
    }

    [Fact]
    public void PickupCapacity_ComparesOneTwoThreeAcrossFleetSizes()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds =
        {
            20261214,
            20261215,
            20261216,
            20261217,
            20261218,
        };
        int[] robotCounts = { 20, 30, 40 };
        int[] pickupCapacities = { 1, 2, 3 };
        var results = new List<CapacityResult>();

        foreach (int robotCount in robotCounts)
        {
            int taskCount = robotCount * 2;
            foreach (int seed in seeds)
            {
                foreach (int pickupCapacity in pickupCapacities)
                {
                    var arm = new CapacityArm(
                        $"pickup{pickupCapacity}-drop2",
                        pickupCapacity,
                        DropCapacity: 2);
                    CapacityResult result = Run(
                        venue,
                        seed,
                        arm,
                        robotCount,
                        taskCount);
                    results.Add(result);
                    output.WriteLine(
                        $"PICKUP-SCALE,{venue.Id},{robotCount},{seed}," +
                        $"{pickupCapacity},{result.Completed},{result.Failed}," +
                        $"{result.ThroughputPerMinute:0.###}," +
                        $"{result.P95CycleSeconds?.ToString("0.###") ?? "NA"}," +
                        $"{result.WaitingRobotTicks},{result.Recoveries}," +
                        $"{result.FirstAssigned},{result.MaxActivePickup}," +
                        $"{result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.InRange(
                        result.MaxActivePickup,
                        0,
                        pickupCapacity);
                }
            }
        }

        foreach (IGrouping<(int Robots, string Arm), CapacityResult> group in
                 results.GroupBy(result => (result.RobotCount, result.Arm)))
        {
            output.WriteLine(
                $"PICKUP-SCALE-SUMMARY,{group.Key.Robots},{group.Key.Arm}," +
                $"completed={group.Average(result => result.Completed):0.###}," +
                $"throughput={group.Average(result => result.ThroughputPerMinute):0.###}," +
                $"p95={group.Average(result => result.P95CycleSeconds ?? 0.0):0.###}," +
                $"wait={group.Average(result => result.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(result => result.Recoveries):0.###}," +
                $"first={group.Average(result => result.FirstAssigned):0.###}");
        }
    }

    private static CapacityResult Run(
        ShowcaseVenue venue,
        int seed,
        CapacityArm arm,
        int robotCount = RobotCount,
        int taskCount = TaskCount)
    {
        StationMap stations = CreateStations(
            venue,
            arm.PickupCapacity,
            arm.DropCapacity);
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning,
            pathPlanner: new AStarPathPlanner(),
            trafficScheduler: new AcyclicTrafficScheduler(int.MaxValue));
        AddRobots(fleet, venue, seed, robotCount);

        var dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false),
            assignmentPolicy:
                new LeastAssignedTrafficAwareIdleRobotAssignmentPolicy());

        IReadOnlyList<Station> pickups =
            stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            stations.GetByKind(StationKind.Drop);
        var tasks = new List<SortingTask>(taskCount);
        for (int index = 0; index < taskCount; index++)
        {
            Station pickup = pickups[index % pickups.Count];
            Station drop = drops[(index + 1) % drops.Count];
            tasks.Add(dispatcher.CreateTask(
                pickup.Id,
                drop.Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        int maxActivePickup = 0;
        int maxActiveDrop = 0;
        int firstAssigned = 0;
        double elapsedSeconds = 0.0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                StepSeconds,
                snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            maxActivePickup = Math.Max(
                maxActivePickup,
                MaxActiveAtStation(tasks, isPickup: true));
            maxActiveDrop = Math.Max(
                maxActiveDrop,
                MaxActiveAtStation(tasks, isPickup: false));
            if (tick == 0)
            {
                firstAssigned = tasks.Count(task =>
                    task.AssignedRobotId is not null);
            }

            elapsedSeconds = snapshot.SimulatedSeconds;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        double[] cycles = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();
        int completed = cycles.Length;
        return new CapacityResult(
            robotCount,
            taskCount,
            arm.Name,
            firstAssigned,
            completed,
            tasks.Count(task => task.State == TaskState.Failed),
            elapsedSeconds > 0.0
                ? completed / (elapsedSeconds / 60.0)
                : 0.0,
            Percentile(cycles, 0.95),
            fleet.GetRuntimeMetrics().WaitingRobotTicks,
            fleet.DeadlockRecoveryCount,
            maxActivePickup,
            maxActiveDrop,
            conflicts);
    }

    private static StationMap CreateStations(
        ShowcaseVenue venue,
        int pickupCapacity,
        int dropCapacity)
    {
        var stationCells = venue.Stations.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        var usedQueueCells = new HashSet<GridPosition>();
        var queueCells =
            new Dictionary<string, IReadOnlyList<GridPosition>>(
                StringComparer.Ordinal);
        var stations = new List<Station>(
            venue.Stations.Stations.Count);
        foreach (Station station in venue.Stations.Stations)
        {
            int capacity = station.Kind switch
            {
                StationKind.Pickup => pickupCapacity,
                StationKind.Drop => dropCapacity,
                _ => station.ServiceCapacity,
            };
            stations.Add(Station.Create(
                station.Id,
                station.Kind,
                station.Cell,
                station.DwellSeconds,
                capacity));
            if (capacity == 1)
            {
                continue;
            }

            GridPosition[] queue = QueueCandidates(station)
                .Where(cell =>
                    venue.Map.IsWalkable(cell) &&
                    !stationCells.Contains(cell) &&
                    usedQueueCells.Add(cell))
                .Take(capacity - 1)
                .ToArray();
            if (queue.Length != capacity - 1)
            {
                throw new InvalidOperationException(
                    $"站点 {station.Id} 无法找到容量 {capacity} 所需队列格。");
            }

            queueCells[station.Id] = queue;
        }

        return new StationMap(stations, queueCells);
    }

    private static IEnumerable<GridPosition> QueueCandidates(
        Station station)
    {
        for (int distance = 1; distance <= 8; distance++)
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

    private static int MaxActiveAtStation(
        IReadOnlyList<SortingTask> tasks,
        bool isPickup)
    {
        return tasks
            .Where(task =>
                task.AssignedRobotId is not null &&
                (isPickup
                    ? task.State is TaskState.ToPickup or TaskState.Picking
                    : task.State is TaskState.ToDrop or TaskState.Dropping))
            .GroupBy(
                task => isPickup
                    ? task.PickupStationId
                    : task.DropStationId,
                StringComparer.Ordinal)
            .Select(group => group.Count())
            .DefaultIfEmpty(0)
            .Max();
    }

    private static void AddRobots(
        FleetSimulation fleet,
        ShowcaseVenue venue,
        int seed,
        int robotCount)
    {
        var occupied = new HashSet<GridPosition>();
        var random = new Random(seed);
        GridPosition[] candidates = Enumerable.Range(0, venue.Map.Rows)
            .SelectMany(row => Enumerable.Range(0, venue.Map.Columns)
                .Select(column => new GridPosition(row, column)))
            .Where(cell =>
                venue.Map.IsWalkable(cell) &&
                venue.Stations.FindByCell(cell) is null)
            .OrderBy(cell => random.Next())
            .ToArray();
        int candidateIndex = 0;
        for (int index = 0; index < robotCount; index++)
        {
            GridPosition cell;
            if (index < venue.StandbyCells.Count)
            {
                cell = venue.StandbyCells[index];
            }
            else
            {
                cell = candidates[candidateIndex++];
            }

            if (!occupied.Add(cell))
            {
                index--;
                continue;
            }

            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{index + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                2.0,
                180.0));
        }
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

    private sealed record CapacityArm(
        string Name,
        int PickupCapacity,
        int DropCapacity);

    private sealed record CapacityResult(
        int RobotCount,
        int TaskCount,
        string Arm,
        int FirstAssigned,
        int Completed,
        int Failed,
        double ThroughputPerMinute,
        double? P95CycleSeconds,
        long WaitingRobotTicks,
        int Recoveries,
        int MaxActivePickup,
        int MaxActiveDrop,
        int Conflicts);
}
