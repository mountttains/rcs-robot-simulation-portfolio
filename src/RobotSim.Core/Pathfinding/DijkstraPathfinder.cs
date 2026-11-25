using System.Diagnostics;
using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// Dijkstra 最短路。按 <c>g(n)</c>（起点到 n 的实际代价）排序，不使用任何启发函数。
/// </summary>
/// <remarks>
/// <para>
/// 本类是课题 5 的**基准算法**：它不依赖启发函数，因此可以作为 A* 正确性的裁判——
/// 同一张图上两者代价必须完全一致。
/// </para>
/// <para>
/// 与 <see cref="AStarPathfinder"/> 是两份独立的搜索主循环，只共享邻接枚举与回溯工具。
/// 刻意不抽成「一个循环 + 可替换排序键」：那样两者会共享同一套边界处理与提前退出条件，
/// 一旦其中一个写错，另一个会以同样方式错，对比实验就失去意义。
/// </para>
/// </remarks>
public static class DijkstraPathfinder
{
    /// <summary>算法名，用于日志与对比表。</summary>
    public const string AlgorithmName = "Dijkstra";

    /// <summary>
    /// 在 <paramref name="map"/> 上规划 <paramref name="start"/> 到 <paramref name="goal"/> 的最短路径。
    /// </summary>
    /// <remarks>
    /// 每一步代价为 1，因此 `g` 恰好等于「已走步数」，用 <see cref="int"/> 累加不会溢出到精度问题。
    /// </remarks>
    public static PathResult FindPath(GridMap map, GridPosition start, GridPosition goal)
    {
        ArgumentNullException.ThrowIfNull(map);

        PathFailureReason validation = GridNeighbors.ValidateEndpoints(map, start, goal);
        if (validation != PathFailureReason.None)
        {
            return PathResult.Failed(validation, expandedNodes: 0, elapsedMs: 0.0);
        }

        // 起点即终点：返回单节点路径，代价 0。这是合法结果，不能当成失败。
        if (start == goal)
        {
            return PathResult.Succeeded(new[] { start }, expandedNodes: 1, elapsedMs: 0.0);
        }

        long stamp = Stopwatch.GetTimestamp();

        // gScore：起点到某格的已知最短代价。不存在的格视为无穷大。
        var gScore = new Dictionary<GridPosition, int> { [start] = 0 };

        // cameFrom：用于从终点回溯路径。
        var cameFrom = new Dictionary<GridPosition, GridPosition>();

        // Close 集：已确定最短代价的格。弹出后不再更新，Dijkstra 的正确性依赖这一点。
        var closed = new HashSet<GridPosition>();

        // 重复入队 + 弹出时判过期，代替 decrease-key。
        // 标准库没有可减键的二叉堆，与其自己实现一棵，不如承受少量冗余条目：
        // 每次松弛都入队一份新代价，弹出时若该代价已不是最优就丢弃。
        var open = new PriorityQueue<GridPosition, int>();
        open.Enqueue(start, 0);

        Span<GridPosition> neighbors = stackalloc GridPosition[GridNeighbors.MaxNeighborCount];
        int expandedNodes = 0;

        while (open.TryDequeue(out GridPosition current, out int currentCost))
        {
            // 过期条目：这个格后来以更小代价重新入队过。
            if (!gScore.TryGetValue(current, out int bestKnown) || currentCost > bestKnown)
            {
                continue;
            }

            if (!closed.Add(current))
            {
                continue;
            }

            expandedNodes++;

            if (current == goal)
            {
                List<GridPosition> path = GridNeighbors.RebuildPath(start, goal, cameFrom);
                double elapsed = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;

                // 路径回溯失败属于内部矛盾，按不可达处理而不是抛异常：
                // 抛异常会让一次普通的规划失败炸掉整个仿真循环。
                return path.Count > 0
                    ? PathResult.Succeeded(path, expandedNodes, elapsed)
                    : PathResult.Failed(PathFailureReason.Unreachable, expandedNodes, elapsed);
            }

            int neighborCount = GridNeighbors.WriteWalkableNeighbors(map, current, neighbors);
            for (int i = 0; i < neighborCount; i++)
            {
                GridPosition neighbor = neighbors[i];

                if (closed.Contains(neighbor))
                {
                    continue;
                }

                // 四邻接、单位边权：新代价就是当前代价 + 1。
                int tentative = bestKnown + 1;

                if (gScore.TryGetValue(neighbor, out int known) && tentative >= known)
                {
                    continue;
                }

                gScore[neighbor] = tentative;
                cameFrom[neighbor] = current;
                open.Enqueue(neighbor, tentative);
            }
        }

        // 队列耗尽仍未到达终点：不连通。
        return PathResult.Failed(
            PathFailureReason.Unreachable,
            expandedNodes,
            Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
    }
}
