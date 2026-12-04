using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>可选的最短路径算法。</summary>
public enum PathfindingAlgorithm
{
    /// <summary>按 g 排序，作为基准与裁判。</summary>
    Dijkstra = 0,

    /// <summary>按 g+h 排序，作为与 Dijkstra 同契约比较的候选实现，不是永久选型。</summary>
    AStar = 1,
}

/// <summary>同一起终点下两种算法的结果对照。课题 5 的验证实验直接消费这个记录。</summary>
public sealed record PathComparison(
    PathResult Dijkstra,
    PathResult AStar)
{
    /// <summary>两者路径代价是否一致。判据要求必须为 true。</summary>
    /// <remarks>
    /// 只比代价、不比路径本身：同一代价的最短路可能有多条，
    /// 两条不同路径长度相同是完全正确的，据此判错会把正确实现判成失败。
    /// </remarks>
    public bool CostMatches => Dijkstra.Success == AStar.Success && Dijkstra.Cost == AStar.Cost;

    /// <summary>两者在完整目标代价（步数、转向、贴边）下是否一致。</summary>
    public bool ObjectiveCostMatches =>
        Dijkstra.Success == AStar.Success &&
        Dijkstra.ObjectiveCost == AStar.ObjectiveCost;

    /// <summary>A* 是否比 Dijkstra 扩展了更少的节点。仅作观察指标，不作为判据。</summary>
    /// <remarks>
    /// 不承诺每张图都更少：空旷地图上 h 几乎线性引导，但小图里常数开销可能抵消收益；
    /// 障碍特别少而起点终点靠近时也可能持平。把它当判据会让正确实现随机失败。
    /// </remarks>
    public bool AStarExpandedFewer => AStar.ExpandedNodes < Dijkstra.ExpandedNodes;
}

/// <summary>
/// 寻路统一入口。按 <see cref="PathfindingAlgorithm"/> 分派到两套独立实现。
/// </summary>
public static class Pathfinder
{
    /// <summary>按指定算法规划路径。</summary>
    public static PathResult FindPath(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        PathfindingAlgorithm algorithm = PathfindingAlgorithm.AStar) =>
        algorithm switch
        {
            PathfindingAlgorithm.Dijkstra => DijkstraPathfinder.FindPath(map, start, goal),
            PathfindingAlgorithm.AStar => AStarPathfinder.FindPath(map, start, goal),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "未知的寻路算法。"),
        };

    /// <summary>
    /// 按指定算法规划路径，并可把一组格当作**临时障碍**。
    /// </summary>
    /// <param name="blocked">视为不可通行的格（其它车当前占着的位置）。null 或空表示无额外障碍。</param>
    /// <remarks>
    /// 供「被阻塞后的局部绕行」使用。不把这组格写进地图：那是别人的临时占用，
    /// 不该污染地图的不变语义。代价是每次重规划要重新构造一遍搜索上下文，
    /// 但重规划只在被阻塞超过阈值时触发，频次极低。
    /// </remarks>
    public static PathResult FindPath(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        IReadOnlySet<GridPosition>? blocked,
        PathfindingAlgorithm algorithm = PathfindingAlgorithm.AStar)
    {
        if (blocked is null || blocked.Count == 0)
        {
            return FindPath(map, start, goal, algorithm);
        }

        return algorithm switch
        {
            PathfindingAlgorithm.Dijkstra => DijkstraPathfinder.FindPath(map, start, goal, blocked),
            PathfindingAlgorithm.AStar => AStarPathfinder.FindPath(map, start, goal, blocked),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "未知的寻路算法。"),
        };
    }

    /// <summary>按完整上下文与指定算法规划路径。</summary>
    public static PathResult FindPath(
        PathPlanningRequest request,
        PathfindingAlgorithm algorithm = PathfindingAlgorithm.AStar)
    {
        ArgumentNullException.ThrowIfNull(request);

        return algorithm switch
        {
            PathfindingAlgorithm.Dijkstra => DijkstraPathfinder.FindPath(request),
            PathfindingAlgorithm.AStar => AStarPathfinder.FindPath(request),
            _ => throw new ArgumentOutOfRangeException(nameof(algorithm), algorithm, "未知的寻路算法。"),
        };
    }

    /// <summary>同一张图、同一起终点跑两种算法并对照。</summary>
    public static PathComparison Compare(GridMap map, GridPosition start, GridPosition goal) =>
        new(
            DijkstraPathfinder.FindPath(map, start, goal),
            AStarPathfinder.FindPath(map, start, goal));

    /// <summary>算法显示名，用于日志与界面。</summary>
    public static string GetDisplayName(PathfindingAlgorithm algorithm) => algorithm switch
    {
        PathfindingAlgorithm.Dijkstra => DijkstraPathfinder.AlgorithmName,
        PathfindingAlgorithm.AStar => AStarPathfinder.AlgorithmName,
        _ => algorithm.ToString(),
    };
}
