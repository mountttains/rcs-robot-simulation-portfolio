using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Pathfinding;

/// <summary>一条待下发的机器人指令，附带它执行完之后的预期位姿。</summary>
/// <param name="Command">要下发的指令。</param>
/// <param name="ExpectedPoseAfter">执行完这条指令后机器人应处的位姿，用于核对执行结果。</param>
/// <param name="Description">人类可读描述，用于事件流。</param>
public readonly record struct PlannedCommand(
    RobotCommand Command,
    Pose2D ExpectedPoseAfter,
    string Description);

/// <summary>
/// 把网格路径折线拆成「移动 + 转向」的指令序列。
/// </summary>
/// <remarks>
/// <para>
/// 这一层存在的理由：真机只认位移与角度，不认「走到第 5 行第 8 列」。
/// 路径必须由调度层拆成一条条原语，机器人才能执行。
/// </para>
/// <para>
/// **为什么按格拆而不是整条直线一次下发**：真机有位置误差，长距离直连会让
/// 误差累积；更要紧的是本设计里每一格都要经过交通预约才能进入，
/// 若整段一次性下发，预约就失去意义——那正是多机碰撞的根源。
/// 因此默认 `metersPerCommand` 等于单格边长，即「逐格下发」。
/// </para>
/// <para>
/// 转向一律按最短方向折算成度数差，与真机「转多少度」的协议一致。
/// </para>
/// </remarks>
public static class RouteCommandBuilder
{
    /// <summary>
    /// 把网格路径拆成指令序列。路径首格视为当前所在格，从第二格开始产生移动指令。
    /// </summary>
    /// <param name="map">地图，用于取得格中心坐标与单格尺寸。</param>
    /// <param name="startPose">机器人当前位姿。</param>
    /// <param name="path">网格路径，必须四邻接且不含障碍。</param>
    /// <exception cref="ArgumentException">路径为空或不是四邻接。</exception>
    public static IReadOnlyList<PlannedCommand> Build(
        GridMap map,
        Pose2D startPose,
        IReadOnlyList<GridPosition> path)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(path);

        if (path.Count == 0)
        {
            throw new ArgumentException("路径不能为空。", nameof(path));
        }

        var commands = new List<PlannedCommand>();
        Pose2D pose = startPose;

        for (int i = 1; i < path.Count; i++)
        {
            GridPosition from = path[i - 1];
            GridPosition to = path[i];

            if (!IsFourNeighbor(from, to))
            {
                throw new ArgumentException(
                    $"路径在 {from} 与 {to} 之间不是四邻接，无法拆成直线指令。", nameof(path));
            }

            WorldPosition targetCenter = map.GetCellCenter(to);

            // 从当前位姿指向目标格心的方向角。第一段可能与路径方向不一致
            // （机器人初始朝向任意），因此先转向再前进。
            double desiredRadians = Math.Atan2(
                targetCenter.YMeters - pose.YMeters,
                targetCenter.XMeters - pose.XMeters);

            double turnDegrees = ToShortestDegrees(pose.ThetaRadians, desiredRadians);
            if (Math.Abs(turnDegrees) > 1e-6)
            {
                pose = pose with { ThetaRadians = Pose2D.NormalizeRadians(desiredRadians) };
                commands.Add(new PlannedCommand(
                    new RobotCommand.Turn(turnDegrees),
                    pose,
                    $"转向 {turnDegrees:0.#}°"));
            }

            double distance = Math.Sqrt(
                Math.Pow(targetCenter.XMeters - pose.XMeters, 2) +
                Math.Pow(targetCenter.YMeters - pose.YMeters, 2));

            if (distance > 1e-9)
            {
                pose = pose.Advance(distance);
                commands.Add(new PlannedCommand(
                    new RobotCommand.Move(distance),
                    pose,
                    $"前进 {distance:0.##} m → ({to.Row},{to.Column})"));
            }
        }

        return commands;
    }

    /// <summary>
    /// 为同向路径段规划下一步动作。生产执行与逐格诊断共用同一几何计算。
    /// </summary>
    internal static PlannedCommand PlanSegmentAction(
        GridMap map,
        Pose2D pose,
        IReadOnlyList<GridPosition> route,
        int startIndex,
        int endIndex,
        double turnToleranceDegrees)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(route);
        if (!double.IsFinite(turnToleranceDegrees)
            || turnToleranceDegrees < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(turnToleranceDegrees));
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
        double desired = endIndex > startIndex
            && startIndex + 1 < route.Count
            ? DesiredDirection(map, route[startIndex], route[startIndex + 1])
            : Math.Atan2(
                target.YMeters - pose.YMeters,
                target.XMeters - pose.XMeters);
        double turnDegrees = ToShortestDegrees(
            pose.ThetaRadians,
            desired);
        if (Math.Abs(turnDegrees) > turnToleranceDegrees)
        {
            Pose2D turned = pose with
            {
                ThetaRadians = Pose2D.NormalizeRadians(desired),
            };
            return new PlannedCommand(
                new RobotCommand.Turn(turnDegrees),
                turned,
                $"转向 {turnDegrees:0.#}°");
        }

        (double dirX, double dirY) = pose.Direction;
        double offsetX = target.XMeters - pose.XMeters;
        double offsetY = target.YMeters - pose.YMeters;
        double distance = Math.Max(
            0.0,
            (offsetX * dirX) + (offsetY * dirY));
        return new PlannedCommand(
            new RobotCommand.Move(distance),
            pose.Advance(distance),
            $"前进 {distance:0.###} m → ({targetCell.Row},{targetCell.Column})");
    }

    /// <summary>
    /// 从当前朝向转到目标朝向所需的最短转角（度），正值为顺时针。
    /// </summary>
    public static double ToShortestDegrees(double fromRadians, double toRadians) =>
        Pose2D.ShortestDeltaRadians(fromRadians, toRadians) * 180.0 / Math.PI;

    private static bool IsFourNeighbor(GridPosition a, GridPosition b) =>
        Math.Abs((long)a.Row - b.Row) +
        Math.Abs((long)a.Column - b.Column) == 1;

    private static double DesiredDirection(
        GridMap map,
        GridPosition fromCell,
        GridPosition toCell)
    {
        WorldPosition from = map.GetCellCenter(fromCell);
        WorldPosition to = map.GetCellCenter(toCell);
        return Math.Atan2(
            to.YMeters - from.YMeters,
            to.XMeters - from.XMeters);
    }
}
