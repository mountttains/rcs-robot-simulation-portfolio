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
    public static int ManhattanDistance(GridPosition from, GridPosition to) =>
        Math.Abs(from.Row - to.Row) + Math.Abs(from.Column - to.Column);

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
