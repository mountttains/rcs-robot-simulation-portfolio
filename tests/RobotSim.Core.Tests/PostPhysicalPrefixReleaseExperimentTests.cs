using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class PostPhysicalPrefixReleaseExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter20_DesignPilot_ComparesPhysicalPrefixRelease()
    {
        foreach (int seed in new[] { 20261280, 20261281, 20261282 })
        {
            Write("EXP0143", "single", Run(seed, enabled: false));
            Write("EXP0143", "release", Run(seed, enabled: true));
        }
    }

    [Fact]
    public void SortingCenter20_IndependentConfirmation_ComparesPhysicalPrefixRelease()
    {
        foreach (int seed in new[] { 20261283, 20261284, 20261285 })
        {
            Write("EXP0143", "single", Run(seed, enabled: false));
            Write("EXP0143", "release", Run(seed, enabled: true));
        }
    }

    [Fact]
    public void SortingCenter20_DesignLongRun6000_ComparesPhysicalPrefixRelease()
    {
        foreach (int seed in new[] { 20261280, 20261281, 20261282 })
        {
            Write(
                "EXP0143",
                "single",
                Run(seed, enabled: false, ticks: 6000));
            Write(
                "EXP0143",
                "release",
                Run(seed, enabled: true, ticks: 6000));
        }
    }

    [Fact]
    public void SortingCenter20_IndependentLongRun6000_ComparesPhysicalPrefixRelease()
    {
        foreach (int seed in new[] { 20261283, 20261284, 20261285 })
        {
            Write(
                "EXP0143",
                "single",
                Run(seed, enabled: false, ticks: 6000));
            Write(
                "EXP0143",
                "release",
                Run(seed, enabled: true, ticks: 6000));
        }
    }

    [Fact]
    public void SortingCenter20_LongRunRegressions_IncludeStagedCommitments()
    {
        foreach (int seed in new[] { 20261280, 20261285 })
        {
            Write(
                "EXP0144",
                "single",
                Run(seed, enabled: false, ticks: 6000));
            Write(
                "EXP0144",
                "release",
                Run(seed, enabled: true, ticks: 6000));
        }
    }

    [Fact]
    public void SortingCenter20_TaskRouteCommitments_ComparePrefixRelease()
    {
        foreach (int seed in new[] { 20261280, 20261281, 20261282 })
        {
            Write(
                "EXP0145",
                "single",
                Run(
                    seed,
                    enabled: false,
                    taskRouteCommitments: true));
            Write(
                "EXP0145",
                "release",
                Run(
                    seed,
                    enabled: true,
                    taskRouteCommitments: true));
        }
    }

    [Fact]
    public void SortingCenterOne_TaskRouteCommitments_PrefixReleaseDiagnostic()
    {
        foreach (int seed in new[] { 20261280, 20261281 })
        {
            Write(
                "EXP0146",
                "single",
                Run(
                    seed,
                    enabled: false,
                    robotCount: 1,
                    taskRouteCommitments: true));
            Write(
                "EXP0146",
                "release",
                Run(
                    seed,
                    enabled: true,
                    robotCount: 1,
                    taskRouteCommitments: true));
        }
    }

    [Fact]
    public void SortingCenter20_BlockedRequesterTailShrink_DesignAndIndependent()
    {
        foreach (int seed in new[]
                 {
                     20261280, 20261281, 20261282,
                     20261283, 20261284, 20261285,
                 })
        {
            Write(
                "EXP0170",
                "single",
                Run(seed, enabled: false, ticks: 6000));
            Write(
                "EXP0170",
                "shrink",
                Run(seed, enabled: false, ticks: 6000, shrink: true));
        }
    }

    [Fact]
    public void SortingCenter20_BlockedRequesterTailShrink_LongRun12000()
    {
        foreach (int seed in new[] { 20261280, 20261281, 20261282 })
        {
            Write(
                "EXP0171",
                "single",
                Run(seed, enabled: false, ticks: 12000));
            Write(
                "EXP0171",
                "shrink",
                Run(
                    seed,
                    enabled: false,
                    ticks: 12000,
                    shrink: true));
        }
    }

    private void Write(
        string experimentCode,
        string arm,
        RunResult result) =>
        output.WriteLine(
            $"{experimentCode}|{arm}|{result.Seed}|" +
            $"{result.Completed}|{result.Failed}|" +
            $"{result.Wait}|{result.Recovery}|{result.Conflicts}|" +
            $"{result.ReleasedPrefixes}|{result.ReleasedCells}|" +
            $"{result.ShrinkAttempts}|{result.Shrunk}|" +
            $"{result.ShrinkCells}|{result.Reason}");

    private static RunResult Run(
        int seed,
        bool enabled,
        int ticks = 1000,
        bool taskRouteCommitments = false,
        int robotCount = 20,
        bool shrink = false)
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: robotCount,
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
                        PostPhysicalPrefixRelease = enabled,
                        ShrinkBlockedRequesterTail = shrink,
                    },
                trafficScheduler: new FixedLaneTrafficScheduler(
                    new AcyclicTrafficScheduler(int.MaxValue),
                    layout),
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    EnableTaskRouteDemandCommitments:
                        taskRouteCommitments));
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < ticks; tick++)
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
            metrics.PostPhysicalPrefixReleaseCount,
            metrics.PostPhysicalPrefixReleasedCellCount,
            metrics.BlockedRequesterTailShrinkAttemptCount,
            metrics.BlockedRequesterTailShrunkCount,
            metrics.BlockedRequesterReleasedTailCellCount,
            metrics.PostPhysicalPrefixReleaseLastOutcome ??
                string.Empty);
        Assert.Equal(0, result.Conflicts);
        Assert.Equal(
            robotCount,
            metrics.TrafficDemandCommitmentRobotCount);
        Assert.True(metrics.TrafficDemandCommitmentCellCount > 0);
        if (enabled && !taskRouteCommitments)
        {
            Assert.True(result.ReleasedPrefixes > 0);
            Assert.True(result.ReleasedCells > 0);
        }
        if (shrink)
        {
            Assert.True(result.ShrinkAttempts > 0);
            Assert.True(result.Shrunk > 0);
            Assert.True(result.ShrinkCells > 0);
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
        long ReleasedPrefixes,
        long ReleasedCells,
        long ShrinkAttempts,
        long Shrunk,
        long ShrinkCells,
        string Reason);
}
