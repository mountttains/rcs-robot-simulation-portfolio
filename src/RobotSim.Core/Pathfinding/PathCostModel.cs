using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// 带方向的搜索状态：当前格 + 到达该格时的入向。
/// </summary>
/// <param name="Cell">当前所在格。</param>
/// <param name="Incoming">
/// 入向序号（<see cref="GridNeighbors.DirectionCount"/> 之一）；
/// 无起点约束用 <see cref="GridNeighbors.NoDirection"/>，
/// 起点朝向不在网格方向容差内用 <see cref="GridNeighbors.ObliqueHeading"/>。
/// </param>
/// <remarks>
/// <para>
/// **为什么状态要带方向**：只按格子做状态时，「从西边进来」与「从北边进来」被视为同一个节点，
/// 于是「下一步要不要转弯」无从判断，所有等长的候选路径在搜索看来完全等价，
/// 最终挑中哪一条由优先队列的出队顺序决定——这正是路径折角多的根因
/// （实测对角跨墙 43 格里有 18 个折角，即平均每 2.4 格拐一次）。
/// </para>
/// <para>
/// **为什么不会像「格 × 方向」那样爆内存**：方向只有 5 个取值，30×30 地图上
/// 状态总数上限是 900 × 5 = 4500。早先一版之所以 OutOfMemory，
/// 是因为把状态与「整条已走方向的哈希」绑在一起，状态空间随路径数爆炸；
/// 这里只记最近一步入向，状态数与地图面积成正比。
/// </para>
/// </remarks>
public readonly record struct PathState(GridPosition Cell, int Incoming)
{
    /// <summary>起点的无向后继状态。</summary>
    public static PathState Origin(GridPosition cell) => new(cell, GridNeighbors.NoDirection);
}

/// <summary>
/// 搜索代价模型：把「转向代价」与「贴边代价」编码进主代价，同时保持外部可见的代价口径不变。
/// </summary>
/// <remarks>
/// <para>
/// **编码方式**：$g = 步数 \times W_{step} + 转向数 \times W_{turn} + 贴边数 \times W_{edge}$。
/// 因为任何路径的转向数与贴边数都不超过步数、而步数不超过地图格数，
/// 在不提供动态格惩罚时，只要 $W_{step}$ 大于 $W_{turn}$ 与 $W_{edge}$ 的最大总贡献，
/// 这个编码就等价于 **先比步数、再比贴边与转向**的字典序。
/// 提供 `PathPlanningRequest.CellPenalties` 时，动态代价直接加到同一目标函数中，
/// 权重足够大时允许用多走格数换取更低拥堵代价；调用方必须显式承担这一语义变化。
/// </para>
/// <para>
/// **为什么必须这样编码而不是加一个小数**：整数比较没有浮点误差；
/// 而且它让「最短步数」成为第一优先级——转向再少也不能为了少拐一个弯而多走两格，
/// 那是给操作者制造「路线莫名其妙绕远」的观感。
/// </para>
/// <para>
/// **为什么还需要贴边代价**（2026-11-27 实测补充）：只有「步数 → 转向数」两级时，
/// 分拣中心的 16 条站点对里有 14 条**全程贴边**（100%）。
/// 站点都在最外圈，等长路径里贴边那条和无贴边那条代价完全相同，于是由出队顺序决定。
/// 结果是全部车流汇到同一条边线上互相堵——20 台车 6000 tick 只完成 4 单、
/// 平均 5.4 台在等待、8 次死锁恢复。加贴边项后等长路径会优先走中间通道，把车流摊开。
/// </para>
/// <para>
/// **为什么外部代价口径不受影响**：<see cref="PathResult.Succeeded"/> 的
/// <c>Cost</c> 是由格数反推的（<c>cells.Count - 1</c>），不读这里的编码值。
/// 因此 A*/Dijkstra 代价一致性、「空旷图代价 == 曼哈顿距离」这些既有断言全部保持有效。
/// </para>
/// </remarks>
public static class PathCostModel
{
    /// <summary>
    /// 步长的权重。取值只需大于「任何可能路径的转向总贡献 + 贴边总贡献」。
    /// </summary>
    /// <remarks>
    /// 取 1_000_000：远大于 30×30 地图上任何路径的（转向数 + 贴边数）× 各自权重之和
    /// （理论上限约 900 × 200 = 180_000），又远小于 <see cref="int"/> 上限，做加法不会溢出。
    /// </remarks>
    public const int StepWeight = 1_000_000;

