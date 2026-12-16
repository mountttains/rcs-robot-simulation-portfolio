using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class ReclaimableReservationWindowTrafficPolicyTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(3, 2),
        new(3, 3),
        new(3, 4),
        new(3, 5),
        new(3, 6),
    };

    [Fact]
    public void RequestBlockedOnlyByTail_ShrinksOwnerThenGrantsRealTraffic()
    {
        var wrapper =
            new ReclaimableReservationWindowTrafficPolicy(
                new TrafficController(new IntersectionMap(
                    new GridMap(7, 9, 1.0))));
        Assert.True(wrapper.TryReserve(
            "OWNER",
            Corridor,
            recordWaitRelation: false).IsGranted);
        Assert.True(wrapper.TrySetMandatoryPrefix(
            "OWNER",
            Corridor.Take(2).ToArray()));

        ReservationResult requester = wrapper.TryReserve(
            "REQUESTER",
            new[] { Corridor[3] },
            recordWaitRelation: true);

        Assert.True(requester.IsGranted);
        Assert.Equal(
            new[] { Corridor[0], Corridor[1] },
            wrapper.GetHeldCells("OWNER"));
        Assert.Equal(
            new[] { Corridor[3] },
            wrapper.GetHeldCells("REQUESTER"));
        Assert.Equal("OWNER", wrapper.Table.GetOwner(Corridor[0]));
        Assert.Equal("OWNER", wrapper.Table.GetOwner(Corridor[1]));
        Assert.Null(wrapper.Table.GetOwner(Corridor[2]));
        Assert.Equal("REQUESTER", wrapper.Table.GetOwner(Corridor[3]));
        Assert.Null(wrapper.Table.GetOwner(Corridor[4]));
        Assert.Equal(1, wrapper.ReclaimAttemptCount);
        Assert.Equal(1, wrapper.ReclaimGrantedCount);
        Assert.Equal(3, wrapper.ReclaimedCellCount);
        Assert.Equal(
            "reclaimed-uncommitted-tail",
            wrapper.LastReclaimReason);
        Assert.Empty(wrapper.GetWaitForEdgesCopy());
    }

    [Fact]
    public void BlockingMandatoryCell_IsNeverReclaimed()
    {
        var wrapper =
            new ReclaimableReservationWindowTrafficPolicy(
                new TrafficController(new IntersectionMap(
                    new GridMap(7, 9, 1.0))));
        Assert.True(wrapper.TryReserve(
            "OWNER",
            Corridor,
            recordWaitRelation: false).IsGranted);
        Assert.True(wrapper.TrySetMandatoryPrefix(
            "OWNER",
            Corridor.Take(2).ToArray()));

        ReservationResult requester = wrapper.TryReserve(
            "REQUESTER",
            new[] { Corridor[1] },
            recordWaitRelation: true);

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            requester.Outcome);
        Assert.Equal(Corridor, wrapper.GetHeldCells("OWNER"));
        Assert.Equal(0, wrapper.ReclaimAttemptCount);
        Assert.Equal(
            new[] { "OWNER" },
            wrapper.GetWaitForEdgesCopy()["REQUESTER"]);
    }

    [Fact]
    public void WithoutRegisteredExecutionPrefix_TailIsNotAssumedReclaimable()
    {
        var wrapper =
            new ReclaimableReservationWindowTrafficPolicy(
                new TrafficController(new IntersectionMap(
                    new GridMap(7, 9, 1.0))));
        Assert.True(wrapper.TryReserve(
            "OWNER",
            Corridor,
            recordWaitRelation: false).IsGranted);

        ReservationResult requester = wrapper.TryReserve(
            "REQUESTER",
            new[] { Corridor[3] },
            recordWaitRelation: true);

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            requester.Outcome);
        Assert.Equal(Corridor, wrapper.GetHeldCells("OWNER"));
        Assert.Equal(0, wrapper.ReclaimAttemptCount);
    }

    [Fact]
    public void Planner_CanKeepExecutionAtBaseWhileReservationExtends()
    {
        ExecutionSegmentPlan plan =
            new DefaultPathExecutionPlanner().PlanSegment(
                Corridor,
                startIndex: 0,
                reservationWindowCells: 4,
                maxReservationCells: 5,
                maxExecutionCells: 2);

        Assert.Equal(1, plan.EndIndex);
        Assert.Equal(4, plan.EffectiveReservationEndIndex);
        Assert.Equal(5, plan.Cells.Count);
        Assert.Equal(Corridor[1], plan.DestinationCell);
        Assert.Equal(Corridor[4], plan.ReservationDestinationCell);
    }

    [Fact]
    public void MultiOwnerReclaim_CommitsAllOwnersAndRequesterInOneRevision()
    {
        var traffic = new TrafficController(new IntersectionMap(
            new GridMap(7, 9, 1.0)));
        Assert.True(traffic.TryReserve(
            "A",
            new[] { Corridor[0], Corridor[1], Corridor[2] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "B",
            new[] { Corridor[3], Corridor[4] },
            recordWaitRelation: false).IsGranted);
        long revision = traffic.Revision;

        TrafficReclaimableReservationResult result =
            traffic.TryReserveWithReclaim(
                "R",
                new[] { Corridor[1], Corridor[4] },
                new[]
                {
                    new TrafficTailRetention(
                        "A",
                        new[] { Corridor[0] }),
                    new TrafficTailRetention(
                        "B",
                        new[] { Corridor[3] }),
                },
                recordWaitRelation: true);

        Assert.True(result.Reservation.IsGranted);
        Assert.Equal(2, result.ReclaimedOwners);
        Assert.Equal(3, result.ReleasedCells);
        Assert.Equal(revision + 1, traffic.Revision);
        Assert.Equal(
            new[] { Corridor[0] },
            traffic.GetHeldCells("A"));
        Assert.Equal(
            new[] { Corridor[3] },
            traffic.GetHeldCells("B"));
        Assert.Equal(
            new[] { Corridor[1], Corridor[4] },
            traffic.GetHeldCells("R"));
        Assert.Equal("R", traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal("R", traffic.Table.GetOwner(Corridor[4]));
        Assert.Null(traffic.Table.GetOwner(Corridor[2]));
        Assert.Empty(traffic.GetWaitForEdgesCopy());
    }

    [Fact]
    public void MultiOwnerReclaim_MandatoryConflictLeavesAllOwnersUnchanged()
    {
        var traffic = new TrafficController(new IntersectionMap(
            new GridMap(7, 9, 1.0)));
        Assert.True(traffic.TryReserve(
            "A",
            new[] { Corridor[0], Corridor[1], Corridor[2] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "B",
            new[] { Corridor[3], Corridor[4] },
            recordWaitRelation: false).IsGranted);
        long revision = traffic.Revision;

        TrafficReclaimableReservationResult result =
            traffic.TryReserveWithReclaim(
                "R",
                new[] { Corridor[1], Corridor[3] },
                new[]
                {
                    new TrafficTailRetention(
                        "A",
                        new[] { Corridor[0] }),
                    new TrafficTailRetention(
                        "B",
                        new[] { Corridor[3] }),
                },
                recordWaitRelation: true);

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            result.Reservation.Outcome);
        Assert.Equal("B", result.Reservation.BlockingRobotId);
        Assert.Equal(Corridor[3], result.Reservation.BlockingCell);
        Assert.Equal(0, result.ReclaimedOwners);
        Assert.Equal(0, result.ReleasedCells);
        Assert.Equal(revision, traffic.Revision);
        Assert.Equal(
            new[] { Corridor[0], Corridor[1], Corridor[2] },
            traffic.GetHeldCells("A"));
        Assert.Equal(
            new[] { Corridor[3], Corridor[4] },
            traffic.GetHeldCells("B"));
        Assert.Empty(traffic.GetHeldCells("R"));
        Assert.Equal(
            new[] { "B" },
            traffic.GetWaitForEdgesCopy()["R"]);
    }
}
