using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class TemporalWindowTrafficExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void RackAisle_TwentyRobots_CompareSequentialAndTemporalAdmission()
    {
        Result sequential = Run(
            nameof(SequentialTrafficScheduler),
            reservationWindowCells: 2);
        Result temporal = Run(
            nameof(TemporalWindowTrafficScheduler),
            2);

        output.WriteLine(
            $"scheduler,completed,failed,cancelled,waiting,deadlocks,deferred," +
            $"assignedTicks,robotTicks");
        Write(sequential);
        Write(temporal);

        Assert.True(sequential.Completed > 0);
        Assert.True(temporal.Completed > 0);
        Assert.Equal(0, sequential.SameCellConflicts);
        Assert.Equal(0, temporal.SameCellConflicts);
    }

    [Fact]
    public void RackAisle_TwentyRobots_CompareReservationWindowSizes()
    {
        Result fullSegment = Run(
            "window-whole-segment",
            reservationWindowCells: 0);
        Result oneStep = Run(
            "window-one-step",
            reservationWindowCells: 1,
            maxReservationCells: 2);
        Result window2 = Run(
            "window-2",
            reservationWindowCells: 2);
        Result window4 = Run(
            "window-4",
            reservationWindowCells: 4);

        output.WriteLine(
            "window,completed,failed,cancelled,waiting,deadlocks,deferred," +
            "assignedTicks,robotTicks");
        Write(fullSegment);
        Write(oneStep);
        Write(window2);
        Write(window4);

        Assert.True(fullSegment.Completed > 0);
        Assert.True(oneStep.Completed > 0);
        Assert.True(window2.Completed > 0);
        Assert.True(window4.Completed > 0);
        Assert.Equal(0, fullSegment.SameCellConflicts);
        Assert.Equal(0, oneStep.SameCellConflicts);
        Assert.Equal(0, window2.SameCellConflicts);
        Assert.Equal(0, window4.SameCellConflicts);
    }

    [Fact]
    public void NamedVenues_TwentyRobots_CompareOneStepAndTwoCellReservations()
    {
        output.WriteLine(
            "venue,seed,variant,completed,failed,waiting,distance," +
            "maxReserved,deadlocks,deferred,recoveryP50,recoveryP95,reentryRate");
        foreach (string venueId in new[]
                 {
                     "sorting-center",
                     "gateway",
                     "rack-aisle",
                     "loop",
                 })
        {
            ShowcaseVenue venue =
                ShowcaseVenue.FindByIdOrFirst(venueId);
            foreach (int seed in new[] { 20261209, 20261210, 20261211 })
            {
                var placement = new InitialRobotPlacementOptions(
                    InitialRobotPlacementMode.StratifiedByWorkArea,
                    seed);
                (string Name, int Window, int Max)[] variants =
                {
                    ("one-step", 1, 2),
                    ("two-step", 2, 0),
                };
                foreach ((string name, int window, int max) in variants)
                {
                    Result result = Run(
                        name,
                        window,
                        max,
                        venue,
                        placement);
                    output.WriteLine(
                        $"{venueId},{seed},{name},{result.Completed}," +
                        $"{result.Failed},{result.WaitingTicks}," +
                        $"{result.DistanceMeters:0.0}," +
                        $"{result.MaximumReservedPathCells}," +
                        $"{result.Deadlocks},{result.Deferred}," +
                        $"{result.RecoveryP50Ticks:0.#}," +
                        $"{result.RecoveryP95Ticks:0.#}," +
                        $"{result.RecoveryReentryRatePercent:0.###}");
                    Assert.True(result.Completed > 0);
                    Assert.Equal(0, result.SameCellConflicts);
                }
            }
        }
    }

    private static Result Run(
        string schedulerPolicyId,
        int reservationWindowCells,
        int maxReservationCells = 0,
        ShowcaseVenue? venue = null,
        InitialRobotPlacementOptions? placement = null)
    {
        const int ticks = 4000;
        AlgorithmProfile profile =
            schedulerPolicyId is
                nameof(SequentialTrafficScheduler) or
                nameof(TemporalWindowTrafficScheduler)
                ? AlgorithmProfile.SortingApplicationDefault
                    .WithTrafficSchedulerPolicyId(schedulerPolicyId)
                : AlgorithmProfile.SortingApplicationDefault;
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                SegmentReservationCells = reservationWindowCells,
                MaxReservationCells = maxReservationCells,
            };
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue ?? ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                profile,
                initialPlacementOptions:
                    placement ??
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                fleetTuning: tuning);

        long assignedTaskTicks = 0;
        long robotTicks = 0;
        int sameCellConflicts = 0;
        var supervisor = new InvariantSupervisor();
        for (int tick = 0; tick < ticks; tick++)
        {
            scenario.Step();
            int assigned = scenario.Dispatcher.Tasks.Count(task =>
                !task.IsTerminal &&
                task.AssignedRobotId is not null);
            assignedTaskTicks += assigned;
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(snapshot);
            if (violations.Count > 0)
            {
                throw new InvalidOperationException(
                    $"{schedulerPolicyId} 在 tick {snapshot.TickCount} " +
                    $"违反不变量：{string.Join("；", violations.Select(item => $"{item.Code}:{item.Message}"))}");
            }

            foreach (IGrouping<GridPosition, AgvSnapshot> group in
                     snapshot.Robots.GroupBy(robot => robot.Cell))
            {
                if (group.Count() > 1)
                {
                    sameCellConflicts++;
                }
            }

            robotTicks += snapshot.Robots.Count;
        }

        ThroughputSnapshot throughput =
            scenario.Dispatcher.CaptureThroughputSnapshot(
                scenario.SimulatedSeconds);
        FleetRuntimeMetrics runtime = scenario.RuntimeMetrics;
        return new Result(
            schedulerPolicyId,
            throughput.CompletedTasks,
            throughput.FailedTasks,
            throughput.CancelledTasks,
            runtime.WaitingRobotTicks,
            runtime.DeadlockRecoveryCount,
            runtime.TrafficSchedulingDeferredCount,
            assignedTaskTicks,
            robotTicks,
            sameCellConflicts,
            runtime.TotalDrivingDistanceMeters,
            runtime.MaximumReservedPathCells,
            runtime.DeadlockRecoveryEpisodes.DurationP50Ticks ?? 0.0,
            runtime.DeadlockRecoveryEpisodes.DurationP95Ticks ?? 0.0,
            runtime.DeadlockRecoveryEpisodes.ReentryRatePercent ?? 0.0);
    }

    private void Write(Result result) =>
        output.WriteLine(
            $"{result.Scheduler},{result.Completed},{result.Failed}," +
            $"{result.Cancelled},{result.WaitingTicks},{result.Deadlocks}," +
            $"{result.Deferred},{result.AssignedTaskTicks},{result.RobotTicks}," +
            $"{result.DistanceMeters:0.0},{result.MaximumReservedPathCells}," +
            $"{result.RecoveryP50Ticks:0.#},{result.RecoveryP95Ticks:0.#}," +
            $"{result.RecoveryReentryRatePercent:0.###}");

    private readonly record struct Result(
        string Scheduler,
        int Completed,
        int Failed,
        int Cancelled,
        long WaitingTicks,
        int Deadlocks,
        int Deferred,
        long AssignedTaskTicks,
        long RobotTicks,
        int SameCellConflicts,
        double DistanceMeters,
        int MaximumReservedPathCells,
        double RecoveryP50Ticks,
        double RecoveryP95Ticks,
        double RecoveryReentryRatePercent);
}
