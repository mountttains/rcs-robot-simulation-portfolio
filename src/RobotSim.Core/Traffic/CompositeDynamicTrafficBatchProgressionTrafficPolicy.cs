using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record CompositeDynamicTrafficBatchProgressionPolicyCheckpoint(
    string PolicyId,
    TrafficCheckpoint Traffic,
    IReadOnlyList<DynamicTrafficBatchProgressionPolicyCheckpoint>
        DomainProgressions);

/// <summary>
/// 将多个互不重叠的动态批次控制域组合为一个交通策略。
/// 一次申请只能命中一个域；跨越两个域的原子段在写入TRAF前拒绝。
/// </summary>
public sealed class CompositeDynamicTrafficBatchProgressionTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      IDynamicTrafficBatchProgressionTickObserver,
      IDynamicTrafficBatchProgressionRecoveryPort,
      IDynamicTrafficBatchPrioritySignal
{
    private readonly ITrafficPolicy _basePolicy;
    private readonly IReadOnlyList<DomainRoute> _domains;

    public CompositeDynamicTrafficBatchProgressionTrafficPolicy(
        ITrafficPolicy basePolicy,
        IReadOnlyList<DynamicTrafficBatchProgressionOptions> domains)
    {
        ArgumentNullException.ThrowIfNull(basePolicy);
        ArgumentNullException.ThrowIfNull(domains);
        if (domains.Count < 2)
        {
            throw new ArgumentException(
                "多批次组合至少需要两个控制域。",
                nameof(domains));
        }
        _basePolicy = basePolicy;
        var routes = new List<DomainRoute>(domains.Count);
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var controlledCells =
            new HashSet<GridPosition>();
        foreach (DynamicTrafficBatchProgressionOptions options in domains)
        {
            ArgumentNullException.ThrowIfNull(options);
            options.Validate();
            if (!options.Enabled
                || options.OrderedProgressionCells is null
                || options.EntryCells is null)
            {
                throw new ArgumentException(
                    "多批次组合中的每个控制域都必须启用并给出推进格与入口。",
                    nameof(domains));
            }
            if (!ids.Add(options.BatchId))
            {
                throw new ArgumentException(
                    $"多批次组合包含重复BatchId：{options.BatchId}。",
                    nameof(domains));
            }
            HashSet<GridPosition> cells = options
                .OrderedProgressionCells
                .Concat(options.EntryCells)
                .ToHashSet();
            foreach (GridPosition cell in cells)
            {
                if (!controlledCells.Add(cell))
                {
                    throw new ArgumentException(
                        $"控制域{options.BatchId}与既有域重叠。",
                        nameof(domains));
                }
            }
            routes.Add(CreateRoute(basePolicy, options, cells));
        }
        _domains = routes.AsReadOnly();
    }

    public string PolicyId =>
        $"{nameof(CompositeDynamicTrafficBatchProgressionTrafficPolicy)}" +
        $"({string.Join(",", _domains.Select(domain =>
            domain.Policy.PolicyId))})";

    public GridReservationTable Table => _basePolicy.Table;
    public int HoldingCount => _basePolicy.HoldingCount;
    public long Revision => _basePolicy.Revision;
    public int DomainCount => _domains.Count;
    public long SpanningRequestCount { get; private set; }
    public string? LastRoutingReason { get; private set; }

    public IReadOnlyList<DynamicTrafficBatchProgressionTrafficPolicy>
        DomainPolicies => _domains
            .Select(domain => domain.Policy)
            .ToArray();

    public long BatchDeferralCount =>
        _domains.Sum(domain => domain.Policy.BatchDeferralCount);
    public long ConfirmedProgressCount =>
        _domains.Sum(domain => domain.Policy.ConfirmedProgressCount);
    public int DomainMemberCount =>
        _domains.Sum(domain =>
            domain.Policy.Contract.MemberCount);
    public int EntryClaimCount =>
        _domains.Sum(domain =>
            domain.Policy.Contract.EntryClaimCount);
    public int ApprovedSegmentCount =>
        _domains.Sum(domain => domain.Policy.ApprovedSegmentCount);
    public int RecoveryBypassCount =>
        _domains.Sum(domain => domain.Policy.RecoveryBypassCount);
    public bool IsEnabled =>
        _domains.All(domain => domain.Policy.IsEnabled);
    public bool RollbackApplied =>
        _domains.Any(domain => domain.Policy.RollbackApplied);
    public string? LastBatchDeferralReason =>
        _domains
            .Select(domain => domain.Policy.LastBatchDeferralReason)
            .LastOrDefault(reason => !string.IsNullOrWhiteSpace(reason));
    public string? LastLifecycleReason =>
        _domains
            .Select(domain => domain.Policy.LastLifecycleReason)
            .LastOrDefault(reason => !string.IsNullOrWhiteSpace(reason));
    public long ReleasedOutsideCorridorPrefixCount =>
        _domains.Sum(domain =>
            domain.Policy.ReleasedOutsideCorridorPrefixCount);
    public long ReleasedOutsideCorridorCellCount =>
        _domains.Sum(domain =>
            domain.Policy.ReleasedOutsideCorridorCellCount);
    public long FrontHandoffAttemptCount =>
        _domains.Sum(domain =>
            domain.Policy.FrontHandoffAttemptCount);
    public long FrontHandoffGrantedCount =>
        _domains.Sum(domain =>
            domain.Policy.FrontHandoffGrantedCount);
    public long BlockedRequesterTailShrinkAttemptCount =>
        _domains.Sum(domain =>
            (domain.Policy.InnerPolicy as
                BlockedRequesterTailShrinkTrafficPolicy)?
                .ShrinkAttemptCount ?? 0);
    public long BlockedRequesterTailShrunkCount =>
        _domains.Sum(domain =>
            (domain.Policy.InnerPolicy as
                BlockedRequesterTailShrinkTrafficPolicy)?
                .ShrinkGrantedCount ?? 0);
    public long BlockedRequesterReleasedTailCellCount =>
        _domains.Sum(domain =>
            (domain.Policy.InnerPolicy as
                BlockedRequesterTailShrinkTrafficPolicy)?
                .ReleasedTailCellCount ?? 0);
    public long BlockedRequesterTailShrinkSuppressedCount =>
        _domains.Sum(domain =>
            (domain.Policy.InnerPolicy as
                BlockedRequesterTailShrinkTrafficPolicy)?
                .ShrinkSuppressedByEligibilityCount ?? 0);

    public bool HasCommittedEntryClaim(string robotId) =>
        _domains.Any(domain =>
            domain.Policy.HasCommittedEntryClaim(robotId));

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
        DomainRoute[] matches = _domains
            .Where(domain => segment.Any(domain.Cells.Contains))
            .ToArray();
        if (matches.Length > 1)
        {
            SpanningRequestCount++;
            LastRoutingReason =
                "multi-batch-request-spans-control-domains";
            return new ReservationResult(
                ReservationOutcome.RejectedByTrafficBatchProgression);
        }
        if (matches.Length == 1)
        {
            LastRoutingReason =
                $"multi-batch-routed:{matches[0].Policy.Contract.BatchId}";
            return matches[0].Policy.TryReserve(
                robotId,
                segment,
                recordWaitRelation);
        }
        LastRoutingReason = "multi-batch-outside-control-domains";
        return _domains[0].Policy.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
    }

    public void ObservePositions(
        long tick,
        IReadOnlyList<TrafficBatchObservedRobot> robots)
    {
        foreach (DomainRoute domain in _domains)
        {
            domain.Policy.ObservePositions(tick, robots);
        }
    }

    public bool SuspendForRecovery(string robotId)
    {
        bool suspended = false;
        foreach (DomainRoute domain in _domains)
        {
            suspended |=
                domain.Policy.SuspendForRecovery(robotId);
        }
        return suspended;
    }

    public bool ResumeAfterRecovery(
        string robotId,
        GridPosition actualCell)
    {
        bool resumed = false;
        foreach (DomainRoute domain in _domains)
        {
            resumed |=
                domain.Policy.ResumeAfterRecovery(
                    robotId,
                    actualCell);
        }
        return resumed;
    }

    public bool Release(string robotId)
    {
        bool released = false;
        foreach (DomainRoute domain in _domains)
        {
            released |= domain.Policy.Release(robotId);
        }
        return released;
    }

    public IReadOnlyList<GridPosition> GetHeldCells(string robotId) =>
        _basePolicy.GetHeldCells(robotId);
    public IReadOnlyList<GridPosition> GetHeldCellsCopy(string robotId) =>
        _basePolicy.GetHeldCellsCopy(robotId);
    public bool RequiresExclusiveReservation(GridPosition cell) =>
        _basePolicy.RequiresExclusiveReservation(cell);
    public IReadOnlyList<string> FindDeadlockCycle() =>
        _basePolicy.FindDeadlockCycle();
    public IReadOnlyDictionary<string, IReadOnlyList<string>>
        GetWaitForEdgesCopy() => _basePolicy.GetWaitForEdgesCopy();

    public bool TryDisableForRollback(
        string reason = "multi-batch-disabled-for-rollback")
    {
        bool changed = false;
        foreach (DomainRoute domain in _domains)
        {
            changed |= domain.Policy.TryDisableForRollback(reason);
        }
        LastRoutingReason = reason;
        return changed;
    }

    public void Reset()
    {
        foreach (DomainRoute domain in _domains)
        {
            domain.Policy.Reset();
        }
        SpanningRequestCount = 0;
        LastRoutingReason = null;
    }

    public CompositeDynamicTrafficBatchProgressionPolicyCheckpoint
        CaptureCompositeCheckpoint()
    {
        if (_basePolicy is not ITrafficPolicyCheckpoint checkpoint)
        {
            throw new InvalidOperationException(
                "多批次组合底层策略不支持检查点。");
        }
        return new(
            PolicyId,
            checkpoint.CaptureCheckpoint(),
            Array.AsReadOnly(_domains
                .Select(domain =>
                    domain.Policy.CaptureProgressionCheckpoint())
                .ToArray()));
    }

    /// <summary>
    /// 先恢复全部域合同，再恢复共享TRAF；任一步失败都回滚已恢复的合同。
    /// 必须在单线程推进暂停时调用，捕获与恢复之间不得插入其他交通决定。
    /// </summary>
    public void RestoreCompositeCheckpoint(
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!string.Equals(
                checkpoint.PolicyId,
                PolicyId,
                StringComparison.Ordinal)
            || checkpoint.Traffic is null
            || checkpoint.DomainProgressions is null
            || checkpoint.DomainProgressions.Count != _domains.Count
            || checkpoint.DomainProgressions.Any(item => item is null)
            || checkpoint.DomainProgressions[0].PolicyId
                == checkpoint.DomainProgressions[1].PolicyId)
        {
            throw new ArgumentException(
                "多批次组合检查点身份、标量或域数量失配。",
                nameof(checkpoint));
        }
        if (_basePolicy is not ITrafficPolicyCheckpoint traffic)
        {
            throw new InvalidOperationException(
                "多批次组合底层策略不支持检查点恢复。");
        }
        DynamicTrafficBatchProgressionPolicyCheckpoint[] previous =
            _domains
                .Select(domain =>
                    domain.Policy.CaptureProgressionCheckpoint())
                .ToArray();
        try
        {
            for (int index = 0; index < _domains.Count; index++)
            {
                _domains[index].Policy.RestoreProgressionCheckpoint(
                    checkpoint.DomainProgressions[index]);
            }
            traffic.RestoreCheckpoint(checkpoint.Traffic);
        }
        catch (Exception failure)
        {
            Exception? rollbackFailure = null;
            for (int index = _domains.Count - 1;
                 index >= 0;
                 index--)
            {
                try
                {
                    _domains[index].Policy
                        .RestoreProgressionCheckpoint(previous[index]);
                }
                catch (Exception rollback)
                {
                    rollbackFailure ??= rollback;
                }
            }
            if (rollbackFailure is not null)
            {
                throw new InvalidOperationException(
                    "多批次组合恢复失败且合同回滚也失败。",
                    new AggregateException(failure, rollbackFailure));
            }
            throw;
        }
        SpanningRequestCount = 0;
        LastRoutingReason = null;
    }

    private static DomainRoute CreateRoute(
        ITrafficPolicy basePolicy,
        DynamicTrafficBatchProgressionOptions options,
        HashSet<GridPosition> cells)
    {
        DynamicTrafficBatchProgressionTrafficPolicy? policy = null;
        ITrafficPolicy inner = basePolicy;
        bool wrapShrink =
            options.RouteAwareBlockedRequesterTailTrim
            || options.BlockedRequesterTailShrinkOnlyForLeafWaiter
            || options.PreserveApprovedSegmentDuringBlockedRequesterTailShrink;
        if (wrapShrink)
        {
            inner = new BlockedRequesterTailShrinkTrafficPolicy(
                inner,
                options
                    .PreserveApprovedSegmentDuringBlockedRequesterTailShrink
                    ? robotId =>
                        policy?.HasApprovedSegment(robotId) == true
                    : null,
                routeAwareTailOnly:
                    options.RouteAwareBlockedRequesterTailTrim,
                leafWaiterOnly:
                    options.BlockedRequesterTailShrinkOnlyForLeafWaiter,
                blockerNotWaitingOnly:
                    options
                        .BlockedRequesterTailShrinkOnlyWhenBlockerNotWaiting,
                allowReciprocalBlockerOnly:
                    options
                        .BlockedRequesterTailShrinkAllowReciprocalBlocker);
        }
        policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            new DynamicTrafficBatchProgressionContract(
                options.BatchId,
                options.OrderedProgressionCells!,
                options.EntryCells!,
                options.Exits!,
                options.PreserveDirectionWhileMultipleMembers,
                options.DeferDirectionFlipUntilEntryDrain),
            options.OrderedProgressionCells!,
            options.EntryCells!,
            options.RevokeBlockedPreEntryOnDirectionChange,
            options.LimitPreEntryReservationToOutsidePrefix,
            options.RegisterPreEntryDirectionClaim,
            options.PrioritizeEntryDirectionClaims,
            options.ReleaseOutsideCorridorPrefixOnObservation,
            options.ReleaseOutsideCorridorPrefixOnExitOnly,
            options.ReleaseOutsideCorridorPrefixOnlyWithoutWaitEdges,
            options.AllowObservedFrontHandoff,
            options.ReleaseOutsideCorridorPrefixOnlySingleton,
            options.ReleaseOutsideCorridorPrefixOnlyExitingMember);
        return new DomainRoute(policy, cells);
    }

    private sealed record DomainRoute(
        DynamicTrafficBatchProgressionTrafficPolicy Policy,
        HashSet<GridPosition> Cells);
}
