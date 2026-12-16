using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class SlidingOnProductionBatchExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter20_ProductionBatch_ComparesPrefixRelease()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            Write("production-batch", Run(seed, release: false));
            Write("batch-plus-release", Run(seed, release: true));
        }
    }

    [Fact]
    public void SortingCenter20_ProductionBatch_ExitOnlyReleaseHasNoMechanism()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            Write(
                "exit-only-release",
                Run(seed, release: true, exitOnly: true));
        }
    }

    [Fact]
    public void SortingCenter20_ProductionBatch_ReleaseWithoutWaitEdges()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            Write(
                "production-batch",
                Run(seed, release: false, withoutWaitEdges: true));
            Write(
                "no-wait-release",
                Run(seed, release: true, withoutWaitEdges: true));
        }
    }

    [Fact]
    public void SortingCenter20_ProductionBatch_ObservedFrontHandoff()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            Write(
                "production-batch",
                Run(seed, release: false, frontHandoff: false));
            Write(
                "batch-front-handoff",
                Run(seed, release: false, frontHandoff: true));
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_ComparesPrefixRelease()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            Write(
                "production-r3-5",
                Run(
                    seed,
                    release: false,
                    useEfficiencyProduction: true),
                "EXP0149");
            Write(
                "r3-5-plus-release",
                Run(
                    seed,
                    release: true,
                    useEfficiencyProduction: true),
                "EXP0149");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_NoWaitRelease()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            Write(
                "r3-5-no-wait-release",
                Run(
                    seed,
                    release: true,
                    withoutWaitEdges: true,
                    useEfficiencyProduction: true),
                "EXP0150");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_SingletonRelease()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            Write(
                "r3-5-singleton-release",
                Run(
                    seed,
                    release: true,
                    singletonOnly: true,
                    useEfficiencyProduction: true),
                "EXP0151");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_ExitingMemberRelease()
    {
        foreach (int seed in new[]
                 {
                     20261290, 20261291, 20261292,
                     20261293, 20261294, 20261295,
                 })
        {
            Write(
                "r3-5-exiting-release",
                Run(
                    seed,
                    release: true,
                    exitingMemberOnly: true,
                    useEfficiencyProduction: true),
                "EXP0152");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_LongRun12000()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            Write(
                "production-r3-5",
                Run(
                    seed,
                    release: false,
                    ticks: 12000,
                    useEfficiencyProduction: true),
                "EXP0153");
            Write(
                "r3-5-plus-release",
                Run(
                    seed,
                    release: true,
                    ticks: 12000,
                    useEfficiencyProduction: true),
                "EXP0153");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_TailShrink()
    {
        foreach (int seed in new[]
                 {
                     20261280, 20261281, 20261282,
                     20261283, 20261284, 20261285,
                 })
        {
            Write(
                "production-r3-5",
                Run(
                    seed,
                    release: false,
                    useEfficiencyProduction: true),
                "EXP0172");
            Write(
                "r3-5-tail-shrink",
                Run(
                    seed,
                    release: false,
                    useEfficiencyProduction: true,
                    enableTailShrink: true),
                "EXP0172");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_TailShrinkLongRun()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            Write(
                "production-r3-5",
                Run(
                    seed,
                    release: false,
                    ticks: 12000,
                    useEfficiencyProduction: true),
                "EXP0173");
            Write(
                "r3-5-tail-shrink",
                Run(
                    seed,
                    release: false,
                    ticks: 12000,
                    useEfficiencyProduction: true,
                    enableTailShrink: true),
                "EXP0173");
        }
    }

    [Fact]
    public void SortingCenter20_EfficiencyProduction_TailShrinkIndependentLongRun()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            Write(
                "production-r3-5",
                Run(
                    seed,
                    release: false,
                    ticks: 12000,
                    useEfficiencyProduction: true),
                "EXP0174");
            Write(
                "r3-5-tail-shrink",
                Run(
                    seed,
                    release: false,
                    ticks: 12000,
                    useEfficiencyProduction: true,
                    enableTailShrink: true),
                "EXP0174");
        }
    }

    private void Write(
        string arm,
        RunResult result,
        string experimentCode = "EXP0141") =>
        output.WriteLine(
            $"{experimentCode}|{arm}|{result.Seed}|" +
            $"{result.Completed}|{result.Failed}|" +
            $"{result.Wait}|{result.Recovery}|{result.Conflicts}|" +
            $"{result.BatchConfirmed}|{result.ReleasedCells}|" +
            $"{result.HandoffAttempts}|{result.Handoffs}|" +
            $"{result.ShrinkAttempts}|{result.Shrunk}|" +
            $"{result.ShrinkCells}");

    private static RunResult Run(
        int seed,
        bool release,
        bool exitOnly = false,
        bool withoutWaitEdges = false,
        bool frontHandoff = false,
        bool useEfficiencyProduction = false,
        bool singletonOnly = false,
        bool exitingMemberOnly = false,
        int ticks = 6000,
        bool enableTailShrink = false)
    {
        DynamicTrafficBatchProgressionOptions batch =
            (useEfficiencyProduction
                ? DynamicTrafficBatchGrayRollout.ResolveTwentyRobot(
                    requested: true,
                    ShowcaseVenue.Default,
                    robotCount: 20)
                : DynamicTrafficBatchGrayRollout.Resolve(
                    requested: true,
                    ShowcaseVenue.Default))
            ?? throw new InvalidOperationException(
                "生产20–30车批次配置未解析。");
        if (release)
        {
            batch = batch with
            {
                ReleaseOutsideCorridorPrefixOnObservation = true,
                ReleaseOutsideCorridorPrefixOnExitOnly = exitOnly,
                ReleaseOutsideCorridorPrefixOnlyWithoutWaitEdges =
                    withoutWaitEdges,
                ReleaseOutsideCorridorPrefixOnlySingleton =
                    singletonOnly,
                ReleaseOutsideCorridorPrefixOnlyExitingMember =
                    exitingMemberOnly,
            };
        }
        if (frontHandoff)
        {
            batch = batch with
            {
                AllowObservedFrontHandoff = true,
            };
        }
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
                    FleetTuningOptions.IntersectionAwareFallback,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    EnableBlockedRequesterTailShrink:
                        enableTailShrink,
                    DynamicTrafficBatchProgression: batch));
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
            metrics.DynamicTrafficBatchConfirmedProgressCount,
            metrics.DynamicTrafficBatchReleasedOutsideCorridorCellCount,
            metrics.DynamicTrafficBatchFrontHandoffAttemptCount,
            metrics.DynamicTrafficBatchFrontHandoffGrantedCount,
            metrics.BlockedRequesterTailShrinkAttemptCount,
            metrics.BlockedRequesterTailShrunkCount,
            metrics.BlockedRequesterReleasedTailCellCount);
        Assert.Equal(0, result.Conflicts);
        Assert.True(result.BatchConfirmed > 0);
        if (release && !exitOnly && !exitingMemberOnly)
        {
            Assert.True(result.ReleasedCells > 0);
        }
        if (exitOnly)
        {
            Assert.Equal(0, result.ReleasedCells);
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
        long BatchConfirmed,
        long ReleasedCells,
        long HandoffAttempts,
        long Handoffs,
        long ShrinkAttempts,
        long Shrunk,
        long ShrinkCells);
}
