using System.Diagnostics;
using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// Dijkstra 最短路。按 <c>g(n)</c>（起点到 n 的实际代价）排序，不使用任何启发函数。
/// </summary>
/// <remarks>
/// <para>
/// 本类是课题 5 的**基准算法**：它不依赖启发函数，因此可以作为 A* 正确性的裁判——
/// 同一张图上两者步数必须完全一致。
/// </para>
/// <para>
/// 与 <see cref="AStarPathfinder"/> 是两份独立的搜索主循环，只共享邻接枚举与回溯工具。
/// 刻意不抽成「一个循环 + 可替换排序键」：那样两者会共享同一套边界处理与提前退出条件，
/// 一旦其中一个写错，另一个会以同样方式错，对比实验就失去意义。
/// </para>
/// <para>
/// **搜索状态同样带方向**（<see cref="PathState"/>）。这不只是为了少拐弯，而是为了让
/// 「与 A* 对照」这件事继续成立：若只有 A* 把方向编码进状态，两者搜索的状态空间就不同，
/// 「步数一致」「A* 扩展不多于 Dijkstra」这些判据会失去前提。
/// 两者的差别必须**只在排序键**上，那才是 A* 与 Dijkstra 的实质差异。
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
    /// 代价编码见 <see cref="PathCostModel"/>：步数、按真实角速度折算的转向时间与贴边。
    /// 排序键是完整 g 本身（不含启发），因此转向和贴边也会参与比较——这与 A* 的口径一致。
    /// </remarks>
    public static PathResult FindPath(GridMap map, GridPosition start, GridPosition goal) =>
        FindPath(map, start, goal, blocked: null);

    /// <summary>
    /// 在 <paramref name="map"/> 上规划路径，并把 <paramref name="blocked"/> 视为额外障碍。
    /// </summary>
    /// <param name="blocked">视为不可通行的格（例如其它车当前占着的位置）。可为 null。</param>
    /// <remarks>
    /// 起点与终点**不**受 <paramref name="blocked"/> 影响：起点就是车自己的位置，
    /// 终点已在业务层校验过可达性。把它们也排除会让「车站在自己占的格上」变成不可解。
    /// 两套搜索都提供这个重载，是为了保持「两者只在排序键上不同」这个前提。
    /// </remarks>
    public static PathResult FindPath(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        IReadOnlySet<GridPosition>? blocked) =>
        FindPath(new PathPlanningRequest(map, start, goal, BlockedCells: blocked));

    /// <summary>按完整规划上下文执行 Dijkstra。</summary>
    public static PathResult FindPath(PathPlanningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Map);
        GridMap map = request.Map;
        PathCostModel.ValidateCellPenalties(request.CellPenalties);
        PathCostModel.PathCostWeights costWeights =
            request.CostWeights ??
            PathCostModel.CreateMotionAlignedWeights(
                map,
                request.Motion);
        costWeights.Validate();

        GridPosition start = request.Start;
        GridPosition goal = request.Goal;
        IReadOnlySet<GridPosition>? blocked = request.BlockedCells;

        PathFailureReason validation = GridNeighbors.ValidateEndpoints(map, start, goal);
        if (validation != PathFailureReason.None)
        {
            return PathResult.Failed(validation, expandedNodes: 0, elapsedMs: 0.0);
        }

        // 起点即终点：返回单节点路径，代价 0。这是合法结果，不能当成失败。
        if (start == goal)
        {
            return PathResult.Succeeded(
                new[] { start },
                expandedNodes: 1,
                elapsedMs: 0.0,
                estimatedTravelSeconds: request.Motion is null ? null : 0.0);
        }

        long stamp = Stopwatch.GetTimestamp();

        int initialDirection = GridNeighbors.ResolveInitialDirection(request.InitialHeadingRadians);
        var origin = new PathState(start, initialDirection);

        // gScore：起点到某状态的已知最短代价。不存在的状态视为无穷大。
        var gScore = new Dictionary<PathState, int> { [origin] = 0 };

        // cameFrom：用于从终点回溯路径。
        var cameFrom = new Dictionary<PathState, PathTraversal>();

        // Close 集：已确定最短代价的状态。弹出后不再更新，Dijkstra 的正确性依赖这一点。
        var closed = new HashSet<PathState>();

        // 重复入队 + 弹出时判过期，代替 decrease-key。
        // 标准库没有可减键的二叉堆，与其自己实现一棵，不如承受少量冗余条目：
        // 每次松弛都入队一份新代价，弹出时若该代价已不是最优就丢弃。
        // 相同 g 的节点按入队序号稳定出队，避免等代价路径依赖 PriorityQueue 的偶然顺序。
        var open = new PriorityQueue<PathState, (int Priority, long Sequence)>();
        long enqueueSequence = 0;
        open.Enqueue(origin, (0, enqueueSequence++));

        Span<GridPosition> neighbors = stackalloc GridPosition[GridNeighbors.MaxNeighborCount];
        int expandedNodes = 0;

        while (open.TryDequeue(out PathState current, out (int Priority, long Sequence) queued))
        {
            // 过期条目：这个状态后来以更小代价重新入队过。
            int currentCost = queued.Priority;
            if (!gScore.TryGetValue(current, out int bestKnown) || currentCost > bestKnown)
            {
                continue;
            }

            if (!closed.Add(current))
            {
                continue;
            }

            expandedNodes++;

            if (current.Cell == goal)
            {
                List<GridPosition> path = RebuildPath(
                    start,
                    cameFrom,
                    current);
                double elapsed = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                (int turnCount, int edgeCellCount) =
                    GridNeighbors.AnalyzePath(map, path, initialDirection);
                double? estimatedSeconds = PathExecutionEstimator.Estimate(
                    map,
                    path,
                    request.InitialHeadingRadians,
                    request.Motion);

                // 路径回溯失败属于内部矛盾，按不可达处理而不是抛异常：
                // 抛异常会让一次普通的规划失败炸掉整个仿真循环。
                return path.Count > 0
                    ? PathResult.Succeeded(
                        path,
                        expandedNodes,
                        elapsed,
                        objectiveCost: bestKnown,
                        turnCount: turnCount,
                        edgeCellCount: edgeCellCount,
                        estimatedTravelSeconds: estimatedSeconds)
                    : PathResult.Failed(PathFailureReason.Unreachable, expandedNodes, elapsed);
            }

            int neighborCount = GridNeighbors.WriteWalkableNeighbors(map, current.Cell, neighbors);
            for (int i = 0; i < neighborCount; i++)
            {
                GridPosition neighbor = neighbors[i];

                if (request.ForbiddenTransitions?.Contains(
                        (current.Cell, neighbor)) == true)
                {
                    continue;
                }

                // 额外障碍：其它车当前占着的格。终点例外（见方法注释）。
                if (blocked is not null && neighbor != goal && blocked.Contains(neighbor))
                {
                    continue;
                }

                if (!GridNeighbors.TryGetDirection(current.Cell, neighbor, out int outgoing))
                {
                    continue;
                }

                var next = new PathState(neighbor, outgoing);

                if (closed.Contains(next))
                {
                    continue;
                }

                int tentative = PathCostModel.AdvanceCost(
                    bestKnown,
                    current.Incoming,
                    outgoing,
                    map,
                    neighbor,
                    request.CellPenalties?.GetValueOrDefault(neighbor) ?? 0,
                    costWeights);

                if (gScore.TryGetValue(next, out int known) && tentative >= known)
                {
                    continue;
                }

                gScore[next] = tentative;
                cameFrom[next] = new PathTraversal(
                    current,
                    MacroCells: null);
                open.Enqueue(next, (tentative, enqueueSequence++));
            }

            if (request.MacroTransitions?.TryGetValue(
                    current.Cell,
                    out IReadOnlyList<PathMacroTransition>? macros)
                == true)
            {
                foreach (PathMacroTransition macro in macros)
                {
                    if (macro.From != current.Cell
                        || !TryEvaluateMacro(
                            request,
                            goal,
                            macro,
                            bestKnown,
                            current.Incoming,
                            map,
                            costWeights,
                            out int tentative,
                            out int outgoing))
                    {
                        continue;
                    }
                    var next = new PathState(macro.To, outgoing);
                    if (closed.Contains(next))
                    {
                        continue;
                    }
                    if (gScore.TryGetValue(next, out int known)
                        && tentative >= known)
                    {
                        continue;
                    }
                    gScore[next] = tentative;
                    cameFrom[next] = new PathTraversal(
                        current,
                        macro.Cells);
                    open.Enqueue(next, (tentative, enqueueSequence++));
                }
            }
        }

        // 队列耗尽仍未到达终点：不连通。
        return PathResult.Failed(
            PathFailureReason.Unreachable,
            expandedNodes,
            Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
    }

    private static bool TryEvaluateMacro(
        PathPlanningRequest request,
        GridPosition goal,
        PathMacroTransition macro,
        int currentCost,
        int incoming,
        GridMap map,
        PathCostModel.PathCostWeights weights,
        out int totalCost,
        out int outgoing)
    {
        totalCost = currentCost;
        outgoing = incoming;
        for (int index = 1; index < macro.Cells.Count; index++)
        {
            GridPosition cell = macro.Cells[index];
            if (!map.IsWalkable(cell)
                || request.BlockedCells?.Contains(cell) == true
                    && cell != goal
                || cell == goal && index < macro.Cells.Count - 1)
            {
                return false;
            }
            if (!GridNeighbors.TryGetDirection(
                    macro.Cells[index - 1],
                    cell,
                    out int nextDirection))
            {
                return false;
            }
            totalCost = PathCostModel.AdvanceCost(
                totalCost,
                outgoing,
                nextDirection,
                map,
                cell,
                request.CellPenalties?.GetValueOrDefault(cell)
                    ?? 0,
                weights);
            outgoing = nextDirection;
        }
        return true;
    }

    private static List<GridPosition> RebuildPath(
        GridPosition start,
        IReadOnlyDictionary<PathState, PathTraversal> cameFrom,
        PathState goalState)
    {
        var edges = new List<(
            PathState Previous,
            PathState Next,
            IReadOnlyList<GridPosition>? MacroCells)>();
        PathState current = goalState;
        while (cameFrom.TryGetValue(
                   current,
                   out PathTraversal? traversal))
        {
            edges.Add((
                traversal.Previous,
                current,
                traversal.MacroCells));
            current = traversal.Previous;
        }
        if (current.Cell != start || edges.Count == 0)
        {
            return new List<GridPosition>();
        }
        edges.Reverse();
        var path = new List<GridPosition>
        {
            edges[0].Previous.Cell,
        };
        foreach (var edge in edges)
        {
            if (edge.MacroCells is null)
            {
                path.Add(edge.Next.Cell);
                continue;
            }
            for (int index = 1;
                 index < edge.MacroCells.Count;
                 index++)
            {
                path.Add(edge.MacroCells[index]);
            }
        }
        return path;
    }

    private sealed record PathTraversal(
        PathState Previous,
        IReadOnlyList<GridPosition>? MacroCells);
}
