using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>一次通行申请的结果。</summary>
public enum ReservationOutcome
{
    /// <summary>申请通过，格已全部锁定。</summary>
    Granted = 0,

    /// <summary>目标格被他人占用，需要等待。</summary>
    BlockedByOccupancy = 1,

    /// <summary>该机器人已有未释放的预约，必须先完成或放弃。</summary>
    AlreadyHolding = 2,
}

/// <summary>一次通行申请的结果详情。</summary>
/// <param name="Outcome">结果。</param>
/// <param name="BlockingRobotId">阻塞方。仅在 <see cref="ReservationOutcome.BlockedByOccupancy"/> 时有值。</param>
/// <param name="BlockingCell">被占用的格。同上。</param>
public readonly record struct ReservationResult(
    ReservationOutcome Outcome,
    string? BlockingRobotId = null,
    GridPosition? BlockingCell = null)
{
    /// <summary>是否通过。</summary>
    public bool IsGranted => Outcome == ReservationOutcome.Granted;
}

/// <summary>
/// 交通控制器：多机通行的唯一裁决处。
/// </summary>
/// <remarks>
/// <para>
/// **核心规则：整段独占，不做逐格锁。** 逐格锁会让两台车在路口中间相遇，
/// 那时双方都已进入、都无法后退，形成不可解的死锁。整段独占把一次穿越
/// 涉及的**全部格**当成一个原子资源：要么全拿到，要么一个都不拿。
/// 代价是路口利用率下降，换来的是「无死锁」这个可证明的性质。
/// </para>
/// <para>
/// **为什么决策层不能直接写位置**（设计方案 v2 的原始约束，此处落实）：
/// 本类只产出「允许/拒绝」这一事实，不移动任何机器人。位置由仿真层按许可执行。
/// 这让交通控制可以脱离渲染与时间推进单独测试。
/// </para>
/// <para>
/// 死锁检测用 Wait-For 图：A 等 B 持有的格，就连一条 A→B 的边；
/// 图中出现环即为死锁。检测到之后由上层决定谁退让，本类只负责把环报出来。
/// </para>
/// </remarks>
public sealed class TrafficController
{
    private readonly GridReservationTable _table = new();
    private readonly IntersectionMap _intersections;

    /// <summary>等待关系：等待者 → 正在等谁。用于死锁检测。</summary>
    private readonly Dictionary<string, string> _waitFor = new();

    /// <summary>各机器人当前持有的整段预约。</summary>
    private readonly Dictionary<string, List<GridPosition>> _holds = new();

    public TrafficController(IntersectionMap intersections)
    {
        ArgumentNullException.ThrowIfNull(intersections);
        _intersections = intersections;
    }

    /// <summary>占用表快照，供诊断与测试读取。</summary>
    public GridReservationTable Table => _table;

    /// <summary>当前持有预约的机器人数。</summary>
    public int HoldingCount => _holds.Count;

    /// <summary>
    /// 为一次穿越申请整段独占。
    /// </summary>
    /// <param name="robotId">申请者。</param>
    /// <param name="segment">本次要经过的全部格，按行进顺序。必须包含起点格。</param>
    /// <remarks>
    /// <para>
    /// 全部格空闲才授予；任一被他人占用则整体拒绝并记录等待关系。
    /// 不做「先拿一部分」的增量授予——那正是死锁的来源。
    /// </para>
    /// <para>
    /// **持有时允许再次申请**，采用「换约」语义：新申请里的格若与旧持有的格重叠，
    /// 重叠部分视为自己已持有；不重叠的旧格在新申请通过后释放。
    /// 这条规则来自真机的行进方式——机器人只能持有一格，走一步就要立刻申请下一格，
    /// 若禁止持有时申请，它永远无法前进。
    /// </para>
    /// <para>
    /// 关键约束：旧格在新申请**通过之前不得释放**。否则会出现「放开旧格 → 别人抢走 →
    /// 新格也拿不到」的中间态，机器人凭空失去立足点。
    /// </para>
    /// </remarks>
    public ReservationResult TryReserve(string robotId, IReadOnlyList<GridPosition> segment) =>
        TryReserve(robotId, segment, recordWaitRelation: true);

    /// <summary>
    /// 为一次穿越申请整段独占，并可选择**不写入等待关系**。
    /// </summary>
    /// <param name="robotId">申请者。</param>
    /// <param name="segment">本次要经过的全部格，按行进顺序。必须包含起点格。</param>
    /// <param name="recordWaitRelation">
    /// 为 false 时不写 Wait-For 边。手动键控通道用它：被挡时调用方当场把一个 <c>false</c>
    /// 返回给用户，不存在「正在等」这个状态，写进等待图会让死锁环把人工操作当成一环，
    /// 进而替一台由人手动操纵的车安排退让。
    /// </param>
    /// <remarks>
    /// <para>
    /// 全部格空闲才授予；任一被他人占用则整体拒绝并（可选）记录等待关系。
    /// 不做「先拿一部分」的增量授予——那正是死锁的来源。
    /// </para>
    /// <para>
    /// **持有时允许再次申请**，采用「换约」语义：新申请里的格若与旧持有的格重叠，
    /// 重叠部分视为自己已持有；不重叠的旧格在新申请通过后释放。
    /// 这条规则来自真机的行进方式——机器人只能持有一格，走一步就要立刻申请下一格，
    /// 若禁止持有时申请，它永远无法前进。
    /// </para>
    /// <para>
    /// 关键约束：旧格在新申请**通过之前不得释放**。否则会出现「放开旧格 → 别人抢走 →
    /// 新格也拿不到」的中间态，机器人凭空失去立足点。
    /// </para>
    /// </remarks>
    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(segment);

