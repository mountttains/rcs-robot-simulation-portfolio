using RobotSim.Core.Map;

namespace RobotSim.Core.Simulation;

/// <summary>
/// EXEC 对一条已确认活动路径的不可变持有快照。
/// </summary>
/// <remarks>
/// 当前只接管活动路径本身；游标、当前段和段生命周期仍由
/// <c>FleetSimulation.RobotPlan</c> 临时承载，后续按行为等价判据逐步迁移。
/// 本类型不读取任务、不申请交通资源，也不下发机器人指令。
/// </remarks>
public sealed class PathExecutionState
{
    private IReadOnlyList<GridPosition>? _activePath;

    public IReadOnlyList<GridPosition>? ActivePath => _activePath;

    public bool HasActivePath => _activePath is { Count: > 0 };

    public int PathIndex { get; private set; }

    public bool NeedsTurn { get; private set; }

    public bool SegmentMoving { get; private set; }

    public int SegmentEndIndex { get; private set; }

    /// <summary>接收整条已确认路径并复制为只读快照。</summary>
    public void Accept(IReadOnlyList<GridPosition> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (path.Count == 0)
        {
            throw new ArgumentException("活动路径不能为空。", nameof(path));
        }

        _activePath = Array.AsReadOnly(path.ToArray());
        PathIndex = 0;
        ResetSegment();
    }

    /// <summary>取消、到达或重新规划前整体作废旧路径。</summary>
    public void Clear()
    {
        _activePath = null;
        PathIndex = 0;
        ResetSegment();
    }

    /// <summary>正常执行中只允许向前推进路径游标。</summary>
    public void AdvanceTo(int index)
    {
        ValidateCursorIndex(index);
        if (index < PathIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"游标不能从 {PathIndex} 自动后退到 {index}。");
        }

        PathIndex = index;
    }

    /// <summary>仅用于死锁退让等显式恢复动作，将游标退回到安全格。</summary>
    public void RewindTo(int index)
    {
        ValidateCursorIndex(index);
        if (index > PathIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"游标不能从 {PathIndex} 通过恢复动作前进到 {index}。");
        }

        PathIndex = index;
    }

    /// <summary>为下一同向段登记终点；此时尚未转向，也未下发位移。</summary>
    public void BeginSegment(int endIndex)
    {
        ValidateCursorIndex(endIndex);
        if (endIndex < PathIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endIndex),
                endIndex,
                "段终点不能位于当前游标之前。");
        }

        SegmentEndIndex = endIndex;
        NeedsTurn = false;
        SegmentMoving = false;
    }

    public void MarkTurning()
    {
        NeedsTurn = true;
        SegmentMoving = false;
    }

    public void CompleteTurn()
    {
        NeedsTurn = false;
    }

    public void MarkMoving()
    {
        NeedsTurn = false;
        SegmentMoving = true;
    }

    /// <summary>段位移完成后结算游标并清除本段生命周期。</summary>
    public void CompleteSegment()
    {
        if (!SegmentMoving)
        {
            throw new InvalidOperationException("当前没有正在执行的位移段。");
        }

        AdvanceTo(Math.Max(PathIndex, SegmentEndIndex));
        ResetSegment();
    }

    public void ResetSegment()
    {
        NeedsTurn = false;
        SegmentMoving = false;
        SegmentEndIndex = 0;
    }

    private void ValidateCursorIndex(int index)
    {
        IReadOnlyList<GridPosition> path =
            _activePath ?? throw new InvalidOperationException("没有活动路径。");
        if (index < 0 || index >= path.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"路径游标必须在 0..{path.Count - 1} 内。");
        }
    }
}
