using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 自动申请被占用拒绝时，把申请者自身尚未进入的预约尾部收缩到当前格。
/// 不释放当前格、不把格授予别人，也不改变等待边记录的目标阻塞方。
/// </summary>
public sealed class BlockedRequesterTailShrinkTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      ITrafficPolicyCheckpoint
{
    private readonly ITrafficPolicy _inner;
    private readonly Func<string, bool>? _eligibility;
    private readonly bool _routeAwareTailOnly;
    private readonly bool _leafWaiterOnly;
    private readonly bool _blockerNotWaitingOnly;
    private readonly bool _allowReciprocalBlockerOnly;

    public BlockedRequesterTailShrinkTrafficPolicy(
        ITrafficPolicy inner,
        Func<string, bool>? eligibility = null,
        bool routeAwareTailOnly = false,
        bool leafWaiterOnly = false,
        bool blockerNotWaitingOnly = false,
        bool allowReciprocalBlockerOnly = false)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _eligibility = eligibility;
        _routeAwareTailOnly = routeAwareTailOnly;
        _leafWaiterOnly = leafWaiterOnly;
        _blockerNotWaitingOnly = blockerNotWaitingOnly;
        _allowReciprocalBlockerOnly =
            allowReciprocalBlockerOnly;
    }

    public string PolicyId =>
        $"{nameof(BlockedRequesterTailShrinkTrafficPolicy)}" +
        $"({(_inner as ITrafficPolicyIdentity)?.PolicyId ?? _inner.GetType().Name})" +
        (_routeAwareTailOnly ? ";route-aware-tail-only" : string.Empty) +
        (_leafWaiterOnly ? ";leaf-waiter-only" : string.Empty) +
        (_blockerNotWaitingOnly
            ? ";blocker-not-waiting-only"
            : string.Empty) +
        (_allowReciprocalBlockerOnly
            ? ";allow-reciprocal-blocker-only"
            : string.Empty) +
        (_eligibility is not null ? ";eligibility-gated" : string.Empty);

    public GridReservationTable Table => _inner.Table;
    public int HoldingCount => _inner.HoldingCount;
    public long Revision => _inner.Revision;
    public long ShrinkAttemptCount { get; private set; }
    public long ShrinkGrantedCount { get; private set; }
    public long ReleasedTailCellCount { get; private set; }
    public long ShrinkSuppressedByEligibilityCount { get; private set; }
    public bool RollbackApplied { get; private set; }

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment) =>
        TryReserve(robotId, segment, recordWaitRelation: true);

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation)
    {
        if (RollbackApplied)
        {
            return _inner.TryReserve(
                robotId,
                segment,
                recordWaitRelation);
        }
        ReservationResult result = _inner.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
        if (recordWaitRelation
            && result.Outcome == ReservationOutcome.BlockedByOccupancy
            && _inner is IBlockedRequesterTailShrinkPolicy shrink)
        {
            if (_eligibility is not null && !_eligibility(robotId))
            {
                ShrinkSuppressedByEligibilityCount++;
                return result;
            }
            IReadOnlyDictionary<string, IReadOnlyList<string>>
                waitFor = _inner.GetWaitForEdgesCopy();
            if (_leafWaiterOnly
                && waitFor.Any(pair =>
                    !string.Equals(
                        pair.Key,
                        robotId,
                        StringComparison.Ordinal)
                    && pair.Value.Contains(
                        robotId,
                        StringComparer.Ordinal)
                    && (!_allowReciprocalBlockerOnly
                        || !string.Equals(
                            pair.Key,
                            result.BlockingRobotId,
                            StringComparison.Ordinal))))
            {
                ShrinkSuppressedByEligibilityCount++;
                return result;
            }
            if (_blockerNotWaitingOnly
                && result.BlockingRobotId is { } blockerId
                && waitFor.ContainsKey(blockerId))
            {
                ShrinkSuppressedByEligibilityCount++;
                return result;
            }
            ShrinkAttemptCount++;
            int released = _routeAwareTailOnly
                && result.BlockingCell is { } blockingCell
                ? shrink.TryTrimBlockedRequesterBeyondRequestedPrefix(
                    robotId,
                    segment,
                    blockingCell)
                : shrink.TryShrinkBlockedRequesterToCurrent(
                    robotId,
                    segment[0]);
            if (released > 0)
            {
                ShrinkGrantedCount++;
                ReleasedTailCellCount += released;
            }
        }
        return result;
    }

    public bool Release(string robotId) => _inner.Release(robotId);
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

    public TrafficCheckpoint CaptureCheckpoint() =>
        _inner is ITrafficPolicyCheckpoint checkpoint
            ? checkpoint.CaptureCheckpoint()
            : throw new InvalidOperationException(
                "失败收窗内层策略不支持检查点。");

    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        if (_inner is not ITrafficPolicyCheckpoint inner)
        {
            throw new InvalidOperationException(
                "失败收窗内层策略不支持检查点恢复。");
        }
        inner.RestoreCheckpoint(checkpoint);
        ShrinkAttemptCount = 0;
        ShrinkGrantedCount = 0;
        ReleasedTailCellCount = 0;
        ShrinkSuppressedByEligibilityCount = 0;
    }

    public void Reset()
    {
        _inner.Reset();
        RollbackApplied = false;
        ShrinkAttemptCount = 0;
        ShrinkGrantedCount = 0;
        ReleasedTailCellCount = 0;
        ShrinkSuppressedByEligibilityCount = 0;
    }

    public void ApplyRollback(bool applied)
    {
        RollbackApplied = applied;
        ShrinkAttemptCount = 0;
        ShrinkGrantedCount = 0;
        ReleasedTailCellCount = 0;
        ShrinkSuppressedByEligibilityCount = 0;
    }
}
