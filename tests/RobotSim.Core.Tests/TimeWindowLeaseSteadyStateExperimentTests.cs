using RobotSim.Core.Algorithms;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// 在默认自动补单与站点容量下比较跨拍时间窗租约，补足固定 40 单实验不能
/// 覆盖的持续运行稳态。
/// </summary>
public sealed class TimeWindowLeaseSteadyStateExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;
    private static readonly int[] DesignSeeds =
    {
        20261224,
        20261225,
        20261226,
        20261227,
        20261228
    };
    private static readonly int[] IndependentSeeds =
    {
        20261229,
        20261230,
        20261231,
        20261232,
        20261233
    };

    [Fact]
    public void SortingCenter30_DefaultSupply_ComparesLeasePolicies()
    {
        TimeWindowLeaseOptions legacy =
            TimeWindowLeaseOptions.Default with
            {
                EnableProgressDrivenHorizon = true
            };
        foreach (int seed in DesignSeeds)
        {
            Write(
                "OFF",
                RunCase(
                    seed,
                    enabled: false,
                    TimeWindowLeaseOptions.Default));
            Write(
                "LEGACY-RECOMMENDED",
                RunCase(seed, enabled: true, legacy));
            Write(
                "RECOVERY-GUARDED",
                RunCase(
                    seed,
                    enabled: true,
                    TimeWindowLeaseOptions.Recommended));
        }
    }

    [Fact]
    public void SortingCenter30_DefaultSupply_ConfirmsRecoveryGuardedLease()
    {
        foreach (int seed in IndependentSeeds)
        {
            Write(
                "OFF",
                RunCase(
                    seed,
                    enabled: false,
                    TimeWindowLeaseOptions.Default));
            Write(
                "RECOVERY-GUARDED",
                RunCase(
                    seed,
                    enabled: true,
                    TimeWindowLeaseOptions.Recommended));
        }
    }

    private void Write(string variant, LeaseRunResult result)
    {
        output.WriteLine(
            $"LEASE-STEADY,{result.Venue},robots={result.RobotCount}," +
            $"{result.Seed},{variant}," +
            $"{(result.Enabled ? "on" : "off")}," +
            $"created={result.Created},completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"throughput={result.Throughput:0.###}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"plans={result.PathPlans}," +
            $"deferred={result.Deferred}," +
            $"breakerActivations={result.BreakerActivations}," +
            $"breakerTicks={result.BreakerTicks}," +
            $"conflicts={result.Conflicts}," +
            $"failedTasks={result.FailedTasks}");
    }

    private static LeaseRunResult RunCase(
        int seed,
        bool enabled,
        TimeWindowLeaseOptions leaseOptions)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 30,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: enabled,
                    TimeWindowLease: enabled
                        ? leaseOptions
                        : null));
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
        int failed = tasks.Count(task =>
            task.State == TaskState.Failed);
        string failedTasks = string.Join(
            "|",
            tasks
                .Where(task => task.State == TaskState.Failed)
                .Select(task =>
                    $"{task.TaskId}:{task.AssignedRobotId}:" +
                    $"{task.LastFailureCode}:" +
                    $"{task.LastExecutionFailureCode}"));
        double throughput = metrics.SimulatedSeconds > 0.0
            ? completed / (metrics.SimulatedSeconds / 60.0)
            : 0.0;
        var result = new LeaseRunResult(
            scenario.Venue.Id,
            scenario.Fleet.RobotCount,
            seed,
            enabled,
            tasks.Count,
            completed,
            failed,
            throughput,
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.PathPlanningCount,
            scenario.TimeWindowLeaseScheduler?
                .DeferredConflictCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .RecoveryCircuitBreakerActivationCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .RecoveryCircuitBreakerTickCount ?? 0,
            conflicts,
            failedTasks);

        Assert.Equal(0, result.Conflicts);
        Assert.True(result.Completed > 0);
        return result;
    }

    private sealed record LeaseRunResult(
        string Venue,
        int RobotCount,
        int Seed,
        bool Enabled,
        int Created,
        int Completed,
        int Failed,
        double Throughput,
        long WaitingRobotTicks,
        long Recoveries,
        long PathPlans,
        long Deferred,
        long BreakerActivations,
        long BreakerTicks,
        int Conflicts,
        string FailedTasks);
}
