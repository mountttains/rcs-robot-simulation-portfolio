using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// EXP-0108 的首轮有限设计矩阵：仅隔离固定车道约束，不启用租约或额外窗口。
/// </summary>
public sealed class FixedLaneTrafficExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 1000;
    private static readonly int[] Seeds =
    {
        20261240,
        20261241,
        20261242,
    };
    private static readonly int[] IndependentSeeds =
    {
        20261243,
        20261244,
        20261245,
    };

    [Fact]
    public void SortingCenter8_Pilot_ComparesFixedLaneConstraint()
    {
        foreach (int seed in Seeds)
        {
            Write(
                "C0",
                Run(seed, fixedLane: false));
            Write(
                "C2",
                Run(seed, fixedLane: true));
        }
    }

    [Fact]
    public void SortingCenter8_Independent_ConfirmsRelaxedLayout()
    {
        foreach (int seed in IndependentSeeds)
        {
            Write(
                "C0",
                Run(seed, fixedLane: false));
            Write(
                "C2",
                Run(seed, fixedLane: true));
        }
    }

    private void Write(
        string arm,
        ExperimentRun result)
    {
        output.WriteLine(
            $"EXP0108,{arm},{result.Seed}," +
            $"created={result.Created}," +
            $"completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"throughput={result.Throughput:0.###}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"plans={result.PathPlans}," +
            $"reverseRejected={result.ReverseRejected}," +
            $"reversePlan={result.ReversePlanRejected}," +
            $"reverseRequest={result.ReverseRequestRejected}," +
            $"reverseRoute={result.ReverseRouteRejected}," +
            $"reverseSample={string.Join("|", result.ReverseSamples)}," +
            $"crossingDeferred={result.CrossingDeferred}," +
            $"crossingAdmitted={result.CrossingAdmitted}," +
            $"conflicts={result.Conflicts}");
    }

    private static ExperimentRun Run(
        int seed,
        bool fixedLane)
    {
        MapTrafficLayout? layout = fixedLane
            ? ShowcaseFixedLaneLayouts
                .CreateSortingCenterCandidateV3(
                    ShowcaseVenue.Default)
            : null;
        FixedLaneTrafficScheduler? scheduler =
            layout is null
                ? null
                : new FixedLaneTrafficScheduler(
                    new AcyclicTrafficScheduler(int.MaxValue),
                    layout);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 8,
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
        int completed = tasks.Count(task =>
            task.State == TaskState.Completed);
        var result = new ExperimentRun(
            seed,
            tasks.Count,
            completed,
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.SimulatedSeconds > 0.0
                ? completed /
                  (metrics.SimulatedSeconds / 60.0)
                : 0.0,
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.PathPlanningCount,
            scheduler?.ReverseDeferralCount ?? 0,
            scheduler?.ReversePlanValidationCount ?? 0,
            scheduler?.ReverseRequestDeferralCount ?? 0,
            scheduler?.ReverseRouteDeferralCount ?? 0,
            scheduler?.ReverseRequestSamples ?? Array.Empty<string>(),
            scheduler?.CrossingDeferralCount ?? 0,
            scheduler?.CrossingAdmissionCount ?? 0,
            conflicts);

        Assert.Equal(0, result.Conflicts);
        Assert.True(result.Created > 0);
        return result;
    }

    private sealed record ExperimentRun(
        int Seed,
        int Created,
        int Completed,
        int Failed,
        double Throughput,
        long WaitingRobotTicks,
        long Recoveries,
        long PathPlans,
        long ReverseRejected,
        long ReversePlanRejected,
        long ReverseRequestRejected,
        long ReverseRouteRejected,
        IReadOnlyList<string> ReverseSamples,
        long CrossingDeferred,
        long CrossingAdmitted,
        int Conflicts);
}
