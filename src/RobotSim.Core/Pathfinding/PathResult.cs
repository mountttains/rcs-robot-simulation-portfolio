using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

/// <summary>规划失败的原因。区分失败类型是为了让 UI 能给出不同的提示，而不是笼统说「不可达」。</summary>
public enum PathFailureReason
{
    /// <summary>没有失败。</summary>
    None = 0,

    /// <summary>起点或终点在地图外。</summary>
    OutOfBounds,

    /// <summary>起点或终点落在障碍格上。</summary>
    EndpointBlocked,

    /// <summary>地图内确实没有连通路径。</summary>
    Unreachable,
}

/// <summary>
/// 一次规划的结果。包含路径本身与搜索过程的统计量（课题 5 要用它对比两种算法）。
/// </summary>
/// <remarks>
/// 用不可变记录而不是「返回 List + 一堆 out 参数」：
/// 统计量与路径必须成对出现才有意义，分开返回很容易出现「换了算法但忘了换统计量」。
/// </remarks>
public sealed record PathResult
{
    private PathResult(
        bool success,
        IReadOnlyList<GridPosition> cells,
        double cost,
        int objectiveCost,
        int turnCount,
        int edgeCellCount,
        double? estimatedTravelSeconds,
        int expandedNodes,
        double elapsedMs,
        PathFailureReason failureReason)
    {
        Success = success;
        Cells = cells;
        Cost = cost;
        ObjectiveCost = objectiveCost;
        TurnCount = turnCount;
        EdgeCellCount = edgeCellCount;
        EstimatedTravelSeconds = estimatedTravelSeconds;
        ExpandedNodes = expandedNodes;
        ElapsedMs = elapsedMs;
        FailureReason = failureReason;
    }

    /// <summary>是否规划成功。</summary>
    public bool Success { get; }

    /// <summary>
    /// 路径格序列，含起点与终点。失败时为空序列。
    /// 相邻两格的曼哈顿距离恒为 1，可直接交给机器人的路线执行逻辑。
    /// </summary>
    public IReadOnlyList<GridPosition> Cells { get; }

    /// <summary>
    /// 路径最短步数。四邻接下每步计 1，因此等于「相邻对数」；
    /// 它不是包含转向和贴边的内部目标代价，后者见 <see cref="ObjectiveCost"/>。
    /// </summary>
    public double Cost { get; }

    /// <summary>按当前步数、转向和贴边权重编码后的内部目标代价。</summary>
    public int ObjectiveCost { get; }

    /// <summary>路径上的转向次数。</summary>
    public int TurnCount { get; }

    /// <summary>进入贴边格的次数。</summary>
    public int EdgeCellCount { get; }

    /// <summary>按请求中的运动参数得到的理想执行时间估计；没有运动参数时为 null。</summary>
    public double? EstimatedTravelSeconds { get; }

    /// <summary>被弹出并展开的节点数，用于对比 Dijkstra 与 A* 的搜索效率。</summary>
    public int ExpandedNodes { get; }

    /// <summary>规划耗时，单位毫秒。</summary>
    public double ElapsedMs { get; }

    /// <summary>失败原因。成功时为 <see cref="PathFailureReason.None"/>。</summary>
    public PathFailureReason FailureReason { get; }

    /// <summary>路径包含的格数。失败时为 0。</summary>
    public int StepCount => Cells.Count;

    /// <summary>复制结果并替换耗时；缓存命中用 0 表示没有重新执行搜索。</summary>
    internal PathResult WithElapsedMilliseconds(double elapsedMs)
    {
        if (!Success)
        {
            return CreateFailure(FailureReason, ExpandedNodes, elapsedMs);
        }

        return CreateSuccess(
            Cells,
            ExpandedNodes,
            elapsedMs,
            objectiveCost: ObjectiveCost,
            turnCount: TurnCount,
            edgeCellCount: EdgeCellCount,
            estimatedTravelSeconds: EstimatedTravelSeconds);
    }

