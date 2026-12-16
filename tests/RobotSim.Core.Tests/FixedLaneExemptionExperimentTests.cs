using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 1000;
    private const int RobotCount = 20;
    private static readonly int[] Seeds =
    {
        20261270,
        20261271,
        20261272,
    };
    private static readonly int[] IndependentSeeds =
    {
        20261273,
        20261274,
        20261275,
    };

    [Fact]
    public void SortingCenter20_DesignPilot_RunsSixFactorArms()
    {
        foreach (int seed in Seeds)
        {
            Write("hard12", Run(seed, penaltyFactor: 12, enabled: false));
            Write("weight4", Run(seed, penaltyFactor: 4, enabled: false));
            Write("weight8", Run(seed, penaltyFactor: 8, enabled: false));
            Write("exempt4", Run(seed, penaltyFactor: 4, enabled: true));
            Write("exempt8", Run(seed, penaltyFactor: 8, enabled: true));
            Write("exempt12", Run(seed, penaltyFactor: 12, enabled: true));
        }
    }

    [Fact]
    public void SortingCenter20_Steady6000_RunsDesignAndIndependentGroups()
    {
        string[] arms =
        {
            "hard12",
            "weight4",
            "weight8",
            "exempt4",
            "exempt8",
            "exempt12",
        };
        foreach ((string group, int[] seeds) in new[]
                 {
                     ("design", Seeds),
                     ("independent", IndependentSeeds),
                 })
        {
            var grouped =
                new Dictionary<string, List<RunResult>>(
                    StringComparer.Ordinal);
            foreach (int seed in seeds)
            {
                (string Arm, RunResult Result)[] runs =
                {
                    ("hard12",
                        Run(seed, penaltyFactor: 12,
                            enabled: false, tickLimit: 6000)),
                    ("weight4",
                        Run(seed, penaltyFactor: 4,
                            enabled: false, tickLimit: 6000)),
                    ("weight8",
                        Run(seed, penaltyFactor: 8,
                            enabled: false, tickLimit: 6000)),
                    ("exempt4",
                        Run(seed, penaltyFactor: 4,
                            enabled: true, tickLimit: 6000)),
                    ("exempt8",
                        Run(seed, penaltyFactor: 8,
                            enabled: true, tickLimit: 6000)),
                    ("exempt12",
                        Run(seed, penaltyFactor: 12,
                            enabled: true, tickLimit: 6000)),
                };
                foreach ((string arm, RunResult result) in runs)
                {
                    Write(arm, result);
                    if (!grouped.TryGetValue(
                            arm,
                            out List<RunResult>? values))
                    {
                        values = new List<RunResult>();
                        grouped.Add(arm, values);
                    }
                    values.Add(result);
                }
            }
            foreach (string arm in arms)
            {
                WriteAggregate(
                    group,
                    arm,
                    grouped[arm]);
            }
        }
    }

    [Fact]
    public void SortingCenter20_Steady6000_ComparesPreEntryRevocation()
    {
        foreach ((string group, int[] seeds) in new[]
                 {
                     ("design", Seeds),
                     ("independent", IndependentSeeds),
                 })
        {
            foreach (int seed in seeds)
            {
                Write(
                    "hard12",
                    Run(seed, penaltyFactor: 12, enabled: false, tickLimit: 6000));
                Write(
                    "exempt12",
                    Run(seed, penaltyFactor: 12, enabled: true, tickLimit: 6000));
                Write(
                    "revocable12",
                    Run(
                        seed,
                        penaltyFactor: 12,
                        enabled: true,
                        tickLimit: 6000,
                        revokeBeforeEntry: true));
            }
        }
    }

    [Fact]
    public void SortingCenter20_Steady6000_ComparesEntryReservationGate()
    {
        foreach ((string group, int[] seeds) in new[]
                 {
                     ("design", Seeds),
                     ("independent", IndependentSeeds),
                 })
        {
            foreach (int seed in seeds)
            {
                Write(
                    "hard12",
                    Run(seed, penaltyFactor: 12, enabled: false, tickLimit: 6000));
                Write(
                    "exempt12",
                    Run(seed, penaltyFactor: 12, enabled: true, tickLimit: 6000));
                Write(
                    "entryReady12",
                    Run(
                        seed,
                        penaltyFactor: 12,
                        enabled: true,
                        tickLimit: 6000,
                        grantOnlyOnEntry: true));
            }
        }
    }

    [Fact]
    public void SortingCenter20_Steady6000_DefersUntilPreEntryProof()
    {
        foreach ((string group, int[] seeds) in new[]
                 {
                     ("design", Seeds),
                     ("independent", IndependentSeeds),
                 })
        {
            foreach (int seed in seeds)
            {
                Write(
                    "hard12",
                    Run(seed, penaltyFactor: 12, enabled: false, tickLimit: 6000));
                Write(
                    "exempt12",
                    Run(seed, penaltyFactor: 12, enabled: true, tickLimit: 6000));
                Write(
                    "entryProof12",
                    Run(
                        seed,
                        penaltyFactor: 12,
                        enabled: true,
                        tickLimit: 6000,
                        deferUntilPreEntryProof: true));
            }
        }
    }

    [Fact]
    public void SortingCenter20_Steady6000_IndependentPendingDispatch()
    {
        var results = new List<RunResult>();
        foreach (int seed in Seeds)
        {
            Write(
                "hard12",
                Run(seed, penaltyFactor: 12, enabled: false, tickLimit: 6000));
            RunResult pending = Run(
                seed,
                penaltyFactor: 12,
                enabled: true,
                tickLimit: 6000,
                independentPendingDispatch: true);
            Write(
                "pendingDispatch12",
                pending);
            Assert.True(pending.PendingEnqueued > 0);
            Assert.True(pending.PendingCommitted > 0);
            Assert.Null(pending.RuntimeFailure);
            Assert.Equal(0, pending.Conflicts);
            results.Add(pending);
        }
        Assert.Contains(results, result => result.Failed > 0);
    }

    [Fact]
    public void SortingCenter20_Long12000_IndependentPendingDispatchLifecycle()
    {
        foreach (int seed in Seeds)
        {
            RunResult pending = Run(
                seed,
                penaltyFactor: 12,
                enabled: true,
                tickLimit: 12000,
                independentPendingDispatch: true);
            Write("pendingDispatch12-12000", pending);
            Assert.Null(pending.RuntimeFailure);
            Assert.Equal(0, pending.Conflicts);
            Assert.Equal(0, pending.Failed);
            Assert.Equal(0, pending.Active);
            Assert.True(pending.PendingEnqueued > 0);
            Assert.True(pending.PendingCommitted > 0);
        }
    }

    [Fact]
    public void SortingCenter20_Long12000_HardBaseline()
    {
        foreach (int seed in Seeds)
        {
            RunResult hard = Run(
                seed,
                penaltyFactor: 12,
                enabled: false,
                tickLimit: 12000);
            Write("hard12-12000", hard);
            Assert.Equal(0, hard.Conflicts);
            Assert.Equal(0, hard.Failed);
        }
    }

    private void Write(string arm, RunResult result)
    {
        output.WriteLine(
            $"EXP0112,{arm},{result.Seed}," +
            $"created={result.Created}," +
            $"completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"planned={result.Planned}," +
            $"attempts={result.ActivationAttempts}," +
            $"granted={result.Granted}," +
            $"denied={result.Denied}," +
            $"released={result.Released}," +
            $"revokedBeforeEntry={result.RevokedBeforeEntry}," +
            $"deferred={result.Deferred}," +
            $"pathDeferred={result.ExistingPathDeferred}," +
            $"pathDirectionDenied={result.ExistingPathDirectionDenied}," +
            $"pathReservedDenied={result.ExistingPathReservedDenied}," +
            $"activationDeferred={result.ActivationDeferred}," +
            $"preEntryProofDeferred={result.PreEntryProofDeferred}," +
            $"pendingEnqueued={result.PendingEnqueued}," +
            $"pendingCommitted={result.PendingCommitted}," +
            $"pendingDeferred={result.PendingDeferred}," +
            $"runtimeFailure={result.RuntimeFailure ?? string.Empty}," +
            $"activeGrants={result.ActiveGrants}," +
            $"grantRobotTicks={result.GrantRobotTicks}," +
            $"unenteredGrantRobotTicks={result.UnenteredGrantRobotTicks}," +
            $"maxGrantAge={result.MaxGrantAge}," +
            $"macroPlans={result.MacroPlans}," +
            $"eligibilityRejected={result.EligibilityRejected}," +
            $"costRejected={result.CostRejected}," +
            $"accepted={result.Accepted}," +
            $"active={result.Active}," +
            $"conflicts={result.Conflicts}");
    }

    private static RunResult Run(
        int seed,
        int penaltyFactor,
        bool enabled,
        int tickLimit = TickLimit,
        bool revokeBeforeEntry = false,
        bool grantOnlyOnEntry = false,
        bool deferUntilPreEntryProof = false,
        bool independentPendingDispatch = false)
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);
        var scheduler = new FixedLaneTrafficScheduler(
            new AcyclicTrafficScheduler(int.MaxValue),
            layout,
            reverseDirectionPenalty: checked(
                PathCostModel.StepWeight * penaltyFactor),
            exemptionOptions: enabled
                ? FixedLaneExemptionOptions.Candidate with
                {
                    RevokeBeforeEntryOnNormalDemand = revokeBeforeEntry,
                    GrantOnlyOnEntryReservation = grantOnlyOnEntry,
                    DeferUntilPreEntryProof = deferUntilPreEntryProof,
                    IndependentPendingDispatch =
                        independentPendingDispatch,
                    BlockLaneBeforeEntry =
                        true,
                    YieldToExistingNormalDemand =
                        false,
                }
                : FixedLaneExemptionOptions.Disabled);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: RobotCount,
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
        string? runtimeFailure = null;
        for (int tick = 0; tick < tickLimit; tick++)
        {
            try
            {
                scenario.Step();
            }
            catch (InvalidOperationException failure)
            {
                runtimeFailure = failure.Message;
                break;
            }
            conflicts += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
        }

        IReadOnlyList<SortingTask> tasks =
            scenario.Dispatcher.Tasks;
        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        FixedLaneExemptionRuntimeSnapshot exemption =
            scenario.CaptureRuntimeSnapshot(version: 1)
                .FixedLaneExemptions
            ?? FixedLaneExemptionRuntimeSnapshot.Disabled;
        FixedLaneExemptionPendingDispatchQueue?
            pendingQueue = scenario.FixedLaneExemptionPendingQueue;
        IReadOnlyList<AgvSnapshot> robotSnapshots =
            scenario.Fleet.GetSnapshot().Robots;
        string activeGrants = string.Join(
            ";",
            exemption.ActiveGrants.Select(grant =>
            {
                AgvSnapshot robot = robotSnapshots.FirstOrDefault(item =>
                    string.Equals(
                        item.RobotId,
                        grant.RobotId,
                        StringComparison.Ordinal));
                return $"{grant.RobotId}@{grant.CurrentCell}:" +
                    $"{grant.LaneId}:entered{grant.HasEnteredLane}:" +
                    $"used{grant.UsedReverseCells}/" +
                    $"{robot.State}:goal{robot.GoalCell}:" +
                    $"wait{robot.WaitingForRobotId}:blocked{robot.BlockedCell}";
            }));
        var result = new RunResult(
            seed,
            tasks.Count,
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            exemption.PlannedCount,
            exemption.ActivationAttemptCount,
            exemption.GrantedCount,
            exemption.DeniedGrantCount,
            exemption.ReleasedGrantCount,
            exemption.RevokedBeforeEntryCount,
            exemption.DeferralCount,
            exemption.ExistingPathDeferralCount,
            scheduler.ExemptionExistingPathDirectionDeniedCount,
            scheduler.ExemptionExistingPathReservedDeniedCount,
            exemption.ActivationDeferralCount,
            metrics.FixedLaneExemptionMacroPlanningCount,
            metrics.FixedLaneExemptionEligibilityRejectedCount,
            metrics.FixedLaneExemptionCostRejectedCount,
            metrics.FixedLaneExemptionCandidateAcceptedCount,
            exemption.ActiveGrantCount,
            conflicts,
            exemption.PreEntryProofDeferralCount,
            pendingQueue?.EnqueuedCount ?? 0,
            pendingQueue?.CommittedCount ?? 0,
            pendingQueue?.DeferredAttemptCount ?? 0,
            runtimeFailure,
            activeGrants,
            scheduler.ExemptionActiveGrantRobotTicks,
            scheduler.ExemptionUnenteredGrantRobotTicks,
            scheduler.ExemptionMaximumObservedGrantAgeTicks);
        if (!independentPendingDispatch)
        {
            Assert.Equal(0, result.Conflicts);
            Assert.Equal(0, result.Failed);
        }
        Assert.Equal(
            enabled,
            exemption.Enabled);
        return result;
    }

    private void WriteAggregate(
        string group,
        string arm,
        IReadOnlyList<RunResult> runs)
    {
        output.WriteLine(
            $"EXP0112-SUMMARY,{group},{arm}," +
            $"completed={runs.Sum(run => run.Completed)}," +
            $"completedBySeed={string.Join("/", runs.Select(run => run.Completed))}," +
            $"failed={runs.Sum(run => run.Failed)}," +
            $"wait={runs.Sum(run => run.WaitingRobotTicks)}," +
            $"recovery={runs.Sum(run => run.Recoveries)}," +
            $"planned={runs.Sum(run => run.Planned)}," +
            $"granted={runs.Sum(run => run.Granted)}," +
            $"denied={runs.Sum(run => run.Denied)}," +
            $"released={runs.Sum(run => run.Released)}," +
            $"revokedBeforeEntry={runs.Sum(run => run.RevokedBeforeEntry)}," +
            $"activeEnd={runs.Sum(run => run.Active)}," +
            $"pathDeferred={runs.Sum(run => run.ExistingPathDeferred)}," +
            $"costRejected={runs.Sum(run => run.CostRejected)}," +
            $"accepted={runs.Sum(run => run.Accepted)}," +
            $"conflicts={runs.Sum(run => run.Conflicts)}");
    }

    private sealed record RunResult(
        int Seed,
        int Created,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        long Planned,
        long ActivationAttempts,
        long Granted,
        long Denied,
        long Released,
        long RevokedBeforeEntry,
        long Deferred,
        long ExistingPathDeferred,
        long ExistingPathDirectionDenied,
        long ExistingPathReservedDenied,
        long ActivationDeferred,
        long MacroPlans,
        long EligibilityRejected,
        long CostRejected,
        long Accepted,
        int Active,
        int Conflicts,
        long PreEntryProofDeferred,
        long PendingEnqueued,
        long PendingCommitted,
        long PendingDeferred,
        string? RuntimeFailure = null,
        string ActiveGrants = "",
        long GrantRobotTicks = 0,
        long UnenteredGrantRobotTicks = 0,
        long MaxGrantAge = 0);
}
