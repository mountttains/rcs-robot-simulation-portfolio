using RobotSim.Core.Map;

namespace RobotSim.Core.Simulation;

/// <summary>一次滚动预约请求的有效窗口格数与总格数上限。</summary>
public readonly record struct RollingReservationWindow(
    int WindowCells,
    int MaxReservationCells,
    int ExecutionCells = 0);

/// <summary>
/// 固定直道自适应预约窗口：以制动距离加缓冲为需求，但只在同一条固定车道的
/// 直线连续段内延伸，遇到转弯或受保护控制资源立即截止。
/// </summary>
public static class AdaptiveReservationWindowPolicy
{
    public static RollingReservationWindow Resolve(
        bool enabled,
        int baseWindowCells,
        int baseMaxReservationCells,
        int adaptiveMaxReservationCells,
        int bufferCells,
        double speedMps,
        double accelerationMps2,
        double cellSizeMeters,
        IReadOnlyList<GridPosition>? route,
        int startIndex,
        IReadOnlySet<GridPosition>? protectedCells,
        MapTrafficLayout? fixedLaneLayout)
    {
        if (baseWindowCells <= 0)
        {
            return new RollingReservationWindow(
                baseWindowCells,
                baseMaxReservationCells);
        }
        int baseTotalCap = baseMaxReservationCells > 0
            ? baseMaxReservationCells
            : baseWindowCells + 1;
        if (!enabled
            || route is not { Count: > 1 }
            || startIndex < 0
            || startIndex >= route.Count - 1
            || fixedLaneLayout is null
            || !(speedMps >= 0.0)
            || !(accelerationMps2 > 0.0)
            || !(cellSizeMeters > 0.0))
        {
            return new RollingReservationWindow(
                baseWindowCells,
                baseMaxReservationCells);
        }

        double brakingMeters =
            speedMps * speedMps /
            (2.0 * accelerationMps2);
        int brakingCells = brakingMeters <= 0.0
            ? 0
            : (int)Math.Ceiling(
                brakingMeters / cellSizeMeters);
        int desiredSteps = Math.Max(
            baseWindowCells,
            brakingCells + bufferCells);
        int totalCap = Math.Max(
            baseTotalCap,
            adaptiveMaxReservationCells);
        int maxSteps = Math.Max(
            baseWindowCells,
            totalCap - 1);
        int fixedLaneSteps = CountFixedStraightSteps(
            route,
            startIndex,
            protectedCells,
            fixedLaneLayout);
        int availableSteps = Math.Min(
            maxSteps,
            fixedLaneSteps);
        int selectedSteps = availableSteps <= baseWindowCells
            ? baseWindowCells
            : Math.Min(desiredSteps, availableSteps);
        return new RollingReservationWindow(
            selectedSteps,
            totalCap);
    }

    private static int CountFixedStraightSteps(
        IReadOnlyList<GridPosition> route,
        int startIndex,
        IReadOnlySet<GridPosition>? protectedCells,
        MapTrafficLayout layout)
    {
        int directionRow =
            route[startIndex + 1].Row - route[startIndex].Row;
        int directionColumn =
            route[startIndex + 1].Column - route[startIndex].Column;
        string? laneId = null;
        int steps = 0;
        for (int index = startIndex + 1;
             index < route.Count;
             index++)
        {
            GridPosition from = route[index - 1];
            GridPosition to = route[index];
            if (to.Row - from.Row != directionRow
                || to.Column - from.Column != directionColumn
                || protectedCells?.Contains(to) == true
                || !layout.TryGetLaneForTransition(
                    from,
                    to,
                    out FixedTrafficLane? lane)
                || lane is null)
            {
                break;
            }
            if (laneId is null)
            {
                laneId = lane.LaneId;
            }
            else if (!string.Equals(
                         laneId,
                         lane.LaneId,
                         StringComparison.Ordinal))
            {
                break;
            }
            steps++;
        }
        return steps;
    }
}
