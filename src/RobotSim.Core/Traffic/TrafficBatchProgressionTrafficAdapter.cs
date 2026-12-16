using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum TrafficBatchProgressionReservationOutcome
{
    Reserved,
    ContractRejected,
    CurrentCellNotOwned,
    TrafficRejected,
}

public sealed record TrafficBatchProgressionReservationResult(
    TrafficBatchProgressionReservationOutcome Outcome,
    TrafficBatchProposalOutcome? ContractOutcome = null,
    TrafficBatchAdvanceProposal? Proposal = null,
    string? BlockingRobotId = null);

public enum TrafficBatchObservationOutcome
{
    AwaitingPhysicalMove,
    Committed,
    Exited,
    UnknownProposal,
    UnexpectedPhysicalCell,
    TargetNotOwnedByRobot,
    CurrentCellRetentionRejected,
    ContractConfirmationRejected,
}

public sealed record TrafficBatchObservationResult(
    TrafficBatchObservationOutcome Outcome,
    string RobotId,
    GridPosition? CurrentCell,
    long? Token = null);

public enum TrafficBatchAbortOutcome
{
    Aborted,
    UnknownProposal,
    AlreadyMoved,
    RetainCurrentRejected,
    ContractAbortRejected,
}

public sealed record TrafficBatchAbortResult(
    TrafficBatchAbortOutcome Outcome,
    string RobotId,
    GridPosition? CurrentCell,
    long? Token = null);

/// <summary>
/// ADR-0058的实验适配器：合同提案后才请求真实TRAF，观察真实位置并先收缩到目标，
/// 再确认合同位置；取消时先收缩到当前格再作废提案。未接入Fleet或生产调度。
/// </summary>
public sealed class TrafficBatchProgressionTrafficAdapter
{
    private readonly TrafficBatchProgressionContract _contract;
    private readonly ITrafficPolicy _traffic;
    private readonly Dictionary<long, TrafficBatchAdvanceProposal> _pending =
        new();

    public TrafficBatchProgressionTrafficAdapter(
        TrafficBatchProgressionContract contract,
        ITrafficPolicy traffic)
    {
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(traffic);
        _contract = contract;
        _traffic = traffic;
    }

    public int PendingReservationCount => _pending.Count;

    public TrafficBatchProgressionReservationResult TryBeginAndReserve(
        string robotId,
        GridPosition targetCell,
        long tick)
    {
        TrafficBatchProposalResult proposed =
            _contract.TryBeginAdvance(robotId, targetCell, tick);
        if (proposed.Outcome != TrafficBatchProposalOutcome.Proposed
            || proposed.Proposal is not { } proposal)
        {
            return new(
                TrafficBatchProgressionReservationOutcome.ContractRejected,
                proposed.Outcome);
        }
        if (!string.Equals(
                _traffic.Table.GetOwner(proposal.FromCell),
                robotId,
                StringComparison.Ordinal))
        {
            _contract.TryAbortAdvance(proposal.Token);
            return new(
                TrafficBatchProgressionReservationOutcome.CurrentCellNotOwned,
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
                TrafficBatchProgressionReservationOutcome.TrafficRejected,
                Proposal: proposal,
                BlockingRobotId: reserved.BlockingRobotId);
        }

        _pending.Add(proposal.Token, proposal);
        return new(
            TrafficBatchProgressionReservationOutcome.Reserved,
            Proposal: proposal);
    }

    /// <summary>
    /// 只有实际观察已到目标且TRAF仍归本车时，先原子收缩到目标，再确认合同。
    /// 仍在上一个格时保留提案和真实预约，等待物理移动提交。
    /// </summary>
    public TrafficBatchObservationResult ObserveAndConfirm(
        string robotId,
        GridPosition observedCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        TrafficBatchAdvanceProposal? proposal = _pending.Values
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

    /// <summary>
    /// 仅用于尚未物理移动的提案。先由真实TRAF收缩回当前格，成功后才作废合同提案；
    /// 收缩失败时保留两者的待提交事实，不能只删合同或只放空间。
    /// </summary>
    public TrafficBatchAbortResult TryAbortAndRetainCurrent(
        string robotId,
        GridPosition observedCell,
        long token)
    {
        if (!_pending.TryGetValue(token, out TrafficBatchAdvanceProposal? proposal)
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