    /// <summary>一次转向的代价增量。与 <see cref="StepWeight"/> 配合形成字典序。</summary>
    public const int TurnWeight = 100;

    /// <summary>
    /// 一格「贴边」的代价增量。贴边 = 四邻中至少一个是障碍或地图边界。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 取 200，**大于 <see cref="TurnWeight"/>**：优先把车流从边线挪开，
    /// 而不是优先少拐弯。依据是实测——贴边导致的拥堵（完成 4 单 / 6000 tick）
    /// 比多拐两个弯（每次停车转向约 1 秒）严重得多。
    /// </para>
    /// <para>
    /// 但必须远小于 <see cref="StepWeight"/>：绕远一格的代价
    /// （1_000_000）远大于全线贴边的代价（约 50 × 200 = 10_000），
    /// 所以**不会**为了走中间而多走一格。
    /// </para>
    /// </remarks>
    public const int EdgeWeight = 200;

    /// <summary>一次路径请求可覆盖的转向与贴边权重；步数权重保持公共口径不变。</summary>
    public readonly record struct PathCostWeights(
        int TurnWeight = PathCostModel.TurnWeight,
        int EdgeWeight = PathCostModel.EdgeWeight)
    {
        public static PathCostWeights Default { get; } =
            new(
                PathCostModel.TurnWeight,
                PathCostModel.EdgeWeight);

        internal void Validate()
        {
            if (TurnWeight < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(TurnWeight),
                    TurnWeight,
                    "转向代价权重不能为负。");
            }

            if (EdgeWeight < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(EdgeWeight),
                    EdgeWeight,
                    "贴边代价权重不能为负。");
            }

        }
    }

    /// <summary>走一步的编码代价。</summary>
    public static int StepCost => StepWeight;

    /// <summary>计算进入下一格后的目标代价，所有非负项以 int 上限饱和。</summary>
    public static int AdvanceCost(
        int currentPathCost,
        int incoming,
        int outgoing,
        GridMap map,
        GridPosition nextCell,
        int cellPenalty)
    {
        return AdvanceCost(
            currentPathCost,
            incoming,
            outgoing,
            map,
            nextCell,
            cellPenalty,
            PathCostWeights.Default);
    }

    public static int AdvanceCost(
        int currentPathCost,
        int incoming,
        int outgoing,
        GridMap map,
        GridPosition nextCell,
        int cellPenalty,
        PathCostWeights weights)
    {
        if (currentPathCost < 0 ||
            cellPenalty < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentPathCost),
                "路径目标代价与格惩罚不能为负。");
        }

        long total = (long)currentPathCost
            + StepCost
            + TurnCost(incoming, outgoing, weights.TurnWeight)
            + EdgeCost(map, nextCell, weights.EdgeWeight)
            + Math.Max(0, cellPenalty);
        return total >= int.MaxValue
            ? int.MaxValue
            : (int)total;
    }

    public static int AddSaturating(int left, int right)
    {
        if (left < 0 || right < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(left),
                "路径代价增量不能为负。");
        }

        long total = (long)left + right;
        return total >= int.MaxValue
            ? int.MaxValue
            : (int)total;
    }

    /// <summary>
    /// 按请求中的地图、起始朝向、权重和动态格惩罚评估一条已存在路径的目标代价。
    /// </summary>
    public static int EvaluatePathCost(
        PathPlanningRequest request,
        IReadOnlyList<GridPosition> path)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(request.Map);
        ArgumentNullException.ThrowIfNull(path);
        ValidateCellPenalties(request.CellPenalties);
        PathCostWeights weights =
            request.CostWeights ?? PathCostWeights.Default;
        weights.Validate();

        PathFailureReason validation =
            GridNeighbors.ValidateEndpoints(
                request.Map,
                request.Start,
                request.Goal);
        if (validation != PathFailureReason.None)
        {
            throw new ArgumentException(
                "待评估路径的请求端点无效。",
                nameof(request));
        }

        if (path.Count == 0 ||
            path[0] != request.Start ||
            path[^1] != request.Goal)
        {
            throw new ArgumentException(
                "待评估路径必须从请求起点开始并在请求终点结束。",
                nameof(path));
        }

        int incoming =
            GridNeighbors.ResolveInitialDirection(
                request.InitialHeadingRadians);
        int cost = 0;
        for (int index = 1; index < path.Count; index++)
        {
            GridPosition previous = path[index - 1];
            GridPosition current = path[index];
            if (!request.Map.IsWithinBounds(current) ||
                !request.Map.IsWalkable(current) ||
                GridNeighbors.ManhattanDistance(previous, current) != 1 ||
                !GridNeighbors.TryGetDirection(
                    previous,
                    current,
                    out int outgoing))
            {
                throw new ArgumentException(
                    "待评估路径必须位于地图内、可通行并保持四邻接连续。",
                    nameof(path));
            }

            cost = AdvanceCost(
                cost,
                incoming,
                outgoing,
                request.Map,
                current,
                request.CellPenalties?.GetValueOrDefault(current) ?? 0,
                weights);
            incoming = outgoing;
        }

        return cost;
    }

    internal static void ValidateCellPenalties(
        IReadOnlyDictionary<GridPosition, int>? penalties)
    {
        if (penalties is not null &&
            penalties.Any(pair => pair.Value < 0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(penalties),
                "动态格惩罚不能为负。");
        }
    }

    /// <summary>在 <paramref name="incoming"/> 入向下走到相邻格，是否算一次转向。</summary>
    /// <remarks>
    /// <see cref="GridNeighbors.NoDirection"/> 表示不提供起点朝向，因此首段不收费；
    /// <see cref="GridNeighbors.ObliqueHeading"/> 表示已知机器人停在非网格方向，首段必然至少转一次。
    /// </remarks>
    public static int TurnCost(int incoming, int outgoing) =>
        TurnCost(incoming, outgoing, TurnWeight);

    public static int TurnCost(
        int incoming,
        int outgoing,
        int turnWeight) =>
        incoming == GridNeighbors.NoDirection
            ? 0
            : incoming == GridNeighbors.ObliqueHeading || incoming != outgoing
                ? turnWeight
                : 0;

    /// <summary>
    /// 进入某格的贴边代价。格的四邻中若存在障碍或越界，就算贴边。
    /// </summary>
    /// <remarks>
    /// 用「四邻不可通行」而不是「离最近障碍的距离」：
    /// 前者只需 4 次查表、零分配，且语义明确（这一格贴着墙/边界）；
    /// 后者要做距离变换，在每步松弛里调用会把寻路变成稀疏图上的距离场计算，
    /// 收益不足以抵消复杂度。
    /// </remarks>
    public static int EdgeCost(GridMap map, GridPosition cell)
    {
        return EdgeCost(map, cell, EdgeWeight);
    }

    public static int EdgeCost(
        GridMap map,
        GridPosition cell,
        int edgeWeight)
    {
        ArgumentNullException.ThrowIfNull(map);

        bool touches =
            !map.IsWalkable(new GridPosition(cell.Row - 1, cell.Column)) ||
            !map.IsWalkable(new GridPosition(cell.Row + 1, cell.Column)) ||
            !map.IsWalkable(new GridPosition(cell.Row, cell.Column - 1)) ||
            !map.IsWalkable(new GridPosition(cell.Row, cell.Column + 1));

        return touches ? edgeWeight : 0;
    }

    /// <summary>
    /// 启发函数：曼哈顿距离换算成同一套编码代价。
    /// </summary>
    /// <remarks>
    /// 乘 <see cref="StepWeight"/> 是必需的：若只加曼哈顿距离，h 会比 g 小几个数量级，
    /// A* 退化成 Dijkstra 的扩展规模——「A* 扩展更少节点」的既有断言随之失效。
    /// 由于每步至少贡献 <see cref="StepWeight"/>，而转向与贴边贡献非负，
    /// 这个 h 可采纳（不高估）且一致（满足三角不等式）。
    /// </remarks>
    public static int Heuristic(GridPosition from, GridPosition to) =>
        AddSaturating(
            0,
            (int)Math.Min(
                (long)GridNeighbors.ManhattanDistance(from, to) *
                StepWeight,
                int.MaxValue));
}
