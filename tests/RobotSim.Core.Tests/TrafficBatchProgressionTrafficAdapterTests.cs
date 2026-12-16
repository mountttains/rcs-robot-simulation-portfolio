using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class TrafficBatchProgressionTrafficAdapterTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(10, 1),
        new(10, 2),
        new(10, 3),
        new(10, 4),
        new(10, 5),
    };

    [Fact]
    public void RealReservation_CommitsOnlyAfterPhysicalArrivalAndShrink()
    {
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic) = Create();

        TrafficBatchProgressionReservationResult reserved = adapter.TryBeginAndReserve(
            "R1",
            Corridor[1],
            tick: 1);

        Assert.Equal(
            TrafficBatchProgressionReservationOutcome.Reserved,
            reserved.Outcome);
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[0]));
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal(
            TrafficBatchObservationOutcome.AwaitingPhysicalMove,
            adapter.ObserveAndConfirm("R1", Corridor[0]).Outcome);
        Assert.Equal(
            Corridor[0],
            adapter.ObserveAndConfirm("R1", Corridor[0]).CurrentCell);

        TrafficBatchObservationResult moved =
            adapter.ObserveAndConfirm("R1", Corridor[1]);

        Assert.Equal(TrafficBatchObservationOutcome.Committed, moved.Outcome);
        Assert.Equal(new[] { Corridor[1] }, traffic.GetHeldCells("R1"));
        Assert.Equal(0, adapter.PendingReservationCount);
    }

    [Fact]
    public void RealTrafficRejection_AbortsContractProposalWithoutMovingOrReleasingCurrent()
    {
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic) = Create();
        Assert.True(traffic.TryReserve(
            "BLOCKER",
            new[] { Corridor[1] },
            recordWaitRelation: false).IsGranted);

        TrafficBatchProgressionReservationResult result = adapter.TryBeginAndReserve(
            "R1",
            Corridor[1],
            tick: 1);

        Assert.Equal(
            TrafficBatchProgressionReservationOutcome.TrafficRejected,
            result.Outcome);
        Assert.Equal("BLOCKER", result.BlockingRobotId);
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[0]));
        Assert.Equal("BLOCKER", traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal(0, adapter.PendingReservationCount);
    }

    [Fact]
    public void Abort_RetainsCurrentBeforeInvalidatingContractProposal()
    {
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic) = Create();
        TrafficBatchAdvanceProposal proposal = adapter
            .TryBeginAndReserve("R1", Corridor[1], tick: 1)
            .Proposal!;

        TrafficBatchAbortResult aborted =
            adapter.TryAbortAndRetainCurrent(
                "R1",
                Corridor[0],
                proposal.Token);

        Assert.Equal(TrafficBatchAbortOutcome.Aborted, aborted.Outcome);
        Assert.Equal(new[] { Corridor[0] }, traffic.GetHeldCells("R1"));
        Assert.Null(traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal(0, adapter.PendingReservationCount);
        Assert.Equal(
            TrafficBatchObservationOutcome.UnknownProposal,
            adapter.ObserveAndConfirm("R1", Corridor[1]).Outcome);
    }

    [Fact]
    public void AbortAfterPhysicalMovement_IsRejectedWithoutChangingOwnership()
    {
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic) = Create();
        TrafficBatchAdvanceProposal proposal = adapter
            .TryBeginAndReserve("R1", Corridor[1], tick: 1)
            .Proposal!;

        TrafficBatchAbortResult result =
            adapter.TryAbortAndRetainCurrent(
                "R1",
                Corridor[1],
                proposal.Token);

        Assert.Equal(TrafficBatchAbortOutcome.AlreadyMoved, result.Outcome);
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[0]));
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal(1, adapter.PendingReservationCount);
    }

    [Fact]
    public void UnexpectedPhysicalCell_KeepsProposalAndRealReservationForRecovery()
    {
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic) = Create();
        adapter.TryBeginAndReserve("R1", Corridor[1], tick: 1);

        TrafficBatchObservationResult result =
            adapter.ObserveAndConfirm("R1", Corridor[2]);

        Assert.Equal(
            TrafficBatchObservationOutcome.UnexpectedPhysicalCell,
            result.Outcome);
        Assert.Equal(1, adapter.PendingReservationCount);
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[1]));
    }

    [Fact]
    public void TargetWithoutRealOwnership_CannotConfirmContract()
    {
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic) = Create();
        adapter.TryBeginAndReserve("R1", Corridor[1], tick: 1);
        Assert.True(traffic.Release("R1"));

        TrafficBatchObservationResult result =
            adapter.ObserveAndConfirm("R1", Corridor[1]);

        Assert.Equal(
            TrafficBatchObservationOutcome.TargetNotOwnedByRobot,
            result.Outcome);
        Assert.Equal(1, adapter.PendingReservationCount);
    }

    [Fact]
    public void MissingInitialOwnership_RejectsBeforeCallingTrafficWithSegment()
    {
        var map = new GridMap(12, 8, 1.0);
        var traffic = new TrafficController(new IntersectionMap(map));
        TrafficBatchProgressionContract contract = CreateContract();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[0], tick: 0));
        var adapter =
            new TrafficBatchProgressionTrafficAdapter(contract, traffic);

        TrafficBatchProgressionReservationResult result =
            adapter.TryBeginAndReserve("R1", Corridor[1], tick: 1);

        Assert.Equal(
            TrafficBatchProgressionReservationOutcome.CurrentCellNotOwned,
            result.Outcome);
        Assert.Null(traffic.Table.GetOwner(Corridor[0]));
        Assert.Null(traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal(0, contract.PendingProposalCount);
    }

    [Fact]
    public void ConfiguredExit_RemovesContractMemberAfterRealArrival()
    {
        var exit = new GridPosition(10, 6);
        (TrafficBatchProgressionTrafficAdapter adapter,
            TrafficBatchProgressionContract contract,
            TrafficController traffic) = Create(startIndex: 4);
        adapter = new TrafficBatchProgressionTrafficAdapter(contract, traffic);

        TrafficBatchProgressionReservationResult reserved =
            adapter.TryBeginAndReserve("R1", exit, tick: 1);
        TrafficBatchObservationResult result =
            adapter.ObserveAndConfirm("R1", exit);

        Assert.Equal(
            TrafficBatchProgressionReservationOutcome.Reserved,
            reserved.Outcome);
        Assert.Equal(TrafficBatchObservationOutcome.Exited, result.Outcome);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(new[] { exit }, traffic.GetHeldCells("R1"));
    }

    private static (
        TrafficBatchProgressionTrafficAdapter Adapter,
        TrafficController Traffic) Create()
    {
        var map = new GridMap(12, 8, 1.0);
        var traffic = new TrafficController(new IntersectionMap(map));
        TrafficBatchProgressionContract contract = CreateContract();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[0], tick: 0));
        Assert.True(traffic.TryReserve(
            "R1",
            new[] { Corridor[0] },
            recordWaitRelation: false).IsGranted);
        return (
            new TrafficBatchProgressionTrafficAdapter(contract, traffic),
            traffic);
    }

    private static (
        TrafficBatchProgressionTrafficAdapter Adapter,
        TrafficBatchProgressionContract Contract,
        TrafficController Traffic) Create(int startIndex)
    {
        var map = new GridMap(12, 8, 1.0);
        var traffic = new TrafficController(new IntersectionMap(map));
        TrafficBatchProgressionContract contract = CreateContract();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[startIndex], tick: 0));
        Assert.True(traffic.TryReserve(
            "R1",
            new[] { Corridor[startIndex] },
            recordWaitRelation: false).IsGranted);
        return (
            new TrafficBatchProgressionTrafficAdapter(contract, traffic),
            contract,
            traffic);
    }

    private static TrafficBatchProgressionContract CreateContract() =>
        new(
            "batch",
            Corridor,
            Corridor.ToHashSet(),
            new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
            {
                [Corridor[4]] =
                    new HashSet<GridPosition> { new(10, 6) },
            });
}
