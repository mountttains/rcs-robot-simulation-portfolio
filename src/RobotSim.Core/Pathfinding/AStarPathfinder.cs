using System.Diagnostics;
using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// A* 最短路。按 <c>f(n) = g(n) + h(n)</c> 排序，启发函数取曼哈顿距离。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Heuristic"/> 在四邻接、单位边权的网格上是**可采纳**（不高估真实代价）
/// 且**一致**（满足三角不等式）的，因此 A* 求得的代价必然与 Dijkstra 相同；
/// 同时它会把搜索引导向终点方向，扩展节点数通常更少。
/// </para>
/// <para>
/// 与 <see cref="DijkstraPathfinder"/> 是两份独立的搜索主循环。这里要自己维护 f 与 g 两套值，
/// 并且必须**检查 closed 集**——启发一致时可以不重开已关闭节点，但前提是这个检查真的存在。
/// </para>
/// </remarks>
public static class AStarPathfinder
{
    /// <summary>算法名，用于日志与对比表。</summary>
    public const string AlgorithmName = "A*";

    /// <summary>启发函数：四邻接网格上用曼哈顿距离。</summary>
    public static int Heuristic(GridPosition from, GridPosition to) =>
        GridNeighbors.ManhattanDistance(from, to);

    /// <summary>
    /// 在 <paramref name="map"/> 上规划 <paramref name="start"/> 到 <paramref name="goal"/> 的最短路径。
    /// </summary>
    public static PathResult FindPath(GridMap map, GridPosition start, GridPosition goal)
    {
        ArgumentNullException.ThrowIfNull(map);

        PathFailureReason validation = GridNeighbors.ValidateEndpoints(map, start, goal);
        if (validation != PathFailureReason.None)
        {
            return PathResult.Failed(validation, expandedNodes: 0, elapsedMs: 0.0);
        }

        if (start == goal)
        {
            return PathResult.Succeeded(new[] { start }, expandedNodes: 1, elapsedMs: 0.0);
        }

        long stamp = Stopwatch.GetTimestamp();

        var gScore = new Dictionary<GridPosition, int> { [start] = 0 };
        var cameFrom = new Dictionary<GridPosition, GridPosition>();
        var closed = new HashSet<GridPosition>();

        // 优先级是该节点的 f 值。入队时算好，避免弹出时再查表。
        var open = new PriorityQueue<GridPosition, int>();
        open.Enqueue(start, Heuristic(start, goal));

        Span<GridPosition> neighbors = stackalloc GridPosition[GridNeighbors.MaxNeighborCount];
        int expandedNodes = 0;

        while (open.TryDequeue(out GridPosition current, out _))
        {
            // 启发一致（consistent）时，第一次弹出某节点即其最优 g，
            // 因此关闭后无需重开；这也正是要求启发函数一致的实用原因。
            if (!closed.Add(current))
            {
                continue;
            }

            expandedNodes++;

            if (current == goal)
            {
                List<GridPosition> path = GridNeighbors.RebuildPath(start, goal, cameFrom);
                double elapsed = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;

                return path.Count > 0
                    ? PathResult.Succeeded(path, expandedNodes, elapsed)
                    : PathResult.Failed(PathFailureReason.Unreachable, expandedNodes, elapsed);
            }

            int currentG = gScore[current];
            int neighborCount = GridNeighbors.WriteWalkableNeighbors(map, current, neighbors);

            for (int i = 0; i < neighborCount; i++)
            {
                GridPosition neighbor = neighbors[i];

                if (closed.Contains(neighbor))
                {
                    continue;
                }

                int tentativeG = currentG + 1;

                if (gScore.TryGetValue(neighbor, out int knownG) && tentativeG >= knownG)
                {
                    continue;
                }

                gScore[neighbor] = tentativeG;
                cameFrom[neighbor] = current;

                // 排序键是 f = g + h，不是 g。这一行正是 A* 与 Dijkstra 的实质差别。
                int f = tentativeG + Heuristic(neighbor, goal);
                open.Enqueue(neighbor, f);
            }
        }

        return PathResult.Failed(
            PathFailureReason.Unreachable,
            expandedNodes,
            Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
    }
}
