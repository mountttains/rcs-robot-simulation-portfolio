using RobotSim.Core.Map;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>一段同向连续路径及其预约范围。</summary>
public sealed record ExecutionSegmentPlan(
    int StartIndex,
    int EndIndex,
    IReadOnlyList<GridPosition> Cells)
{
    public GridPosition DestinationCell => Cells[^1];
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
        int reservationWindowCells = 0);

    ExecutionCommandPlan PlanNextCommand(
        GridMap map,
        Pose2D pose,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex);
}

/// <summary>
/// 当前默认执行规划：同向连续格合段，先转向、后整段位移。
/// </summary>
public sealed class DefaultPathExecutionPlanner : IPathExecutionPlanner
{
    private const double TurnToleranceDegrees = 1.0;

    public ExecutionSegmentPlan PlanSegment(
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int reservationWindowCells = 0)
    {
        ArgumentNullException.ThrowIfNull(route);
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
        int end = reservationWindowCells > 0
            ? Math.Min(fullEnd, startIndex + reservationWindowCells)
            : fullEnd;

        var cells = new GridPosition[end - startIndex + 1];
        for (int i = startIndex; i <= end; i++)
        {
            cells[i - startIndex] = route[i];
        }

        return new ExecutionSegmentPlan(
            startIndex,
            end,
            Array.AsReadOnly(cells));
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

        GridPosition targetCell = route[endIndex];
        WorldPosition target = map.GetCellCenter(targetCell);

        // 方向取路径相邻格心差，而非当前位置到段末连线，避免格内偏移放大成横向漂移。
        double desired;
        if (endIndex > startIndex && startIndex + 1 < route.Count)
        {
            WorldPosition from = map.GetCellCenter(route[startIndex]);
            WorldPosition to = map.GetCellCenter(route[startIndex + 1]);
            desired = Math.Atan2(
                to.YMeters - from.YMeters,
                to.XMeters - from.XMeters);
        }
        else
        {
            desired = Math.Atan2(
                target.YMeters - pose.YMeters,
                target.XMeters - pose.XMeters);
        }

        double turnDegrees =
            Pose2D.ShortestDeltaRadians(pose.ThetaRadians, desired) * 180.0 / Math.PI;
        if (Math.Abs(turnDegrees) > TurnToleranceDegrees)
        {
            return new ExecutionCommandPlan(
                new RobotCommand.Turn(turnDegrees),
                NeedsTurn: true,
                SegmentMoving: false);
        }

        (double dirX, double dirY) = pose.Direction;
        double offsetX = target.XMeters - pose.XMeters;
        double offsetY = target.YMeters - pose.YMeters;
        double distance = Math.Max(0.0, (offsetX * dirX) + (offsetY * dirY));

        return new ExecutionCommandPlan(
            new RobotCommand.Move(distance),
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
}
