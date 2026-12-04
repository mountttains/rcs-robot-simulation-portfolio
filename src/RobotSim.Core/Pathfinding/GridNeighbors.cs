using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// 两种算法共用的网格邻接与路径回溯工具。
/// </summary>
/// <remarks>
/// 只把「与算法无关」的部分放在这里：邻居枚举、终点回溯、端点前置校验。
/// 搜索主循环（Dijkstra 按 g、A* 按 g+h）必须各自实现——那是课题 5 要对比的对象，
/// 抽成同一个循环再换排序键，就变成了「一种算法两个名字」，验收判据会失效。
/// </remarks>
internal static class GridNeighbors
{
    /// <summary>
    /// 四邻接偏移。行号向下增大、列号向右增大。
    /// 不含对角：对角会切过两格公共顶点，在有障碍时属于穿角，会绕过本应挡住的墙。
    /// </summary>
    private static readonly (int RowDelta, int ColumnDelta)[] Offsets =
    {
        (-1, 0), // 北
        (0, 1),  // 东
        (1, 0),  // 南
        (0, -1), // 西
    };

    /// <summary>可通行邻居数量上限，用于调用方预分配。</summary>
    public const int MaxNeighborCount = 4;

    /// <summary>方向数量，与 <see cref="Offsets"/> 一致；带方向的搜索状态用它约束入向取值。</summary>
    public const int DirectionCount = 4;

    /// <summary>无入向：路径起点没有「从哪个方向来」。</summary>
    public const int NoDirection = -1;

    /// <summary>起点朝向不在四个网格方向容差内。首段至少按一次转向计。</summary>
    public const int ObliqueHeading = -2;

    /// <summary>
    /// 枚举可通行邻居，写入调用方提供的缓冲区并返回实际个数。
    /// </summary>
    /// <remarks>
    /// 用调用方缓冲区而不是返回新数组或迭代器：寻路会调用它几十万次，
    /// 每次分配一个小数组在 30×30 上还不明显，但验收要求扩展到更大图时就会成为主要开销。
    /// </remarks>
    public static int WriteWalkableNeighbors(
        GridMap map,
        GridPosition cell,
        Span<GridPosition> buffer)
    {
        int count = 0;

        foreach ((int rowDelta, int columnDelta) in Offsets)
        {
            var candidate = new GridPosition(cell.Row + rowDelta, cell.Column + columnDelta);
            if (!map.IsWalkable(candidate))
            {
                continue;
            }

            buffer[count++] = candidate;
        }

        return count;
    }

    /// <summary>曼哈顿距离。四邻接、单位边权下它可采纳且一致，用作 A* 的启发函数。</summary>
    public static int ManhattanDistance(GridPosition from, GridPosition to)
    {
        long distance =
            Math.Abs((long)from.Row - to.Row) +
            Math.Abs((long)from.Column - to.Column);
        return distance >= int.MaxValue
            ? int.MaxValue
            : (int)distance;
    }

    /// <summary>统计一条合法四邻接路径的转向次数与进入贴边格次数。</summary>
    /// <remarks>起点没有方向，因此首段不计转向；贴边统计与搜索代价一致，只统计进入的格。</remarks>
    public static (int TurnCount, int EdgeCellCount) AnalyzePath(
        GridMap map,
        IReadOnlyList<GridPosition> path) =>
        AnalyzePath(map, path, NoDirection);

    /// <summary>统计路径转向与贴边；可把机器人当前朝向计入首段转向。</summary>
    public static (int TurnCount, int EdgeCellCount) AnalyzePath(
        GridMap map,
        IReadOnlyList<GridPosition> path,
        int initialDirection)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(path);

        if (path.Count <= 1)
        {
            return (0, 0);
        }

        int turns = 0;
        int edgeCells = 0;
        int previousDirection = initialDirection;

        for (int i = 1; i < path.Count; i++)
        {
            if (!TryGetDirection(path[i - 1], path[i], out int direction))
            {
                continue;
            }

            if (previousDirection == ObliqueHeading ||
                (previousDirection != NoDirection && previousDirection != direction))
            {
                turns++;
            }

            previousDirection = direction;
            if (PathCostModel.EdgeCost(map, path[i]) > 0)
            {
                edgeCells++;
            }
        }

