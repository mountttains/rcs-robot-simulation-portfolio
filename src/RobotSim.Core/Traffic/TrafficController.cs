using System.Collections.ObjectModel;
using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>一次通行申请的结果。</summary>
public enum ReservationOutcome
{
    // Keep zero outside the enum: ReservationResult is a value type and
    // default(ReservationResult) must never imply a granted reservation.
    /// <summary>申请通过，格已全部锁定。</summary>
    Granted = 1,

    /// <summary>目标格被他人占用，需要等待。</summary>
    BlockedByOccupancy = 2,

    /// <summary>换约与当前持有格完全不重叠，无法证明机器人仍在连续位置上。</summary>
    DiscontinuousChange = 3,

    /// <summary>
    /// 自动执行段未持有覆盖全部未来格的有效时间窗租约，因此在写入 TRAF 前被拒绝。
    /// </summary>
    RejectedByTimeWindowLease = 4,

    /// <summary>
    /// 路径包含固定车道逆向边，在写入TRAF或下发移动前被统一运行时门禁拒绝。
    /// </summary>
    RejectedByFixedLaneDirection = 5,
}

/// <summary>一次通行申请的结果详情。</summary>
/// <param name="Outcome">结果。</param>
/// <param name="BlockingRobotId">阻塞方。仅在 <see cref="ReservationOutcome.BlockedByOccupancy"/> 时有值。</param>
/// <param name="BlockingCell">被占用的格。同上。</param>
/// <param name="LeaseTokens">
/// 自动预约通过租约门禁后实际匹配到的租约令牌。人工、退让、恢复和非租约场景为空。
/// 这些令牌是本次准入的审计凭证，不构成第二套空间所有权。
/// </param>
public readonly record struct ReservationResult(
    ReservationOutcome Outcome,
    string? BlockingRobotId = null,
    GridPosition? BlockingCell = null,
    IReadOnlyList<string>? LeaseTokens = null)
{
    /// <summary>是否通过。</summary>
    public bool IsGranted => Outcome == ReservationOutcome.Granted;

    internal void ValidateFor(
        string requestingRobotId,
        string parameterName)
    {
        if (!Enum.IsDefined(Outcome))
        {
            throw new ArgumentException(
                $"未定义的通行申请结果 {(int)Outcome}。",
                parameterName);
        }

        bool hasBlocker =
            !string.IsNullOrWhiteSpace(BlockingRobotId);
        bool hasBlockingCell = BlockingCell is not null;
        if (Outcome == ReservationOutcome.BlockedByOccupancy)
        {
            if (!hasBlocker
                || !hasBlockingCell
                || string.Equals(
                    BlockingRobotId,
                    requestingRobotId,
                    StringComparison.Ordinal)
                || BlockingCell is { } blocked
                    && (blocked.Row < 0 || blocked.Column < 0))
            {
                throw new ArgumentException(
                    "占位拒绝必须包含非自身、非负格的有效阻塞归因。",
                    parameterName);
            }
            if (LeaseTokens is not null)
            {
                throw new ArgumentException(
                    "只有已授予的预约才能携带租约令牌。",
                    parameterName);
            }

            return;
        }

        if (BlockingRobotId is not null || BlockingCell is not null)
        {
            throw new ArgumentException(
                "非占位拒绝结果不得携带阻塞归因。",
                parameterName);
        }

        if (LeaseTokens is null)
        {
            return;
        }

        if (Outcome != ReservationOutcome.Granted
            || LeaseTokens.Count == 0
            || LeaseTokens.Any(string.IsNullOrWhiteSpace)
            || LeaseTokens.Distinct(StringComparer.Ordinal).Count() !=
                LeaseTokens.Count)
        {
            throw new ArgumentException(
                "只有已授予的预约才能携带非空、唯一、非空白的租约令牌。",
                parameterName);
        }
    }
}

