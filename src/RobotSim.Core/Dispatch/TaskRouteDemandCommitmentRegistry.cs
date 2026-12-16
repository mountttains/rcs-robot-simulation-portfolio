using RobotSim.Core.Map;

namespace RobotSim.Core.Dispatch;

/// <summary>
/// TASK/PLAN在派发前提交的待分发任务路线需求。Fleet只读取它保护可回收格，
/// 不据此授予空间所有权。
/// </summary>
public sealed class TaskRouteDemandCommitmentRegistry
{
    private HashSet<GridPosition> _cells = new();

    public bool IsComplete { get; private set; }
    public long ValidThroughTick { get; private set; } = -1;
    public int PendingTaskCount { get; private set; }
    public int PlannedRouteCount { get; private set; }
    public IReadOnlySet<GridPosition> Cells => _cells;

    public void Replace(
        IEnumerable<GridPosition> cells,
        int pendingTaskCount,
        int plannedRouteCount,
        bool isComplete,
        long validThroughTick)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (pendingTaskCount < 0
            || plannedRouteCount < 0
            || validThroughTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(validThroughTick));
        }
        _cells = cells.ToHashSet();
        PendingTaskCount = pendingTaskCount;
        PlannedRouteCount = plannedRouteCount;
        IsComplete = isComplete;
        ValidThroughTick = validThroughTick;
    }

    public void Invalidate()
    {
        _cells.Clear();
        PendingTaskCount = 0;
        PlannedRouteCount = 0;
        IsComplete = false;
        ValidThroughTick = -1;
    }

    public bool IsUsableAt(long tick) =>
        IsComplete && tick <= ValidThroughTick;
}
