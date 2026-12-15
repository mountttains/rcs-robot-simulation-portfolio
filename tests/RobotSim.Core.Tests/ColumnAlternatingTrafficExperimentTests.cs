using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class ColumnAlternatingTrafficExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;
    private static readonly int[] Seeds =
    {
        20261260,
        20261261,
        20261262,
    };
    private static readonly int[] IndependentSeeds =
    {
        20261263,
        20261264,
        20261265,
    };

    [Fact]
    public void SortingCenter20_ComparesColumnAlternatingV5()
    {
        foreach (int seed in Seeds)
        {
            Write("B", Run(seed, fixedLane: false));
            Write("V5", Run(seed, fixedLane: true));
        }
    }

    [Fact]
    public void SortingCenter20_Independent_ConfirmsColumnAlternatingV5()
    {
        foreach (int seed in IndependentSeeds)
        {
            Write("B", Run(seed, fixedLane: false));
            Write("V5", Run(seed, fixedLane: true));
        }
    }

    [Fact]
    public void SortingCenter30_ComparesColumnAlternatingV5()
    {
        foreach (int seed in Seeds)
        {
            Write("B", Run(seed, fixedLane: false, robotCount: 30));
            Write("V5", Run(seed, fixedLane: true, robotCount: 30));
        }
    }

    [Fact]
    public void SortingCenter30_Independent_ConfirmsColumnAlternatingV5()
    {
        foreach (int seed in IndependentSeeds)
        {
            Write("B", Run(seed, fixedLane: false, robotCount: 30));
            Write("V5", Run(seed, fixedLane: true, robotCount: 30));
        }
    }

    private void Write(string arm, RunResult result)
    {
        output.WriteLine(
            $"EXP0110,{arm},{result.Seed}," +
            $"completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"clearance={result.ClearanceDeferred}," +
            $"crossing={result.CrossingDeferred}," +
            $"conflicts={result.Conflicts}");
    }

    private static RunResult Run(
        int seed,
        bool fixedLane,
        int robotCount = 20)
    {
        FixedLaneTrafficScheduler? scheduler = null;
        if (fixedLane)
        {
            MapTrafficLayout layout =
                ShowcaseFixedLaneLayouts
                    .CreateSortingCenterColumnAlternatingV5(
                        ShowcaseVenue.Default);
            scheduler = new FixedLaneTrafficScheduler(
                new AcyclicTrafficScheduler(int.MaxValue),
                layout);
        }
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
                trafficScheduler: scheduler,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false));
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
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
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            scheduler?.LaneClearanceDeferralCount ?? 0,
            scheduler?.CrossingDeferralCount ?? 0,
            conflicts);

        Assert.Equal(0, result.Conflicts);
        return result;
    }

    private sealed record RunResult(
        int Seed,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        long ClearanceDeferred,
        long CrossingDeferred,
        int Conflicts);
}
