using RobotSim.Core.Map;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 只在当前其他车辆活动路线均不需求的同向直道格上扩窗。基础窗口保持不变；
/// 第一个被其他路线需求、受保护或需要转向的格之前截止，不猜测未来任务。
/// </summary>
public static class DemandAwareReservationWindowPolicy
{
    public static RollingReservationWindow Resolve(
        bool enabled,
        int baseWindowCells,
        int baseMaxReservationCells,
        IReadOnlyList<GridPosition>? route,
        int startIndex,
        IReadOnlySet<GridPosition> protectedCells,
        IReadOnlySet<GridPosition> otherRouteDemand)
    {
        if (!enabled
            || baseWindowCells <= 0
            || route is not { Count: > 1 }
            || startIndex < 0
            || startIndex >= route.Count - 1)
        {
            return new RollingReservationWindow(
                baseWindowCells,
                baseMaxReservationCells);
        }

        int directionRow =
            route[startIndex + 1].Row - route[startIndex].Row;
        int directionColumn =
            route[startIndex + 1].Column - route[startIndex].Column;
        int extensionEnd = startIndex + baseWindowCells;
        for (int index = extensionEnd + 1;
             index < route.Count;
             index++)
        {
            GridPosition from = route[index - 1];
            GridPosition to = route[index];
            if (to.Row - from.Row != directionRow
                || to.Column - from.Column != directionColumn
                || protectedCells.Contains(to)
                || otherRouteDemand.Contains(to))
            {
                break;
            }
            extensionEnd = index;
        }

        if (extensionEnd <= startIndex + baseWindowCells)
        {
            return new RollingReservationWindow(
                baseWindowCells,
                baseMaxReservationCells);
        }

        int selectedSteps = extensionEnd - startIndex;
        return new RollingReservationWindow(
            selectedSteps,
            selectedSteps + 1);
    }
}
