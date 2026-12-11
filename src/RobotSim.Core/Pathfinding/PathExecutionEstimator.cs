using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// 把格路径转换为理想执行时间估计：每次转向停车，随后按梯形/三角形速度曲线直行。
/// </summary>
/// <remarks>
/// 用于路径代价观测和事件重规划中的等待/绕行时间比较。估计从格心开始，
/// 尚不考虑机器人起步时偏离格心的额外回中距离；该信息需要后续把完整 Pose 纳入规划请求。
/// </remarks>
internal static class PathExecutionEstimator
{
    public static double? Estimate(
        GridMap map,
        IReadOnlyList<GridPosition> path,
        double? initialHeadingRadians,
        PathMotionParameters? motion)
    {
        if (motion is not { } parameters ||
            path.Count <= 1 ||
            !(parameters.MaxSpeedMps > 0.0) || !double.IsFinite(parameters.MaxSpeedMps) ||
            !(parameters.AccelerationMps2 > 0.0) || !double.IsFinite(parameters.AccelerationMps2) ||
            !(parameters.AngularSpeedDegPerSec > 0.0) || !double.IsFinite(parameters.AngularSpeedDegPerSec))
        {
            return null;
        }

        int firstDirection = GridNeighbors.TryGetDirection(path[0], path[1], out int direction)
            ? direction
            : GridNeighbors.NoDirection;

        double turnRadians = InitialTurnRadians(initialHeadingRadians, firstDirection);
        double moveSeconds = 0.0;
        int segmentCells = 1;

        for (int i = 2; i < path.Count; i++)
        {
            if (!GridNeighbors.TryGetDirection(path[i - 1], path[i], out int currentDirection))
            {
                return null;
            }

            if (currentDirection == firstDirection)
            {
                segmentCells++;
                continue;
            }

            moveSeconds += TrapezoidSeconds(
                segmentCells * map.CellSizeMeters,
                parameters.MaxSpeedMps,
                parameters.AccelerationMps2);
            turnRadians += Math.PI / 2.0;
            firstDirection = currentDirection;
            segmentCells = 1;
        }

        moveSeconds += TrapezoidSeconds(
            segmentCells * map.CellSizeMeters,
            parameters.MaxSpeedMps,
            parameters.AccelerationMps2);

        if (!double.IsFinite(moveSeconds))
        {
            return null;
        }

        double turnSeconds =
            turnRadians / (parameters.AngularSpeedDegPerSec * Math.PI / 180.0);
        double totalSeconds = moveSeconds + turnSeconds;

        return double.IsFinite(totalSeconds) && totalSeconds >= 0.0
            ? totalSeconds
            : null;
    }

    private static double InitialTurnRadians(double? headingRadians, int firstDirection)
    {
        if (firstDirection == GridNeighbors.NoDirection)
        {
            return 0.0;
        }

        double desired = DirectionRadians(firstDirection);
        if (headingRadians is not { } heading || !double.IsFinite(heading))
        {
            // 请求未提供朝向时不凭空增加首段转角；只有调用方明确提供朝向才可估计。
            return 0.0;
        }

        double delta = heading - desired;
        delta = Math.IEEERemainder(delta, Math.PI * 2.0);
        return Math.Abs(delta);
    }

    private static double DirectionRadians(int direction) => direction switch
    {
        0 => -Math.PI / 2.0,
        1 => 0.0,
        2 => Math.PI / 2.0,
        3 => Math.PI,
        _ => 0.0,
    };

    private static double TrapezoidSeconds(double distanceMeters, double maxSpeedMps, double accelerationMps2)
    {
        if (distanceMeters <= 0.0)
        {
            return 0.0;
        }

        double triangularPeak = Math.Sqrt(accelerationMps2 * distanceMeters);
        if (triangularPeak <= maxSpeedMps)
        {
            return 2.0 * triangularPeak / accelerationMps2;
        }

        double accelerationDistance = maxSpeedMps * maxSpeedMps / accelerationMps2;
        return
            (2.0 * maxSpeedMps / accelerationMps2) +
            (Math.Max(0.0, distanceMeters - accelerationDistance) / maxSpeedMps);
    }
}
