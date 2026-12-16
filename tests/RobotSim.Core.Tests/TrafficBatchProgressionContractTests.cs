using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class TrafficBatchProgressionContractTests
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
    public void Member_AdvancesOnlyAfterTrafficCommitCallbackSucceeds()
    {
        TrafficBatchProgressionContract contract = Create();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[0], tick: 0));

        TrafficBatchProposalResult result =
            contract.TryBeginAdvance("R1", Corridor[1], tick: 1);
        TrafficBatchAdvanceProposal proposal =
            Assert.IsType<TrafficBatchAdvanceProposal>(result.Proposal);
        Assert.Equal(Corridor[0], contract.CaptureMembers().Single().CurrentCell);
        Assert.Equal(
            Corridor[1],
            contract.CaptureMembers().Single().PendingTargetCell);

        bool callbackCalled = false;
        TrafficBatchCommitResult committed = contract.TryCommitAdvance(
            proposal.Token,
            () =>
            {
                callbackCalled = true;
                return true;
            });

        Assert.True(callbackCalled);
        Assert.Equal(TrafficBatchCommitOutcome.Committed, committed.Outcome);
        Assert.Equal(Corridor[1], committed.CurrentCell);
        Assert.Equal(Corridor[1], contract.CaptureMembers().Single().CurrentCell);
        Assert.Null(contract.CaptureMembers().Single().PendingTargetCell);
    }

    [Fact]
    public void Join_RejectsDuplicateOccupancyAndJoiningAhead()
    {
        TrafficBatchProgressionContract contract = Create();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[1], tick: 0));

        Assert.Equal(
            TrafficBatchJoinOutcome.CellOccupied,
            contract.TryJoin("R2", Corridor[1], tick: 0));
        Assert.Equal(
            TrafficBatchJoinOutcome.WouldOvertakeExistingMember,
            contract.TryJoin("R2", Corridor[2], tick: 0));
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R2", Corridor[0], tick: 0));
        Assert.Equal(2, contract.MemberCount);
    }

    [Fact]
    public void Advance_RejectsOccupiedTargetAndNonAdjacentCorridorCell()
    {
        TrafficBatchProgressionContract contract = Create();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R2", Corridor[1], 0));
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[0], 0));

        Assert.Equal(
            TrafficBatchProposalOutcome.TargetOccupiedByMember,
            contract.TryBeginAdvance("R1", Corridor[1], 1).Outcome);
        Assert.Equal(
            TrafficBatchProposalOutcome.TargetNotAllowed,
            contract.TryBeginAdvance("R1", Corridor[2], 1).Outcome);
        Assert.Equal(0, contract.PendingProposalCount);
    }

    [Fact]
    public void TwoMembers_CanHoldDistinctNextTargetsConcurrently()
    {
        TrafficBatchProgressionContract contract = Create();
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R2", Corridor[2], 0));
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[0], 0));

        TrafficBatchAdvanceProposal first = Assert.IsType<
            TrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);
        TrafficBatchAdvanceProposal second = Assert.IsType<
            TrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R2", Corridor[3], 1).Proposal);

        Assert.NotEqual(first.Token, second.Token);
        Assert.Equal(2, contract.PendingProposalCount);
        Assert.Equal(
            TrafficBatchCommitOutcome.Committed,
            contract.TryCommitAdvance(first.Token, () => true).Outcome);
        Assert.Equal(
            TrafficBatchCommitOutcome.Committed,
            contract.TryCommitAdvance(second.Token, () => true).Outcome);
        Assert.Equal(
            new[] { Corridor[1], Corridor[3] },
            contract.CaptureMembers().Select(member => member.CurrentCell));
    }

    [Fact]
    public void SharedExitTarget_CanHaveOnlyOnePendingProposal()
    {
        var cells = new[]
        {
            new GridPosition(0, 0),
            new GridPosition(0, 1),
            new GridPosition(1, 1),
        };
        var exit = new GridPosition(1, 0);
        var contract = new TrafficBatchProgressionContract(
            "turn",
            cells,
            new HashSet<GridPosition> { cells[0], cells[2] },
            new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
            {
                [cells[0]] = new HashSet<GridPosition> { exit },
                [cells[2]] = new HashSet<GridPosition> { exit },
            });
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R2", cells[2], 0));
        Assert.Equal(
            TrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", cells[0], 0));

        Assert.Equal(
            TrafficBatchProposalOutcome.Proposed,
            contract.TryBeginAdvance("R1", exit, 1).Outcome);
        Assert.Equal(
            TrafficBatchProposalOutcome.TargetHasPendingAdvance,
            contract.TryBeginAdvance("R2", exit, 1).Outcome);
    }

    [Fact]
    public void RejectedTrafficCommit_LeavesPositionUnchangedAndClearsProposal()
    {
        TrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);
        TrafficBatchAdvanceProposal proposal = Assert.IsType<
            TrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);

        TrafficBatchCommitResult result =
            contract.TryCommitAdvance(proposal.Token, () => false);

        Assert.Equal(
            TrafficBatchCommitOutcome.TrafficCommitRejected,
            result.Outcome);
        Assert.Equal(Corridor[0], result.CurrentCell);
        Assert.Equal(0, contract.PendingProposalCount);
        Assert.Equal(Corridor[0], contract.CaptureMembers().Single().CurrentCell);
        Assert.Equal(
            TrafficBatchCommitOutcome.UnknownOrCompletedToken,
            contract.TryCommitAdvance(proposal.Token, () => true).Outcome);
    }

    [Fact]
    public void CompletedAndAbortedTokens_CannotBeReused()
    {
        TrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);
        TrafficBatchAdvanceProposal first = Assert.IsType<
            TrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);
        contract.TryCommitAdvance(first.Token, () => true);

        Assert.False(contract.TryAbortAdvance(first.Token));
        Assert.Equal(
            TrafficBatchCommitOutcome.UnknownOrCompletedToken,
            contract.TryCommitAdvance(first.Token, () => true).Outcome);

        TrafficBatchAdvanceProposal second = Assert.IsType<
            TrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[2], 2).Proposal);
        Assert.True(contract.TryAbortAdvance(second.Token));
        Assert.Equal(
            TrafficBatchCommitOutcome.UnknownOrCompletedToken,
            contract.TryCommitAdvance(second.Token, () => true).Outcome);
        Assert.Equal(Corridor[1], contract.CaptureMembers().Single().CurrentCell);
    }

    [Fact]
    public void SuspendedMember_BlocksProgressUntilExplicitResume()
    {
        TrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);

        Assert.Equal(
            TrafficBatchProposalOutcome.Proposed,
            contract.Suspend("R1", "traffic-deferred"));
        Assert.Equal(
            TrafficBatchMemberState.Suspended,
            contract.CaptureMembers().Single().State);
        Assert.Equal(
            TrafficBatchProposalOutcome.MemberSuspended,
            contract.TryBeginAdvance("R1", Corridor[1], 1).Outcome);
        Assert.True(contract.Resume("R1"));
        Assert.Equal(
            TrafficBatchProposalOutcome.Proposed,
            contract.TryBeginAdvance("R1", Corridor[1], 2).Outcome);
    }

    [Fact]
    public void AllowedExit_RemovesMemberOnlyAfterTrafficCommit()
    {
        TrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[4], 0);
        var exit = new GridPosition(10, 6);
        TrafficBatchAdvanceProposal proposal = Assert.IsType<
            TrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", exit, 1).Proposal);

        Assert.True(proposal.IsExit);
        TrafficBatchCommitResult result =
            contract.TryCommitAdvance(proposal.Token, () => true);

        Assert.Equal(TrafficBatchCommitOutcome.Exited, result.Outcome);
        Assert.Equal(0, contract.MemberCount);
        Assert.Empty(contract.CaptureMembers());
        Assert.Equal(
            TrafficBatchProposalOutcome.NotMember,
            contract.TryBeginAdvance("R1", new GridPosition(10, 7), 2).Outcome);
    }

    [Fact]
    public void MemberWithPendingProposal_CannotBeSuspended()
    {
        TrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);
        contract.TryBeginAdvance("R1", Corridor[1], 1);

        Assert.Equal(
            TrafficBatchProposalOutcome.AlreadyProposed,
            contract.Suspend("R1", "deferred"));
        Assert.Equal(
            TrafficBatchProposalOutcome.AlreadyProposed,
            contract.TryBeginAdvance("R1", Corridor[2], 2).Outcome);
    }

    [Fact]
    public void Constructor_RejectsNonAdjacentConfiguredExit()
    {
        Assert.Throws<ArgumentException>(() =>
            new TrafficBatchProgressionContract(
                "bad",
                Corridor,
                new HashSet<GridPosition> { Corridor[0] },
                new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
                {
                    [Corridor[4]] =
                        new HashSet<GridPosition> { new(20, 20) },
                }));
    }

    private static TrafficBatchProgressionContract Create() =>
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
