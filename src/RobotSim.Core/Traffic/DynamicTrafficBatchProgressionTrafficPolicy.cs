using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public interface IDynamicTrafficBatchProgressionTickObserver
{
    void ObservePositions(
        long tick,
        IReadOnlyList<TrafficBatchObservedRobot> robots);
}

public interface IDynamicTrafficBatchProgressionRecoveryPort
{
    bool SuspendForRecovery(string robotId);
    bool ResumeAfterRecovery(string robotId, GridPosition actualCell);
}

public interface IDynamicTrafficBatchPrioritySignal
{
    bool HasCommittedEntryClaim(string robotId);
}

public sealed record DynamicTrafficBatchApprovedSegmentCheckpoint(
    DynamicTrafficBatchAdvanceProposal Proposal,
    IReadOnlyList<GridPosition> Targets,
    IReadOnlyList<GridPosition> OriginalSegment);

public sealed record DynamicTrafficBatchPreEntryCheckpoint(
    string RobotId,
    IReadOnlyList<GridPosition> Cells,
    TrafficBatchDirection Direction);

public sealed record DynamicTrafficBatchProgressionPolicyCheckpoint(
    string PolicyId,
    DynamicTrafficBatchProgressionContractCheckpoint Contract,
    IReadOnlyList<DynamicTrafficBatchApprovedSegmentCheckpoint> Approved,
    IReadOnlyList<DynamicTrafficBatchPreEntryCheckpoint> PreEntry,
    string? PendingEntryRobotId,
    TrafficBatchDirection PendingEntryDirection,
    IReadOnlyList<string> RecoveryBypassRobotIds,
    bool RollbackApplied = false,
    string? LastLifecycleReason = null);

