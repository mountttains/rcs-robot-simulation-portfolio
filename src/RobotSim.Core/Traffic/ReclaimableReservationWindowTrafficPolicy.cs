using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// EXEC在当前申请成功后登记“当前执行必需前缀”。窗口后续格仍由内层TRAF独占，
/// 但其他自动请求只被这些尾格挡住时，可先收缩原owner到必需前缀，再重试真实授予。
/// </summary>
public interface IReclaimableReservationWindowRegistry
{
    bool TrySetMandatoryPrefix(
        string robotId,
        IReadOnlyList<GridPosition> mandatoryCells);
}

public sealed class ReclaimableReservationWindowTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      ITrafficPolicyCheckpoint,
      IReclaimableReservationWindowRegistry
{
    private readonly ITrafficPolicy _inner;
    private readonly Dictionary<string, GridPosition[]> _mandatory =
        new(StringComparer.Ordinal);

    public ReclaimableReservationWindowTrafficPolicy(
        ITrafficPolicy inner)
    {
        ArgumentNullException.ThrowIfNull(inner);
        _inner = inner;
    }

    public string PolicyId =>
        $"{nameof(ReclaimableReservationWindowTrafficPolicy)}" +
        $"({(_inner as ITrafficPolicyIdentity)?.PolicyId ?? _inner.GetType().Name})";

    public GridReservationTable Table => _inner.Table;
    public int HoldingCount => _inner.HoldingCount;
    public long Revision => _inner.Revision;
    public long ReclaimAttemptCount { get; private set; }
    public long ReclaimGrantedCount { get; private set; }
    public long ReclaimedCellCount { get; private set; }
    public string? LastReclaimReason { get; private set; }

    public bool TrySetMandatoryPrefix(
        string robotId,
        IReadOnlyList<GridPosition> mandatoryCells)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(mandatoryCells);
        if (mandatoryCells.Count == 0)
        {
            return false;
        }
        IReadOnlyList<GridPosition> held =
            _inner.GetHeldCells(robotId);
        if (held.Count < mandatoryCells.Count)
        {
            return false;
        }
        for (int index = 0; index < mandatoryCells.Count; index++)
        {
            if (held[index] != mandatoryCells[index])
            {
                return false;
            }
        }
        _mandatory[robotId] = mandatoryCells.ToArray();
        return true;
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
        // owner开始一次新申请后，旧执行前缀可能已收缩或改写；在EXEC重新登记前
        // 不把旧元数据解释为可回收承诺。
        _mandatory.Remove(robotId);
        ReservationResult result = _inner.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
        if (!recordWaitRelation
            || result.Outcome != ReservationOutcome.BlockedByOccupancy)
        {
            return result;
        }

        if (_inner is IReclaimableTrafficTransactionPolicy transaction
            && TryBuildRetentions(
                robotId,
                segment,
                out TrafficTailRetention[] retentions))
        {
            ReclaimAttemptCount++;
            TrafficReclaimableReservationResult reclaimed =
                transaction.TryReserveWithReclaim(
                    robotId,
                    segment,
                    retentions,
                    recordWaitRelation);
            if (reclaimed.Reservation.IsGranted)
            {
                foreach (TrafficTailRetention retention in retentions)
                {
                    _mandatory.Remove(retention.OwnerRobotId);
                }
                ReclaimGrantedCount++;
                ReclaimedCellCount += reclaimed.ReleasedCells;
                LastReclaimReason = "reclaimed-uncommitted-tail";
                return reclaimed.Reservation;
            }
            LastReclaimReason = "multi-owner-transaction-rejected";
            return reclaimed.Reservation.Outcome
                    == ReservationOutcome.BlockedByOccupancy
                ? reclaimed.Reservation
                : result;
        }

        int attempts = 0;
        while (result.Outcome == ReservationOutcome.BlockedByOccupancy
               && result.BlockingCell is { } blockingCell
               && result.BlockingRobotId is { } owner
               && !string.Equals(
                   owner,
                   robotId,
                   StringComparison.Ordinal)
               && attempts++ < 32
               && _mandatory.TryGetValue(
                   owner,
                   out GridPosition[]? mandatory)
               && !mandatory.Contains(blockingCell)
               && TryShrinkReclaimableTail(owner, mandatory))
        {
            result = _inner.TryReserve(
                robotId,
                segment,
                recordWaitRelation);
        }
        return result;
    }

    private bool TryBuildRetentions(
        string requester,
        IReadOnlyList<GridPosition> segment,
        out TrafficTailRetention[] retentions)
    {
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (GridPosition cell in segment)
        {
            string? owner = _inner.Table.GetOwner(cell);
            if (owner is not null
                && !string.Equals(
                    owner,
                    requester,
                    StringComparison.Ordinal))
            {
                owners.Add(owner);
            }
        }
        if (owners.Count == 0)
        {
            retentions = [];
            return false;
        }
        var built = new List<TrafficTailRetention>(owners.Count);
        foreach (string owner in owners.OrderBy(
                     item => item,
                     StringComparer.Ordinal))
        {
            if (!_mandatory.TryGetValue(
                    owner,
                    out GridPosition[]? mandatory))
            {
                retentions = [];
                return false;
            }
            IReadOnlyList<GridPosition> held =
                _inner.GetHeldCells(owner);
            var requestedByOwner = segment
                .Where(cell => string.Equals(
                    _inner.Table.GetOwner(cell),
                    owner,
                    StringComparison.Ordinal))
                .ToArray();
            if (requestedByOwner.Length == 0
                || held.Count <= mandatory.Length
                || requestedByOwner.Any(mandatory.Contains))
            {
                retentions = [];
                return false;
            }
            built.Add(new TrafficTailRetention(
                owner,
                mandatory));
        }
        retentions = built.ToArray();
        return true;
    }

    private bool TryShrinkReclaimableTail(
        string owner,
        GridPosition[] mandatory)
    {
        ReclaimAttemptCount++;
        int heldBefore = _inner.GetHeldCells(owner).Count;
        if (heldBefore <= mandatory.Length)
        {
            return false;
        }
        ReservationResult shrunk = _inner.TryReserve(
            owner,
            mandatory,
            recordWaitRelation: false);
        if (!shrunk.IsGranted)
        {
            LastReclaimReason = "traffic-shrink-rejected";
            return false;
        }
        _mandatory.Remove(owner);
        int released = heldBefore - mandatory.Length;
        ReclaimGrantedCount++;
        ReclaimedCellCount += released;
        LastReclaimReason = "reclaimed-uncommitted-tail";
        return true;
    }

    public bool Release(string robotId)
    {
        _mandatory.Remove(robotId);
        return _inner.Release(robotId);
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

    public TrafficCheckpoint CaptureCheckpoint() =>
        _inner is ITrafficPolicyCheckpoint checkpoint
            ? checkpoint.CaptureCheckpoint()
            : throw new InvalidOperationException(
                "可回收窗口内层策略不支持检查点。");

    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        if (_inner is not ITrafficPolicyCheckpoint inner)
        {
            throw new InvalidOperationException(
                "可回收窗口内层策略不支持检查点恢复。");
        }
        inner.RestoreCheckpoint(checkpoint);
        _mandatory.Clear();
    }

    public void Reset()
    {
        _mandatory.Clear();
        _inner.Reset();
        ReclaimAttemptCount = 0;
        ReclaimGrantedCount = 0;
        ReclaimedCellCount = 0;
        LastReclaimReason = null;
    }
}
