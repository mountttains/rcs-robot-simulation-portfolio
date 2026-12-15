using System.Diagnostics;
using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// A* 最短路。按 <c>f(n) = g(n) + h(n)</c> 排序，启发函数取曼哈顿距离。
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Heuristic"/> 在四邻接网格上是**可采纳**（不高估真实代价）
/// 且**一致**（满足三角不等式）的，因此 A* 求得的步数必然与 Dijkstra 相同；
/// 同时它会把搜索引导向终点方向，扩展节点数通常更少。
/// </para>
/// <para>
/// **搜索状态带方向**（<see cref="PathState"/>）：只按格做状态时，「从西边进来」与
/// 「从北边进来」被视为同一节点，于是「这一步要不要转弯」无从判断，
/// 所有等长候选在搜索看来完全等价，最终挑中哪条由优先队列的出队顺序决定——
/// 表现为每两三格就拐一次。在本仿真里折角格外昂贵：**每次转向都要停车原地旋转**
/// （真机不能边走边转），所以折角多 = 吞吐低，不只是观感问题。
/// </para>
/// <para>
/// 代价编码见 <see cref="PathCostModel"/>：步数、按真实角速度折算的转向时间与贴边
/// 进入同一目标函数。对外
/// <see cref="PathResult.Cost"/> 仍保留最短步数口径，同时通过
/// <see cref="PathResult.ObjectiveCost"/> 暴露搜索实际使用的目标代价。
/// </para>
/// </remarks>
public static class AStarPathfinder
{
    /// <summary>算法名，用于日志与对比表。</summary>
    public const string AlgorithmName = "A*";

    /// <summary>启发函数：四邻接网格上用曼哈顿距离（已换算成 <see cref="PathCostModel"/> 的编码量级）。</summary>
    public static int Heuristic(GridPosition from, GridPosition to) =>
        PathCostModel.Heuristic(from, to);

    /// <summary>
    /// 在 <paramref name="map"/> 上规划 <paramref name="start"/> 到 <paramref name="goal"/> 的最短路径。
    /// </summary>
    public static PathResult FindPath(GridMap map, GridPosition start, GridPosition goal) =>
        FindPath(map, start, goal, blocked: null);

    /// <summary>
    /// 在 <paramref name="map"/> 上规划路径，并把 <paramref name="blocked"/> 视为额外障碍。
    /// </summary>
    /// <param name="blocked">视为不可通行的格（例如其它车当前占着的位置）。可为 null。</param>
    /// <remarks>
    /// 起点与终点**不**受 <paramref name="blocked"/> 影响：起点就是车自己的位置，
    /// 终点已在业务层校验过可达性。把它们也排除会让「车站在自己占的格上」变成不可解。
    /// </remarks>
    public static PathResult FindPath(
        GridMap map,
        GridPosition start,
        GridPosition goal,
        IReadOnlySet<GridPosition>? blocked) =>
        FindPath(new PathPlanningRequest(map, start, goal, BlockedCells: blocked));

    /// <summary>按完整规划上下文执行 A*。</summary>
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

        var gScore = new Dictionary<PathState, int> { [origin] = 0 };
        var cameFrom = new Dictionary<PathState, PathState>();
        var closed = new HashSet<PathState>();

        // 相同 f 的节点按入队序号稳定出队。PriorityQueue 本身不承诺稳定顺序，
        // 等代价路径若依赖运行时排序会破坏「同场景同结果」。
        var open = new PriorityQueue<PathState, (int Priority, long Sequence)>();
        long enqueueSequence = 0;
        open.Enqueue(origin, (Heuristic(start, goal), enqueueSequence++));

        Span<GridPosition> neighbors = stackalloc GridPosition[GridNeighbors.MaxNeighborCount];
        int expandedNodes = 0;

        while (open.TryDequeue(out PathState current, out _))
        {
            // 启发一致（consistent）时，第一次弹出某状态即其最优 g，因此关闭后无需重开。
            if (!closed.Add(current))
            {
                continue;
            }

            expandedNodes++;

            if (current.Cell == goal)
            {
                List<GridPosition> path = GridNeighbors.RebuildPathWithDirection(
                    start, goal, cameFrom, current.Incoming);
                double elapsed = Stopwatch.GetElapsedTime(stamp).TotalMilliseconds;
                (int turnCount, int edgeCellCount) =
                    GridNeighbors.AnalyzePath(map, path, initialDirection);
                double? estimatedSeconds = PathExecutionEstimator.Estimate(
                    map,
                    path,
                    request.InitialHeadingRadians,
                    request.Motion);

                return path.Count > 0
                    ? PathResult.Succeeded(
                        path,
                        expandedNodes,
                        elapsed,
                        objectiveCost: gScore[current],
                        turnCount: turnCount,
                        edgeCellCount: edgeCellCount,
                        estimatedTravelSeconds: estimatedSeconds)
                    : PathResult.Failed(PathFailureReason.Unreachable, expandedNodes, elapsed);
            }

            int currentG = gScore[current];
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

                int tentativeG = PathCostModel.AdvanceCost(
                    currentG,
                    current.Incoming,
                    outgoing,
                    map,
                    neighbor,
                    request.CellPenalties?.GetValueOrDefault(neighbor) ?? 0,
                    costWeights);

                if (gScore.TryGetValue(next, out int knownG) && tentativeG >= knownG)
                {
                    continue;
                }

                gScore[next] = tentativeG;
                cameFrom[next] = current;

                // 排序键是 f = g + h，不是 g。这一行正是 A* 与 Dijkstra 的实质差别。
                int f = PathCostModel.AddSaturating(
                    tentativeG,
                    Heuristic(neighbor, goal));
                open.Enqueue(next, (f, enqueueSequence++));
            }
        }

        return PathResult.Failed(
            PathFailureReason.Unreachable,
            expandedNodes,
            Stopwatch.GetElapsedTime(stamp).TotalMilliseconds);
    }
}
