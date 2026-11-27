using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 多车容量与大规模车队的基线行为。
/// </summary>
/// <remarks>
/// 默认车数改为 20 之后，「场地放得下吗」变成一个必须先证明的前提：
/// 放不下时构造会抛异常，而如果只有某一个场地放不下，用户只会在切到那个场地时才发现。
/// </remarks>
public sealed class FleetCapacityTests
{
    private const double StepSeconds = 0.05;

    /// <summary>
    /// 20 台车在四个内置场地上都能放下，且互不叠格。
    /// </summary>
    [Fact]
    public void TwentyRobots_FitOnEveryBuiltInVenue()
    {
        const int robotCount = 20;

        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            GridMap map = venue.Map;
            var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

            // 复刻 SortingScenario 的起始格策略：待命格优先，其后按到最近待命格的曼哈顿距离。
            GridPosition[] standby = venue.StandbyCells.ToArray();
            var used = new HashSet<GridPosition>();

            for (int i = 0; i < robotCount; i++)
            {
                GridPosition? cell = PickCell(map, fleet, standalone: standby, used);

                Assert.True(cell.HasValue, $"场地 {venue.Id} 放不下第 {i + 1} 台车。");

                used.Add(cell!.Value);

                WorldPosition center = map.GetCellCenter(cell.Value);
                fleet.AddRobot(new AgvRobot(
                    $"R{i + 1:00}", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
            }

            Assert.Equal(robotCount, fleet.Robots.Count);

            // 开局不允许叠格：AddRobot 现在起始格被占会抛异常，所以这里再核一次总数。
            Assert.Equal(robotCount, fleet.Traffic.Table.OccupiedCount);
        }
    }

    private static GridPosition? PickCell(
        GridMap map,
        FleetSimulation fleet,
        GridPosition[] standalone,
        HashSet<GridPosition> used)
    {
        foreach (GridPosition cell in standalone)
        {
            if (map.IsWalkable(cell) && !fleet.IsCellOccupied(cell) && !used.Contains(cell))
            {
                return cell;
            }
        }

        GridPosition? best = null;
        int bestDistance = int.MaxValue;

        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);

                if (!map.IsWalkable(cell) || fleet.IsCellOccupied(cell) || used.Contains(cell))
                {
                    continue;
                }

                int distance = standalone.Length == 0
                    ? Math.Abs(row - (map.Rows / 2)) + Math.Abs(column - (map.Columns / 2))
                    : standalone.Min(s => Math.Abs(row - s.Row) + Math.Abs(column - s.Column));

                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    best = cell;
                }
            }
        }

        return best;
    }

    /// <summary>
    /// 20 台车静止时不会互相踩格，也不会在推进中产生同格。
    /// </summary>
    /// <remarks>
    /// 大规模车队下最容易暴露的缺陷是「同 tick 双车抢占同一格」——
    /// 两台车时几乎撞不上，二十台时几乎必然撞上。
    /// </remarks>
    [Fact]
    public void TwentyRobots_DoNotShareCellsWhileIdle()
    {
        const int robotCount = 20;
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        int placed = 0;
        for (int row = 0; row < map.Rows && placed < robotCount; row++)
        {
            for (int column = 0; column < map.Columns && placed < robotCount; column++)
            {
                var cell = new GridPosition(row, column);

                if (!map.IsWalkable(cell) || fleet.IsCellOccupied(cell))
                {
                    continue;
                }

                WorldPosition center = map.GetCellCenter(cell);
                fleet.AddRobot(new AgvRobot(
                    $"R{placed + 1:00}", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));

                placed++;
            }
        }

        for (int tick = 0; tick < 200; tick++)
        {
            fleet.Step();

            var seen = new HashSet<GridPosition>();
            foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
            {
                Assert.True(seen.Add(robot.Cell), $"tick {tick}：{robot.RobotId} 与其他车同处 {robot.Cell}。");
            }
        }
    }
}