        if (segment.Count == 0)
        {
            return new ReservationResult(ReservationOutcome.Granted);
        }

        _holds.TryGetValue(robotId, out List<GridPosition>? previousHold);
        var previous = previousHold is null
            ? new HashSet<GridPosition>()
            : new HashSet<GridPosition>(previousHold);

        // 先全量检查，确认没有任何冲突才落表。这保证「要么全拿，要么全不拿」。
        foreach (GridPosition cell in segment)
        {
            string? owner = _table.GetOwner(cell);
            if (owner is not null && owner != robotId)
            {
                if (recordWaitRelation)
                {
                    _waitFor[robotId] = owner;
                }

                return new ReservationResult(ReservationOutcome.BlockedByOccupancy, owner, cell);
            }
        }

        var granted = new List<GridPosition>(segment.Count);
        foreach (GridPosition cell in segment)
        {
            _table.TryReserve(cell, robotId);
            granted.Add(cell);
        }

        // 换约：释放本次不再需要的旧格。必须放在全部新格落表之后。
        foreach (GridPosition cell in previous)
        {
            if (!granted.Contains(cell))
            {
                _table.Release(cell, robotId);
            }
        }

        _holds[robotId] = granted;

        // 拿到资源后不再是等待者。
        _waitFor.Remove(robotId);
        return new ReservationResult(ReservationOutcome.Granted);
    }

    /// <summary>释放某机器人的整段预约。</summary>
    /// <returns>释放成功（或本来就没有预约）返回 true。</returns>
    public bool Release(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        _waitFor.Remove(robotId);

        if (!_holds.TryGetValue(robotId, out List<GridPosition>? cells))
        {
            return true;
        }

        foreach (GridPosition cell in cells)
        {
            _table.Release(cell, robotId);
        }

        _holds.Remove(robotId);
        return true;
    }

    /// <summary>某机器人当前持有的全部格。</summary>
    /// <remarks>
    /// 返回的是内部列表的**引用**，只在仿真线程内立即消费才安全。
    /// 要跨线程（例如塞进发布给界面的快照）必须先自行拷贝，
    /// 否则界面读到一半时仿真线程正在往里追加，遍历会抛
    /// <see cref="InvalidOperationException"/>。
    /// </remarks>
    public IReadOnlyList<GridPosition> GetHeldCells(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return _holds.TryGetValue(robotId, out List<GridPosition>? cells)
            ? cells
            : Array.Empty<GridPosition>();
    }

    /// <summary>
    /// 某机器人当前持有的全部格的**副本**，可安全交给其他线程。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="GetHeldCells"/> 并存而不是取代它：后者在仿真线程内的热路径上零分配，
    /// 只有需要把持有格发布出去时才用这个拷贝版本。
    /// </remarks>
    public IReadOnlyList<GridPosition> GetHeldCellsCopy(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return _holds.TryGetValue(robotId, out List<GridPosition>? cells) && cells.Count > 0
            ? cells.ToArray()
            : Array.Empty<GridPosition>();
    }

    /// <summary>
    /// 判定某格是否为需要独占预约的路口。
    /// </summary>
    public bool RequiresExclusiveReservation(GridPosition cell) => _intersections.IsIntersection(cell);

    /// <summary>
    /// 检测死锁：返回一个等待环（机器人编号序列），无死锁返回空序列。
    /// </summary>
    /// <remarks>
    /// 沿 Wait-For 图走，碰到已访问节点即成环。环的起点按「最小值优先」选取，
    /// 只是为了让同一场景每次都返回同一个环，便于测试与日志比对。
    /// </remarks>
    public IReadOnlyList<string> FindDeadlockCycle()
    {
        var visiting = new HashSet<string>();
        var visited = new HashSet<string>();

        foreach (string start in _waitFor.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (visited.Contains(start))
            {
                continue;
            }

            List<string>? cycle = WalkForCycle(start, visiting, visited);
            if (cycle is not null)
            {
                return cycle;
            }
        }

        return Array.Empty<string>();
    }

    private List<string>? WalkForCycle(string start, HashSet<string> visiting, HashSet<string> visited)
    {
        var path = new List<string>();
        string? current = start;

        while (current is not null)
        {
            if (visiting.Contains(current))
            {
                // 找到环：截取从环入口到当前的部分。
                int index = path.IndexOf(current);
                return index >= 0 ? path.GetRange(index, path.Count - index) : path;
            }

            if (visited.Contains(current) || !_waitFor.TryGetValue(current, out string? next))
            {
                break;
            }

            visiting.Add(current);
            path.Add(current);
            current = next;
        }

        foreach (string node in path)
        {
            visiting.Remove(node);
            visited.Add(node);
        }

        return null;
    }

    /// <summary>
    /// 死锁恢复：让指定机器放弃预约。上层据此投递退让动作。
    /// </summary>
    /// <returns>该机器人确实持有预约并被释放返回 true。</returns>
    /// <remarks>
    /// 只释放资源，不决定机器人退到哪一格——那是仿真层的事。
    /// 本类保持「只裁决不移动」的边界。
    /// </remarks>
    public bool BreakReservation(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        return Release(robotId);
    }

    /// <summary>清空全部占用与等待关系，用于场景重置。</summary>
    public void Reset()
    {
        _table.Clear();
        _holds.Clear();
        _waitFor.Clear();
    }
}
