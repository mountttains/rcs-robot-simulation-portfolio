using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>四种可切换场地的平滑策略与遗留问题采样。</summary>
public sealed class PathSmoothingCrossVenueExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;

    [Fact]
    public void SelectableVenues_CompareSmoothingModesAndIdleDropOccupancy()
    {
        int[] seeds = { 20261214, 20261215, 20261216 };
        SmoothingArm[] arms =
        [
            new(
                "objective-only",
                PathSmoothingMode.ObjectiveOnly),
            new(
                "traffic-safe",
                PathSmoothingMode.TrafficSafe),
            new(
                "off",
                PathSmoothingMode.Off),
        ];
        var results = new List<SmoothingResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.Selectable)
        {
            foreach (int seed in seeds)
            {
                foreach (SmoothingArm arm in arms)
                {
                    SmoothingResult result = Run(
                        venue,
                        seed,
                        arm);
                    results.Add(result);
                    output.WriteLine(
                        $"SMOOTHING-VENUE,{venue.Id},{seed},{arm.Name}," +
                        $"{result.Completed},{result.Failed}," +
                        $"{result.Throughput:0.###}," +
                        $"{result.P95CycleSeconds?.ToString("0.###") ?? "NA"}," +
                        $"{result.WaitingRobotTicks},{result.Recoveries}," +
                        $"{result.PathPlans},{result.DistanceMeters:0.###}," +
                        $"{result.TurnDegrees:0.###},{result.MaxIdleAtDrop}," +
                        $"{result.IdleAtDropSamples},{result.EventInstalls}," +
                        $"{result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                }
            }
        }

        foreach (IGrouping<(string Venue, string Arm), SmoothingResult> group in
                 results.GroupBy(result =>
                     (result.Venue, result.Arm)))
        {
            output.WriteLine(
                $"SMOOTHING-VENUE-SUMMARY,{group.Key.Venue},{group.Key.Arm}," +
                $"completed={group.Average(result => result.Completed):0.###}," +
                $"throughput={group.Average(result => result.Throughput):0.###}," +
                $"p95={group.Average(result => result.P95CycleSeconds ?? 0.0):0.###}," +
                $"wait={group.Average(result => result.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(result => result.Recoveries):0.###}," +
                $"plans={group.Average(result => result.PathPlans):0.###}," +
                $"distance={group.Average(result => result.DistanceMeters):0.###}," +
                $"turns={group.Average(result => result.TurnDegrees):0.###}," +
                $"maxIdleDrop={group.Average(result => result.MaxIdleAtDrop):0.###}," +
                $"idleDropSamples={group.Average(result => result.IdleAtDropSamples):0.###}," +
                $"events={group.Average(result => result.EventInstalls):0.###}");
        }
    }

    private static SmoothingResult Run(
        ShowcaseVenue venue,
        int seed,
        SmoothingArm arm)
    {
        const int robotCount = 20;
        const int taskCount = 40;
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                scenarioTuning: new ScenarioTuningOptions(
                    PathSmoothingMode: arm.Mode));
        scenario.ConfigureAutoIssue(false);

        IReadOnlyList<Station> pickups =
            scenario.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            scenario.Stations.GetByKind(StationKind.Drop);
        var dropCells = drops
            .SelectMany(station =>
                new[]
                {
                    StationServiceCell.Resolve(
                        scenario.Map,
                        station),
                }
                .Concat(scenario.Stations.GetQueueCells(station.Id)))
            .ToHashSet();
        var tasks = new List<SortingTask>(taskCount);
        for (int index = 0; index < taskCount; index++)
        {
            tasks.Add(scenario.Dispatcher.CreateTask(
                pickups[index % pickups.Count].Id,
                drops[(index + 1) % drops.Count].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        int maxIdleAtDrop = 0;
        int idleAtDropSamples = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot =
                scenario.Fleet.GetSnapshot();
            conflicts += supervisor.Check(snapshot).Count;
            HashSet<string> busyRobotIds = tasks
                .Where(task =>
                    task.AssignedRobotId is not null &&
                    !task.IsTerminal)
                .Select(task => task.AssignedRobotId!)
                .ToHashSet(StringComparer.Ordinal);
            int idleAtDrop = snapshot.Robots.Count(robot =>
                robot.HasValidCell &&
                dropCells.Contains(robot.ValidCell!.Value) &&
                !busyRobotIds.Contains(robot.RobotId) &&
                robot.State is
                    DispatchState.Idle or DispatchState.Arrived);
            maxIdleAtDrop = Math.Max(maxIdleAtDrop, idleAtDrop);
            idleAtDropSamples += idleAtDrop;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        double[] cycles = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();
        int completed = cycles.Length;
        return new SmoothingResult(
            venue.Id,
            arm.Name,
            completed,
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.SimulatedSeconds > 0.0
                ? completed / (metrics.SimulatedSeconds / 60.0)
                : 0.0,
            Percentile(cycles, 0.95),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.PathPlanningCount,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalTurnDegrees,
            maxIdleAtDrop,
            idleAtDropSamples,
            metrics.EventReplanInstalledCount,
            conflicts);
    }

    private static double? Percentile(
        double[] values,
        double percentile)
    {
        if (values.Length == 0)
        {
            return null;
        }

        double[] ordered = values.OrderBy(value => value).ToArray();
        int index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return ordered[Math.Clamp(index, 0, ordered.Length - 1)];
    }

    private sealed record SmoothingArm(
        string Name,
        PathSmoothingMode Mode);

    private sealed record SmoothingResult(
        string Venue,
        string Arm,
        int Completed,
        int Failed,
        double Throughput,
        double? P95CycleSeconds,
        long WaitingRobotTicks,
        int Recoveries,
        int PathPlans,
        double DistanceMeters,
        double TurnDegrees,
        int MaxIdleAtDrop,
        int IdleAtDropSamples,
        int EventInstalls,
        int Conflicts);
}
