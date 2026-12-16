using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class ReclaimableReservationWindowExperimentTests(
    ITestOutputHelper output)
{
    private static readonly int[] DesignSeeds =
    {
        20261280,
        20261281,
        20261282,
    };

    [Fact]
    public void SortingCenter20_DesignPilot_ComparesReclaimableTail()
    {
        foreach (int seed in DesignSeeds)
        {
            Write("single", Run(seed, enabled: false));
            Write("reclaimable", Run(seed, enabled: true));
        }
    }

    private void Write(string arm, RunResult result) =>
        output.WriteLine(
            $"EXP0120|{arm}|{result.Seed}|1000|" +
            $"{result.Completed}|{result.Failed}|" +
            $"{result.WaitingRobotTicks}|{result.Recoveries}|" +
            $"{result.Conflicts}|{result.Resolved}|" +
            $"{result.Extended}|{result.MaxCells}|" +
            $"{result.ReclaimAttempts}|{result.ReclaimGranted}|" +
            $"{result.ReleasedCells}|{result.Reason}");

    private static RunResult Run(int seed, bool enabled)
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
                ReclaimableReservationWindow = enabled,
            };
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
                fleetTuning: tuning,
                trafficScheduler: scheduler,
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
            tasks.Count(task =>
                task.State == TaskState.Completed),
            tasks.Count(task =>
                task.State == TaskState.Failed),
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            conflicts,
            metrics.ReclaimableWindowResolvedCount,
            metrics.ReclaimableWindowExtendedCount,
            metrics.ReclaimableWindowMaxObservedCells,
            metrics.ReclaimableWindowAttemptCount,
            metrics.ReclaimableWindowGrantedCount,
            metrics.ReclaimableWindowReleasedCellCount,
            metrics.ReclaimableWindowLastReason ?? string.Empty);
        Assert.Equal(0, result.Conflicts);
        if (enabled)
        {
            Assert.True(result.Resolved > 0);
            Assert.True(result.Extended > 0);
        }
        else
        {
            Assert.Equal(0, result.Resolved);
            Assert.Equal(0, result.ReclaimGranted);
        }
        return result;
    }

    private sealed record RunResult(
        int Seed,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        long Recoveries,
        int Conflicts,
        long Resolved,
        long Extended,
        int MaxCells,
        long ReclaimAttempts,
        long ReclaimGranted,
        long ReleasedCells,
        string Reason);
}
