using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public class TaskAssignmentFairnessExperimentTests
{
    private const int RobotCount = 20;
    private const int TickCount = 6_000;

    [Fact]
    public void FairAssignmentAndInitialPlacement_CompareAcrossThreeSeeds()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center");
        int[] seeds = [20261201, 20261202, 20261203];
        Variant[] variants =
        [
            new(
                "nearest-near",
                new NearestIdleRobotAssignmentPolicy(),
                InitialRobotPlacementOptions.NearStandby),
            new(
                "fair-near",
                new LeastAssignedNearestIdleRobotAssignmentPolicy(),
                InitialRobotPlacementOptions.NearStandby),
            new(
                "round-robin-near",
                new RoundRobinIdleRobotAssignmentPolicy(),
                InitialRobotPlacementOptions.NearStandby),
            new(
                "nearest-stratified",
                new NearestIdleRobotAssignmentPolicy(),
                null),
            new(
                "fair-stratified",
                new LeastAssignedNearestIdleRobotAssignmentPolicy(),
                null),
        ];

        var results = new List<RunResult>();
        foreach (int seed in seeds)
        {
            foreach (Variant variant in variants)
            {
                InitialRobotPlacementOptions placement =
                    variant.FixedPlacement
                    ?? new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed);
                results.Add(Run(
                    venue,
                    seed,
                    variant,
                    placement));
            }
        }

        foreach (RunResult result in results)
        {
            Console.WriteLine(
                $"TASK-FAIRNESS,{result.Variant},{result.Seed}," +
                $"{result.DistinctAssignedRobots},{result.MaxFirstAssignedSeconds:R}," +
                $"{result.Completed},{result.Failed},{result.WaitingRobotTicks}," +
                $"{result.TotalDrivingDistanceMeters:R},{result.FailureSummary}");
        }

        RunResult[] fair = results
            .Where(result => result.Variant.StartsWith(
                "fair-",
                StringComparison.Ordinal))
            .ToArray();
        Assert.All(
            fair,
            result => Assert.Equal(
                RobotCount,
                result.DistinctAssignedRobots));
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int seed,
        Variant variant,
        InitialRobotPlacementOptions placement)
    {
        AlgorithmProfile profile =
            AlgorithmProfile.Default.WithTaskAssignmentPolicyId(
                TaskPolicyIdentity.Describe(
                    variant.AssignmentPolicy));
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                RobotCount,
                2.0,
                90.0,
                profile,
                initialPlacementOptions: placement,
                assignmentPolicy: variant.AssignmentPolicy);
        var firstAssigned = new Dictionary<string, double>(
            StringComparer.Ordinal);
        for (int tick = 0; tick < TickCount; tick++)
        {
            scenario.Step();
            foreach (SortingTask task in scenario.Dispatcher.Tasks)
            {
                if (task.AssignedRobotId is { } robotId)
                {
                    firstAssigned.TryAdd(
                        robotId,
                        scenario.SimulatedSeconds);
                }
            }
        }

        ThroughputSnapshot throughput =
            scenario.Dispatcher.CaptureThroughputSnapshot(
                scenario.SimulatedSeconds);
        FleetRuntimeMetrics runtime = scenario.RuntimeMetrics;
        return new RunResult(
            variant.Name,
            seed,
            firstAssigned.Count,
            firstAssigned.Count == 0
                ? double.NaN
                : firstAssigned.Values.Max(),
            throughput.CompletedTasks,
            throughput.FailedTasks,
            runtime.WaitingRobotTicks,
            runtime.TotalDrivingDistanceMeters,
            string.Join(
                ";",
                scenario.Dispatcher.Tasks
                    .Where(task => task.IsTerminal)
                    .GroupBy(task =>
                        task.LastFailureCode ?? "unknown",
                        StringComparer.Ordinal)
                    .OrderBy(group => group.Key, StringComparer.Ordinal)
                    .Select(group =>
                        $"{group.Key}:{group.Count()}")));
    }

    private sealed record Variant(
        string Name,
        ITaskAssignmentPolicy AssignmentPolicy,
        InitialRobotPlacementOptions? FixedPlacement);

    private sealed record RunResult(
        string Variant,
        int Seed,
        int DistinctAssignedRobots,
        double MaxFirstAssignedSeconds,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        double TotalDrivingDistanceMeters,
        string FailureSummary);
}
