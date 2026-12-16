using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>一段同向连续执行路径及其预约范围。</summary>
/// <param name="StartIndex">本段在当前活动路径中的起始索引。</param>
/// <param name="EndIndex">本条移动指令的终点索引。</param>
/// <param name="Cells">本次原子申请的路径格，可越过执行终点以覆盖保护区。</param>
/// <param name="ReservationEndIndex">本次预约的终点索引；-1 表示与执行终点相同。</param>
public sealed record ExecutionSegmentPlan(
    int StartIndex,
    int EndIndex,
    IReadOnlyList<GridPosition> Cells,
    int ReservationEndIndex = -1)
{
    public int EffectiveReservationEndIndex =>
        ReservationEndIndex >= 0 ? ReservationEndIndex : EndIndex;

    public GridPosition DestinationCell =>
        Cells[EndIndex - StartIndex];

    public GridPosition ReservationDestinationCell => Cells[^1];
}

/// <summary>
/// 下一执行动作的纯规划结果。
/// </summary>
/// <param name="Command">转向或位移指令。</param>
/// <param name="NeedsTurn">下发后等待转向完成，后续 tick 再发位移。</param>
/// <param name="SegmentMoving">下发后整段位移正在执行。</param>
public readonly record struct ExecutionCommandPlan(
    RobotCommand Command,
    bool NeedsTurn,
    bool SegmentMoving);

/// <summary>
/// 路径执行规划端口：只把既定路径和当前位姿映射为段/动作，不申请预约、不修改实体。
/// </summary>
public interface IPathExecutionPlanner
{
    ExecutionSegmentPlan PlanSegment(
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int reservationWindowCells = 0,
        IReadOnlySet<GridPosition>? protectedCells = null,
        int maxReservationCells = 0,
        IReadOnlySet<GridPosition>? retainedReservationCells = null,
        int maxExecutionCells = 0);

    ExecutionCommandPlan PlanNextCommand(
        GridMap map,
        Pose2D pose,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex);
}

/// <summary>路径执行规划实现的可选稳定身份。</summary>
public interface IPathExecutionPlannerIdentity : IPolicyIdentity
{
}

