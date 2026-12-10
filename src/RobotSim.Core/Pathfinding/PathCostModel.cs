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
/// 搜索代价模型：把步数、真实运动时间的转向代价与贴边代价编码进同一目标函数。
/// </summary>
/// <remarks>
/// <para>
/// **编码方式**：
/// $g = 步数 \times W_{step} + 转角单位数 \times W_{turn} + 贴边数 \times W_{edge} + 动态格惩罚$。
/// 有运动参数时，<see cref="CreateMotionAlignedWeights"/> 按
/// 「90° 转向时间 ÷ 单格直行时间」换算 $W_{turn}$，使目标函数表达真实时间代价，
/// 而不是固定地让少走一格无条件压过所有转向。
/// </para>
/// <para>
/// **为什么仍使用整数编码**：整数比较没有浮点误差，便于确定性和可重复测试。
/// 运动权重向上取整会引入不足一个编码单位的时间误差，但它只影响极接近的候选；
/// 是否绕行仍由完整目标函数决定，不会单独以格数或转向数作硬优先。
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
    /// <summary>一个直行格的代价单位，也是运动时间转向权重的换算基准。</summary>
    /// <remarks>
    /// 取 1_000_000 是为了让“秒”可被折算成足够细的整数刻度，同时地图规模下
    /// 仍可远离 <see cref="int"/> 上限；饱和加法会兜住极端参数组合。
    /// </remarks>
    public const int StepWeight = 1_000_000;

    /// <summary>
    /// 无运动参数时一次 90° 转向的默认代价；180° 按两个 90° 计。
    /// </summary>
    /// <remarks>
    /// 仿真运行会提供运动参数，并通过 <see cref="CreateMotionAlignedWeights"/>
    /// 使用真实角速度换算权重；该常量只作为缺少运动上下文时的确定性默认值。
    /// </remarks>
    public const int TurnWeight = StepWeight;

    /// <summary>
    /// 一格「贴边」的代价增量。贴边 = 四邻中至少一个是障碍或地图边界。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 取 200，作为把车流从边线挪开的软偏好。它不压过真实运动时间折算后的转向代价，
    /// 依据是贴边导致的拥堵曾使场景完成数降到 4 单 / 6000 tick；具体交通效果仍须由
    /// 多机实验验证。
    /// </para>
    /// <para>
    /// 但必须远小于 <see cref="StepWeight"/>：单格贴边偏好不应单独压过绕行的直行时间。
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
            request.CostWeights ??
            CreateMotionAlignedWeights(
                request.Map,
                request.Motion);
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
        int turnWeight)
    {
        if (incoming == GridNeighbors.NoDirection)
        {
            return 0;
        }

        if (incoming == GridNeighbors.ObliqueHeading)
        {
            return turnWeight;
        }

        int difference = Math.Abs(incoming - outgoing) % 4;
        int quarterTurns = Math.Min(difference, 4 - difference);
        return quarterTurns * turnWeight;
    }

    /// <summary>
    /// 将格步时间与 90° 转向时间折算到同一代价单位。
    /// </summary>
    public static PathCostWeights CreateMotionAlignedWeights(
        GridMap map,
        PathMotionParameters? motion)
    {
        ArgumentNullException.ThrowIfNull(map);
        if (motion is not { } parameters
            || !(parameters.MaxSpeedMps > 0.0)
            || !double.IsFinite(parameters.MaxSpeedMps)
            || !(parameters.AngularSpeedDegPerSec > 0.0)
            || !double.IsFinite(parameters.AngularSpeedDegPerSec))
        {
            return PathCostWeights.Default;
        }

        double moveSeconds =
            map.CellSizeMeters / parameters.MaxSpeedMps;
        double quarterTurnRadians = Math.PI / 2.0;
        double turnSeconds = quarterTurnRadians /
            (parameters.AngularSpeedDegPerSec * Math.PI / 180.0);
        if (!(moveSeconds > 0.0)
            || !double.IsFinite(moveSeconds)
            || !double.IsFinite(turnSeconds))
        {
            return PathCostWeights.Default;
        }

        double weightedTurn = StepWeight *
            turnSeconds / moveSeconds;
        int turnWeight = weightedTurn >= int.MaxValue
            ? int.MaxValue
            : Math.Max(1, (int)Math.Ceiling(weightedTurn));
        return new PathCostWeights(turnWeight, EdgeWeight);
    }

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
