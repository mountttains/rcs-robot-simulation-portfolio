using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>一次通行申请的结果。</summary>
public enum ReservationOutcome
{
    /// <summary>申请通过，格已全部锁定。</summary>
    Granted = 0,

    /// <summary>目标格被他人占用，需要等待。</summary>
    BlockedByOccupancy = 1,

    /// <summary>换约与当前持有格完全不重叠，无法证明机器人仍在连续位置上。</summary>
    DiscontinuousChange = 2,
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
/// <para>
/// **当前策略仍对整段中的每个格做独占预约。** 路口识别结果暂作诊断与未来策略输入，
/// 不会单独改变放行结果；不得把「能识别路口」表述成「路口交通规则已生效」。
/// </para>
/// </remarks>
public sealed class TrafficController : ITrafficPolicy
{
    private readonly GridReservationTable _table = new();
    private readonly IntersectionMap _intersections;

    /// <summary>等待关系：等待者 → 当前阻止它前进的全部机器人。用于死锁检测。</summary>
    private readonly Dictionary<string, HashSet<string>> _waitFor = new(StringComparer.Ordinal);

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
    /// <para>
    /// 换约还必须至少保留一个旧持有格。完全不重叠的申请返回
    /// <see cref="ReservationOutcome.DiscontinuousChange"/>，表示无法从交通表证明
    /// 机器人是连续移动到新位置的；需要换位时调用方必须先显式 <see cref="Release"/>。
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
        var requested = new HashSet<GridPosition>(segment);

        // 除首次落位外，换约必须保留至少一个当前持有格。否则交通层会允许
        //「持有 A → 直接拿 B → 释放 A」这种没有连续位置证明的跳变。
        // 真正需要完全换位时，调用方必须先显式 Release，再重新预约。
        if (previous.Count > 0 && !requested.Overlaps(previous))
        {
            return new ReservationResult(ReservationOutcome.DiscontinuousChange);
        }

        // 先全量检查，确认没有任何冲突才落表。这保证「要么全拿，要么全不拿」。
        HashSet<string>? blockers = null;
        string? firstBlocker = null;
        GridPosition? firstBlockingCell = null;

        foreach (GridPosition cell in segment)
        {
            string? owner = _table.GetOwner(cell);
            if (owner is not null && owner != robotId)
            {
                blockers ??= new HashSet<string>(StringComparer.Ordinal);
                blockers.Add(owner);
                firstBlocker ??= owner;
                firstBlockingCell ??= cell;
            }
        }

        if (blockers is not null)
        {
            if (recordWaitRelation)
            {
                _waitFor[robotId] = blockers;
            }

            return new ReservationResult(
                ReservationOutcome.BlockedByOccupancy,
                firstBlocker,
                firstBlockingCell);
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
            if (!requested.Contains(cell))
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
    /// 查询某格是否为路口。当前仅作诊断，未改变整段逐格独占的放行规则。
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
        var state = new Dictionary<string, VisitState>(StringComparer.Ordinal);
        var path = new List<string>();

        foreach (string start in _waitFor.Keys.OrderBy(k => k, StringComparer.Ordinal))
        {
            if (state.ContainsKey(start))
            {
                continue;
            }

            List<string>? cycle = WalkForCycle(start, state, path);
            if (cycle is not null)
            {
                return cycle;
            }
        }

        return Array.Empty<string>();
    }

    private List<string>? WalkForCycle(
        string start,
        Dictionary<string, VisitState> state,
        List<string> path)
    {
        state[start] = VisitState.Visiting;
        path.Add(start);

        if (_waitFor.TryGetValue(start, out HashSet<string>? nextRobots))
        {
            foreach (string next in nextRobots.OrderBy(id => id, StringComparer.Ordinal))
            {
                VisitState nextState = state.TryGetValue(next, out VisitState known)
                    ? known
                    : VisitState.Unvisited;

                if (nextState == VisitState.Visiting)
                {
                    int index = path.IndexOf(next);
                    return index >= 0
                        ? path.GetRange(index, path.Count - index)
                        : new List<string>(path);
                }

                if (nextState == VisitState.Visited)
                {
                    continue;
                }

                List<string>? cycle = WalkForCycle(next, state, path);
                if (cycle is not null)
                {
                    return cycle;
                }
            }
        }

        path.RemoveAt(path.Count - 1);
        state[start] = VisitState.Visited;

        return null;
    }

    private enum VisitState
    {
        Unvisited = 0,
        Visiting = 1,
        Visited = 2,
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