        return (turns, edgeCells);
    }

    /// <summary>把机器人当前绝对朝向映射为搜索入向；偏离网格方向时返回斜向标记。</summary>
    /// <param name="headingRadians">θ 从 +X 起算，顺时针为正；null/NaN 表示不约束起点朝向。</param>
    public static int ResolveInitialDirection(double? headingRadians)
    {
        if (headingRadians is not { } heading || !double.IsFinite(heading))
        {
            return NoDirection;
        }

        const double toleranceRadians = Math.PI / 180.0;
        double quarterTurn = Math.PI / 2.0;
        double nearestQuarter = Math.Round(heading / quarterTurn);

        if (Math.Abs(heading - (nearestQuarter * quarterTurn)) > toleranceRadians)
        {
            return ObliqueHeading;
        }

        int index = (int)nearestQuarter;
        return ((index % DirectionCount) + DirectionCount) % DirectionCount;
    }

    /// <summary>
    /// 求「从 <paramref name="from"/> 走到相邻格 <paramref name="to"/>」这一步的方向序号。
    /// </summary>
    /// <param name="direction">方向序号，取值与 <see cref="Offsets"/> 一致；相邻格以外返回 -1。</param>
    /// <returns>两格确实相邻（曼哈顿距离 1）返回 true。</returns>
    /// <remarks>
    /// 方向序号是 <see cref="PathState.Incoming"/> 的取值来源。用线性扫描 4 个偏移而不是
    /// 用符号函数拼序号：两者结果必须与 <see cref="Offsets"/> 严格一致，而这个一致关系
    /// 是「转向判定」正确性的唯一依据，只有一处定义才不会分叉。
    /// </remarks>
    public static bool TryGetDirection(GridPosition from, GridPosition to, out int direction)
    {
        int rowDelta = to.Row - from.Row;
        int columnDelta = to.Column - from.Column;

        for (int i = 0; i < Offsets.Length; i++)
        {
            if (Offsets[i].RowDelta == rowDelta && Offsets[i].ColumnDelta == columnDelta)
            {
                direction = i;
                return true;
            }
        }

        direction = NoDirection;
        return false;
    }

    /// <summary>
    /// 由带方向的 <c>cameFrom</c> 回溯出格序列。
    /// </summary>
    /// <remarks>
    /// 与按 <see cref="GridPosition"/> 回溯分开：带方向时前驱必须用 <see cref="PathState"/>
    /// 作键，否则同一格的多个入向会互相覆盖前驱记录，回溯出的路径与搜索认定代价对不上。
    /// </remarks>
    public static List<GridPosition> RebuildPathWithDirection(
        GridPosition start,
        GridPosition goal,
        IReadOnlyDictionary<PathState, PathState> cameFrom,
        int goalIncoming)
    {
        var path = new List<GridPosition> { goal };

        var current = new PathState(goal, goalIncoming);
        int guard = 0;
        int limit = (start.Row - goal.Row) + (start.Column - goal.Column);

        // 上限用「最大可能步数」兜底，防止搜索记录自相矛盾时死循环。
        _ = limit;

        while (current.Cell != start)
        {
            if (!cameFrom.TryGetValue(current, out PathState previous))
            {
                // 没有前驱却还没回到起点：搜索记录自相矛盾。返回空路径，
                // 由调用方按「不可达」处理，而不是让仿真循环抛异常。
                return new List<GridPosition>();
            }

            path.Add(previous.Cell);
            current = previous;

            if (++guard > 100_000)
            {
                return new List<GridPosition>();
            }
        }

        path.Reverse();
        return path;
    }

    /// <summary>
    /// 由 <c>cameFrom</c> 从终点回溯出起点到终点的完整路径。
    /// </summary>
    public static List<GridPosition> RebuildPath(
        GridPosition start,
        GridPosition goal,
        IReadOnlyDictionary<GridPosition, GridPosition> cameFrom)
    {
        var path = new List<GridPosition> { goal };
        GridPosition current = goal;

        while (current != start)
        {
            if (!cameFrom.TryGetValue(current, out GridPosition previous))
            {
                // 走到这里说明搜索记录本身有问题：没有前驱却还没回到起点。
                // 返回空路径而不是死循环或返回残缺路径，让调用方按「不可达」处理。
                return new List<GridPosition>();
            }

            path.Add(previous);
            current = previous;
        }

        path.Reverse();
        return path;
    }

    /// <summary>
    /// 端点前置校验：越界或落在障碍上直接失败，不进搜索。
    /// </summary>
    /// <returns>校验通过返回 <see cref="PathFailureReason.None"/>，否则返回对应原因。</returns>
    public static PathFailureReason ValidateEndpoints(GridMap map, GridPosition start, GridPosition goal)
    {
        if (!map.IsWithinBounds(start) || !map.IsWithinBounds(goal))
        {
            return PathFailureReason.OutOfBounds;
        }

        if (!map.IsWalkable(start) || !map.IsWalkable(goal))
        {
            return PathFailureReason.EndpointBlocked;
        }

        return PathFailureReason.None;
    }
}
