using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// EXP-0109 设计矩阵：固定车道、滑动空间窗口、跨拍租约三因素阶梯。
/// </summary>
public sealed class LayeredTrafficExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 1000;
    private const int ScaleTickLimit = 6000;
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
    private static readonly int[] ScaleSeeds =
    {
        20261250,
        20261251,
        20261252,
    };
    private static readonly int[] ScaleIndependentSeeds =
    {
        20261253,
        20261254,
        20261255,
    };
    private static readonly HashSet<string> IndependentArms =
        new(StringComparer.Ordinal)
        {
            "B",
            "F",
            "W",
            "T",
            "FWT",
        };
    private static readonly (string Name, bool Fixed, bool Window, bool Lease)[]
        Arms =
        {
            ("B", false, false, false),
            ("F", true, false, false),
            ("W", false, true, false),
            ("T", false, false, true),
            ("FW", true, true, false),
            ("FT", true, false, true),
            ("WT", false, true, true),
            ("FWT", true, true, true),
        };

    [Fact]
    public void SortingCenter8_Design_ComparesThreeFactorLadder()
    {
        foreach (int seed in Seeds)
        {
            foreach (var arm in Arms)
            {
                Write(arm.Name, Run(seed, arm.Fixed, arm.Window, arm.Lease));
            }
        }
    }

    [Fact]
    public void SortingCenter8_Independent_ConfirmsLayeredCandidate()
    {
        foreach (int seed in IndependentSeeds)
        {
            foreach (var arm in Arms
                         .Where(item =>
                             IndependentArms.Contains(
                                 item.Name)))
            {
                Write(arm.Name, Run(seed, arm.Fixed, arm.Window, arm.Lease));
            }
        }
    }

    [Fact]
    public void SortingCenter20_Long_ComparesFrozenFwtCandidate()
    {
        RunScale(robotCount: 20);
    }

    [Fact]
    public void SortingCenter20_Long_EliminatesFailedFwtFactors()
    {
        foreach (int seed in ScaleSeeds)
        {
            foreach (var arm in Arms.Where(item =>
                         item.Name is
                             "F" or "W" or "T" or "FW" or "WT"))
            {
                RunResult result = Run(
                    seed,
                    arm.Fixed,
                    arm.Window,
                    arm.Lease,
                    robotCount: 20,
                    tickLimit: ScaleTickLimit);
                output.WriteLine(
                    $"EXP0109-ELIM,{arm.Name},{seed}," +
                    $"completed={result.Completed}," +
                    $"failed={result.Failed}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"leaseDeferred={result.LeaseDeferred}," +
                    $"conflicts={result.Conflicts}");
            }
        }
    }

    [Fact]
    public void SortingCenter20_Long_Independent_ConfirmsFixedLaneOnly()
    {
        foreach (int seed in ScaleIndependentSeeds)
        {
            foreach (var arm in Arms.Where(item =>
                         item.Name is "B" or "F"))
            {
                RunResult result = Run(
                    seed,
                    arm.Fixed,
                    arm.Window,
                    arm.Lease,
                    robotCount: 20,
                    tickLimit: ScaleTickLimit);
                output.WriteLine(
                    $"EXP0109-CONFIRM-F,{arm.Name},{seed}," +
                    $"completed={result.Completed}," +
                    $"failed={result.Failed}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"conflicts={result.Conflicts}");
            }
        }
    }

    [Fact]
    public void SortingCenter30_Long_Independent_ConfirmsFixedLaneOnly()
    {
        foreach (int seed in ScaleIndependentSeeds)
        {
            foreach (var arm in Arms.Where(item =>
                         item.Name is "B" or "F"))
            {
                RunResult result = Run(
                    seed,
                    arm.Fixed,
                    arm.Window,
                    arm.Lease,
                    robotCount: 30,
                    tickLimit: ScaleTickLimit);
                output.WriteLine(
                    $"EXP0109-CONFIRM-F30,{arm.Name},{seed}," +
                    $"completed={result.Completed}," +
                    $"failed={result.Failed}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"conflicts={result.Conflicts}");
            }
        }
    }

    [Fact]
    public void SortingCenter40_Long_Independent_ConfirmsFixedLaneOnly()
    {
        foreach (int seed in ScaleIndependentSeeds)
        {
            foreach (var arm in Arms.Where(item =>
                         item.Name is "B" or "F"))
            {
                RunResult result = Run(
                    seed,
                    arm.Fixed,
                    arm.Window,
                    arm.Lease,
                    robotCount: 40,
                    tickLimit: ScaleTickLimit);
                output.WriteLine(
                    $"EXP0109-CONFIRM-F40,{arm.Name},{seed}," +
                    $"completed={result.Completed}," +
                    $"failed={result.Failed}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"conflicts={result.Conflicts}");
            }
        }
    }

    [Fact]
    public void SortingCenterSmallScales_Long_ConfirmsFixedLaneBoundary()
    {
        int[] seeds = ScaleSeeds
            .Concat(ScaleIndependentSeeds)
            .ToArray();
        foreach (int robotCount in new[] { 2, 5, 8 })
        {
            foreach (int seed in seeds)
            {
                foreach (var arm in Arms.Where(item =>
                             item.Name is "B" or "F"))
                {
                    RunResult result = Run(
                        seed,
                        arm.Fixed,
                        arm.Window,
                        arm.Lease,
                        robotCount,
                        ScaleTickLimit);
                    output.WriteLine(
                        $"EXP0109-SMALL,{arm.Name},{robotCount},{seed}," +
                        $"completed={result.Completed}," +
                        $"failed={result.Failed}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"conflicts={result.Conflicts}");
                }
            }
        }
    }

    [Fact]
    public void SortingCenter30_Long_ComparesFrozenFwtCandidate()
    {
        RunFixedScale(robotCount: 30);
    }

    [Fact]
    public void SortingCenter40_Long_ComparesFrozenFwtCandidate()
    {
        RunFixedScale(robotCount: 40);
    }

    private void RunScale(int robotCount)
    {
        foreach (int seed in ScaleSeeds)
        {
            foreach (var arm in Arms.Where(item =>
                         item.Name is "B" or "FWT"))
            {
                RunResult result = Run(
                    seed,
                    arm.Fixed,
                    arm.Window,
                    arm.Lease,
                    robotCount,
                    ScaleTickLimit);
                output.WriteLine(
                    $"EXP0109-SCALE,{arm.Name},{robotCount},{seed}," +
                    $"completed={result.Completed}," +
                    $"failed={result.Failed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"leaseDeferred={result.LeaseDeferred}," +
                    $"conflicts={result.Conflicts}");
            }
        }
    }

    private void RunFixedScale(int robotCount)
    {
        foreach (int seed in ScaleSeeds)
        {
            foreach (var arm in Arms.Where(item =>
                         item.Name is "B" or "F"))
            {
                RunResult result = Run(
                    seed,
                    arm.Fixed,
                    arm.Window,
                    arm.Lease,
                    robotCount,
                    ScaleTickLimit);
                output.WriteLine(
                    $"EXP0109-SCALE-F,{arm.Name},{robotCount},{seed}," +
                    $"completed={result.Completed}," +
                    $"failed={result.Failed}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"fixedRejected={result.FixedRejected}," +
                    $"conflicts={result.Conflicts}");
            }
        }
    }

    private void Write(string arm, RunResult result)
    {
        output.WriteLine(
            $"EXP0109,{arm},{result.Seed}," +
            $"completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"throughput={result.Throughput:0.###}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"plans={result.PathPlans}," +
            $"fixedRejected={result.FixedRejected}," +
            $"crossingDeferred={result.CrossingDeferred}," +
            $"leaseDeferred={result.LeaseDeferred}," +
            $"conflicts={result.Conflicts}");
    }

    private static RunResult Run(
        int seed,
        bool fixedLane,
        bool window,
        bool lease,
        int robotCount = 8,
        int tickLimit = TickLimit)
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
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                SegmentReservationCells =
                    window ? 2 : 1,
                MaxReservationCells =
                    window ? 4 : 2,
            };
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
                fleetTuning: tuning,
                trafficScheduler: scheduler,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableFixedLaneTraffic: false,
                    EnableTimeWindowLease: lease,
                    TimeWindowLease: lease
                        ? TimeWindowLeaseOptions.Recommended
                        : null));
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < tickLimit; tick++)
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
        var result = new RunResult(
            seed,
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
            scheduler?.CrossingDeferralCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .DeferredConflictCount ?? 0,
            conflicts);

        Assert.Equal(0, result.Conflicts);
        return result;
    }

    private sealed record RunResult(
        int Seed,
        int Completed,
        int Failed,
        double Throughput,
        long WaitingRobotTicks,
        long Recoveries,
        long PathPlans,
        long FixedRejected,
        long CrossingDeferred,
        long LeaseDeferred,
        int Conflicts);
}
