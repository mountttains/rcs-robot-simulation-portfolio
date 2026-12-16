using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class TrafficPhysicalHandoffTests
{
    private static readonly GridPosition[] Row =
    {
        new(3, 1),
        new(3, 2),
        new(3, 3),
        new(3, 4),
        new(3, 5),
    };

    [Fact]
    public void ObservedLeaderMove_ReleasesOnlyVacatedPrefixAndGrantsFollower()
    {
        TrafficController traffic = Create(out _);
        Assert.True(traffic.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2], Row[3] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "FOLLOWER",
            new[] { Row[0] },
            recordWaitRelation: false).IsGranted);
        long revision = traffic.Revision;

        TrafficPhysicalHandoffResult result =
            traffic.TryCommitObservedHandoff(
                "LEADER",
                observedCell: Row[2],
                "FOLLOWER",
                new[] { Row[0], Row[1] },
                recordWaitRelation: true);

        Assert.True(result.Reservation.IsGranted);
        Assert.Equal(1, result.ReleasedLeaderCells);
        Assert.Equal(revision + 1, traffic.Revision);
        Assert.Equal(
            new[] { Row[2], Row[3] },
            traffic.GetHeldCells("LEADER"));
        Assert.Equal(
            new[] { Row[0], Row[1] },
            traffic.GetHeldCells("FOLLOWER"));
        Assert.Equal("FOLLOWER", traffic.Table.GetOwner(Row[1]));
        Assert.Equal("LEADER", traffic.Table.GetOwner(Row[2]));
        Assert.Empty(traffic.GetWaitForEdgesCopy());
    }

    [Fact]
    public void MinimalHandoff_RetainsUnrequestedVacatedPrefix()
    {
        TrafficController traffic = Create(out _);
        Assert.True(traffic.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2], Row[3] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "FOLLOWER",
            new[] { Row[0] },
            recordWaitRelation: false).IsGranted);

        TrafficPhysicalHandoffResult result =
            traffic.TryCommitObservedHandoff(
                "LEADER",
                observedCell: Row[3],
                "FOLLOWER",
                new[] { Row[0], Row[1] },
                recordWaitRelation: true,
                releaseOnlyRequestedPrefix: true);

        Assert.True(result.Reservation.IsGranted);
        Assert.Equal(1, result.ReleasedLeaderCells);
        Assert.Equal(
            new[] { Row[2], Row[3] },
            traffic.GetHeldCells("LEADER"));
        Assert.Equal(
            new[] { Row[0], Row[1] },
            traffic.GetHeldCells("FOLLOWER"));
    }

    [Fact]
    public void ObservedCellNotOwnedByLeader_LeavesAllTrafficUnchanged()
    {
        TrafficController traffic = Create(out _);
        Assert.True(traffic.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "FOLLOWER",
            new[] { Row[0] },
            recordWaitRelation: false).IsGranted);
        long revision = traffic.Revision;

        TrafficPhysicalHandoffResult result =
            traffic.TryCommitObservedHandoff(
                "LEADER",
                observedCell: Row[3],
                "FOLLOWER",
                new[] { Row[0], Row[1] },
                recordWaitRelation: true);

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            result.Reservation.Outcome);
        Assert.Equal(0, result.ReleasedLeaderCells);
        Assert.Equal(revision, traffic.Revision);
        Assert.Equal(
            new[] { Row[1], Row[2] },
            traffic.GetHeldCells("LEADER"));
        Assert.Equal(
            new[] { Row[0] },
            traffic.GetHeldCells("FOLLOWER"));
        Assert.Equal(
            new[] { "LEADER" },
            traffic.GetWaitForEdgesCopy()["FOLLOWER"]);
    }

    [Fact]
    public void ObservedPrefixRelease_ReturnsVacatedCellWithoutGrantingWaiter()
    {
        TrafficController traffic = Create(out _);
        Assert.True(traffic.TryReserve(
            "AHEAD",
            new[] { Row[4] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            traffic.TryReserve(
                "LEADER",
                new[] { Row[1], Row[2], Row[3], Row[4] },
                recordWaitRelation: true).Outcome);
        GridPosition otherCell = new(2, 1);
        Assert.True(traffic.TryReserve(
            "OTHER",
            new[] { otherCell },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            traffic.TryReserve(
                "OTHER",
                new[] { otherCell, Row[1] },
                recordWaitRelation: true).Outcome);
        long revision = traffic.Revision;

        TrafficObservedPrefixReleaseResult result =
            traffic.TryReleaseObservedPrefix(
                "LEADER",
                observedCell: Row[2]);

        Assert.True(result.Released);
        Assert.Equal(1, result.ReleasedCells);
        Assert.Equal(revision + 1, traffic.Revision);
        Assert.Equal(
            new[] { Row[2] },
            traffic.GetHeldCells("LEADER"));
        Assert.Null(traffic.Table.GetOwner(Row[1]));
        Assert.Equal(
            new[] { "AHEAD" },
            traffic.GetWaitForEdgesCopy()["LEADER"]);
        Assert.False(
            traffic.GetWaitForEdgesCopy().ContainsKey("OTHER"));
        Assert.Equal(
            new[] { otherCell },
            traffic.GetHeldCells("OTHER"));
    }

    [Fact]
    public void ObservedLeaderMove_PreservesLeadersIndependentWaitRelation()
    {
        TrafficController traffic = Create(out _);
        Assert.True(traffic.TryReserve(
            "AHEAD",
            new[] { Row[4] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            traffic.TryReserve(
                "LEADER",
                new[] { Row[1], Row[2], Row[3], Row[4] },
                recordWaitRelation: true).Outcome);
        Assert.True(traffic.TryReserve(
            "FOLLOWER",
            new[] { Row[0] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            traffic.TryReserve(
                "FOLLOWER",
                new[] { Row[0], Row[1] },
                recordWaitRelation: true).Outcome);

        TrafficPhysicalHandoffResult result =
            traffic.TryCommitObservedHandoff(
                "LEADER",
                observedCell: Row[2],
                "FOLLOWER",
                new[] { Row[0], Row[1] },
                recordWaitRelation: true);

        Assert.True(result.Reservation.IsGranted);
        Assert.Equal(
            new[] { "AHEAD" },
            traffic.GetWaitForEdgesCopy()["LEADER"]);
        Assert.False(
            traffic.GetWaitForEdgesCopy().ContainsKey("FOLLOWER"));
    }

    [Fact]
    public void ObservedLeaderMove_RetargetsOtherWaitersToNewCellOwner()
    {
        TrafficController traffic = Create(out _);
        Assert.True(traffic.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2] },
            recordWaitRelation: false).IsGranted);
        Assert.True(traffic.TryReserve(
            "FOLLOWER",
            new[] { Row[0] },
            recordWaitRelation: false).IsGranted);
        GridPosition otherCell = new(2, 1);
        Assert.True(traffic.TryReserve(
            "OTHER",
            new[] { otherCell },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            traffic.TryReserve(
                "OTHER",
                new[] { otherCell, Row[1] },
                recordWaitRelation: true).Outcome);

        TrafficPhysicalHandoffResult result =
            traffic.TryCommitObservedHandoff(
                "LEADER",
                observedCell: Row[2],
                "FOLLOWER",
                new[] { Row[0], Row[1] },
                recordWaitRelation: true);

        Assert.True(result.Reservation.IsGranted);
        Assert.Equal(
            new[] { "FOLLOWER" },
            traffic.GetWaitForEdgesCopy()["OTHER"]);
    }

    [Fact]
    public void PostPhysicalPolicy_CommitsRecordedFollowerOnlyAfterLeaderObservation()
    {
        TrafficController inner = Create(out _);
        var policy = new PostPhysicalHandoffTrafficPolicy(
            inner,
            declaredLanes: new[]
            {
                new FixedTrafficLane(
                    "test-row",
                    FixedTrafficLaneAxis.Row,
                    Row[0].Row,
                    Row[0].Column,
                    Row[^1].Column,
                    direction: 1),
            });
        Assert.True(policy.TryReserve(
            "LEADER",
            new[] { Row[1], Row[2] },
            recordWaitRelation: false).IsGranted);
        Assert.True(policy.TryReserve(
            "FOLLOWER",
            new[] { Row[0] },
            recordWaitRelation: false).IsGranted);
        ReservationResult blocked = policy.TryReserve(
            "FOLLOWER",
            new[] { Row[0], Row[1] },
            recordWaitRelation: true);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blocked.Outcome);
        Assert.Equal(1, policy.DeferredRequestCount);

        policy.ObservePhysicalPositions(
            tick: 1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "LEADER",
                    Row[1],
                    "LEADER",
                    HasValidCell: true),
                new TrafficBatchObservedRobot(
                    "FOLLOWER",
                    Row[0],
                    "FOLLOWER",
                    HasValidCell: true),
            },
            _ => true);
        Assert.Equal(0, policy.CommitAttemptCount);

        Assert.True(policy.TryReserve(
            "FOLLOWER",
            new[] { Row[0], Row[1] },
            recordWaitRelation: true).Outcome
            == ReservationOutcome.BlockedByOccupancy);
        policy.ObservePhysicalPositions(
            tick: 2,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "LEADER",
                    Row[2],
                    "LEADER",
                    HasValidCell: true),
                new TrafficBatchObservedRobot(
                    "FOLLOWER",
                    Row[0],
                    "FOLLOWER",
                    HasValidCell: true),
            },
            request =>
                request.LeaderRobotId == "LEADER"
                && request.FollowerRobotId == "FOLLOWER"
                && request.BlockingCell == Row[1]
                && request.Segment.SequenceEqual(
                    new[] { Row[0], Row[1] }));

        Assert.Equal(0, policy.CommitAttemptCount);
        Assert.Equal(
            new[] { Row[1], Row[2] },
            policy.GetHeldCells("LEADER"));
        ReservationResult handedOff = policy.TryReserve(
            "FOLLOWER",
            new[] { Row[0], Row[1] },
            recordWaitRelation: true);

        Assert.True(handedOff.IsGranted);
        Assert.Equal(1, policy.CommitAttemptCount);
        Assert.Equal(1, policy.CommitGrantedCount);
        Assert.Equal(1, policy.ReleasedLeaderCellCount);
        Assert.Equal(
            new[] { Row[0], Row[1] },
            policy.GetHeldCells("FOLLOWER"));
        Assert.Equal(
            new[] { Row[2] },
            policy.GetHeldCells("LEADER"));
    }

    private static TrafficController Create(out IntersectionMap map)
    {
        var grid = new GridMap(7, 9, 1.0);
        map = new IntersectionMap(grid);
        return new TrafficController(map);
    }
}