/// <summary>
/// 交通控制器：多机通行的唯一裁决处。
/// </summary>
/// <remarks>
/// <para>
/// **核心规则：整段独占，不做逐格锁。** 逐格锁会让两台车在路口中间相遇，
/// 那时双方都已进入、都无法后退，形成不可解的死锁。整段独占把一次穿越
/// 涉及的**全部格**当成一个原子资源：要么全拿到，要么一个都不拿。
/// 代价是路口利用率下降。整段独占只能降低部分持有并等待的风险，
/// 不能据此宣称系统已无死锁；跨段互相等待仍由环检测与恢复机制处理。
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
public sealed class TrafficController
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      ITrafficPolicyBatchReservation,
      ITrafficPolicyCheckpoint
{
    public string PolicyId => nameof(TrafficController);

    private readonly GridReservationTable _table = new();
    private readonly IntersectionMap _intersections;

    /// <summary>等待关系：等待者 → 当前阻止它前进的全部机器人。用于死锁检测。</summary>
    private readonly Dictionary<string, HashSet<string>> _waitFor = new(StringComparer.Ordinal);

    /// <summary>各机器人当前持有的整段预约。</summary>
    private readonly Dictionary<string, List<GridPosition>> _holds = new();
    private long _revision;

    public TrafficController(IntersectionMap intersections)
    {
        ArgumentNullException.ThrowIfNull(intersections);
        _intersections = intersections;
    }

    /// <summary>占用表快照，供诊断与测试读取。</summary>
    public GridReservationTable Table => _table;

    /// <summary>当前持有预约的机器人数。</summary>
    public int HoldingCount => _holds.Count;

    public long Revision => _revision;

    /// <summary>采集持有格、等待边与版本，不改变当前交通状态。</summary>
    public TrafficCheckpoint CaptureCheckpoint()
    {
        var checkpoint = new TrafficCheckpoint(
            _revision,
            Array.AsReadOnly(_holds
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new TrafficReservationHold(
                    pair.Key,
                    Array.AsReadOnly(pair.Value.ToArray())))
                .ToArray()),
            Array.AsReadOnly(_waitFor
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new TrafficWaitDependency(
                    pair.Key,
                    Array.AsReadOnly(pair.Value
                        .Order(StringComparer.Ordinal)
                        .ToArray())))
                .ToArray()));
        int heldCellCount = checkpoint.Holds.Sum(
            hold => hold.Cells.Count);
        if (_table.OccupiedCount != heldCellCount
            || checkpoint.Holds.Any(hold =>
                hold.Cells.Any(cell =>
                    !string.Equals(
                        _table.GetOwner(cell),
                        hold.RobotId,
                        StringComparison.Ordinal))))
        {
            throw new InvalidOperationException(
                "交通控制器的持有格、等待边与占用表不一致。");
        }

        return checkpoint;
    }

    /// <summary>
    /// 在仅含各机器人当前格的初始交通表上原子恢复检查点。
    /// </summary>
    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (checkpoint.Revision < _revision
            || checkpoint.Holds.Count != _holds.Count
            || _waitFor.Count != 0
            || _holds.Any(pair =>
            {
                GridPosition[] current = pair.Value.ToArray();
                return current.Length != 1
                    || checkpoint.Holds.All(hold =>
                        !string.Equals(
                            hold.RobotId,
                            pair.Key,
                            StringComparison.Ordinal)
                        || hold.Cells.Count != 1
                        || hold.Cells[0] != current[0])
                    || !string.Equals(
                        _table.GetOwner(current[0]),
                        pair.Key,
                        StringComparison.Ordinal);
            }))
        {
            throw new InvalidOperationException(
                "交通检查点只能恢复到仅含各机器人当前格的初始预约表。");
        }

        _table.Clear();
        foreach (TrafficReservationHold hold in checkpoint.Holds)
        {
            foreach (GridPosition cell in hold.Cells)
            {
                if (!_table.TryReserve(cell, hold.RobotId))
                {
                    throw new InvalidOperationException(
                        "交通检查点预检后仍发生持有格冲突。");
                }
            }
        }

        _holds.Clear();
        foreach (TrafficReservationHold hold in checkpoint.Holds)
        {
            _holds[hold.RobotId] = hold.Cells.ToList();
        }

        _waitFor.Clear();
        foreach (TrafficWaitDependency dependency in checkpoint.WaitFor)
        {
            _waitFor[dependency.WaitingRobotId] =
                dependency.BlockingRobotIds.ToHashSet(
                    StringComparer.Ordinal);
        }

        _revision = checkpoint.Revision;
    }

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
        ValidateSegmentCells(segment);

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
            else
            {
                _waitFor.Remove(robotId);
            }

            return new ReservationResult(
                ReservationOutcome.BlockedByOccupancy,
                firstBlocker,
                firstBlockingCell);
        }

        EnsureRevisionCanAdvance();
        var granted = new List<GridPosition>(segment.Count);
        var grantedCells = new HashSet<GridPosition>();
        foreach (GridPosition cell in segment)
        {
            if (!grantedCells.Add(cell))
            {
                continue;
            }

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
        _revision++;
        return new ReservationResult(ReservationOutcome.Granted);
    }

    /// <summary>
    /// 原子提交一组交通换约；任一请求预检失败时不改变持有格、等待边或版本。
    /// </summary>
    /// <remarks>
    /// 该操作只接受保持至少一个既有持有格的换约，或对完全空闲格的首次预约。
    /// 它不允许把一台机器人刚释放的格在同一批次中直接转给另一台机器人；
    /// 这种位置交换必须由上层显式建模后重新申请。
    /// </remarks>
    public TrafficBatchReservationResult TryReserveBatch(
        IReadOnlyList<TrafficReservationRequest> requests)
    {
        ArgumentNullException.ThrowIfNull(requests);
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        var plannedOwners =
            new Dictionary<GridPosition, string>(requests.Count);
        var operations =
            new List<BatchReservationOperation>(requests.Count);

        for (int index = 0; index < requests.Count; index++)
        {
            TrafficReservationRequest request = requests[index];
            ArgumentNullException.ThrowIfNull(request);
            ArgumentException.ThrowIfNullOrWhiteSpace(request.RobotId);
            if (!robotIds.Add(request.RobotId))
            {
                throw new ArgumentException(
                    $"批量预约包含重复机器人 {request.RobotId}。",
                    nameof(requests));
            }

            ArgumentNullException.ThrowIfNull(
                request.Cells,
                nameof(requests));
            GridPosition[] segment = request.Cells.ToArray();
            ValidateSegmentCells(segment);
            if (segment.Length == 0)
            {
                continue;
            }

            _holds.TryGetValue(
                request.RobotId,
                out List<GridPosition>? previousHold);
            var previous = previousHold is null
                ? new HashSet<GridPosition>()
                : new HashSet<GridPosition>(previousHold);
            var requested = new HashSet<GridPosition>(segment);
            if (previous.Count > 0 &&
                !requested.Overlaps(previous))
            {
                return TrafficBatchReservationResult.Rejected(
                    index,
                    new ReservationResult(
                        ReservationOutcome.DiscontinuousChange));
            }

            foreach (GridPosition cell in segment)
            {
                if (plannedOwners.TryGetValue(
                        cell,
                        out string? plannedOwner) &&
                    !string.Equals(
                        plannedOwner,
                        request.RobotId,
                        StringComparison.Ordinal))
                {
                    return TrafficBatchReservationResult.Rejected(
                        index,
                        new ReservationResult(
                            ReservationOutcome.BlockedByOccupancy,
                            plannedOwner,
                            cell));
                }

                string? owner = _table.GetOwner(cell);
                if (owner is null ||
                    string.Equals(
                        owner,
                        request.RobotId,
                        StringComparison.Ordinal))
                {
                    continue;
                }

                return TrafficBatchReservationResult.Rejected(
                    index,
                    new ReservationResult(
                        ReservationOutcome.BlockedByOccupancy,
                        owner,
                        cell));
            }

            foreach (GridPosition cell in segment)
            {
                plannedOwners[cell] = request.RobotId;
            }

            operations.Add(new BatchReservationOperation(
                request.RobotId,
                segment,
                previous,
                requested));
        }

        if (operations.Count == 0)
        {
            return TrafficBatchReservationResult.Granted;
        }

        // 版本耗尽必须在任何持有格变更前暴露。
        EnsureRevisionCanAdvance();
        foreach (BatchReservationOperation operation in operations)
        {
            var granted = new List<GridPosition>(
                operation.Segment.Length);
            var grantedCells = new HashSet<GridPosition>();
            foreach (GridPosition cell in operation.Segment)
            {
                if (!grantedCells.Add(cell))
                {
                    continue;
                }

                if (!_table.TryReserve(cell, operation.RobotId))
                {
                    throw new InvalidOperationException(
                        $"批量预约预检后，机器人 {operation.RobotId} " +
                        $"仍无法取得格 ({cell.Row}, {cell.Column})。");
                }

                granted.Add(cell);
            }

            foreach (GridPosition cell in operation.Previous)
            {
                if (!operation.Requested.Contains(cell))
                {
                    _table.Release(cell, operation.RobotId);
                }
            }

            _holds[operation.RobotId] = granted;
            _waitFor.Remove(operation.RobotId);
        }

        _revision++;
        return TrafficBatchReservationResult.Granted;
    }

    /// <summary>释放某机器人的整段预约。</summary>
    /// <returns>释放成功（或本来就没有预约）返回 true。</returns>
    public bool Release(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);

        if (!_holds.TryGetValue(robotId, out List<GridPosition>? cells))
        {
            _waitFor.Remove(robotId);
            return true;
        }

        EnsureRevisionCanAdvance();
        _waitFor.Remove(robotId);
        foreach (GridPosition cell in cells)
        {
            _table.Release(cell, robotId);
        }

        _holds.Remove(robotId);
        _revision++;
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

    /// <summary>返回等待图的确定性只读副本。</summary>
    public IReadOnlyDictionary<string, IReadOnlyList<string>>
        GetWaitForEdgesCopy()
    {
        var copy =
            new SortedDictionary<string, IReadOnlyList<string>>(
                StringComparer.Ordinal);
        foreach ((string waiter, HashSet<string> blockers) in _waitFor)
        {
            copy[waiter] = Array.AsReadOnly(
                blockers.OrderBy(id => id, StringComparer.Ordinal).ToArray());
        }

        return new ReadOnlyDictionary<string, IReadOnlyList<string>>(copy);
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
        EnsureRevisionCanAdvance();
        _table.Clear();
        _holds.Clear();
        _waitFor.Clear();
        _revision++;
    }

    private void EnsureRevisionCanAdvance()
    {
        if (_revision == long.MaxValue)
        {
            throw new InvalidOperationException(
                "交通预约版本已达到可表示上限。");
        }
    }

    private static void ValidateSegmentCells(
        IReadOnlyList<GridPosition> segment)
    {
        for (int index = 0; index < segment.Count; index++)
        {
            GridPosition cell = segment[index];
            if (cell.Row < 0 || cell.Column < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(segment),
                    cell,
                    $"通行申请格[{index}]的行列索引不得为负数。");
            }
        }
    }

    private sealed record BatchReservationOperation(
        string RobotId,
        GridPosition[] Segment,
        HashSet<GridPosition> Previous,
        HashSet<GridPosition> Requested);
}
