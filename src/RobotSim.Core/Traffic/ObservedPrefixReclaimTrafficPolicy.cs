using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>
/// 拍末只记录领航者已真实驶出的格；下一拍有已准入请求实际需要这些格时，
/// 才在同一TRAF事务内释放前缀并授予请求者，不提前改变公共池。
/// </summary>
public sealed class ObservedPrefixReclaimTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      IPostPhysicalPrefixReleaseObserver,
      ITrafficPolicyCheckpoint
{
    private readonly ITrafficPolicy _inner;
    private readonly Dictionary<string, GridPosition> _observed =
        new(StringComparer.Ordinal);

    public ObservedPrefixReclaimTrafficPolicy(ITrafficPolicy inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
    }

    public string PolicyId =>
        $"{nameof(ObservedPrefixReclaimTrafficPolicy)}" +
        $"({(_inner as ITrafficPolicyIdentity)?.PolicyId ?? _inner.GetType().Name})";

    public GridReservationTable Table => _inner.Table;
    public int HoldingCount => _inner.HoldingCount;
    public long Revision => _inner.Revision;
    public long ObservedPrefixCount { get; private set; }
    public long CommitAttemptCount { get; private set; }
    public long CommitGrantedCount { get; private set; }
    public long ReleasedCellCount { get; private set; }
    public string? LastOutcome { get; private set; }

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment) =>
        TryReserve(robotId, segment, recordWaitRelation: true);

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation)
    {
        if (recordWaitRelation
            && _inner is IPhysicalTrafficHandoffPolicy transaction
            && segment.Count > 0)
        {
            IReadOnlyDictionary<string, IReadOnlyList<string>> waitFor =
                _inner.GetWaitForEdgesCopy();
            foreach ((string leaderId, GridPosition observed) in
                     _observed.ToArray())
            {
                if (string.Equals(
                        leaderId,
                        robotId,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                if (waitFor.Any(pair =>
                    !string.Equals(
                        pair.Key,
                        robotId,
                        StringComparison.Ordinal)
                    && pair.Value.Contains(
                        leaderId,
                        StringComparer.Ordinal)))
                {
                    continue;
                }
                IReadOnlyList<GridPosition> held =
                    _inner.GetHeldCellsCopy(leaderId);
                int observedIndex = IndexOf(held, observed);
                if (observedIndex <= 0)
                {
                    _observed.Remove(leaderId);
                    continue;
                }
                bool requested = false;
                for (int index = 0; index < observedIndex; index++)
                {
                    if (segment.Contains(held[index]))
                    {
                        requested = true;
                        break;
                    }
                }
                if (!requested)
                {
                    continue;
                }
                CommitAttemptCount++;
                TrafficPhysicalHandoffResult committed =
                    transaction.TryCommitObservedHandoff(
                        leaderId,
                        observed,
                        robotId,
                        segment,
                        recordWaitRelation: false);
                if (committed.Reservation.IsGranted)
                {
                    _observed.Remove(leaderId);
                    CommitGrantedCount++;
                    ReleasedCellCount +=
                        committed.ReleasedLeaderCells;
                    LastOutcome =
                        "observed-prefix-reclaim-granted";
                    return committed.Reservation;
                }
                LastOutcome = "reclaim-rejected:" +
                    committed.Reservation.Outcome;
            }
        }
        return _inner.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
    }

    public void ObservePhysicalPositions(
        IReadOnlyList<TrafficBatchObservedRobot> robots,
        Func<string, GridPosition, bool> isNeededByOtherActiveRoute)
    {
        ArgumentNullException.ThrowIfNull(robots);
        ArgumentNullException.ThrowIfNull(
            isNeededByOtherActiveRoute);
        foreach (TrafficBatchObservedRobot robot in robots)
        {
            if (!robot.HasValidCell
                || !string.Equals(
                    robot.CurrentCellOwner,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                continue;
            }
            IReadOnlyList<GridPosition> held =
                _inner.GetHeldCellsCopy(robot.RobotId);
            if (IndexOf(held, robot.CurrentCell) <= 0)
            {
                continue;
            }
            _observed[robot.RobotId] = robot.CurrentCell;
            ObservedPrefixCount++;
            LastOutcome = "observed-prefix-ready";
        }
    }

    public bool Release(string robotId)
    {
        _observed.Remove(robotId);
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
                "延期物理重分配内层策略不支持检查点。");

    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        if (_inner is not ITrafficPolicyCheckpoint inner)
        {
            throw new InvalidOperationException(
                "延期物理重分配内层策略不支持检查点恢复。");
        }
        inner.RestoreCheckpoint(checkpoint);
        _observed.Clear();
        ObservedPrefixCount = 0;
        CommitAttemptCount = 0;
        CommitGrantedCount = 0;
        ReleasedCellCount = 0;
        LastOutcome = null;
    }

    public void Reset()
    {
        _inner.Reset();
        _observed.Clear();
        ObservedPrefixCount = 0;
        CommitAttemptCount = 0;
        CommitGrantedCount = 0;
        ReleasedCellCount = 0;
        LastOutcome = null;
    }

    private static int IndexOf(
        IReadOnlyList<GridPosition> cells,
        GridPosition target)
    {
        for (int index = 0; index < cells.Count; index++)
        {
            if (cells[index] == target)
            {
                return index;
            }
        }
        return -1;
    }
}