/// <summary>
/// ADR-0058默认不装配的策略装饰器。所有空间申请（包括EXEC滚动续约）都经过它，
/// 先取得动态合同提案再委托真实TRAF；物理到达后由Fleet拍末观察确认。
/// </summary>
public sealed class DynamicTrafficBatchProgressionTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      IDynamicTrafficBatchProgressionTickObserver,
      IDynamicTrafficBatchProgressionRecoveryPort,
      IDynamicTrafficBatchPrioritySignal,
      IObservedPrefixReleaseTrafficPolicy,
      IBlockedRequesterTailShrinkPolicy,
      ITrafficPolicyCheckpoint
{
    private readonly ITrafficPolicy _inner;
    private readonly DynamicTrafficBatchProgressionContract _contract;
    private readonly IReadOnlyDictionary<GridPosition, int> _cellOrder;
    private readonly HashSet<GridPosition> _corridorCells;
    private readonly HashSet<GridPosition> _entryCells;
    private readonly Dictionary<string, ApprovedSegment> _approved =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, PreEntryAgreement> _preEntry =
        new(StringComparer.Ordinal);
    private readonly bool _revokeBlockedPreEntryOnDirectionChange;
    private readonly bool _limitPreEntryReservationToOutsidePrefix;
    private readonly bool _registerPreEntryDirectionClaim;
    private readonly bool _prioritizeEntryDirectionClaims;
    private readonly bool _releaseOutsideCorridorPrefixOnObservation;
    private readonly bool _releaseOutsideCorridorPrefixOnExitOnly;
    private readonly bool _releaseOutsideCorridorPrefixOnlyWithoutWaitEdges;
    private readonly bool _allowObservedFrontHandoff;
    private readonly bool _releaseOutsideCorridorPrefixOnlySingleton;
    private readonly bool _releaseOutsideCorridorPrefixOnlyExitingMember;
    private string? _pendingEntryRobotId;
    private TrafficBatchDirection _pendingEntryDirection;
    private readonly HashSet<string> _recoveryBypass =
        new(StringComparer.Ordinal);
    private readonly HashSet<string> _readyForCorridorEntry =
        new(StringComparer.Ordinal);
    private bool _rollbackApplied;

    public DynamicTrafficBatchProgressionTrafficPolicy(
        ITrafficPolicy inner,
        DynamicTrafficBatchProgressionContract contract,
        IReadOnlyList<GridPosition> orderedCells,
        IReadOnlySet<GridPosition> entryCells,
        bool revokeBlockedPreEntryOnDirectionChange = false,
        bool limitPreEntryReservationToOutsidePrefix = false,
        bool registerPreEntryDirectionClaim = false,
        bool prioritizeEntryDirectionClaims = false,
        bool releaseOutsideCorridorPrefixOnObservation = false,
        bool releaseOutsideCorridorPrefixOnExitOnly = false,
        bool releaseOutsideCorridorPrefixOnlyWithoutWaitEdges = false,
        bool allowObservedFrontHandoff = false,
        bool releaseOutsideCorridorPrefixOnlySingleton = false,
        bool releaseOutsideCorridorPrefixOnlyExitingMember = false)
    {
        ArgumentNullException.ThrowIfNull(inner);
        ArgumentNullException.ThrowIfNull(contract);
        ArgumentNullException.ThrowIfNull(orderedCells);
        ArgumentNullException.ThrowIfNull(entryCells);
        if (orderedCells.Count < 2
            || entryCells.Count == 0
            || entryCells.Any(cell => !orderedCells.Contains(cell)))
        {
            throw new ArgumentException(
                "动态批次策略需要有序推进格与域内入口。",
                nameof(entryCells));
        }
        _inner = inner;
        _contract = contract;
        _cellOrder = orderedCells
            .Select((cell, index) => (cell, index))
            .ToDictionary(pair => pair.cell, pair => pair.index);
        _corridorCells = orderedCells.ToHashSet();
        _entryCells = entryCells.ToHashSet();
        _revokeBlockedPreEntryOnDirectionChange =
            revokeBlockedPreEntryOnDirectionChange;
        _limitPreEntryReservationToOutsidePrefix =
            limitPreEntryReservationToOutsidePrefix;
        _registerPreEntryDirectionClaim =
            registerPreEntryDirectionClaim;
        _prioritizeEntryDirectionClaims =
            prioritizeEntryDirectionClaims;
        _releaseOutsideCorridorPrefixOnObservation =
            releaseOutsideCorridorPrefixOnObservation;
        _releaseOutsideCorridorPrefixOnExitOnly =
            releaseOutsideCorridorPrefixOnExitOnly;
        _releaseOutsideCorridorPrefixOnlyWithoutWaitEdges =
            releaseOutsideCorridorPrefixOnlyWithoutWaitEdges;
        _allowObservedFrontHandoff = allowObservedFrontHandoff;
        _releaseOutsideCorridorPrefixOnlySingleton =
            releaseOutsideCorridorPrefixOnlySingleton;
        _releaseOutsideCorridorPrefixOnlyExitingMember =
            releaseOutsideCorridorPrefixOnlyExitingMember;
    }

    public string PolicyId =>
        $"{nameof(DynamicTrafficBatchProgressionTrafficPolicy)}" +
        $"({(_inner as ITrafficPolicyIdentity)?.PolicyId ?? _inner.GetType().Name}" +
        $";{_contract.BatchId}" +
        (_limitPreEntryReservationToOutsidePrefix
            ? ";limit-pre-entry-outside-prefix"
            : string.Empty) +
        (_registerPreEntryDirectionClaim
            ? ";register-pre-entry-direction-claim"
            : string.Empty) +
        (_prioritizeEntryDirectionClaims
            ? ";prioritize-entry-direction-claims"
            : string.Empty) +
        (_releaseOutsideCorridorPrefixOnObservation
            ? ";release-outside-corridor-prefix"
            : string.Empty) +
        (_releaseOutsideCorridorPrefixOnExitOnly
            ? ";exit-only"
            : string.Empty) +
        (_releaseOutsideCorridorPrefixOnlyWithoutWaitEdges
            ? ";without-wait-edges"
            : string.Empty) +
        (_allowObservedFrontHandoff
            ? ";observed-front-handoff"
            : string.Empty) +
        (_releaseOutsideCorridorPrefixOnlySingleton
            ? ";singleton-release"
            : string.Empty) +
        (_releaseOutsideCorridorPrefixOnlyExitingMember
            ? ";exiting-release"
            : string.Empty) +
        ")";

    public bool HasCommittedEntryClaim(string robotId) =>
        _prioritizeEntryDirectionClaims
        && _contract.HasEntryDirectionClaim(robotId);

    public bool HasApprovedSegment(string robotId) =>
        _approved.ContainsKey(robotId);

    public TrafficObservedPrefixReleaseResult TryReleaseObservedPrefix(
        string robotId,
        GridPosition observedCell,
        IReadOnlySet<GridPosition>? excludedCells = null)
    {
        if (_rollbackApplied
            || _inner is not IObservedPrefixReleaseTrafficPolicy release)
        {
            return new(false, 0);
        }
        return release.TryReleaseObservedPrefix(
            robotId,
            observedCell,
            excludedCells);
    }

    public int TryShrinkBlockedRequesterToCurrent(
        string robotId,
        GridPosition currentCell)
    {
        if (_rollbackApplied
            || _inner is not IBlockedRequesterTailShrinkPolicy shrink)
        {
            return 0;
        }
        return shrink.TryShrinkBlockedRequesterToCurrent(
            robotId,
            currentCell);
    }

    public int TryTrimBlockedRequesterBeyondRequestedPrefix(
        string robotId,
        IReadOnlyList<GridPosition> requestedSegment,
        GridPosition blockingCell)
    {
        if (_rollbackApplied
            || _inner is not IBlockedRequesterTailShrinkPolicy shrink)
        {
            return 0;
        }
        return shrink.TryTrimBlockedRequesterBeyondRequestedPrefix(
            robotId,
            requestedSegment,
            blockingCell);
    }

    public GridReservationTable Table => _inner.Table;
    public ITrafficPolicy InnerPolicy => _inner;
    public DynamicTrafficBatchProgressionContract Contract => _contract;
    public int HoldingCount => _inner.HoldingCount;
    public long Revision => _inner.Revision;
    public long BatchDeferralCount { get; private set; }
    public long ConfirmedProgressCount { get; private set; }
    public string? LastBatchDeferralReason { get; private set; }
    public int ApprovedSegmentCount => _approved.Count;
    public int RecoveryBypassCount => _recoveryBypass.Count;
    public bool IsEnabled => !_rollbackApplied;
    public bool RollbackApplied => _rollbackApplied;
    public string? LastLifecycleReason { get; private set; }
    public long ReleasedOutsideCorridorPrefixCount { get; private set; }
    public long ReleasedOutsideCorridorCellCount { get; private set; }
    public long FrontHandoffAttemptCount { get; private set; }
    public long FrontHandoffGrantedCount { get; private set; }

    public DynamicTrafficBatchProgressionPolicyCheckpoint
        CaptureProgressionCheckpoint() =>
        new(
            PolicyId,
            _contract.CaptureCheckpoint(),
            Array.AsReadOnly(_approved
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair =>
                    new DynamicTrafficBatchApprovedSegmentCheckpoint(
                        pair.Value.Proposal,
                        Array.AsReadOnly(pair.Value.Targets.ToArray()),
                        Array.AsReadOnly(
                            pair.Value.OriginalSegment.ToArray())))
                .ToArray()),
            Array.AsReadOnly(_preEntry
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair =>
                    new DynamicTrafficBatchPreEntryCheckpoint(
                        pair.Key,
                        Array.AsReadOnly(pair.Value.Cells.ToArray()),
                        pair.Value.Direction))
                .ToArray()),
            _pendingEntryRobotId,
            _pendingEntryDirection,
            Array.AsReadOnly(_recoveryBypass
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray()),
            _rollbackApplied,
            LastLifecycleReason);

    public void RestoreProgressionCheckpoint(
        DynamicTrafficBatchProgressionPolicyCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!string.Equals(
                checkpoint.PolicyId,
                PolicyId,
                StringComparison.Ordinal)
            || checkpoint.Contract is null
            || checkpoint.Approved is null
            || checkpoint.PreEntry is null
            || checkpoint.RecoveryBypassRobotIds is null
            || checkpoint.RollbackApplied
                && (checkpoint.LastLifecycleReason is null
                    || checkpoint.Contract.Members is { Count: > 0 }
                    || checkpoint.Contract.Pending is { Count: > 0 }
                    || checkpoint.Approved.Count > 0
                    || checkpoint.PreEntry.Count > 0
                    || checkpoint.RecoveryBypassRobotIds.Count > 0)
            || !Enum.IsDefined(checkpoint.PendingEntryDirection))
        {
            throw new ArgumentException(
                "动态批次策略检查点标识或枚举非法。",
                nameof(checkpoint));
        }
        var approved = new Dictionary<string, ApprovedSegment>(
            StringComparer.Ordinal);
        foreach (DynamicTrafficBatchApprovedSegmentCheckpoint saved in
                 checkpoint.Approved)
        {
            if (saved is null
                || saved.Proposal is null
                || saved.Targets is not { Count: > 0 }
                || saved.OriginalSegment is not { Count: > 1 }
                || saved.Targets[0] != saved.Proposal.ToCell
                || saved.Targets.Any(cell =>
                    !saved.OriginalSegment.Contains(cell))
                || !checkpoint.Contract.Pending.Any(item =>
                    item.Token == saved.Proposal.Token
                    && item.Proposal == saved.Proposal)
                || !approved.TryAdd(
                    saved.Proposal.RobotId,
                    new ApprovedSegment(
                        saved.Proposal,
                        saved.Targets.ToList(),
                        saved.OriginalSegment.ToArray())))
            {
                throw new ArgumentException(
                    "动态批次策略检查点包含重复或失配的批准段。",
                    nameof(checkpoint));
            }
        }
        if (checkpoint.RecoveryBypassRobotIds.Any(string.IsNullOrWhiteSpace)
            || checkpoint.RecoveryBypassRobotIds.Distinct(
                StringComparer.Ordinal).Count()
                != checkpoint.RecoveryBypassRobotIds.Count)
        {
            throw new ArgumentException(
                "动态批次策略检查点恢复集合非法。",
                nameof(checkpoint));
        }
        var preEntry = RestorePreEntry(
            checkpoint,
            approved);
        ValidateCheckpointDirection(
            checkpoint,
            approved,
            preEntry);

        _contract.RestoreCheckpoint(checkpoint.Contract);
        _approved.Clear();
        foreach ((string robotId, ApprovedSegment segment) in approved)
        {
            _approved.Add(robotId, segment);
        }
        _preEntry.Clear();
        foreach ((string robotId, PreEntryAgreement agreement) in preEntry)
        {
            _preEntry.Add(robotId, agreement);
        }
        _pendingEntryRobotId = checkpoint.PendingEntryRobotId;
        _pendingEntryDirection = checkpoint.PendingEntryDirection;
        _recoveryBypass.Clear();
        _readyForCorridorEntry.Clear();
        foreach (string robotId in checkpoint.RecoveryBypassRobotIds)
        {
            _recoveryBypass.Add(robotId);
        }
        BatchDeferralCount = 0;
        ConfirmedProgressCount = 0;
        LastBatchDeferralReason = null;
        _rollbackApplied = checkpoint.RollbackApplied;
        if (_inner is BlockedRequesterTailShrinkTrafficPolicy
            blockedShrink)
        {
            blockedShrink.ApplyRollback(
                checkpoint.RollbackApplied);
        }
        LastLifecycleReason = checkpoint.LastLifecycleReason;
        ReleasedOutsideCorridorPrefixCount = 0;
        ReleasedOutsideCorridorCellCount = 0;
        FrontHandoffAttemptCount = 0;
        FrontHandoffGrantedCount = 0;
    }

    public bool TryDisableForRollback(
        string reason = "dynamic-batch-disabled-for-rollback")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (_rollbackApplied)
        {
            return false;
        }
        // 回退只撤掉派生批次事实；内层TRAF持有格和等待边必须原样保留。
        _approved.Clear();
        _preEntry.Clear();
        _recoveryBypass.Clear();
        _readyForCorridorEntry.Clear();
        ClearPendingEntryDirection();
        _contract.Reset();
        _rollbackApplied = true;
        if (_inner is BlockedRequesterTailShrinkTrafficPolicy
            blockedShrink)
        {
            blockedShrink.ApplyRollback(true);
        }
        LastLifecycleReason = reason.Trim();
        ReleasedOutsideCorridorPrefixCount = 0;
        ReleasedOutsideCorridorCellCount = 0;
        FrontHandoffAttemptCount = 0;
        FrontHandoffGrantedCount = 0;
        return true;
    }

    public TrafficCheckpoint CaptureCheckpoint() =>
        _inner is ITrafficPolicyCheckpoint checkpoint
            ? checkpoint.CaptureCheckpoint()
            : throw new InvalidOperationException(
                "动态批次策略内层交通策略不支持检查点。");

    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        if (_inner is not ITrafficPolicyCheckpoint checkpointPort)
        {
            throw new InvalidOperationException(
                "动态批次策略内层交通策略不支持检查点恢复。");
        }
        checkpointPort.RestoreCheckpoint(checkpoint);
    }

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment) =>
        TryReserve(robotId, segment, recordWaitRelation: true);

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(segment);
        if (_rollbackApplied)
        {
            return _inner.TryReserve(
                robotId,
                segment,
                recordWaitRelation);
        }
        if (_recoveryBypass.Contains(robotId))
        {
            return _inner.TryReserve(
                robotId,
                segment,
                recordWaitRelation);
        }
        if (segment.Count == 0)
        {
            return _inner.TryReserve(robotId, segment, recordWaitRelation);
        }
        if (segment.Any(cell =>
                _inner.Table.GetOwner(cell) is { } owner
                && !string.Equals(
                    owner,
                    robotId,
                    StringComparison.Ordinal)))
        {
            // 占位事实首先由真实TRAF报告，保留阻塞方、阻塞格和Wait-For边，
            // 让既有死锁检测/恢复仍能看到由合同成员造成的等待环。
            return _inner.TryReserve(
                robotId,
                segment,
                recordWaitRelation);
        }
        if (!_corridorCells.Contains(segment[0]))
        {
            int entryIndex = -1;
            for (int index = 1; index < segment.Count; index++)
            {
                if (_corridorCells.Contains(segment[index]))
                {
                    entryIndex = index;
                    break;
                }
            }
            if (entryIndex > 0)
            {
                if (_limitPreEntryReservationToOutsidePrefix
                    && !_readyForCorridorEntry.Contains(robotId))
                {
                    if (!recordWaitRelation)
                    {
                        return RejectBatch(
                            "dynamic-batch-outside-prefix-extension-deferred");
                    }
                    GridPosition[] outsidePrefix =
                        segment.Take(entryIndex).ToArray();
                    ReservationResult prefixResult =
                        _inner.TryReserve(
                            robotId,
                            outsidePrefix,
                            recordWaitRelation);
                    if (prefixResult.IsGranted)
                    {
                        _readyForCorridorEntry.Add(robotId);
                        prefixResult = prefixResult with
                        {
                            GrantedCells = Array.AsReadOnly(
                                outsidePrefix),
                        };
                    }
                    return prefixResult;
                }
                TrafficBatchDirection desired =
                    GetLongitudinalEntryDirection(
                        segment[entryIndex - 1],
                        segment[entryIndex]) ?? TrafficBatchDirection.Undecided;
                TrafficBatchDirection? segmentDirection =
                    ValidatePreEntrySegment(
                        robotId,
                        segment,
                        entryIndex,
                        desired);
                if (segmentDirection is null)
                {
                    return RejectBatch(
                        "dynamic-batch-pre-entry-segment-not-allowed:" +
                        string.Join(">", segment.Select(cell =>
                            $"({cell.Row},{cell.Column})")));
                }
                desired = segmentDirection.Value;
                if (ShouldDeferEntryDirection(desired))
                {
                    if (_revokeBlockedPreEntryOnDirectionChange
                        && _preEntry.ContainsKey(robotId)
                        && _inner.TryReserve(
                            robotId,
                            new[] { segment[0] },
                            recordWaitRelation: false).IsGranted)
                    {
                        _preEntry.Remove(robotId);
                        _contract.ReleaseEntryDirectionClaim(robotId);
                        if (string.Equals(
                                _pendingEntryRobotId,
                                robotId,
                                StringComparison.Ordinal))
                        {
                            ClearPendingEntryDirection();
                        }
                        return RejectBatch(
                            "dynamic-batch-pre-entry-revoked-for-direction");
                    }
                    return RejectBatch(
                        "dynamic-batch-entry-against-direction");
                }
                bool claimedDirection = false;
                if (_registerPreEntryDirectionClaim
                    && desired != TrafficBatchDirection.Undecided)
                {
                    if (!_contract.TryClaimEntryDirection(
                            robotId,
                            desired))
                    {
                        return RejectBatch(
                            "dynamic-batch-entry-direction-claim-conflict");
                    }
                    claimedDirection = true;
                }
                if (_contract.ClaimedDirection
                        == TrafficBatchDirection.Undecided
                    && _pendingEntryDirection
                        == TrafficBatchDirection.Undecided
                    && !_preEntry.Values.Any(agreement =>
                        agreement.Direction
                            != TrafficBatchDirection.Undecided)
                    && desired != TrafficBatchDirection.Undecided)
                {
                    _pendingEntryRobotId = robotId;
                    _pendingEntryDirection = desired;
                }
                ReservationResult entryResult =
                    _inner.TryReserve(
                        robotId,
                        segment,
                        recordWaitRelation);
                if (!entryResult.IsGranted
                    && string.Equals(
                        _pendingEntryRobotId,
                        robotId,
                        StringComparison.Ordinal))
                {
                    ClearPendingEntryDirection();
                }
                if (!entryResult.IsGranted && claimedDirection)
                {
                    _contract.ReleaseEntryDirectionClaim(robotId);
                }
                if (entryResult.IsGranted)
                {
                    _preEntry[robotId] = new PreEntryAgreement(
                        segment.Skip(entryIndex).ToArray(),
                        desired);
                }
                return entryResult;
            }
            ReservationResult outsideResult =
                _inner.TryReserve(robotId, segment, recordWaitRelation);
            if (outsideResult.IsGranted)
            {
                _preEntry.Remove(robotId);
                _contract.ReleaseEntryDirectionClaim(robotId);
                _readyForCorridorEntry.Remove(robotId);
                if (string.Equals(
                        _pendingEntryRobotId,
                        robotId,
                        StringComparison.Ordinal))
                {
                    ClearPendingEntryDirection();
                }
            }
            return outsideResult;
        }

        string? reason = EnsureMemberAndProposal(robotId, segment);
        if (reason is not null)
        {
            return RejectBatch(reason);
        }
        ReservationResult result =
            _inner.TryReserve(robotId, segment, recordWaitRelation);
        if (!result.IsGranted
            && _allowObservedFrontHandoff
            && result.Outcome == ReservationOutcome.BlockedByOccupancy
            && result.BlockingRobotId is { } frontRobotId
            && _inner is IPhysicalTrafficHandoffPolicy handoff)
        {
            DynamicTrafficBatchMemberSnapshot? front =
                _contract.CaptureMembers().FirstOrDefault(member =>
                    string.Equals(
                        member.RobotId,
                        frontRobotId,
                        StringComparison.Ordinal));
            if (front is not null
                && result.BlockingCell != front.CurrentCell
                && string.Equals(
                    _inner.Table.GetOwner(front.CurrentCell),
                    front.RobotId,
                    StringComparison.Ordinal))
            {
                FrontHandoffAttemptCount++;
                TrafficPhysicalHandoffResult committed =
                    handoff.TryCommitObservedHandoff(
                        front.RobotId,
                        front.CurrentCell,
                        robotId,
                        segment,
                        recordWaitRelation);
                if (committed.Reservation.IsGranted)
                {
                    FrontHandoffGrantedCount++;
                    return committed.Reservation;
                }
            }
        }
        if (!result.IsGranted)
        {
            AbortUncommitted(robotId);
        }
        else if (segment.Count == 1
                 && _approved.TryGetValue(
                     robotId,
                     out ApprovedSegment? approved)
                 && approved.Proposal.FromCell == segment[0])
        {
            // Fleet停机/换目标已在真实TRAF成功收缩回旧出发格；该批段的未移动
            // 提案必须作废，但成员当前格事实保留到后续实际移动/退出。
            AbortUncommitted(robotId);
        }
        return result;
    }

    public void ObservePositions(
        long tick,
        IReadOnlyList<TrafficBatchObservedRobot> robots)
    {
        ArgumentNullException.ThrowIfNull(robots);
        if (_rollbackApplied)
        {
            return;
        }
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        var exitedRobotIds =
            new HashSet<string>(StringComparer.Ordinal);
        foreach (string robotId in _recoveryBypass.ToArray())
        {
            DynamicTrafficBatchMemberSnapshot? member =
                _contract.CaptureMembers().FirstOrDefault(item =>
                    string.Equals(
                        item.RobotId,
                        robotId,
                        StringComparison.Ordinal));
            TrafficBatchObservedRobot? observed =
                robots.FirstOrDefault(item =>
                    string.Equals(
                        item.RobotId,
                        robotId,
                        StringComparison.Ordinal));
            if (member is null
                || observed is null
                || !observed.HasValidCell
                || observed.CurrentCell == member.CurrentCell
                || !string.Equals(
                    observed.CurrentCellOwner,
                    robotId,
                    StringComparison.Ordinal))
            {
                continue;
            }
            _contract.TryReconcileRecoveryPosition(
                robotId,
                observed.CurrentCell);
        }
        foreach ((string robotId, PreEntryAgreement agreement) in
                 _preEntry.ToArray())
        {
            TrafficBatchObservedRobot? observed = robots.FirstOrDefault(item =>
                string.Equals(
                    item.RobotId,
                    robotId,
                    StringComparison.Ordinal));
            if (observed is null
                || !observed.HasValidCell
                || observed.CurrentCell != agreement.Cells[0]
                || !string.Equals(
                    observed.CurrentCellOwner,
                    robotId,
                    StringComparison.Ordinal))
            {
                continue;
            }
            DynamicTrafficBatchJoinOutcome joined =
                _contract.TryJoin(
                    robotId,
                    observed.CurrentCell,
                    tick);
            _preEntry.Remove(robotId);
            _contract.ReleaseEntryDirectionClaim(robotId);
            _readyForCorridorEntry.Remove(robotId);
            if (joined != DynamicTrafficBatchJoinOutcome.Joined
                || agreement.Cells.Count <= 1)
            {
                continue;
            }
            DynamicTrafficBatchProposalResult proposed =
                _contract.TryBeginAdvance(
                    robotId,
                    agreement.Cells[1],
                    tick);
            if (proposed.Outcome
                    != DynamicTrafficBatchProposalOutcome.Proposed
                || proposed.Proposal is not { } proposal)
            {
                continue;
            }
            _approved.Add(
                robotId,
                new ApprovedSegment(
                    proposal,
                    agreement.Cells.Skip(1).ToList(),
                    agreement.Cells));
        }
        foreach ((string robotId, ApprovedSegment approved) in
                 _approved.ToArray())
        {
            if (_recoveryBypass.Contains(robotId))
            {
                continue;
            }
            TrafficBatchObservedRobot? observed = robots.FirstOrDefault(item =>
                string.Equals(
                    item.RobotId,
                    robotId,
                    StringComparison.Ordinal));
            if (observed is null
                || !observed.HasValidCell
                || observed.CurrentCell
                    == approved.Proposal.FromCell)
            {
                continue;
            }
            if (observed.CurrentCell != approved.Proposal.ToCell
                || !string.Equals(
                    observed.CurrentCellOwner,
                    robotId,
                    StringComparison.Ordinal))
            {
                AbortUncommitted(robotId);
                continue;
            }

            TrafficBatchCommitResult committed =
                _contract.TryCommitAdvance(
                    approved.Proposal.Token,
                    () => true,
                    allowDirectionChange:
                        !_contract
                            .DeferDirectionFlipUntilEntryDrain
                        || DirectionChangeIsUncommitted(
                            approved.Proposal
                                .ProposedDirection));
            if (committed.Outcome is not
                (TrafficBatchCommitOutcome.Committed
                    or TrafficBatchCommitOutcome.Exited))
            {
                _approved.Remove(robotId);
                continue;
            }
            ConfirmedProgressCount++;
            if (committed.Outcome ==
                TrafficBatchCommitOutcome.Exited)
            {
                exitedRobotIds.Add(robotId);
            }
            approved.Targets.RemoveAt(0);
            if (approved.Targets.Count == 0
                || committed.Outcome == TrafficBatchCommitOutcome.Exited)
            {
                _approved.Remove(robotId);
                continue;
            }

            DynamicTrafficBatchProposalResult next =
                _contract.TryBeginAdvance(
                    robotId,
                    approved.Targets[0],
                    tick);
            if (next.Outcome
                    != DynamicTrafficBatchProposalOutcome.Proposed
                || next.Proposal is not { } proposal)
            {
                _approved.Remove(robotId);
                continue;
            }
            approved.Proposal = proposal;
        }
        if (_contract.ClaimedDirection != TrafficBatchDirection.Undecided)
        {
            ClearPendingEntryDirection();
        }
        if (_releaseOutsideCorridorPrefixOnObservation
            && _inner is IObservedPrefixReleaseTrafficPolicy release)
        {
            var memberIds = _contract.CaptureMembers()
                .Select(member => member.RobotId)
                .ToHashSet(StringComparer.Ordinal);
            IReadOnlySet<string> releasableIds =
                _releaseOutsideCorridorPrefixOnExitOnly
                    ? exitedRobotIds
                    : memberIds;
            if (_releaseOutsideCorridorPrefixOnlyExitingMember)
            {
                releasableIds = _contract.CaptureCheckpoint()
                    .Pending
                    .Where(item => item.Proposal.IsExit)
                    .Select(item => item.Proposal.RobotId)
                    .ToHashSet(StringComparer.Ordinal);
            }
            IReadOnlyDictionary<string, IReadOnlyList<string>> waitFor =
                _inner.GetWaitForEdgesCopy();
            foreach (TrafficBatchObservedRobot robot in robots)
            {
                if (!releasableIds.Contains(robot.RobotId)
                    || !robot.HasValidCell
                    || !string.Equals(
                        robot.CurrentCellOwner,
                        robot.RobotId,
                        StringComparison.Ordinal)
                    || (_releaseOutsideCorridorPrefixOnlyWithoutWaitEdges
                        && (waitFor.ContainsKey(robot.RobotId)
                            || waitFor.Any(pair =>
                                pair.Value.Contains(
                                    robot.RobotId,
                                    StringComparer.Ordinal))))
                    || (_releaseOutsideCorridorPrefixOnlySingleton
                        && memberIds.Count != 1))
                {
                    continue;
                }
                TrafficObservedPrefixReleaseResult released =
                    release.TryReleaseObservedPrefix(
                        robot.RobotId,
                        robot.CurrentCell,
                        excludedCells: _corridorCells);
                if (released.Released)
                {
                    ReleasedOutsideCorridorPrefixCount++;
                    ReleasedOutsideCorridorCellCount +=
                        released.ReleasedCells;
                }
            }
        }
    }

    public bool Release(string robotId)
    {
        if (_rollbackApplied)
        {
            return _inner.Release(robotId);
        }
        AbortUncommitted(robotId);
        _preEntry.Remove(robotId);
        _contract.ReleaseEntryDirectionClaim(robotId);
        if (string.Equals(
                _pendingEntryRobotId,
                robotId,
                StringComparison.Ordinal))
        {
            ClearPendingEntryDirection();
        }
        return _inner.Release(robotId);
    }

    public bool SuspendForRecovery(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_rollbackApplied)
        {
            return false;
        }
        bool member = _contract.CaptureMembers().Any(item =>
            string.Equals(
                item.RobotId,
                robotId,
                StringComparison.Ordinal));
        if (!member)
        {
            return false;
        }
        AbortUncommitted(robotId);
        _preEntry.Remove(robotId);
        _contract.ReleaseEntryDirectionClaim(robotId);
        DynamicTrafficBatchProposalOutcome suspended =
            _contract.Suspend(robotId, "fleet-recovery");
        if (suspended
                is not (DynamicTrafficBatchProposalOutcome.Proposed
                    or DynamicTrafficBatchProposalOutcome.AlreadyProposed))
        {
            return false;
        }
        _recoveryBypass.Add(robotId);
        ClearPendingEntryDirection();
        return true;
    }

    public bool ResumeAfterRecovery(
        string robotId,
        GridPosition actualCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (_rollbackApplied)
        {
            return false;
        }
        if (!_recoveryBypass.Contains(robotId))
        {
            return false;
        }
        bool stillMember = _contract.CaptureMembers().Any(member =>
            string.Equals(
                member.RobotId,
                robotId,
                StringComparison.Ordinal));
        if (stillMember
            && !_contract.TryReconcileRecoveryPosition(
                robotId,
                actualCell))
        {
            return false;
        }
        bool remainsAfterReconcile =
            _contract.CaptureMembers().Any(member =>
                string.Equals(
                    member.RobotId,
                    robotId,
                    StringComparison.Ordinal));
        if (remainsAfterReconcile && !_contract.Resume(robotId))
        {
            return false;
        }
        _recoveryBypass.Remove(robotId);
        return true;
    }

    public IReadOnlyList<GridPosition> GetHeldCells(string robotId) =>
        _inner.GetHeldCells(robotId);

    public IReadOnlyList<GridPosition> GetHeldCellsCopy(string robotId) =>
        _inner.GetHeldCellsCopy(robotId);

    public bool RequiresExclusiveReservation(GridPosition cell) =>
        _inner.RequiresExclusiveReservation(cell);

    public IReadOnlyList<string> FindDeadlockCycle() =>
        _inner.FindDeadlockCycle();

    public IReadOnlyDictionary<string, IReadOnlyList<string>> 
        GetWaitForEdgesCopy() => _inner.GetWaitForEdgesCopy();

    public void Reset()
    {
        _approved.Clear();
        _preEntry.Clear();
        _recoveryBypass.Clear();
        _readyForCorridorEntry.Clear();
        ClearPendingEntryDirection();
        _contract.Reset();
        _inner.Reset();
        BatchDeferralCount = 0;
        ConfirmedProgressCount = 0;
        LastBatchDeferralReason = null;
        _rollbackApplied = false;
        if (_inner is BlockedRequesterTailShrinkTrafficPolicy
            blockedShrink)
        {
            blockedShrink.ApplyRollback(false);
        }
        LastLifecycleReason = null;
        ReleasedOutsideCorridorPrefixCount = 0;
        ReleasedOutsideCorridorCellCount = 0;
        FrontHandoffAttemptCount = 0;
        FrontHandoffGrantedCount = 0;
    }

    private string? EnsureMemberAndProposal(
        string robotId,
        IReadOnlyList<GridPosition> segment)
    {
        GridPosition current = segment[0];
        bool member = _contract.CaptureMembers().Any(item =>
            string.Equals(
                item.RobotId,
                robotId,
                StringComparison.Ordinal));
        bool joinedThisRequest = false;
        if (!member)
        {
            DynamicTrafficBatchJoinOutcome joined =
                _contract.TryJoin(robotId, current, tick: 0);
            if (joined != DynamicTrafficBatchJoinOutcome.Joined)
            {
                return $"dynamic-batch-join-{joined}";
            }
            joinedThisRequest = true;
        }
        if (segment.Count == 1)
        {
            return null;
        }
        if (_approved.TryGetValue(robotId, out ApprovedSegment? approved))
        {
            if (segment.Count < 2
                || segment[0] != approved.Proposal.FromCell
                || segment[1] != approved.Proposal.ToCell
                || segment.Any(cell =>
                    !approved.OriginalSegment.Contains(cell)))
            {
                return "dynamic-batch-segment-extension-not-proposed";
            }
            return null;
        }

        DynamicTrafficBatchProposalResult proposed =
            _contract.TryBeginAdvance(robotId, segment[1], tick: 0);
        if (proposed.Outcome
                != DynamicTrafficBatchProposalOutcome.Proposed
            || proposed.Proposal is not { } proposal)
        {
            if (joinedThisRequest)
            {
                _contract.TryCancelUncommittedJoin(robotId);
            }
            return
                $"dynamic-batch-{proposed.Outcome}:{segment[1]}";
        }
        TrafficBatchDirection proposedDirection =
            proposed.Proposal.ProposedDirection;
        if (joinedThisRequest
            && ShouldDeferEntryDirection(proposedDirection))
        {
            _contract.TryAbortAdvance(proposal.Token);
            _contract.TryCancelUncommittedJoin(robotId);
            return "dynamic-batch-entry-against-direction";
        }
        if (proposedDirection != TrafficBatchDirection.Undecided
            && (_pendingEntryDirection
                    != TrafficBatchDirection.Undecided
                && proposedDirection != _pendingEntryDirection
                || _preEntry.Values.Any(agreement =>
                    agreement.Direction
                        != TrafficBatchDirection.Undecided
                    && proposedDirection != agreement.Direction)))
        {
            _contract.TryAbortAdvance(proposal.Token);
            if (joinedThisRequest)
            {
                _contract.TryCancelUncommittedJoin(robotId);
            }
            return "dynamic-batch-direction-changed-before-entry";
        }
        if (!ValidateTargets(
                robotId,
                segment,
                proposal.ProposedDirection))
        {
            _contract.TryAbortAdvance(proposal.Token);
            if (joinedThisRequest)
            {
                _contract.TryCancelUncommittedJoin(robotId);
            }
            return "dynamic-batch-segment-target-not-allowed:" +
                string.Join(">", segment.Select(cell =>
                    $"({cell.Row},{cell.Column})")) +
                $":{proposal.ProposedDirection}:{_contract.Direction}";
        }
        var targets = segment.Skip(1).ToList();
        ClearPendingEntryDirection();
        _approved.Add(
            robotId,
            new ApprovedSegment(
                proposal,
                targets,
                segment.ToArray()));
        return null;
    }

    private bool ValidateTargets(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        TrafficBatchDirection proposedDirection)
    {
        TrafficBatchDirection direction =
            proposedDirection == TrafficBatchDirection.Undecided
                ? _contract.Direction
                : proposedDirection;
        bool exited = false;
        for (int index = 1; index < segment.Count; index++)
        {
            GridPosition from = segment[index - 1];
            GridPosition to = segment[index];
            if (_corridorCells.Contains(to))
            {
                if (exited)
                {
                    return false;
                }
                if (!_cellOrder.TryGetValue(from, out int fromOrder)
                    || !_cellOrder.TryGetValue(to, out int toOrder))
                {
                    return false;
                }
                int delta = toOrder - fromOrder;
                TrafficBatchDirection step =
                    delta == 1
                        ? TrafficBatchDirection.Forward
                        : delta == -1
                            ? TrafficBatchDirection.Reverse
                            : TrafficBatchDirection.Undecided;
                if (step == TrafficBatchDirection.Undecided
                    || direction == TrafficBatchDirection.Undecided)
                {
                    direction = step;
                }
                if (step != direction)
                {
                    return false;
                }
            }
            else if (!exited)
            {
                if (!_contract.IsConfiguredExit(from, to))
                {
                    return false;
                }
                exited = true;
            }

            if (_contract.CaptureMembers().Any(member =>
                    !string.Equals(
                        member.RobotId,
                        robotId,
                        StringComparison.Ordinal)
                    && member.CurrentCell == to)
                || _approved.Any(pair =>
                    !string.Equals(
                        pair.Key,
                        robotId,
                        StringComparison.Ordinal)
                    && pair.Value.Targets.Contains(to)))
            {
                return false;
            }
        }
        return true;
    }

    private TrafficBatchDirection? ValidatePreEntrySegment(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        int entryIndex,
        TrafficBatchDirection longitudinalEntry)
    {
        TrafficBatchDirection direction = longitudinalEntry;
        GridPosition[] plannedCells = segment.Skip(entryIndex).ToArray();
        bool exited = false;
        for (int index = entryIndex; index < segment.Count; index++)
        {
            GridPosition cell = segment[index];
            if (_corridorCells.Contains(cell))
            {
                if (exited)
                {
                    return null;
                }
                if (index > entryIndex)
                {
                    if (!_cellOrder.TryGetValue(
                            segment[index - 1],
                            out int previousOrder)
                        || !_cellOrder.TryGetValue(cell, out int order))
                    {
                        return null;
                    }
                    int delta = order - previousOrder;
                    TrafficBatchDirection step =
                        delta == 1
                            ? TrafficBatchDirection.Forward
                            : delta == -1
                                ? TrafficBatchDirection.Reverse
                                : TrafficBatchDirection.Undecided;
                    if (step == TrafficBatchDirection.Undecided)
                    {
                        return null;
                    }
                    if (direction == TrafficBatchDirection.Undecided)
                    {
                        direction = step;
                    }
                    if (step != direction)
                    {
                        return null;
                    }
                }
            }
            else if (!exited)
            {
                if (index == entryIndex
                    || !_contract.IsConfiguredExit(segment[index - 1], cell))
                {
                    return null;
                }
                exited = true;
            }
            if (_contract.CaptureMembers().Any(member =>
                    !string.Equals(
                        member.RobotId,
                        robotId,
                        StringComparison.Ordinal)
                    && member.CurrentCell == cell)
                || _approved.Any(pair =>
                    !string.Equals(
                        pair.Key,
                        robotId,
                        StringComparison.Ordinal)
                    && pair.Value.Targets.Contains(cell))
                || _preEntry.Any(pair =>
                    !string.Equals(
                        pair.Key,
                        robotId,
                        StringComparison.Ordinal)
                    && pair.Value.Cells.Any(plannedCells.Contains)))
            {
                return null;
            }
        }
        return direction;
    }

    private TrafficBatchDirection? GetLongitudinalEntryDirection(
        GridPosition outsideCell,
        GridPosition entryCell)
    {
        if (!_cellOrder.TryGetValue(entryCell, out int entryOrder)
            || entryOrder != 0
                && entryOrder != _cellOrder.Count - 1)
        {
            return null;
        }
        GridPosition axisStart = _cellOrder
            .OrderBy(pair => pair.Value)
            .First().Key;
        GridPosition axisNext = _cellOrder
            .OrderBy(pair => pair.Value)
            .Skip(1)
            .First().Key;
        int axisRow = Math.Sign(axisNext.Row - axisStart.Row);
        int axisColumn = Math.Sign(
            axisNext.Column - axisStart.Column);
        int entryRow = Math.Sign(
            entryCell.Row - outsideCell.Row);
        int entryColumn = Math.Sign(
            entryCell.Column - outsideCell.Column);
        if (entryRow == 0 && entryColumn == 0)
        {
            return null;
        }
        TrafficBatchDirection longitudinal =
            entryRow == axisRow && entryColumn == axisColumn
                ? TrafficBatchDirection.Forward
                : entryRow == -axisRow
                    && entryColumn == -axisColumn
                    ? TrafficBatchDirection.Reverse
                    : TrafficBatchDirection.Undecided;
        return longitudinal;
    }

    private bool ShouldDeferEntryDirection(
        TrafficBatchDirection desired)
    {
        if (desired == TrafficBatchDirection.Undecided)
        {
            return false;
        }
        TrafficBatchDirection claimed =
            _contract.ClaimedDirection;
        if (claimed == TrafficBatchDirection.Undecided)
        {
            return _pendingEntryDirection
                    != TrafficBatchDirection.Undecided
                && desired != _pendingEntryDirection
                || _preEntry.Values.Any(agreement =>
                    agreement.Direction
                        != TrafficBatchDirection.Undecided
                    && agreement.Direction != desired);
        }
        return desired != claimed
            && _approved.Values.Any(segment =>
                segment.Proposal.ProposedDirection == claimed);
    }

    private Dictionary<string, PreEntryAgreement> RestorePreEntry(
        DynamicTrafficBatchProgressionPolicyCheckpoint checkpoint,
        IReadOnlyDictionary<string, ApprovedSegment> approved)
    {
        var restored = new Dictionary<string, PreEntryAgreement>(
            StringComparer.Ordinal);
        var planned = new HashSet<GridPosition>();
        foreach (DynamicTrafficBatchPreEntryCheckpoint saved in
                 checkpoint.PreEntry)
        {
            if (saved is null
                || string.IsNullOrWhiteSpace(saved.RobotId)
                || saved.Cells is not { Count: > 0 }
                || !Enum.IsDefined(saved.Direction)
                || approved.ContainsKey(saved.RobotId)
                || checkpoint.RecoveryBypassRobotIds.Contains(
                    saved.RobotId,
                    StringComparer.Ordinal)
                || !IsConfiguredPreEntryPath(
                    saved.Cells,
                    saved.Direction))
            {
                throw new ArgumentException(
                    "动态批次策略检查点包含非法入口前约定。",
                    nameof(checkpoint));
            }
            if (checkpoint.Contract.Members.Any(member =>
                    member is not null
                    && saved.Cells.Contains(member.CurrentCell))
                || approved.Values.Any(segment =>
                    segment.Targets.Any(saved.Cells.Contains)
                    || saved.Cells.Any(segment.Targets.Contains))
                || saved.Cells.Any(cell => !planned.Add(cell)))
            {
                throw new ArgumentException(
                    "动态批次策略检查点入口前约定与既有目标冲突。",
                    nameof(checkpoint));
            }
            if (!restored.TryAdd(
                    saved.RobotId,
                    new PreEntryAgreement(
                        saved.Cells.ToArray(),
                        saved.Direction)))
            {
                throw new ArgumentException(
                    "动态批次策略检查点包含重复入口前车辆。",
                    nameof(checkpoint));
            }
        }
        return restored;
    }

    private bool IsConfiguredPreEntryPath(
        IReadOnlyList<GridPosition> cells,
        TrafficBatchDirection direction)
    {
        if (!_corridorCells.Contains(cells[0]))
        {
            return false;
        }
        TrafficBatchDirection derived = TrafficBatchDirection.Undecided;
        bool exited = false;
        for (int index = 0; index < cells.Count; index++)
        {
            GridPosition cell = cells[index];
            if (_corridorCells.Contains(cell))
            {
                if (exited)
                {
                    return false;
                }
                if (index > 0)
                {
                    GridPosition previous = cells[index - 1];
                    if (!_cellOrder.TryGetValue(previous, out int previousOrder)
                        || !_cellOrder.TryGetValue(cell, out int order))
                    {
                        return false;
                    }
                    TrafficBatchDirection step = order == previousOrder + 1
                        ? TrafficBatchDirection.Forward
                        : order == previousOrder - 1
                            ? TrafficBatchDirection.Reverse
                            : TrafficBatchDirection.Undecided;
                    if (step == TrafficBatchDirection.Undecided
                        || derived != TrafficBatchDirection.Undecided
                            && derived != step)
                    {
                        return false;
                    }
                    derived = step;
                }
                continue;
            }
            if (!exited
                && (index == 0
                    || !_contract.IsConfiguredExit(
                        cells[index - 1],
                        cell)))
            {
                return false;
            }
            exited = true;
        }
        return derived == TrafficBatchDirection.Undecided
            || direction == derived;
    }

    private static void ValidateCheckpointDirection(
        DynamicTrafficBatchProgressionPolicyCheckpoint checkpoint,
        IReadOnlyDictionary<string, ApprovedSegment> approved,
        IReadOnlyDictionary<string, PreEntryAgreement> preEntry)
    {
        if (checkpoint.PendingEntryRobotId is null
            && checkpoint.PendingEntryDirection
                != TrafficBatchDirection.Undecided
            || checkpoint.PendingEntryRobotId is not null
                && (string.IsNullOrWhiteSpace(
                        checkpoint.PendingEntryRobotId)
                    || checkpoint.PendingEntryDirection
                        == TrafficBatchDirection.Undecided
                    || !(
                        preEntry.TryGetValue(
                            checkpoint.PendingEntryRobotId,
                            out PreEntryAgreement? pending)
                            && pending.Direction
                                == checkpoint.PendingEntryDirection
                        || checkpoint.Contract.Members.Any(member =>
                            member is not null
                            && string.Equals(
                                member.RobotId,
                                checkpoint.PendingEntryRobotId,
                                StringComparison.Ordinal)))))
        {
            throw new ArgumentException(
                "动态批次策略检查点入口方向状态非法。",
                nameof(checkpoint));
        }

        TrafficBatchDirection claimed = checkpoint.Contract.Direction;
        if (claimed == TrafficBatchDirection.Undecided)
        {
            claimed = checkpoint.Contract.Pending
                .Where(item => item?.Proposal is not null)
                .Select(item => item.Proposal.ProposedDirection)
                .FirstOrDefault(direction =>
                    direction != TrafficBatchDirection.Undecided);
        }
        TrafficBatchDirection pendingDirection =
            checkpoint.PendingEntryDirection;
        foreach (TrafficBatchDirection direction in
                 approved.Values
                     .Select(segment =>
                         segment.Proposal.ProposedDirection)
                     .Concat(preEntry.Values.Select(item =>
                         item.Direction)))
        {
            if (direction == TrafficBatchDirection.Undecided)
            {
                continue;
            }
            if (claimed == TrafficBatchDirection.Undecided)
            {
                claimed = direction;
            }
            else if (claimed != direction)
            {
                throw new ArgumentException(
                    "动态批次策略检查点包含相互冲突的推进方向。",
                    nameof(checkpoint));
            }
        }
        if (pendingDirection != TrafficBatchDirection.Undecided
            && claimed != TrafficBatchDirection.Undecided
            && claimed != pendingDirection)
        {
            throw new ArgumentException(
                "动态批次策略检查点入口方向与批次方向冲突。",
                nameof(checkpoint));
        }
    }

    private void ClearPendingEntryDirection()
    {
        _pendingEntryRobotId = null;
        _pendingEntryDirection = TrafficBatchDirection.Undecided;
    }

    private bool DirectionChangeIsUncommitted(
        TrafficBatchDirection proposedDirection)
    {
        if (proposedDirection == TrafficBatchDirection.Undecided)
        {
            return true;
        }
        return (_pendingEntryDirection ==
                    TrafficBatchDirection.Undecided
                || _pendingEntryDirection == proposedDirection)
            && !_preEntry.Values.Any(agreement =>
                agreement.Direction
                    != TrafficBatchDirection.Undecided
                && agreement.Direction
                    != proposedDirection);
    }

    private void AbortUncommitted(string robotId)
    {
        if (!_approved.Remove(robotId, out ApprovedSegment? approved))
        {
            return;
        }
        _contract.TryAbortAdvance(approved.Proposal.Token);
    }

    private ReservationResult RejectBatch(string reason)
    {
        BatchDeferralCount++;
        LastBatchDeferralReason = reason;
        return new ReservationResult(
            ReservationOutcome.RejectedByTrafficBatchProgression);
    }

    private sealed class ApprovedSegment(
        DynamicTrafficBatchAdvanceProposal proposal,
        List<GridPosition> targets,
        IReadOnlyList<GridPosition> originalSegment)
    {
        public DynamicTrafficBatchAdvanceProposal Proposal { get; set; } =
            proposal;
        public List<GridPosition> Targets { get; } = targets;
        public IReadOnlyList<GridPosition> OriginalSegment { get; } =
            originalSegment;
    }

    private sealed record PreEntryAgreement(
        IReadOnlyList<GridPosition> Cells,
        TrafficBatchDirection Direction);
}