/// <summary>
/// 当前默认执行规划：同向连续格合段，先转向、后整段位移。
/// 启用滚动预约时，普通走廊按窗口续约，转弯和路口保护区一次整块预约。
/// </summary>
public sealed class DefaultPathExecutionPlanner
    : IPathExecutionPlanner,
      IPathExecutionPlannerIdentity
{
    private const double TurnToleranceDegrees = 1.0;

    public string PolicyId => nameof(DefaultPathExecutionPlanner);

    public ExecutionSegmentPlan PlanSegment(
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int reservationWindowCells = 0,
        IReadOnlySet<GridPosition>? protectedCells = null,
        int maxReservationCells = 0,
        IReadOnlySet<GridPosition>? retainedReservationCells = null,
        int maxExecutionCells = 0)
    {
        ArgumentNullException.ThrowIfNull(route);
        if (reservationWindowCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reservationWindowCells));
        }

        if (maxReservationCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxReservationCells),
                maxReservationCells,
                "单次预约格数上限不能为负；0 表示不限制。");
        }
        if (maxExecutionCells < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxExecutionCells),
                maxExecutionCells,
                "执行段格数上限不能为负；0 表示不限制。");
        }

        if (route.Count == 0)
        {
            throw new ArgumentException("路径不能为空。", nameof(route));
        }

        if (startIndex < 0 || startIndex >= route.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(startIndex),
                startIndex,
                $"路径索引必须在 0..{route.Count - 1} 内。");
        }

        int fullEnd = FindStraightSegmentEnd(route, startIndex);
        int requestedEnd = reservationWindowCells > 0
            ? reservationWindowCells >= fullEnd - startIndex
                ? fullEnd
                : startIndex + reservationWindowCells
            : fullEnd;
        if (maxReservationCells > 0)
        {
            requestedEnd = Math.Min(
                requestedEnd,
                startIndex + maxReservationCells - 1);
        }

        int reservationEnd = requestedEnd;

        // 未设置硬上限时，保护区不能只拿一半：申请跨入保护区时，把入口、控制点和出口一次锁全。
        // 执行终点仍停在不跨转角的完整直段末尾，避免把一条 Move 指令穿过转角。
        if (reservationWindowCells > 0)
        {
            foreach ((int zoneStart, int zoneEnd) in
                     FindProtectedIntervals(route, protectedCells))
            {
                if (reservationEnd >= zoneStart && startIndex <= zoneEnd)
                {
                    reservationEnd = Math.Max(reservationEnd, zoneEnd);
                }
            }
        }

        // 上限是实验用硬边界：连续保护区超过上限时在本拍申请处截断，
        // 下一段仍须重新申请。逐格独占预约继续保证同格安全，但截断段
        // 不再承诺“整个连续保护区一次原子锁定”。
        if (maxReservationCells > 0)
        {
            reservationEnd = Math.Min(
                reservationEnd,
                startIndex + maxReservationCells - 1);
        }

        // 强制保留格来自真实 TRAF 事务与调度契约，例如已获准进入瓶颈的车辆
        // 必须持续持有到出口。它不是可选的保护区扩边，滚动窗口的硬上限不能
        // 在两拍之间把它裁掉；申请仍是从当前位置到该格的连续路径。
        if (retainedReservationCells is { Count: > 0 })
        {
            for (int index = startIndex;
                 index < route.Count;
                 index++)
            {
                if (retainedReservationCells.Contains(route[index]))
                {
                    reservationEnd = Math.Max(
                        reservationEnd,
                        index);
                    break;
                }
            }
        }

        int end = Math.Min(fullEnd, reservationEnd);
        if (maxExecutionCells > 0)
        {
            end = Math.Min(
                end,
                startIndex + maxExecutionCells - 1);
        }

        var cells = new GridPosition[reservationEnd - startIndex + 1];
        for (int i = startIndex; i <= reservationEnd; i++)
        {
            cells[i - startIndex] = route[i];
        }

        return new ExecutionSegmentPlan(
            startIndex,
            end,
            Array.AsReadOnly(cells),
            reservationEnd);
    }

    public ExecutionCommandPlan PlanNextCommand(
        GridMap map,
        Pose2D pose,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(route);
        if (route.Count == 0)
        {
            throw new ArgumentException("路径不能为空。", nameof(route));
        }

        if (startIndex < 0 || startIndex >= route.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(startIndex));
        }

        if (endIndex < startIndex || endIndex >= route.Count)
        {
            throw new ArgumentOutOfRangeException(nameof(endIndex));
        }

        PlannedCommand command = RouteCommandBuilder.PlanSegmentAction(
            map,
            pose,
            route,
            startIndex,
            endIndex,
            TurnToleranceDegrees);
        if (command.Command is RobotCommand.Turn)
        {
            return new ExecutionCommandPlan(
                command.Command,
                NeedsTurn: true,
                SegmentMoving: false);
        }

        return new ExecutionCommandPlan(
            command.Command,
            NeedsTurn: false,
            SegmentMoving: true);
    }

    private static int FindStraightSegmentEnd(
        IReadOnlyList<GridPosition> route,
        int startIndex)
    {
        if (startIndex >= route.Count - 1)
        {
            return Math.Max(startIndex, route.Count - 1);
        }

        int end = startIndex + 1;
        if (end >= route.Count)
        {
            return Math.Max(startIndex, route.Count - 1);
        }

        int rowDelta = route[end].Row - route[startIndex].Row;
        int columnDelta = route[end].Column - route[startIndex].Column;

        while (end + 1 < route.Count)
        {
            int nextRowDelta = route[end + 1].Row - route[end].Row;
            int nextColumnDelta = route[end + 1].Column - route[end].Column;

            if (nextRowDelta != rowDelta || nextColumnDelta != columnDelta)
            {
                break;
            }

            end++;
        }

        return end;
    }

    /// <summary>
    /// 将转弯控制点及路口控制点扩展为“入口 + 控制点 + 出口”的连续保护区。
    /// </summary>
    private static IReadOnlyList<(int Start, int End)> FindProtectedIntervals(
        IReadOnlyList<GridPosition> route,
        IReadOnlySet<GridPosition>? protectedCells)
    {
        var centers = new HashSet<int>();
        for (int index = 1; index < route.Count - 1; index++)
        {
            int incomingRow =
                Math.Sign(route[index].Row - route[index - 1].Row);
            int incomingColumn =
                Math.Sign(route[index].Column - route[index - 1].Column);
            int outgoingRow =
                Math.Sign(route[index + 1].Row - route[index].Row);
            int outgoingColumn =
                Math.Sign(route[index + 1].Column - route[index].Column);
            if (incomingRow != outgoingRow ||
                incomingColumn != outgoingColumn)
            {
                centers.Add(index);
            }
        }

        if (protectedCells is not null)
        {
            for (int index = 0; index < route.Count; index++)
            {
                if (protectedCells.Contains(route[index]))
                {
                    centers.Add(index);
                }
            }
        }

        var intervals = new List<(int Start, int End)>();
        foreach (int center in centers.Order())
        {
            int start = Math.Max(0, center - 1);
            int end = Math.Min(route.Count - 1, center + 1);
            if (intervals.Count > 0 &&
                start <= intervals[^1].End + 1)
            {
                intervals[^1] = (
                    intervals[^1].Start,
                    Math.Max(intervals[^1].End, end));
            }
            else
            {
                intervals.Add((start, end));
            }
        }

        return intervals;
    }
}
