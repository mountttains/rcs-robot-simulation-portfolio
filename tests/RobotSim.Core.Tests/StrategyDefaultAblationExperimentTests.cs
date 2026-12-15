using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// 当前生产策略默认值的一因子消融。
/// </summary>
public sealed class StrategyDefaultAblationExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;

    [Fact]
    public void CurrentDefaults_CompareOneSwitchDisabledOrEnabled()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215, 20261216 };
        int[] robotCounts = { 20, 30 };
        StrategyArm[] arms =
        [
            new("baseline", ScenarioTuningOptions.Default),
            new(
                "traffic-aware-off",
                new ScenarioTuningOptions(
                    TrafficAwarePlanning: false)),
            new(
                "hard-blockers-off",
                new ScenarioTuningOptions(
                    UseHardTrafficBlockers: false)),
            new(
                "retreat-peer-path-off",
                new ScenarioTuningOptions(
                    RetreatIntoPeersPath: false)),
            new(
                "avoid-reentry-off",
                new ScenarioTuningOptions(
                    AvoidDeadlockReentry: false)),
            new(
                "cooperative-evacuation-off",
                new ScenarioTuningOptions(
                    CooperativeEvacuation: false)),
            new(
                "reset-recovery-budget-on",
                new ScenarioTuningOptions(
                    ResetRecoveryBudgetAfterFailure: true)),
            new(
                "path-smoothing-off",
                new ScenarioTuningOptions(
                    EnablePathSmoothing: false)),
            new(
                "relay-after-drop-on",
                new ScenarioTuningOptions(
                    RelayAfterDrop: true)),
            new(
                "blocked-event-replan-off",
                new ScenarioTuningOptions(
                    EnableGoalReleaseReplanning: false,
                    EnableBlockedEventReplanning: false)),
        ];
        var results = new List<StrategyResult>();

        foreach (int robotCount in robotCounts)
        {
            int taskCount = robotCount * 2;
            foreach (int seed in seeds)
            {
                foreach (StrategyArm arm in arms)
                {
                    StrategyResult result = Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        arm);
                    results.Add(result);
                    output.WriteLine(
                        $"STRATEGY-ABLATION,{robotCount},{seed},{arm.Name}," +
                        $"{result.Completed},{result.Failed}," +
                        $"{result.Throughput:0.###}," +
                        $"{result.P95CycleSeconds?.ToString("0.###") ?? "NA"}," +
                        $"{result.WaitingRobotTicks},{result.Recoveries}," +
                        $"{result.EventInstalls},{result.PathPlans}," +
                        $"{result.DistanceMeters:0.###},{result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                }
            }
        }

        foreach (IGrouping<(int Robots, string Arm), StrategyResult> group in
                 results.GroupBy(result =>
                     (result.RobotCount, result.Arm)))
        {
            output.WriteLine(
                $"STRATEGY-SUMMARY,{group.Key.Robots},{group.Key.Arm}," +
                $"completed={group.Average(result => result.Completed):0.###}," +
                $"failed={group.Average(result => result.Failed):0.###}," +
                $"throughput={group.Average(result => result.Throughput):0.###}," +
                $"p95={group.Average(result => result.P95CycleSeconds ?? 0.0):0.###}," +
                $"wait={group.Average(result => result.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(result => result.Recoveries):0.###}," +
                $"events={group.Average(result => result.EventInstalls):0.###}," +
                $"plans={group.Average(result => result.PathPlans):0.###}," +
                $"distance={group.Average(result => result.DistanceMeters):0.###}");
        }
    }

    [Fact]
    public void OptimizedPathSmoothing_ComparesTrafficSafeOnAndOff()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215, 20261216 };
        int[] robotCounts = { 20, 30 };
        StrategyArm[] arms =
        [
            new("traffic-safe-smoothing-on", ScenarioTuningOptions.Default),
            new(
                "smoothing-off",
                new ScenarioTuningOptions(
                    EnablePathSmoothing: false)),
        ];
        var results = new List<StrategyResult>();

        foreach (int robotCount in robotCounts)
        {
            int taskCount = robotCount * 2;
            foreach (int seed in seeds)
            {
                foreach (StrategyArm arm in arms)
                {
                    StrategyResult result = Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        arm);
                    results.Add(result);
                    output.WriteLine(
                        $"OPTIMIZED-SMOOTHING,{robotCount},{seed},{arm.Name}," +
                        $"{result.Completed},{result.Failed}," +
                        $"{result.Throughput:0.###}," +
                        $"{result.P95CycleSeconds?.ToString("0.###") ?? "NA"}," +
                        $"{result.WaitingRobotTicks},{result.Recoveries}," +
                        $"{result.PathPlans},{result.DistanceMeters:0.###}," +
                        $"{result.TurnDegrees:0.###},{result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                }
            }
        }

        foreach (IGrouping<(int Robots, string Arm), StrategyResult> group in
                 results.GroupBy(result =>
                     (result.RobotCount, result.Arm)))
        {
            output.WriteLine(
                $"OPTIMIZED-SMOOTHING-SUMMARY,{group.Key.Robots},{group.Key.Arm}," +
                $"completed={group.Average(result => result.Completed):0.###}," +
                $"throughput={group.Average(result => result.Throughput):0.###}," +
                $"p95={group.Average(result => result.P95CycleSeconds ?? 0.0):0.###}," +
                $"wait={group.Average(result => result.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(result => result.Recoveries):0.###}," +
                $"plans={group.Average(result => result.PathPlans):0.###}," +
                $"distance={group.Average(result => result.DistanceMeters):0.###}," +
                $"turns={group.Average(result => result.TurnDegrees):0.###}");
        }
    }

    private static StrategyResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        StrategyArm arm)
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
                scenarioTuning: arm.Tuning);
        scenario.ConfigureAutoIssue(false);

        IReadOnlyList<Station> pickups =
            scenario.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            scenario.Stations.GetByKind(StationKind.Drop);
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
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            conflicts += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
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
        return new StrategyResult(
            robotCount,
            arm.Name,
            completed,
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.SimulatedSeconds > 0.0
                ? completed / (metrics.SimulatedSeconds / 60.0)
                : 0.0,
            Percentile(cycles, 0.95),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.EventReplanInstalledCount,
            metrics.PathPlanningCount,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalTurnDegrees,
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

    private sealed record StrategyArm(
        string Name,
        ScenarioTuningOptions Tuning);

    private sealed record StrategyResult(
        int RobotCount,
        string Arm,
        int Completed,
        int Failed,
        double Throughput,
        double? P95CycleSeconds,
        long WaitingRobotTicks,
        int Recoveries,
        int EventInstalls,
        int PathPlans,
        double DistanceMeters,
        double TurnDegrees,
        int Conflicts);
}
