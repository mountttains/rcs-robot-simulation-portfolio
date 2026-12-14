using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>ADR-0011 的有限执行失败处置对照实验。</summary>
public sealed class TaskExecutionFailureExperimentTests(ITestOutputHelper output)
{
    [Fact]
    public void FixedVenues_ComparePreserveAndReassignBeforePickup()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var records = new List<FailurePolicyRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(4, robotCount * 2);
                foreach (int seed in seeds)
                {
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        new PreserveTaskExecutionFailurePolicy(),
                        "preserve"));
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        new ReassignBeforePickupExecutionFailurePolicy(),
                        "reassign-before-pickup"));
                }
            }
        }

        foreach (FailurePolicyRun record in records)
        {
            output.WriteLine(
                $"EXEC-FAILURE,{record.VenueId},{record.RobotCount},{record.TaskCount}," +
                $"{record.Seed},{record.Policy},{record.Completed},{record.Failed}," +
                $"{record.Cancelled},{record.Reassignments},{record.P95CycleSeconds?.ToString("0.###") ?? "NA"}," +
                $"{record.DistanceMeters:0.###},{record.WaitingTicks},{record.Conflicts}");
        }

        var comparisons = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .Select(group => (
                Preserve: group.Single(record => record.Policy == "preserve"),
                Reassign: group.Single(record => record.Policy == "reassign-before-pickup")))
            .ToArray();
        int improved = comparisons.Count(pair =>
            pair.Reassign.Completed > pair.Preserve.Completed);
        int regressed = comparisons.Count(pair =>
            pair.Reassign.Completed < pair.Preserve.Completed);
        int tied = comparisons.Length - improved - regressed;

        output.WriteLine(
            $"EXEC-FAILURE-SUMMARY,pairs={comparisons.Length},improved={improved}," +
            $"regressed={regressed},tied={tied}," +
            $"preserveCompleted={comparisons.Average(pair => pair.Preserve.Completed):0.###}," +
            $"reassignCompleted={comparisons.Average(pair => pair.Reassign.Completed):0.###}," +
            $"reassignments={comparisons.Sum(pair => pair.Reassign.Reassignments)}");

        foreach (var regression in comparisons
                     .Where(pair => pair.Reassign.Completed < pair.Preserve.Completed)
                     .OrderBy(pair => pair.Preserve.VenueId, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Preserve.RobotCount)
                     .ThenBy(pair => pair.Preserve.Seed))
        {
            output.WriteLine(
                $"EXEC-FAILURE-REGRESSION,{regression.Preserve.VenueId}," +
                $"{regression.Preserve.RobotCount},{regression.Preserve.Seed}," +
                $"{regression.Preserve.Completed},{regression.Reassign.Completed}," +
                $"{regression.Preserve.DistanceMeters:0.###}," +
                $"{regression.Reassign.DistanceMeters:0.###}");
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * 2,
            records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.InRange(
                record.Completed + record.Failed + record.Cancelled,
                0,
                record.TaskCount);
        });

        FailurePolicyRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(4, robotCounts[0] * 2),
            seeds[0],
            new ReassignBeforePickupExecutionFailurePolicy(),
            "reassign-before-pickup");
        Assert.Equal(
            records.Single(record =>
                record.VenueId == venues[0].Id &&
                record.RobotCount == robotCounts[0] &&
                record.Seed == seeds[0] &&
                record.Policy == "reassign-before-pickup"),
            repeated);
    }

    private static FailurePolicyRun Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        ITaskExecutionFailurePolicy policy,
        string policyName)
    {
        const double stepSeconds = 0.05;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            FleetTuningOptions.EfficiencyFirst with
            {
                FailedRetryCooldownTicks = 0,
            },
            devicePortFactory: robot =>
                robot.RobotId == "R01"
                    ? new AlwaysRejectingDevicePort(robot.RobotId)
                    : new SimulationDeviceAdapter(robot));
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
                NoProgressTimeoutSeconds: 60.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false),
            executionFailurePolicy: policy);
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
        for (int tick = 0; tick < 4000; tick++)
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
        return new FailurePolicyRun(
            venue.Id,
            robotCount,
            taskCount,
            seed,
            policyName,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            tasks.Sum(task => task.ExecutionReassignmentCount),
            Percentile(cycles, 0.95),
            metrics.TotalDrivingDistanceMeters,
            metrics.WaitingRobotTicks,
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

    private sealed record FailurePolicyRun(
        string VenueId,
        int RobotCount,
        int TaskCount,
        int Seed,
        string Policy,
        int Completed,
        int Failed,
        int Cancelled,
        int Reassignments,
        double? P95CycleSeconds,
        double DistanceMeters,
        long WaitingTicks,
        int Conflicts);

    private sealed class AlwaysRejectingDevicePort(string robotId)
        : IRobotDevicePort
    {
        public string RobotId { get; } = robotId;

        public DeviceCommandResult TrySubmit(RobotCommand command) =>
            new(DeviceCommandAcceptance.Rejected, "实验注入设备拒绝");

        public DeviceRobotState CaptureState() =>
            new(
                RobotId,
                default,
                0.0,
                true,
                DeviceCommandAcceptance.Rejected);
    }
}
