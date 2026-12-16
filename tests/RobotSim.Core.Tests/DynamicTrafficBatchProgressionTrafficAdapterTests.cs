using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class DynamicTrafficBatchProgressionTrafficAdapterTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(3, 5),
        new(4, 5),
        new(5, 5),
        new(6, 5),
    };

    [Fact]
    public void PendingReverseAndForwardProposals_CannotBothReserve()
    {
        (DynamicTrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic,
            DynamicTrafficBatchProgressionContract contract) = CreateFull();
        Assert.True(traffic.TryReserve(
            "R2",
            new[] { Corridor[0] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(
            DynamicTrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R2", Corridor[0], 0));

        DynamicTrafficBatchReservationResult reverse =
            adapter.TryBeginAndReserve("R1", Corridor[2], 1);
        DynamicTrafficBatchReservationResult forward =
            adapter.TryBeginAndReserve("R2", Corridor[1], 1);

        Assert.Equal(
            DynamicTrafficBatchReservationOutcome.Reserved,
            reverse.Outcome);
        Assert.Equal(
            DynamicTrafficBatchReservationOutcome.ContractRejected,
            forward.Outcome);
        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.TargetAgainstBatchDirection,
            forward.ContractOutcome);
        Assert.Null(traffic.Table.GetOwner(Corridor[1]));
        Assert.Equal("R2", traffic.Table.GetOwner(Corridor[0]));
        Assert.Equal("R1", traffic.Table.GetOwner(Corridor[2]));
    }

    [Fact]
    public void RealRejection_DoesNotAcquireDirectionOrMove()
    {
        (DynamicTrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic,
            DynamicTrafficBatchProgressionContract contract) = CreateFull();
        Assert.True(traffic.TryReserve(
            "BLOCK",
            new[] { Corridor[2] },
            recordWaitRelation: false).IsGranted);

        DynamicTrafficBatchReservationResult result =
            adapter.TryBeginAndReserve("R1", Corridor[2], 1);

        Assert.Equal(
            DynamicTrafficBatchReservationOutcome.TrafficRejected,
            result.Outcome);
        Assert.Equal("BLOCK", result.BlockingRobotId);
        Assert.Equal(
            TrafficBatchDirection.Undecided,
            contract.Direction);
        Assert.Equal(0, contract.PendingProposalCount);
    }

    [Fact]
    public void ReverseMoveAndExit_ConfirmThroughRealTrafficAndResetDirection()
    {
        (DynamicTrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic,
            DynamicTrafficBatchProgressionContract contract) = CreateFull();
        var exit = new GridPosition(5, 4);

        DynamicTrafficBatchReservationResult reverse =
            adapter.TryBeginAndReserve("R1", Corridor[2], 1);
        TrafficBatchObservationResult moved =
            adapter.ObserveAndConfirm("R1", Corridor[2]);
        Assert.Equal(TrafficBatchDirection.Reverse, contract.Direction);
        DynamicTrafficBatchReservationResult exitResult =
            adapter.TryBeginAndReserve("R1", exit, 2);
        TrafficBatchObservationResult exited =
            adapter.ObserveAndConfirm("R1", exit);

        Assert.Equal(
            DynamicTrafficBatchReservationOutcome.Reserved,
            reverse.Outcome);
        Assert.Equal(TrafficBatchObservationOutcome.Committed, moved.Outcome);
        Assert.Equal(
            DynamicTrafficBatchReservationOutcome.Reserved,
            exitResult.Outcome);
        Assert.Equal(TrafficBatchObservationOutcome.Exited, exited.Outcome);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
        Assert.Equal(new[] { exit }, traffic.GetHeldCells("R1"));
    }

    [Fact]
    public void Abort_RetainsCurrentAndClearsPendingDirectionClaim()
    {
        (DynamicTrafficBatchProgressionTrafficAdapter adapter,
            TrafficController traffic,
            DynamicTrafficBatchProgressionContract contract) = CreateFull();
        DynamicTrafficBatchAdvanceProposal proposal = adapter
            .TryBeginAndReserve("R1", Corridor[2], 1)
            .Proposal!;

        TrafficBatchAbortResult abort =
            adapter.TryAbortAndRetainCurrent(
                "R1",
                Corridor[3],
                proposal.Token);

        Assert.Equal(TrafficBatchAbortOutcome.Aborted, abort.Outcome);
        Assert.Equal(new[] { Corridor[3] }, traffic.GetHeldCells("R1"));
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
        Assert.Equal(0, contract.PendingProposalCount);
    }

    private static (
        DynamicTrafficBatchProgressionTrafficAdapter Adapter,
        TrafficController Traffic,
        DynamicTrafficBatchProgressionContract Contract) CreateFull()
    {
        var map = new GridMap(12, 10, 1.0);
        var traffic = new TrafficController(new IntersectionMap(map));
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in Corridor)
        {
            exits[cell] = new HashSet<GridPosition>
            {
                new(cell.Row, cell.Column - 1),
            };
        }
        var contract = new DynamicTrafficBatchProgressionContract(
            "dynamic",
            Corridor,
            Corridor.ToHashSet(),
            exits);
        Assert.Equal(
            DynamicTrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[3], 0));
        Assert.True(traffic.TryReserve(
            "R1",
            new[] { Corridor[3] },
            recordWaitRelation: false).IsGranted);
        return (
            new DynamicTrafficBatchProgressionTrafficAdapter(
                contract,
                traffic),
            traffic,
            contract);
    }

}
