using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class DynamicTrafficBatchProgressionContractTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(1, 0),
        new(2, 0),
        new(3, 0),
        new(4, 0),
    };

    [Fact]
    public void FirstDomainMove_DirectionFollowsActiveStepsAndExitsLocally()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[3], 0);
        contract.TryJoin("R2", Corridor[0], 0);

        DynamicTrafficBatchAdvanceProposal reverse = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[2], 1).Proposal);
        Assert.Equal(
            TrafficBatchCommitOutcome.Committed,
            contract.TryCommitAdvance(reverse.Token, () => true).Outcome);
        Assert.Equal(TrafficBatchDirection.Reverse, contract.Direction);
        DynamicTrafficBatchAdvanceProposal forwardWhileOccupied =
            Assert.IsType<DynamicTrafficBatchAdvanceProposal>(
                contract.TryBeginAdvance(
                    "R2",
                    Corridor[1],
                    2).Proposal);
        Assert.Equal(
            TrafficBatchCommitOutcome.Committed,
            contract.TryCommitAdvance(
                forwardWhileOccupied.Token,
                () => true).Outcome);
        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);

        DynamicTrafficBatchAdvanceProposal exit = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance(
                "R1",
                new GridPosition(3, -1),
                3).Proposal);
        contract.TryCommitAdvance(exit.Token, () => true);
        Assert.Equal(1, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);

        DynamicTrafficBatchAdvanceProposal exitLast = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance(
                "R2",
                new GridPosition(2, -1),
                4).Proposal);
        contract.TryCommitAdvance(exitLast.Token, () => true);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);

        contract.TryJoin("R3", Corridor[2], 5);
        DynamicTrafficBatchAdvanceProposal forward = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R3", Corridor[3], 6).Proposal);
        contract.TryCommitAdvance(forward.Token, () => true);
        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);
    }

    [Fact]
    public void PreserveDirection_MultiMemberStable_LastMemberCanTurn()
    {
        DynamicTrafficBatchProgressionContract contract =
            Create(preserveDirectionWhileMultipleMembers: true);
        contract.TryJoin("R1", Corridor[0], 0);
        contract.TryJoin("R2", Corridor[3], 0);
        DynamicTrafficBatchAdvanceProposal first = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);
        contract.TryCommitAdvance(first.Token, () => true);
        DynamicTrafficBatchAdvanceProposal reverse = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R2", Corridor[2], 2).Proposal);

        contract.TryCommitAdvance(reverse.Token, () => true);

        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);
        DynamicTrafficBatchAdvanceProposal exitFirst = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance(
                "R1",
                new GridPosition(
                    Corridor[1].Row,
                    Corridor[1].Column - 1),
                3).Proposal);
        contract.TryCommitAdvance(exitFirst.Token, () => true);
        DynamicTrafficBatchAdvanceProposal lastReverse = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R2", Corridor[1], 4).Proposal);
        contract.TryCommitAdvance(lastReverse.Token, () => true);

        Assert.Equal(TrafficBatchDirection.Reverse, contract.Direction);
    }

    [Fact]
    public void EntryDirectionClaim_BlocksOpposingAdvanceUntilReleased()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[3], 0);
        Assert.True(contract.TryClaimEntryDirection(
            "ENTRY",
            TrafficBatchDirection.Forward));
        Assert.Equal(
            DynamicTrafficBatchProposalOutcome
                .TargetAgainstBatchDirection,
            contract.TryBeginAdvance(
                "R1",
                Corridor[2],
                1).Outcome);

        Assert.True(contract.ReleaseEntryDirectionClaim("ENTRY"));
        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.Proposed,
            contract.TryBeginAdvance(
                "R1",
                Corridor[2],
                2).Outcome);
    }

    [Fact]
    public void EntryDirectionClaim_RoundTripsCheckpoint()
    {
        DynamicTrafficBatchProgressionContract source = Create();
        Assert.True(source.TryClaimEntryDirection(
            "ENTRY",
            TrafficBatchDirection.Forward));
        DynamicTrafficBatchProgressionContractCheckpoint checkpoint =
            source.CaptureCheckpoint();
        DynamicTrafficBatchProgressionContract restored = Create();

        restored.RestoreCheckpoint(checkpoint);

        Assert.Equal(1, restored.EntryClaimCount);
        Assert.True(restored.HasEntryDirectionClaim("ENTRY"));
        Assert.False(restored.TryClaimEntryDirection(
            "OPPOSITE",
            TrafficBatchDirection.Reverse));
        Assert.True(restored.ReleaseEntryDirectionClaim("ENTRY"));
        Assert.Equal(0, restored.EntryClaimCount);
    }

    [Fact]
    public void DynamicEntry_CanJoinAheadOrBehindExistingFlow()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        Assert.Equal(
            DynamicTrafficBatchJoinOutcome.Joined,
            contract.TryJoin("R1", Corridor[0], 0));
        DynamicTrafficBatchAdvanceProposal first = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);
        contract.TryCommitAdvance(first.Token, () => true);

        Assert.Equal(
            DynamicTrafficBatchJoinOutcome.Joined,
            contract.TryJoin("AHEAD", Corridor[3], 2));
        Assert.Equal(
            DynamicTrafficBatchJoinOutcome.Joined,
            contract.TryJoin("BEHIND", Corridor[0], 2));
        Assert.Equal(3, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);
    }

    [Fact]
    public void FrontMemberMustCommitVacatedCellBeforeFollowerCanMoveIntoIt()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);
        contract.TryJoin("R2", Corridor[1], 0);
        DynamicTrafficBatchAdvanceProposal front = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R2", Corridor[2], 1).Proposal);

        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.TargetOccupiedByMember,
            contract.TryBeginAdvance("R1", Corridor[1], 1).Outcome);
        contract.TryCommitAdvance(front.Token, () => true);
        DynamicTrafficBatchAdvanceProposal follower = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);
        Assert.Equal(
            TrafficBatchCommitOutcome.Committed,
            contract.TryCommitAdvance(follower.Token, () => true).Outcome);
        Assert.Equal(
            new[] { Corridor[1], Corridor[2] },
            contract.CaptureMembers().Select(member => member.CurrentCell));
    }

    [Fact]
    public void TrafficRejectionAndAbort_DoNotSetDirectionOrMoveMember()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);
        DynamicTrafficBatchAdvanceProposal rejected = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);

        Assert.Equal(
            TrafficBatchCommitOutcome.TrafficCommitRejected,
            contract.TryCommitAdvance(rejected.Token, () => false).Outcome);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
        Assert.Equal(Corridor[0], contract.CaptureMembers().Single().CurrentCell);

        DynamicTrafficBatchAdvanceProposal aborted = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 2).Proposal);
        Assert.True(contract.TryAbortAdvance(aborted.Token));
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
        Assert.Equal(
            TrafficBatchCommitOutcome.UnknownOrCompletedToken,
            contract.TryCommitAdvance(aborted.Token, () => true).Outcome);
    }

    [Fact]
    public void Suspend_BlocksUntilExplicitResume()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[0], 0);

        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.Proposed,
            contract.Suspend("R1", "fault"));
        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.MemberSuspended,
            contract.TryBeginAdvance("R1", Corridor[1], 1).Outcome);
        Assert.True(contract.Resume("R1"));
        Assert.False(contract.Resume("R1"));
        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.Proposed,
            contract.TryBeginAdvance("R1", Corridor[1], 2).Outcome);
    }

    [Fact]
    public void Checkpoint_RoundTripsDirectionMembersAndPendingProposal()
    {
        DynamicTrafficBatchProgressionContract contract = Create();
        contract.TryJoin("R1", Corridor[2], 0);
        contract.TryJoin("R2", Corridor[0], 0);
        DynamicTrafficBatchAdvanceProposal reverse = Assert.IsType<
            DynamicTrafficBatchAdvanceProposal>(
            contract.TryBeginAdvance("R1", Corridor[1], 1).Proposal);
        DynamicTrafficBatchProgressionContractCheckpoint checkpoint =
            contract.CaptureCheckpoint();

        contract.Reset();
        Assert.Equal(0, contract.MemberCount);
        contract.RestoreCheckpoint(checkpoint);

        Assert.Equal(2, contract.MemberCount);
        Assert.Equal(1, contract.PendingProposalCount);
        Assert.Equal(checkpoint.Revision, contract.Revision);
        Assert.Equal(checkpoint.Direction, contract.Direction);
        Assert.Equal(
            reverse.ToCell,
            contract.CaptureMembers()
                .Single(member => member.RobotId == "R1")
                .PendingTargetCell);
        Assert.Equal(
            TrafficBatchCommitOutcome.Committed,
            contract.TryCommitAdvance(reverse.Token, () => true).Outcome);
        Assert.Equal(TrafficBatchDirection.Reverse, contract.Direction);
        Assert.Equal(Corridor[1], contract.CaptureMembers()
            .Single(member => member.RobotId == "R1").CurrentCell);
    }

    [Fact]
    public void RestoreCheckpoint_RejectsDuplicateMemberWithoutMutatingState()
    {
        DynamicTrafficBatchProgressionContract source = Create();
        source.TryJoin("R1", Corridor[0], 0);
        DynamicTrafficBatchProgressionContractCheckpoint valid =
            source.CaptureCheckpoint();
        DynamicTrafficBatchProgressionContractCheckpoint corrupt =
            valid with
            {
                Members = valid.Members
                    .Concat(new[] { valid.Members[0] })
                    .ToArray(),
            };
        DynamicTrafficBatchProgressionContract target = Create();

        Assert.Throws<ArgumentException>(
            () => target.RestoreCheckpoint(corrupt));
        Assert.Equal(0, target.MemberCount);
        Assert.Equal(TrafficBatchDirection.Undecided, target.Direction);
        Assert.Equal(0, target.Revision);
    }

    private static DynamicTrafficBatchProgressionContract Create(
        bool preserveDirectionWhileMultipleMembers = false,
        bool deferDirectionFlipUntilEntryDrain = false)
    {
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
        return new DynamicTrafficBatchProgressionContract(
            "dynamic",
            Corridor,
            Corridor.ToHashSet(),
            exits,
            preserveDirectionWhileMultipleMembers,
            deferDirectionFlipUntilEntryDrain);
    }
}
