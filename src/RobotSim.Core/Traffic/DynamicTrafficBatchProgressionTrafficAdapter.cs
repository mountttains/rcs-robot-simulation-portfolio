using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum DynamicTrafficBatchReservationOutcome
{
    Reserved,
    ContractRejected,
    CurrentCellNotOwned,
    TrafficRejected,
}

public sealed record DynamicTrafficBatchReservationResult(
    DynamicTrafficBatchReservationOutcome Outcome,
    DynamicTrafficBatchProposalOutcome? ContractOutcome = null,
    DynamicTrafficBatchAdvanceProposal? Proposal = null,
    string? BlockingRobotId = null);

/// <summary>
/// 动态方向合同专用真实TRAF适配器；仍为默认未装配的实验能力。
/// </summary>
public sealed class DynamicTrafficBatchProgressionTrafficAdapter
{
    private readonly DynamicTrafficBatchProgressionContract _contract;
    private readonly ITrafficPolicy _traffic;
    private readonly Dictionary<
        long,
        DynamicTrafficBatchAdvanceProposal> _pending = new();

    public DynamicTrafficBatchProgressionTrafficAdapter(
        DynamicTrafficBatchProgressionContract contract,
        ITrafficPolicy traffic)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(traffic);
        _contract = contract;
        _traffic = traffic;
    }

    public int PendingReservationCount => _pending.Count;

    public DynamicTrafficBatchReservationResult TryBeginAndReserve(
        string robotId,
        GridPosition targetCell,
        long tick)
    {
        DynamicTrafficBatchProposalResult proposed =
            _contract.TryBeginAdvance(robotId, targetCell, tick);
        if (proposed.Outcome
                != DynamicTrafficBatchProposalOutcome.Proposed
            || proposed.Proposal is not { } proposal)
        {
            return new(
                DynamicTrafficBatchReservationOutcome.ContractRejected,
                proposed.Outcome);
        }
        if (!string.Equals(
                _traffic.Table.GetOwner(proposal.FromCell),
                robotId,
                StringComparison.Ordinal))
        {
            _contract.TryAbortAdvance(proposal.Token);
            return new(
                DynamicTrafficBatchReservationOutcome.CurrentCellNotOwned,
                Proposal: proposal);
        }

        ReservationResult reserved = _traffic.TryReserve(
            robotId,
            new[] { proposal.FromCell, proposal.ToCell },
            recordWaitRelation: false);
        reserved.ValidateFor(robotId, nameof(reserved));
        if (!reserved.IsGranted)
        {
            _contract.TryAbortAdvance(proposal.Token);
            return new(
                DynamicTrafficBatchReservationOutcome.TrafficRejected,
                Proposal: proposal,
                BlockingRobotId: reserved.BlockingRobotId);
        }

        _pending.Add(proposal.Token, proposal);
        return new(
            DynamicTrafficBatchReservationOutcome.Reserved,
            Proposal: proposal);
    }

    public TrafficBatchObservationResult ObserveAndConfirm(
        string robotId,
        GridPosition observedCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        DynamicTrafficBatchAdvanceProposal? proposal = _pending.Values
            .FirstOrDefault(item => string.Equals(
                item.RobotId,
                robotId,
                StringComparison.Ordinal));
        if (proposal is null)
        {
            return new(
                TrafficBatchObservationOutcome.UnknownProposal,
                robotId,
                observedCell);
        }
        if (observedCell == proposal.FromCell)
        {
            return new(
                TrafficBatchObservationOutcome.AwaitingPhysicalMove,
                robotId,
                observedCell,
                proposal.Token);
        }
        if (observedCell != proposal.ToCell)
        {
            return new(
                TrafficBatchObservationOutcome.UnexpectedPhysicalCell,
                robotId,
                observedCell,
                proposal.Token);
        }
        if (!string.Equals(
                _traffic.Table.GetOwner(observedCell),
                robotId,
                StringComparison.Ordinal))
        {
            return new(
                TrafficBatchObservationOutcome.TargetNotOwnedByRobot,
                robotId,
                observedCell,
                proposal.Token);
        }
        if (proposal.ProposedDirection != TrafficBatchDirection.Undecided
            && _contract.Direction != TrafficBatchDirection.Undecided
            && proposal.ProposedDirection != _contract.Direction)
        {
            return new(
                TrafficBatchObservationOutcome.ContractConfirmationRejected,
                robotId,
                observedCell,
                proposal.Token);
        }

        ReservationResult retained = _traffic.TryReserve(
            robotId,
            new[] { observedCell },
            recordWaitRelation: false);
        retained.ValidateFor(robotId, nameof(retained));
        if (!retained.IsGranted)
        {
            return new(
                TrafficBatchObservationOutcome.CurrentCellRetentionRejected,
                robotId,
                observedCell,
                proposal.Token);
        }

        TrafficBatchCommitResult confirmed = _contract.TryCommitAdvance(
            proposal.Token,
            () => true);
        _pending.Remove(proposal.Token);
        return confirmed.Outcome switch
        {
            TrafficBatchCommitOutcome.Committed =>
                new(
                    TrafficBatchObservationOutcome.Committed,
                    robotId,
                    observedCell,
                    proposal.Token),
            TrafficBatchCommitOutcome.Exited =>
                new(
                    TrafficBatchObservationOutcome.Exited,
                    robotId,
                    observedCell,
                    proposal.Token),
            _ => new(
                TrafficBatchObservationOutcome.ContractConfirmationRejected,
                robotId,
                observedCell,
                proposal.Token),
        };
    }

    public TrafficBatchAbortResult TryAbortAndRetainCurrent(
        string robotId,
        GridPosition observedCell,
        long token)
    {
        if (!_pending.TryGetValue(
                token,
                out DynamicTrafficBatchAdvanceProposal? proposal)
            || !string.Equals(
                proposal.RobotId,
                robotId,
                StringComparison.Ordinal))
        {
            return new(
                TrafficBatchAbortOutcome.UnknownProposal,
                robotId,
                observedCell,
                token);
        }
        if (observedCell != proposal.FromCell)
        {
            return new(
                TrafficBatchAbortOutcome.AlreadyMoved,
                robotId,
                observedCell,
                token);
        }

        ReservationResult retained = _traffic.TryReserve(
            robotId,
            new[] { observedCell },
            recordWaitRelation: false);
        retained.ValidateFor(robotId, nameof(retained));
        if (!retained.IsGranted)
        {
            return new(
                TrafficBatchAbortOutcome.RetainCurrentRejected,
                robotId,
                observedCell,
                token);
        }
        if (!_contract.TryAbortAdvance(token))
        {
            return new(
                TrafficBatchAbortOutcome.ContractAbortRejected,
                robotId,
                observedCell,
                token);
        }

        _pending.Remove(token);
        return new(
            TrafficBatchAbortOutcome.Aborted,
            robotId,
            observedCell,
            token);
    }
}
