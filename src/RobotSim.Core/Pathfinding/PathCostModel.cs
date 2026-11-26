using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>
/// 带方向的搜索状态：当前格 + 到达该格时的入向。
/// </summary>
/// <param name="Cell">当前所在格。</param>
/// <param name="Incoming">
/// 入向序号（<see cref="GridNeighbors.DirectionCount"/> 之一），
/// 起点用 <see cref="GridNeighbors.NoDirection"/>。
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
/// 搜索代价模型：把「转向代价」编码进主代价，同时保持外部可见的代价口径不变。
/// </summary>
/// <remarks>
/// <para>
/// **编码方式**：$g = 步数 \times S + 转向数$，其中 $S$ 取
/// <see cref="StepWeight"/>。因为任何路径的转向数都不超过步数、而步数不超过地图格数，
/// 只要 $S$ 大于地图格数，这个编码就等价于**先比步数、再比转向数**的字典序。
/// </para>
/// <para>
/// **为什么必须这样编码而不是加一个小数**：整数比较没有浮点误差；
/// 而且它让「最短步数」成为第一优先级——转向再少也不能为了少拐一个弯而多走两格，
/// 那是给操作者制造「路线莫名其妙绕远」的观感。
/// </para>
/// <para>
/// **为什么外部代价口径不受影响**：<see cref="PathResult.Succeeded"/> 的
/// <c>Cost</c> 是由格数反推的（<c>cells.Count - 1</c>），不读这里的编码值。
/// 因此 A*/Dijkstra 代价一致性、「空旷图代价 == 曼哈顿距离」这些既有断言全部保持有效，
/// 同时在测试里可以直接断言路径的**折角数**。
/// </para>
/// </remarks>
public static class PathCostModel
{
    /// <summary>
    /// 步长的权重。取值只需大于任何可能路径的转向数。
    /// </summary>
    /// <remarks>
    /// 取 4096：远大于 30×30 地图上任何路径的步数（理论上限 900），
    /// 又远小于 <see cref="int"/> 上限，做加法不会溢出。
    /// </remarks>
    public const int StepWeight = 4096;

    /// <summary>一次转向的代价增量。恒为 1，与 <see cref="StepWeight"/> 配合形成字典序。</summary>
    public const int TurnWeight = 1;

    /// <summary>走一步的编码代价。</summary>
    public static int StepCost => StepWeight;

    /// <summary>在 <paramref name="incoming"/> 入向下走到相邻格，是否算一次转向。</summary>
    /// <remarks>
    /// 起点（<see cref="GridNeighbors.NoDirection"/>）不算转向：
    /// 开局朝向由调度指定，那一步不是「路径要求的拐弯」。
    /// </remarks>
    public static int TurnCost(int incoming, int outgoing) =>
        incoming == GridNeighbors.NoDirection || incoming == outgoing ? 0 : TurnWeight;

    /// <summary>
    /// 启发函数：曼哈顿距离换算成同一套编码代价。
    /// </summary>
    /// <remarks>
    /// 乘 <see cref="StepWeight"/> 是必需的：若只加曼哈顿距离，h 会比 g 小三个数量级，
    /// A* 退化成 Dijkstra 的扩展规模——「A* 扩展更少节点」的既有断言随之失效。
    /// 由于每步至少贡献 <see cref="StepWeight"/>，而转向贡献非负，
    /// 这个 h 可采纳（不高估）且一致（满足三角不等式）。
    /// </remarks>
    public static int Heuristic(GridPosition from, GridPosition to) =>
        GridNeighbors.ManhattanDistance(from, to) * StepWeight;
}
