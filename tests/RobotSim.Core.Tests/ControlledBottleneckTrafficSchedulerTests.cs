using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class ControlledBottleneckTrafficSchedulerTests
{
    private static readonly BottleneckAppointmentOptions Options =
        new(
            SlotTicks: 10,
            SlotsPerDirectionTurn: 1,
            MaxPendingPerDirection: 8,
            MissCooldownTicks: 5);

    [Fact]
    public void ReadyForwardVehicle_WaitsForCoarseSlotThenGetsSinglePermit()
    {
        ControlledBottleneckTrafficScheduler scheduler =
            CreateScheduler();
        TrafficSchedulingRobotContext forward =
            ForwardRobot("F1");

        TrafficSchedulingDecision waiting =
            Assert.Single(
                scheduler.Schedule(Request(
                    tick: 3,
                    forward)).Decisions);
        bool heldAfterWaiting =
            scheduler.ShouldHoldRouteAt(
                "F1",
                forward.CurrentCell);
        TrafficSchedulingDecision permitted =
            Assert.Single(
                scheduler.Schedule(Request(
                    tick: 10,
                    forward)).Decisions);
        TrafficSchedulingDecision repeated =
            Assert.Single(
                scheduler.Schedule(Request(
                    tick: 11,
                    forward)).Decisions);

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            waiting.Action);
        Assert.Equal(
            "bottleneck-appointment-wait",
            waiting.Reason);
        Assert.True(
            heldAfterWaiting);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            permitted.Action);
        Assert.Equal(
            "bottleneck-appointment-permitted",
            permitted.Reason);
        Assert.False(
            scheduler.ShouldHoldRouteAt(
                "F1",
                forward.CurrentCell));
        Assert.Equal(
            "bottleneck-appointment-consumed",
            repeated.Reason);
        ControlledBottleneckRuntimeSnapshot snapshot =
            scheduler.CaptureSnapshot();
        Assert.Equal(1, snapshot.PermittedCount);
        Assert.Equal(0, snapshot.MaxEntryPermissionDelayTicks);
    }

    [Fact]
    public void InnerDirectionToken_BlocksOppositeRequestBeforeAppointment()
    {
        ControlledBottleneckTrafficScheduler scheduler =
            CreateScheduler();
        TrafficSchedulingRobotContext forward =
            ForwardRobot("F1");
        TrafficSchedulingRobotContext reverse =
            ReverseRobot("R1");

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                tick: 0,
                forward,
                reverse));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            "bottleneck-appointment-permitted",
            decisions["F1"].Reason);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R1"].Action);
        Assert.Equal(
            "corridor-opposite-direction",
            decisions["R1"].Reason);
        Assert.Equal(1, scheduler.CaptureSnapshot().PermittedCount);
        Assert.Equal(0, scheduler.CaptureSnapshot().ScheduledCount);
        Assert.Equal(0, scheduler.CaptureSnapshot().PendingCount);
    }

    [Fact]
    public void MultiHeldVehicleAtHoldingCell_IsNotConsideredReady()
    {
        ControlledBottleneckTrafficScheduler scheduler =
            CreateScheduler();
        TrafficSchedulingRobotContext forward =
            ForwardRobot("F1");
        var notReady = new TrafficSchedulingRobotContext(
            forward.RobotId,
            forward.CurrentCell,
            forward.IsTrafficDecisionCandidate,
            forward.HasActivePath,
            forward.NeedsReservationRequest,
            forward.RequestedSegment,
            new[]
            {
                new GridPosition(0, 1),
                new GridPosition(1, 1),
            },
            forward.SchedulingWaitSinceTick,
            forward.TaskPriority,
            forward.RemainingPathCellCount,
            remainingPathCells: forward.RemainingPathCells,
            estimatedTicksPerCell: forward.EstimatedTicksPerCell);

        TrafficSchedulingDecision decision = Assert.Single(
            scheduler.Schedule(Request(
                tick: 0,
                notReady)).Decisions);

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
        Assert.Equal(
            "bottleneck-holding-not-clear",
            decision.Reason);
        Assert.Equal(0, scheduler.CaptureSnapshot().PermittedCount);
        Assert.Equal(0, scheduler.CaptureSnapshot().ScheduledCount);
    }

    private static ControlledBottleneckTrafficScheduler
        CreateScheduler()
    {
        var inner = new CorridorAdmissionTrafficScheduler(
            new[]
            {
                new GridPosition(1, 1),
                new GridPosition(2, 1),
                new GridPosition(3, 1),
            },
            maxVehiclesInside: 2);
        return new ControlledBottleneckTrafficScheduler(
            inner,
            new Dictionary<
                GridPosition,
                BottleneckAppointmentDirection>
            {
                [new GridPosition(0, 1)] =
                    BottleneckAppointmentDirection.Forward,
                [new GridPosition(4, 1)] =
                    BottleneckAppointmentDirection.Reverse,
            },
            Options);
    }

    private static TrafficSchedulingRequest Request(
        long tick,
        params TrafficSchedulingRobotContext[] robots) =>
        new(tick, robots);

    private static TrafficSchedulingRobotContext ForwardRobot(
        string robotId) =>
        Robot(
            robotId,
            new GridPosition(0, 1),
            new[]
            {
                new GridPosition(0, 1),
                new GridPosition(1, 1),
                new GridPosition(2, 1),
                new GridPosition(3, 1),
                new GridPosition(4, 1),
            });

    private static TrafficSchedulingRobotContext ReverseRobot(
        string robotId) =>
        Robot(
            robotId,
            new GridPosition(4, 1),
            new[]
            {
                new GridPosition(4, 1),
                new GridPosition(3, 1),
                new GridPosition(2, 1),
                new GridPosition(1, 1),
                new GridPosition(0, 1),
            });

    private static TrafficSchedulingRobotContext Robot(
        string robotId,
        GridPosition current,
        IReadOnlyList<GridPosition> path) =>
        new(
            robotId,
            current,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                current,
                path[1],
            },
            heldCells: new[] { current },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: path.Count - 1,
            remainingPathCells: path,
            estimatedTicksPerCell: 1);
}
