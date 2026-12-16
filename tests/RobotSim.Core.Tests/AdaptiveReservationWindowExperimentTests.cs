using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class AdaptiveReservationWindowExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 1000;
    private const int RobotCount = 20;
    private static readonly int[] Seeds =
    {
        20261280,
        20261281,
        20261282,
    };

    [Fact]
    public void SortingCenter20_DesignPilot_ComparesSingleStepAndAdaptiveWindow()
    {
        foreach (int seed in Seeds)
        {
            Write("single", Run(seed, adaptive: false));
            Write("adaptive", Run(seed, adaptive: true));
        }
    }

    [Fact]
    public void SortingCenter20_DesignPilot_ComparesDemandAwareWindow()
    {
        foreach (int seed in Seeds)
        {
            Write("single", Run(seed, adaptive: false));
            Write("demand", Run(seed, adaptive: false, demandAware: true));
        }
    }

    [Fact]
    public void SortingCenter20_Independent_ConfirmsDemandAwareWindow()
    {
        foreach (int seed in new[] { 20261283, 20261284, 20261285 })
        {
            Write("single", Run(seed, adaptive: false));
            Write("demand", Run(seed, adaptive: false, demandAware: true));
        }
    }

    private void Write(string arm, RunResult result)
    {
        output.WriteLine(
            $"EXP0113,{arm},{result.Seed}," +
            $"completed={result.Completed}," +
            $"failed={result.Failed}," +
            $"wait={result.WaitingRobotTicks}," +
            $"recovery={result.Recoveries}," +
            $"resolved={result.Resolved}," +
            $"extended={result.Extended}," +
            $"maxCells={result.MaxCells}," +
            $"extensionAttempts={result.ExtensionAttempts}," +
            $"extensionGranted={result.ExtensionGranted}," +
            $"demandResolved={result.DemandResolved}," +
            $"demandExtended={result.DemandExtended}," +
            $"demandMaxCells={result.DemandMaxCells}," +
            $"conflicts={result.Conflicts}");
    }

    private static RunResult Run(
        int seed,
        bool adaptive,
        bool demandAware = false)
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    ShowcaseVenue.Default);
        var scheduler = new FixedLaneTrafficScheduler(
            new AcyclicTrafficScheduler(int.MaxValue),
            layout);
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                AdaptiveReservationWindow = adaptive,
                AdaptiveReservationMaxCells = 6,
                AdaptiveReservationBufferCells = 1,
                DemandAwareReservationWindow = demandAware,
            };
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
                fleetTuning: tuning,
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
            metrics.AdaptiveReservationWindowResolvedCount,
            metrics.AdaptiveReservationWindowExtendedCount,
            metrics.AdaptiveReservationWindowMaxObservedCells,
            metrics.RollingReservationExtensionAttemptCount,
            metrics.RollingReservationExtensionGrantedCount,
            metrics.DemandAwareReservationWindowResolvedCount,
            metrics.DemandAwareReservationWindowExtendedCount,
            metrics.DemandAwareReservationWindowMaxObservedCells,
            conflicts);
        Assert.Equal(0, result.Conflicts);
        Assert.Equal(0, result.Failed);
        if (adaptive)
        {
            Assert.True(result.Resolved > 0);
            Assert.True(result.Extended > 0);
            Assert.InRange(result.MaxCells, 2, 6);
        }
        else
        {
            Assert.Equal(0, result.Resolved);
            Assert.Equal(0, result.Extended);
        }
        if (demandAware)
        {
            Assert.True(result.DemandResolved > 0);
            Assert.True(result.DemandExtended > 0);
            Assert.True(result.DemandMaxCells >= 2);
        }
        else
        {
            Assert.Equal(0, result.DemandResolved);
            Assert.Equal(0, result.DemandExtended);
        }
        return result;
    }

    private sealed record RunResult(
        int Seed,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        long Resolved,
        long Extended,
        int MaxCells,
        long ExtensionAttempts,
        long ExtensionGranted,
        long DemandResolved,
        long DemandExtended,
        int DemandMaxCells,
        int Conflicts);
}
