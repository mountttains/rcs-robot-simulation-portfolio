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
        Write(window2);
        Write(window4);

        Assert.True(fullSegment.Completed > 0);
        Assert.True(window2.Completed > 0);
        Assert.True(window4.Completed > 0);
        Assert.Equal(0, fullSegment.SameCellConflicts);
        Assert.Equal(0, window2.SameCellConflicts);
        Assert.Equal(0, window4.SameCellConflicts);
    }

    private static Result Run(
        string schedulerPolicyId,
        int reservationWindowCells)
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
            };
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                profile,
                initialPlacementOptions:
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
            sameCellConflicts);
    }

    private void Write(Result result) =>
        output.WriteLine(
            $"{result.Scheduler},{result.Completed},{result.Failed}," +
            $"{result.Cancelled},{result.WaitingTicks},{result.Deadlocks}," +
            $"{result.Deferred},{result.AssignedTaskTicks},{result.RobotTicks}");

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
        int SameCellConflicts);
}
