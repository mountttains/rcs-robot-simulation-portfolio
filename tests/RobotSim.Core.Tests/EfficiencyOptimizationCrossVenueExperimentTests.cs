using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// EXP-0104：四场地核对空闲离场、路线缓存与密集车队预设。
/// </summary>
public sealed class EfficiencyOptimizationCrossVenueExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;

    [Fact]
    public void SelectableVenues_CompareIdleEvacuationDelays()
    {
        int[] seeds = { 20261214, 20261215, 20261216 };
        Arm[] arms =
        [
            new("idle-delay-20", true, 20),
            new("idle-delay-100", true, 100),
            new("idle-delay-200", true, 200),
            new("idle-evacuation-off", false, 20),
        ];
        var results = new List<RunResult>();

        foreach (ShowcaseVenue venue in ShowcaseVenue.Selectable)
        {
            foreach (int seed in seeds)
            {
                foreach (Arm arm in arms)
                {
                    RunResult result = Run(
                        venue,
                        robotCount: 20,
                        taskCount: 40,
                        seed,
                        arm.Name,
                        new ScenarioTuningOptions(
                            EnableIdleEvacuation: arm.IdleEvacuation,
                            IdleEvacuationDelayTicks: arm.DelayTicks,
                            EnableRoutePlanningCache: true,
                            EnableFleetScaleStrategyPreset: false));
                    results.Add(result);
                    output.WriteLine(Format(result));
                    Assert.Equal(0, result.Conflicts);
                }
            }
        }

        foreach (IGrouping<(string Venue, string Arm), RunResult> group in
                 results.GroupBy(result => (result.Venue, result.Arm)))
        {
            output.WriteLine(
                $"EFFICIENCY-OPT-SUMMARY,{group.Key.Venue}," +
                $"{group.Key.Arm}," +
                $"completed={group.Average(item => item.Completed):0.###}," +
                $"failed={group.Average(item => item.Failed):0.###}," +
                $"throughput={group.Average(item => item.Throughput):0.###}," +
                $"wait={group.Average(item => item.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(item => item.Recoveries):0.###}," +
                $"plannerCalls={group.Average(item => item.PlannerCalls):0.###}," +
                $"cacheHits={group.Average(item => item.CacheHits):0.###}," +
                $"evacuations={group.Average(item => item.IdleEvacuations):0.###}," +
                $"maxIdleDrop={group.Average(item => item.MaxIdleAtDrop):0.###}," +
                $"idleDropSamples={group.Average(item => item.IdleAtDropSamples):0.###}," +
                $"distance={group.Average(item => item.DistanceMeters):0.###}");
        }
    }

    [Fact]
    public void DenseSortingFleet_ComparesPresetAndBalancedBaseline()
    {
        int[] seeds = { 20261214, 20261215, 20261216 };
        (string Name, bool Enabled)[] arms =
        [
            ("dense-fleet-preset", true),
            ("balanced-baseline", false),
        ];
        var results = new List<RunResult>();

        foreach (int seed in seeds)
        {
            foreach ((string name, bool enabled) in arms)
            {
                RunResult result = Run(
                    ShowcaseVenue.Default,
                    robotCount: 30,
                    taskCount: 60,
                    seed,
                    name,
                    new ScenarioTuningOptions(
                        EnableFleetScaleStrategyPreset: enabled));
                results.Add(result);
                output.WriteLine(Format(result));
                Assert.Equal(0, result.Conflicts);
            }
        }

        foreach (IGrouping<string, RunResult> group in
                 results.GroupBy(result => result.Arm))
        {
            output.WriteLine(
                $"EFFICIENCY-PRESET-SUMMARY,{group.Key}," +
                $"completed={group.Average(item => item.Completed):0.###}," +
                $"failed={group.Average(item => item.Failed):0.###}," +
                $"throughput={group.Average(item => item.Throughput):0.###}," +
                $"wait={group.Average(item => item.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(item => item.Recoveries):0.###}," +
                $"plannerCalls={group.Average(item => item.PlannerCalls):0.###}," +
                $"cacheHits={group.Average(item => item.CacheHits):0.###}," +
                $"evacuations={group.Average(item => item.IdleEvacuations):0.###}," +
                $"maxIdleDrop={group.Average(item => item.MaxIdleAtDrop):0.###}");
        }
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        string arm,
        ScenarioTuningOptions tuning)
    {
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
                scenarioTuning: tuning);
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
                }.Concat(
                    scenario.Stations.GetQueueCells(station.Id)))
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
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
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
        return new RunResult(
            venue.Id,
            arm,
            seed,
            completed,
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.SimulatedSeconds > 0.0
                ? completed / (metrics.SimulatedSeconds / 60.0)
                : 0.0,
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.PathPlanningCount,
            metrics.PathPlannerInvocationCount,
            metrics.PathCacheHitCount,
            scenario.Dispatcher.IdleEvacuationAcceptedCount,
            metrics.TotalDrivingDistanceMeters,
            maxIdleAtDrop,
            idleAtDropSamples,
            conflicts);
    }

    private static string Format(RunResult result) =>
        $"EFFICIENCY-OPT,{result.Venue},{result.Arm},{result.Seed}," +
        $"{result.Completed},{result.Failed},{result.Throughput:0.###}," +
        $"{result.WaitingRobotTicks},{result.Recoveries}," +
        $"{result.PathPlans},{result.PlannerCalls},{result.CacheHits}," +
        $"{result.IdleEvacuations}," +
        $"{result.DistanceMeters:0.###},{result.MaxIdleAtDrop}," +
        $"{result.IdleAtDropSamples},{result.Conflicts}";

    private sealed record Arm(
        string Name,
        bool IdleEvacuation,
        int DelayTicks);

    private sealed record RunResult(
        string Venue,
        string Arm,
        int Seed,
        int Completed,
        int Failed,
        double Throughput,
        long WaitingRobotTicks,
        int Recoveries,
        int PathPlans,
        int PlannerCalls,
        int CacheHits,
        int IdleEvacuations,
        double DistanceMeters,
        int MaxIdleAtDrop,
        int IdleAtDropSamples,
        int Conflicts);
}
