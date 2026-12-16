using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class ObservedPrefixReclaimExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter20_DesignPilot_ComparesObservedPrefixReclaim()
    {
        foreach (int seed in new[] { 20261280, 20261281, 20261282 })
        {
            Write("single", Run(seed, enabled: false));
            Write("reclaim", Run(seed, enabled: true));
        }
    }

    private void Write(string arm, RunResult result) =>
        output.WriteLine(
            $"EXP0128|{arm}|{result.Seed}|" +
            $"{result.Completed}|{result.Failed}|" +
            $"{result.Wait}|{result.Recovery}|{result.Conflicts}|" +
            $"{result.Candidates}|{result.Attempts}|" +
            $"{result.Granted}|{result.Released}|{result.Reason}");

    private static RunResult Run(int seed, bool enabled)
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                fleetTuning:
                    FleetTuningOptions.IntersectionAwareFallback with
                    {
                        ObservedPrefixReclaim = enabled,
                    },
                trafficScheduler: new FixedLaneTrafficScheduler(
                    new AcyclicTrafficScheduler(int.MaxValue),
                    layout),
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false));
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            scenario.Step();
            conflicts += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
        }
        IReadOnlyList<SortingTask> tasks =
            scenario.Dispatcher.Tasks;
        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        var result = new RunResult(
            seed,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            conflicts,
            metrics.ObservedPrefixCandidateCount,
            metrics.ObservedPrefixReclaimAttemptCount,
            metrics.ObservedPrefixReclaimGrantedCount,
            metrics.ObservedPrefixReclaimReleasedCellCount,
            metrics.ObservedPrefixReclaimLastOutcome ??
                string.Empty);
        Assert.Equal(0, result.Conflicts);
        if (enabled)
        {
            Assert.True(result.Candidates > 0);
            Assert.True(result.Attempts > 0);
            Assert.True(result.Granted > 0);
        }
        return result;
    }

    private sealed record RunResult(
        int Seed,
        int Completed,
        int Failed,
        long Wait,
        long Recovery,
        int Conflicts,
        long Candidates,
        long Attempts,
        long Granted,
        long Released,
        string Reason);
}
