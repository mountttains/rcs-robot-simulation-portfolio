using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public interface IPostPhysicalPrefixReleaseObserver
{
    void ObservePhysicalPositions(
        IReadOnlyList<TrafficBatchObservedRobot> robots,
        Func<string, GridPosition, bool> isNeededByOtherActiveRoute);
}

/// <summary>
/// 物理位置确认后，只释放各机器人已经真实驶出的持有前缀。
/// 释放格回到TRAF公共池，不授予任何后车；准入仍由下一拍正常调度完成。
/// </summary>
public sealed class PostPhysicalPrefixReleaseTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      IPostPhysicalPrefixReleaseObserver,
      ITrafficPolicyCheckpoint
{
    private readonly ITrafficPolicy _inner;
    private readonly IReadOnlySet<GridPosition>? _zoneCells;
    private readonly bool _zoneCellsAreExcluded;
    private readonly bool _requireNoWaitEdges;

    public PostPhysicalPrefixReleaseTrafficPolicy(
        ITrafficPolicy inner,
        IReadOnlySet<GridPosition>? zoneCells = null,
        bool zoneCellsAreExcluded = false,
        bool requireNoWaitEdges = true)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _zoneCells = zoneCells;
        _zoneCellsAreExcluded = zoneCellsAreExcluded;
        _requireNoWaitEdges = requireNoWaitEdges;
    }

    public string PolicyId =>
        $"{nameof(PostPhysicalPrefixReleaseTrafficPolicy)}" +
        $"({(_inner as ITrafficPolicyIdentity)?.PolicyId ?? _inner.GetType().Name})";

    public GridReservationTable Table => _inner.Table;
    public int HoldingCount => _inner.HoldingCount;
    public long Revision => _inner.Revision;
    public long ReleasedPrefixCount { get; private set; }
    public long ReleasedCellCount { get; private set; }
    public string? LastOutcome { get; private set; }

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment) =>
        _inner.TryReserve(robotId, segment);

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation) =>
        _inner.TryReserve(robotId, segment, recordWaitRelation);

    public void ObservePhysicalPositions(
        IReadOnlyList<TrafficBatchObservedRobot> robots,
        Func<string, GridPosition, bool> isNeededByOtherActiveRoute)
    {
        ArgumentNullException.ThrowIfNull(robots);
        ArgumentNullException.ThrowIfNull(
            isNeededByOtherActiveRoute);
        if (_inner is not IObservedPrefixReleaseTrafficPolicy transaction)
        {
            LastOutcome = "prefix-release-inner-unsupported";
            return;
        }
        IReadOnlyDictionary<string, IReadOnlyList<string>> waitFor =
            _inner.GetWaitForEdgesCopy();
        foreach (TrafficBatchObservedRobot robot in robots)
        {
            if (!robot.HasValidCell
                || !string.Equals(
                    robot.CurrentCellOwner,
                    robot.RobotId,
                    StringComparison.Ordinal)
                || (_requireNoWaitEdges
                    && (waitFor.ContainsKey(robot.RobotId)
                        || waitFor.Any(pair =>
                            pair.Value.Contains(
                                robot.RobotId,
                                StringComparer.Ordinal)))))
            {
                continue;
            }
            IReadOnlyList<GridPosition> held =
                _inner.GetHeldCellsCopy(robot.RobotId);
            int observedIndex = -1;
            for (int index = 0; index < held.Count; index++)
            {
                if (held[index] == robot.CurrentCell)
                {
                    observedIndex = index;
                    break;
                }
            }
            if (observedIndex <= 0
                || (_zoneCells is not null
                    && _zoneCells.Contains(held[0])
                        == _zoneCellsAreExcluded)
                || (_zoneCells is not null
                    && _zoneCellsAreExcluded
                    && (IsNearProtected(held[0])
                        || IsNearProtected(robot.CurrentCell)))
                || isNeededByOtherActiveRoute(
                    robot.RobotId,
                    held[0]))
            {
                continue;
            }
            TrafficObservedPrefixReleaseResult result =
                transaction.TryReleaseObservedPrefix(
                    robot.RobotId,
                    robot.CurrentCell);
            if (!result.Released)
            {
                continue;
            }
            ReleasedPrefixCount++;
            ReleasedCellCount += result.ReleasedCells;
            LastOutcome = "post-physical-prefix-released";
        }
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
                "物理前缀释放内层策略不支持检查点。");

    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        if (_inner is not ITrafficPolicyCheckpoint inner)
        {
            throw new InvalidOperationException(
                "物理前缀释放内层策略不支持检查点恢复。");
        }
        inner.RestoreCheckpoint(checkpoint);
        ReleasedPrefixCount = 0;
        ReleasedCellCount = 0;
        LastOutcome = null;
    }

    public void Reset()
    {
        _inner.Reset();
        ReleasedPrefixCount = 0;
        ReleasedCellCount = 0;
        LastOutcome = null;
    }

    private bool IsNearProtected(GridPosition cell)
    {
        for (int rowOffset = -1; rowOffset <= 1; rowOffset++)
        {
            for (int columnOffset = -1;
                 columnOffset <= 1;
                 columnOffset++)
            {
                if (_zoneCells!.Contains(new GridPosition(
                        cell.Row + rowOffset,
                        cell.Column + columnOffset)))
                {
                    return true;
                }
            }
        }
        return false;
    }
}