    /// <summary>创建成功规划结果；路径会被复制为只读快照。</summary>
    public static PathResult CreateSuccess(
        IReadOnlyList<GridPosition> cells,
        int expandedNodes,
        double elapsedMs,
        int objectiveCost = 0,
        int turnCount = 0,
        int edgeCellCount = 0,
        double? estimatedTravelSeconds = null)
    {
        ArgumentNullException.ThrowIfNull(cells);
        if (cells.Count == 0)
        {
            throw new ArgumentException(
                "成功路径不能为空。",
                nameof(cells));
        }

        ValidateMetrics(
            expandedNodes,
            elapsedMs,
            objectiveCost,
            turnCount,
            edgeCellCount,
            estimatedTravelSeconds);
        GridPosition[] snapshot = cells.ToArray();
        for (int index = 1; index < snapshot.Length; index++)
        {
            GridPosition previous = snapshot[index - 1];
            GridPosition current = snapshot[index];
            long distance =
                Math.Abs((long)previous.Row - current.Row) +
                Math.Abs((long)previous.Column - current.Column);
            if (distance != 1)
            {
                throw new ArgumentException(
                    "成功路径必须由四邻接连续格组成。",
                    nameof(cells));
            }
        }

        return new(
            success: true,
            cells: Array.AsReadOnly(snapshot),
            cost: Math.Max(snapshot.Length - 1, 0),
            objectiveCost,
            turnCount,
            edgeCellCount,
            estimatedTravelSeconds,
            expandedNodes,
            elapsedMs,
            PathFailureReason.None);
    }

    /// <summary>创建失败规划结果。</summary>
    public static PathResult CreateFailure(
        PathFailureReason reason,
        int expandedNodes,
        double elapsedMs)
    {
        if (!Enum.IsDefined(reason) || reason == PathFailureReason.None)
        {
            throw new ArgumentOutOfRangeException(
                nameof(reason),
                reason,
                "失败结果必须包含已定义的失败原因。");
        }

        ValidateMetrics(
            expandedNodes,
            elapsedMs,
            objectiveCost: 0,
            turnCount: 0,
            edgeCellCount: 0,
            estimatedTravelSeconds: null);
        return new(
            success: false,
            Array.Empty<GridPosition>(),
            cost: 0.0,
            objectiveCost: 0,
            turnCount: 0,
            edgeCellCount: 0,
            estimatedTravelSeconds: null,
            expandedNodes,
            elapsedMs,
            reason);
    }

    internal static PathResult Succeeded(
        IReadOnlyList<GridPosition> cells,
        int expandedNodes,
        double elapsedMs,
        int objectiveCost = 0,
        int turnCount = 0,
        int edgeCellCount = 0,
        double? estimatedTravelSeconds = null) =>
        CreateSuccess(
            cells,
            expandedNodes,
            elapsedMs,
            objectiveCost,
            turnCount,
            edgeCellCount,
            estimatedTravelSeconds);

    internal static PathResult Failed(PathFailureReason reason, int expandedNodes, double elapsedMs) =>
        CreateFailure(
            reason,
            expandedNodes,
            elapsedMs);

    private static void ValidateMetrics(
        int expandedNodes,
        double elapsedMs,
        int objectiveCost,
        int turnCount,
        int edgeCellCount,
        double? estimatedTravelSeconds)
    {
        if (expandedNodes < 0
            || !double.IsFinite(elapsedMs)
            || elapsedMs < 0.0
            || objectiveCost < 0
            || turnCount < 0
            || edgeCellCount < 0
            || estimatedTravelSeconds is { } estimate
                && (!double.IsFinite(estimate) || estimate < 0.0))
        {
            throw new ArgumentOutOfRangeException(
                nameof(expandedNodes),
                "路径结果包含负值或非有限统计量。");
        }
    }

    /// <summary>供断言与日志使用的单行描述。</summary>
    public override string ToString()
    {
        if (!Success)
        {
            return $"失败({FailureReason}) · 扩展 {ExpandedNodes} 节点 · {ElapsedMs:0.00} ms";
        }

        string estimate = EstimatedTravelSeconds is { } seconds
            ? $" · 预计执行 {seconds:0.00} s"
            : string.Empty;

        return $"成功 {StepCount} 格 · 转向 {TurnCount} · 贴边 {EdgeCellCount} · " +
               $"目标代价 {ObjectiveCost} · 扩展 {ExpandedNodes} 节点 · {ElapsedMs:0.00} ms" +
               estimate;
    }
}
