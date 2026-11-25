using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 演示入口用的确定性场景数据。
/// </summary>
/// <remarks>
/// 存在的理由是让「演示」不依赖操作者即兴选点：同一个按钮在任意时刻按下，
/// 都应落到同一个已知可达、且能看清绕行过程的组合上。
/// 这里只放选取规则与常量，不驱动任何状态修改——命令仍由 UI 投递给仿真引擎。
/// </remarks>
public static class DemoScenarios
{
    /// <summary>
    /// 单机演示的固定起点。避开默认地图中部那道墙（第 15 行），
    /// 否则机器人开局就站在障碍格上，任何规划都会因「起点在障碍上」被拒。
    /// </summary>
    public static readonly GridPosition DefaultStartCell = new(20, 15);

    /// <summary>单机演示的固定初始朝向。</summary>
    public const Heading DefaultHeading = Heading.North;

    /// <summary>
    /// 从当前格出发，挑选「路径代价最大且可达」的角点作为演示目的地。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 演示要看得见绕行，就必须跨过整张图；但固定写死一个目标格会在机器人已经站到
    /// 那一格时退化成零长度路径，演示看起来像坏了。因此按「最远的角」动态挑选。
    /// </para>
    /// <para>
    /// 只试四个角点而不是全图暴力比较：四个候选已经足以覆盖「跨障碍、
    /// 走最长走廊」的展示需求，代价是四次规划而不是九百次，
    /// 且完全复用生产寻路器，不另写一套距离场。
    /// </para>
    /// </remarks>
    /// <returns>最远的可达角点；四个角全部不可达或都在当前格时返回 null。</returns>
    public static GridPosition? PickFarthestCornerGoal(
        GridMap map,
        GridPosition from,
        PathfindingAlgorithm algorithm = PathfindingAlgorithm.AStar)
    {
        ArgumentNullException.ThrowIfNull(map);

        const int inset = 2;
        int lastRow = map.Rows - 1 - inset;
        int lastColumn = map.Columns - 1 - inset;

        if (lastRow <= inset || lastColumn <= inset)
        {
            // 地图太小，没有可用的内缩角点。
            return null;
        }

        GridPosition[] corners =
        [
            new(inset, inset),
            new(inset, lastColumn),
            new(lastRow, inset),
            new(lastRow, lastColumn),
        ];

        GridPosition? best = null;
        double bestCost = double.NegativeInfinity;

        foreach (GridPosition corner in corners)
        {
            if (corner == from || !map.IsWalkable(corner))
            {
                continue;
            }

            PathResult result = Pathfinder.FindPath(map, from, corner, algorithm);
            if (!result.Success)
            {
                continue;
            }

            if (result.Cost > bestCost)
            {
                bestCost = result.Cost;
                best = corner;
            }
        }

        return best;
    }
}
