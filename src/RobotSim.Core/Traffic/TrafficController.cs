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

    /// <summary>
    /// 动态批次推进合同尚未允许该下一段；在写入TRAF或下发动作前拒绝。
    /// </summary>
    RejectedByTrafficBatchProgression = 6,
}

/// <summary>一次通行申请的结果详情。</summary>
/// <param name="Outcome">结果。</param>
/// <param name="BlockingRobotId">阻塞方。仅在 <see cref="ReservationOutcome.BlockedByOccupancy"/> 时有值。</param>
/// <param name="BlockingCell">被占用的格。同上。</param>
/// <param name="LeaseTokens">
/// 自动预约通过租约门禁后实际匹配到的租约令牌。人工、退让、恢复和非租约场景为空。
/// 这些令牌是本次准入的审计凭证，不构成第二套空间所有权。
/// </param>
/// <param name="GrantedCells">
/// 策略实际授予的连续前缀；null 表示沿用完整申请段。仅已授予结果可携带，
/// 执行侧必须据此规划命令，不能按原始申请段越权运动。
/// </param>
public readonly record struct ReservationResult(
    ReservationOutcome Outcome,
    string? BlockingRobotId = null,
    GridPosition? BlockingCell = null,
    IReadOnlyList<string>? LeaseTokens = null,
    IReadOnlyList<GridPosition>? GrantedCells = null)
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
            if (GrantedCells is not null)
            {
                throw new ArgumentException(
                    "占位拒绝不得携带实际授予段。",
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

        if (GrantedCells is not null
            && (Outcome != ReservationOutcome.Granted
                || GrantedCells.Count == 0
                || GrantedCells.Any(cell =>
                    cell.Row < 0 || cell.Column < 0)
                || GrantedCells.Distinct().Count()
                    != GrantedCells.Count))
        {
            throw new ArgumentException(
                "只有已授予预约才能携带非空、非负且不重复的实际授予段。",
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

public sealed record TrafficTailRetention(
    string OwnerRobotId,
    IReadOnlyList<GridPosition> MandatoryCells);

public readonly record struct TrafficReclaimableReservationResult(
    ReservationResult Reservation,
    int ReclaimedOwners,
    int ReleasedCells);

public readonly record struct TrafficPhysicalHandoffResult(
    ReservationResult Reservation,
    int ReleasedLeaderCells);

public readonly record struct TrafficObservedPrefixReleaseResult(
    bool Released,
    int ReleasedCells);

public interface IReclaimableTrafficTransactionPolicy
{
    TrafficReclaimableReservationResult TryReserveWithReclaim(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        IReadOnlyList<TrafficTailRetention> retentions,
        bool recordWaitRelation);
}

public interface IPhysicalTrafficHandoffPolicy
{
    TrafficPhysicalHandoffResult TryCommitObservedHandoff(
        string leaderRobotId,
        GridPosition observedCell,
        string followerRobotId,
        IReadOnlyList<GridPosition> followerSegment,
        bool recordWaitRelation,
        bool releaseOnlyRequestedPrefix = false);
}

public interface IObservedPrefixReleaseTrafficPolicy
{
    TrafficObservedPrefixReleaseResult TryReleaseObservedPrefix(
        string robotId,
        GridPosition observedCell,
        IReadOnlySet<GridPosition>? excludedCells = null);
}

public interface IBlockedRequesterTailShrinkPolicy
{
    int TryShrinkBlockedRequesterToCurrent(
        string robotId,
        GridPosition currentCell);

    int TryTrimBlockedRequesterBeyondRequestedPrefix(
        string robotId,
        IReadOnlyList<GridPosition> requestedSegment,
        GridPosition blockingCell);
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
      ITrafficPolicyCheckpoint,
      IReclaimableTrafficTransactionPolicy,
      IPhysicalTrafficHandoffPolicy,
      IObservedPrefixReleaseTrafficPolicy,
      IBlockedRequesterTailShrinkPolicy
{
    public string PolicyId => nameof(TrafficController);

    private readonly GridReservationTable _table = new();
    private readonly IntersectionMap _intersections;

    /// <summary>等待关系：等待者 → 当前阻止它前进的全部机器人。用于死锁检测。</summary>
    private readonly Dictionary<string, HashSet<string>> _waitFor = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<GridPosition>>
        _waitBlockedCells = new(StringComparer.Ordinal);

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
        if (_waitFor.Count != _waitBlockedCells.Count
            || _waitBlockedCells.Any(pair =>
                !_waitFor.ContainsKey(pair.Key)
                || pair.Value.Count == 0))
        {
            throw new InvalidOperationException(
                "交通控制器的等待边缺少阻塞格证据。");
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
            || checkpoint.WaitFor.Count != 0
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
        _waitBlockedCells.Clear();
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
        HashSet<GridPosition>? blockingCells = null;
        string? firstBlocker = null;
        GridPosition? firstBlockingCell = null;

        foreach (GridPosition cell in segment)
        {
            string? owner = _table.GetOwner(cell);
            if (owner is not null && owner != robotId)
            {
                blockers ??= new HashSet<string>(StringComparer.Ordinal);
                blockingCells ??= new HashSet<GridPosition>();
                blockers.Add(owner);
                blockingCells.Add(cell);
                firstBlocker ??= owner;
                firstBlockingCell ??= cell;
            }
        }

        if (blockers is not null)
        {
            if (recordWaitRelation)
            {
                RecordWaitRelation(
                    robotId,
                    blockers,
                    blockingCells!);
            }
            else
            {
                ClearWaitRelation(robotId);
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
        ClearWaitRelation(robotId);
        ReconcileWaitRelations();
        _revision++;
        return new ReservationResult(ReservationOutcome.Granted);
    }

    /// <summary>
    /// 在单一版本推进中收缩多个owner的未承诺尾部并把可授予格转给请求方。
    /// 所有owner、必需前缀和目标格先只读验证；拒绝或异常时持有、等待边和版本全不变。
    /// </summary>
    public TrafficReclaimableReservationResult TryReserveWithReclaim(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        IReadOnlyList<TrafficTailRetention> retentions,
        bool recordWaitRelation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(segment);
        ArgumentNullException.ThrowIfNull(retentions);
        ValidateSegmentCells(segment);
        if (segment.Count == 0)
        {
            return new(
                new ReservationResult(ReservationOutcome.Granted),
                0,
                0);
        }

        _holds.TryGetValue(robotId, out List<GridPosition>? previousHold);
        var previous = previousHold is null
            ? new HashSet<GridPosition>()
            : new HashSet<GridPosition>(previousHold);
        var requested = new HashSet<GridPosition>(segment);
        if (previous.Count > 0 && !requested.Overlaps(previous))
        {
            return new(
                new ReservationResult(
                    ReservationOutcome.DiscontinuousChange),
                0,
                0);
        }

        var released = new HashSet<GridPosition>();
        var normalized =
            new List<(string Owner, GridPosition[] Mandatory)>();
        var owners = new HashSet<string>(StringComparer.Ordinal);
        foreach (TrafficTailRetention retention in retentions)
        {
            ArgumentNullException.ThrowIfNull(retention);
            string owner = retention.OwnerRobotId;
            ArgumentException.ThrowIfNullOrWhiteSpace(owner);
            ArgumentNullException.ThrowIfNull(
                retention.MandatoryCells);
            if (string.Equals(
                    owner,
                    robotId,
                    StringComparison.Ordinal)
                || !owners.Add(owner)
                || !_holds.TryGetValue(
                    owner,
                    out List<GridPosition>? held)
                || retention.MandatoryCells.Count == 0
                || retention.MandatoryCells.Count >= held.Count)
            {
                return RejectRetention();
            }
            GridPosition[] mandatory =
                retention.MandatoryCells.ToArray();
            if (mandatory.Any(cell =>
                    !held.Contains(cell)
                    || !string.Equals(
                        _table.GetOwner(cell),
                        owner,
                        StringComparison.Ordinal))
                || !held.Take(mandatory.Length).SequenceEqual(mandatory))
            {
                return RejectRetention();
            }
            for (int index = mandatory.Length;
                 index < held.Count;
                 index++)
            {
                if (!released.Add(held[index])
                    || !string.Equals(
                        _table.GetOwner(held[index]),
                        owner,
                        StringComparison.Ordinal))
                {
                    return RejectRetention();
                }
            }
            normalized.Add((owner, mandatory));
        }

        var blockers = new HashSet<string>(StringComparer.Ordinal);
        var blockingCells = new HashSet<GridPosition>();
        string? firstBlocker = null;
        GridPosition? firstBlockingCell = null;
        foreach (GridPosition cell in segment)
        {
            string? owner = _table.GetOwner(cell);
            if (owner is null
                || string.Equals(owner, robotId, StringComparison.Ordinal)
                || released.Contains(cell))
            {
                continue;
            }
            blockers.Add(owner);
            blockingCells.Add(cell);
            firstBlocker ??= owner;
            firstBlockingCell ??= cell;
        }
        if (blockers.Count > 0)
        {
            if (recordWaitRelation)
            {
                RecordWaitRelation(
                    robotId,
                    blockers,
                    blockingCells);
            }
            else
            {
                ClearWaitRelation(robotId);
            }
            return new(
                new ReservationResult(
                    ReservationOutcome.BlockedByOccupancy,
                    firstBlocker,
                    firstBlockingCell),
                0,
                0);
        }

        EnsureRevisionCanAdvance();
        Dictionary<string, List<GridPosition>> previousHolds =
            _holds.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToList(),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> previousWait =
            _waitFor.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<string>(
                    pair.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<GridPosition>> previousWaitCells =
            _waitBlockedCells.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<GridPosition>(pair.Value),
                StringComparer.Ordinal);
        try
        {
            foreach ((string owner, GridPosition[] mandatory) in normalized)
            {
                List<GridPosition> held = _holds[owner];
                for (int index = mandatory.Length;
                     index < held.Count;
                     index++)
                {
                    if (!_table.Release(held[index], owner))
                    {
                        throw new InvalidOperationException(
                            "多owner尾部事务无法释放已预检尾格。");
                    }
                }
                _holds[owner] = mandatory.ToList();
            }

            var granted = new List<GridPosition>(segment.Count);
            var grantedCells = new HashSet<GridPosition>();
            foreach (GridPosition cell in segment)
            {
                if (!grantedCells.Add(cell))
                {
                    continue;
                }
                if (!_table.TryReserve(cell, robotId))
                {
                    throw new InvalidOperationException(
                        "多owner尾部事务无法授予已预检目标格。");
                }
                granted.Add(cell);
            }
            foreach (GridPosition cell in previous)
            {
                if (!requested.Contains(cell))
                {
                    _table.Release(cell, robotId);
                }
            }
            _holds[robotId] = granted;
            ClearWaitRelation(robotId);
            ReconcileWaitRelations();
            _revision++;
            return new(
                new ReservationResult(ReservationOutcome.Granted),
                normalized.Count,
                released.Count);
        }
        catch
        {
            _table.Clear();
            _holds.Clear();
            foreach ((string owner, List<GridPosition> held) in
                     previousHolds)
            {
                _holds.Add(owner, held);
                foreach (GridPosition cell in held)
                {
                    _table.TryReserve(cell, owner);
                }
            }
            _waitFor.Clear();
            foreach ((string waiter, HashSet<string> ownersAfterRollback) in
                     previousWait)
            {
                _waitFor.Add(waiter, ownersAfterRollback);
            }
            _waitBlockedCells.Clear();
            foreach ((string waiter, HashSet<GridPosition> cellsAfterRollback) in
                     previousWaitCells)
            {
                _waitBlockedCells.Add(waiter, cellsAfterRollback);
            }
            throw;
        }
    }

    /// <summary>
    /// 物理位置确认后交接：前车已实际到达observedCell，只释放其在持有序列中的
    /// 已驶出前缀；同一Revision内保留前车余段并授予后车请求段。失败零修改。
    /// </summary>
    public TrafficPhysicalHandoffResult TryCommitObservedHandoff(
        string leaderRobotId,
        GridPosition observedCell,
        string followerRobotId,
        IReadOnlyList<GridPosition> followerSegment,
        bool recordWaitRelation,
        bool releaseOnlyRequestedPrefix = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(leaderRobotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(followerRobotId);
        ArgumentNullException.ThrowIfNull(followerSegment);
        if (string.Equals(
                leaderRobotId,
                followerRobotId,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "物理交接的领航者与跟随者不能相同。");
        }
        ValidateSegmentCells(followerSegment);
        if (followerSegment.Count == 0
            || !_holds.TryGetValue(
                leaderRobotId,
                out List<GridPosition>? leaderHold)
            || !string.Equals(
                _table.GetOwner(observedCell),
                leaderRobotId,
                StringComparison.Ordinal))
        {
            return RejectedHandoff(
                ReservationOutcome.BlockedByOccupancy,
                leaderRobotId,
                observedCell,
                followerRobotId,
                recordWaitRelation);
        }
        int observedIndex = leaderHold.IndexOf(observedCell);
        if (observedIndex <= 0
            || leaderHold.Take(observedIndex).Any(cell =>
                !string.Equals(
                    _table.GetOwner(cell),
                    leaderRobotId,
                    StringComparison.Ordinal)))
        {
            return new(
                new ReservationResult(
                    ReservationOutcome.DiscontinuousChange),
                0);
        }

        int releasedCount = observedIndex;
        if (releaseOnlyRequestedPrefix)
        {
            releasedCount = 0;
            var followerRequestedCells =
                new HashSet<GridPosition>(followerSegment);
            for (int index = 0; index < observedIndex; index++)
            {
                if (followerRequestedCells.Contains(leaderHold[index]))
                {
                    releasedCount = index + 1;
                }
            }
            if (releasedCount == 0)
            {
                return new(
                    new ReservationResult(
                        ReservationOutcome.DiscontinuousChange),
                    0);
            }
        }
        HashSet<GridPosition> released =
            leaderHold.Take(releasedCount).ToHashSet();
        GridPosition[] retained =
            leaderHold.Skip(releasedCount).ToArray();
        _holds.TryGetValue(
            followerRobotId,
            out List<GridPosition>? followerPreviousHold);
        var followerPrevious = followerPreviousHold is null
            ? new HashSet<GridPosition>()
            : new HashSet<GridPosition>(followerPreviousHold);
        var followerRequested =
            new HashSet<GridPosition>(followerSegment);
        if (followerPrevious.Count > 0
            && !followerRequested.Overlaps(followerPrevious))
        {
            return new(
                new ReservationResult(
                    ReservationOutcome.DiscontinuousChange),
                0);
        }
        var blockers = new HashSet<string>(StringComparer.Ordinal);
        string? firstBlocker = null;
        GridPosition? firstBlockingCell = null;
        foreach (GridPosition cell in followerSegment)
        {
            string? owner = _table.GetOwner(cell);
            if (owner is null
                || string.Equals(
                    owner,
                    followerRobotId,
                    StringComparison.Ordinal)
                || released.Contains(cell))
            {
                continue;
            }
            blockers.Add(owner);
            firstBlocker ??= owner;
            firstBlockingCell ??= cell;
        }
        if (blockers.Count > 0)
        {
            return RejectedHandoff(
                ReservationOutcome.BlockedByOccupancy,
                firstBlocker!,
                firstBlockingCell!.Value,
                followerRobotId,
                recordWaitRelation);
        }

        EnsureRevisionCanAdvance();
        Dictionary<string, List<GridPosition>> previousHolds =
            _holds.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToList(),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> previousWait =
            _waitFor.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<string>(
                    pair.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<GridPosition>> previousWaitCells =
            _waitBlockedCells.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<GridPosition>(pair.Value),
                StringComparer.Ordinal);
        try
        {
            foreach (GridPosition cell in released)
            {
                if (!_table.Release(cell, leaderRobotId))
                {
                    throw new InvalidOperationException(
                        "物理交接事务无法释放已驶出格。");
                }
            }
            _holds[leaderRobotId] = retained.ToList();

            var granted = new List<GridPosition>(
                followerSegment.Count);
            var unique = new HashSet<GridPosition>();
            foreach (GridPosition cell in followerSegment)
            {
                if (!unique.Add(cell))
                {
                    continue;
                }
                if (!_table.TryReserve(cell, followerRobotId))
                {
                    throw new InvalidOperationException(
                        "物理交接事务无法授予预检后的跟随段。");
                }
                granted.Add(cell);
            }
            foreach (GridPosition cell in followerPrevious)
            {
                if (!followerRequested.Contains(cell))
                {
                    _table.Release(cell, followerRobotId);
                }
            }
            _holds[followerRobotId] = granted;
            ClearWaitRelation(followerRobotId);
            ReconcileWaitRelations();
            _revision++;
            return new(
                new ReservationResult(ReservationOutcome.Granted),
                released.Count);
        }
        catch
        {
            _table.Clear();
            _holds.Clear();
            foreach ((string owner, List<GridPosition> held) in
                     previousHolds)
            {
                _holds.Add(owner, held);
                foreach (GridPosition cell in held)
                {
                    _table.TryReserve(cell, owner);
                }
            }
            _waitFor.Clear();
            foreach ((string waiter, HashSet<string> blockersAfter) in
                     previousWait)
            {
                _waitFor.Add(waiter, blockersAfter);
            }
            _waitBlockedCells.Clear();
            foreach ((string waiter, HashSet<GridPosition> cellsAfterRollback) in
                     previousWaitCells)
            {
                _waitBlockedCells.Add(waiter, cellsAfterRollback);
            }
            throw;
        }
    }

    /// <summary>
    /// 物理观察确认后，只收回机器人已经真实驶出的持有前缀。
    /// 不把格授予任何后车；下一拍由正常调度和申请流程竞争，等待边按格所有权同步重算。
    /// </summary>
    public TrafficObservedPrefixReleaseResult TryReleaseObservedPrefix(
        string robotId,
        GridPosition observedCell,
        IReadOnlySet<GridPosition>? excludedCells = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_holds.TryGetValue(
                robotId,
                out List<GridPosition>? held)
            || !string.Equals(
                _table.GetOwner(observedCell),
                robotId,
                StringComparison.Ordinal))
        {
            return new(false, 0);
        }
        int observedIndex = held.IndexOf(observedCell);
        if (observedIndex <= 0
            || held.Take(observedIndex).Any(cell =>
                !string.Equals(
                    _table.GetOwner(cell),
                    robotId,
                    StringComparison.Ordinal)))
        {
            return new(false, 0);
        }

        int releaseCount = observedIndex;
        if (excludedCells is not null)
        {
            releaseCount = 0;
            while (releaseCount < observedIndex
                && !excludedCells.Contains(held[releaseCount]))
            {
                releaseCount++;
            }
            if (releaseCount == 0)
            {
                return new(false, 0);
            }
        }
        GridPosition[] released = held
            .Take(releaseCount)
            .ToArray();
        GridPosition[] retained = held
            .Skip(releaseCount)
            .ToArray();
        EnsureRevisionCanAdvance();
        Dictionary<string, List<GridPosition>> previousHolds =
            _holds.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToList(),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> previousWait =
            _waitFor.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<string>(
                    pair.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<GridPosition>> previousWaitCells =
            _waitBlockedCells.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<GridPosition>(pair.Value),
                StringComparer.Ordinal);
        try
        {
            foreach (GridPosition cell in released)
            {
                if (!_table.Release(cell, robotId))
                {
                    throw new InvalidOperationException(
                        "物理观察后收缩无法释放已驶出前缀。");
                }
            }
            _holds[robotId] = retained.ToList();
            ReconcileWaitRelations();
            _revision++;
            return new(true, released.Length);
        }
        catch
        {
            _table.Clear();
            _holds.Clear();
            foreach ((string owner, List<GridPosition> cells) in
                     previousHolds)
            {
                _holds.Add(owner, cells);
                foreach (GridPosition cell in cells)
                {
                    _table.TryReserve(cell, owner);
                }
            }
            _waitFor.Clear();
            foreach ((string waiter, HashSet<string> blockers) in
                     previousWait)
            {
                _waitFor.Add(waiter, blockers);
            }
            _waitBlockedCells.Clear();
            foreach ((string waiter, HashSet<GridPosition> cells) in
                     previousWaitCells)
            {
                _waitBlockedCells.Add(waiter, cells);
            }
            throw;
        }
    }

    public int TryShrinkBlockedRequesterToCurrent(
        string robotId,
        GridPosition currentCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!_holds.TryGetValue(
                robotId,
                out List<GridPosition>? held)
            || held.Count <= 1)
        {
            return 0;
        }
        if (!held.Contains(currentCell)
            || !string.Equals(
                _table.GetOwner(currentCell),
                robotId,
                StringComparison.Ordinal))
        {
            return 0;
        }
        EnsureRevisionCanAdvance();
        Dictionary<string, List<GridPosition>> previousHolds =
            _holds.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToList(),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> previousWait =
            _waitFor.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<string>(
                    pair.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<GridPosition>> previousWaitCells =
            _waitBlockedCells.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<GridPosition>(pair.Value),
                StringComparer.Ordinal);
        try
        {
            foreach (GridPosition cell in held)
            {
                if (cell == currentCell)
                {
                    continue;
                }
                if (!_table.Release(cell, robotId))
                {
                    throw new InvalidOperationException(
                        "失败收窗事务无法释放申请者尾部。");
                }
            }
            int released = held.Count - 1;
            _holds[robotId] = new List<GridPosition>
            {
                currentCell,
            };
            ReconcileWaitRelations();
            _revision++;
            return released;
        }
        catch
        {
            _table.Clear();
            _holds.Clear();
            foreach ((string owner, List<GridPosition> cells) in
                     previousHolds)
            {
                _holds.Add(owner, cells);
                foreach (GridPosition cell in cells)
                {
                    _table.TryReserve(cell, owner);
                }
            }
            _waitFor.Clear();
            foreach ((string waiter, HashSet<string> blockers) in
                     previousWait)
            {
                _waitFor.Add(waiter, blockers);
            }
            _waitBlockedCells.Clear();
            foreach ((string waiter, HashSet<GridPosition> cells) in
                     previousWaitCells)
            {
                _waitBlockedCells.Add(waiter, cells);
            }
            throw;
        }
    }

    public int TryTrimBlockedRequesterBeyondRequestedPrefix(
        string robotId,
        IReadOnlyList<GridPosition> requestedSegment,
        GridPosition blockingCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(requestedSegment);
        if (requestedSegment.Count == 0
            || !_holds.TryGetValue(
                robotId,
                out List<GridPosition>? held)
            || held.Count <= 1
            || held[0] != requestedSegment[0]
            || !string.Equals(
                _table.GetOwner(held[0]),
                robotId,
                StringComparison.Ordinal))
        {
            return 0;
        }
        int blockingIndex = -1;
        for (int index = 0; index < requestedSegment.Count; index++)
        {
            if (requestedSegment[index] == blockingCell)
            {
                blockingIndex = index;
                break;
            }
        }
        if (blockingIndex <= 0)
        {
            return 0;
        }
        int retainedCount = 1;
        while (retainedCount < held.Count
            && retainedCount < blockingIndex
            && held[retainedCount]
                == requestedSegment[retainedCount])
        {
            retainedCount++;
        }
        if (retainedCount == held.Count)
        {
            return 0;
        }
        EnsureRevisionCanAdvance();
        Dictionary<string, List<GridPosition>> previousHolds =
            _holds.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.ToList(),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<string>> previousWait =
            _waitFor.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<string>(
                    pair.Value,
                    StringComparer.Ordinal),
                StringComparer.Ordinal);
        Dictionary<string, HashSet<GridPosition>> previousWaitCells =
            _waitBlockedCells.ToDictionary(
                pair => pair.Key,
                pair => new HashSet<GridPosition>(pair.Value),
                StringComparer.Ordinal);
        try
        {
            GridPosition[] released =
                held.Skip(retainedCount).ToArray();
            foreach (GridPosition cell in released)
            {
                if (!_table.Release(cell, robotId))
                {
                    throw new InvalidOperationException(
                        "路线感知收窗事务无法释放申请者无用尾部。");
                }
            }
            _holds[robotId] =
                held.Take(retainedCount).ToList();
            ReconcileWaitRelations();
            _revision++;
            return released.Length;
        }
        catch
        {
            _table.Clear();
            _holds.Clear();
            foreach ((string owner, List<GridPosition> cells) in
                     previousHolds)
            {
                _holds.Add(owner, cells);
                foreach (GridPosition cell in cells)
                {
                    _table.TryReserve(cell, owner);
                }
            }
            _waitFor.Clear();
            foreach ((string waiter, HashSet<string> blockers) in
                     previousWait)
            {
                _waitFor.Add(waiter, blockers);
            }
            _waitBlockedCells.Clear();
            foreach ((string waiter, HashSet<GridPosition> cells) in
                     previousWaitCells)
            {
                _waitBlockedCells.Add(waiter, cells);
            }
            throw;
        }
    }

    private TrafficPhysicalHandoffResult RejectedHandoff(
        ReservationOutcome outcome,
        string blockerId,
        GridPosition cell,
        string followerRobotId,
        bool recordWaitRelation)
    {
        if (recordWaitRelation)
        {
            RecordWaitRelation(
                followerRobotId,
                new HashSet<string>(
                    new[] { blockerId },
                    StringComparer.Ordinal),
                new HashSet<GridPosition> { cell });
        }
        else
        {
            ClearWaitRelation(followerRobotId);
        }
        return new(
            new ReservationResult(
                outcome,
                blockerId,
                cell),
            0);
    }

    private static TrafficReclaimableReservationResult RejectRetention() =>
        new(
            new ReservationResult(
                ReservationOutcome.DiscontinuousChange),
            0,
            0);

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
            ClearWaitRelation(operation.RobotId);
        }

        ReconcileWaitRelations();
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
            ClearWaitRelation(robotId);
            return true;
        }

        EnsureRevisionCanAdvance();
        ClearWaitRelation(robotId);
        foreach (GridPosition cell in cells)
        {
            _table.Release(cell, robotId);
        }

        _holds.Remove(robotId);
        ReconcileWaitRelations();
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
        _waitBlockedCells.Clear();
        _revision++;
    }

    private void RecordWaitRelation(
        string waiterRobotId,
        IEnumerable<string> blockingRobotIds,
        IEnumerable<GridPosition> blockingCells)
    {
        _waitFor[waiterRobotId] =
            blockingRobotIds.ToHashSet(StringComparer.Ordinal);
        _waitBlockedCells[waiterRobotId] =
            blockingCells.ToHashSet();
    }

    private void ClearWaitRelation(string robotId)
    {
        _waitFor.Remove(robotId);
        _waitBlockedCells.Remove(robotId);
    }

    /// <summary>
    /// 在所有权变化后按真实阻塞格重算等待边；同一格转给新owner时保留等待事实，
    /// 格被释放或改由等待者自己持有时只移除失效格。
    /// </summary>
    private void ReconcileWaitRelations()
    {
        foreach ((string waiter, HashSet<GridPosition> blockedCells) in
                 _waitBlockedCells.ToArray())
        {
            var remaining = new HashSet<GridPosition>();
            var blockers =
                new HashSet<string>(StringComparer.Ordinal);
            foreach (GridPosition cell in blockedCells)
            {
                string? owner = _table.GetOwner(cell);
                if (owner is null
                    || string.Equals(
                        owner,
                        waiter,
                        StringComparison.Ordinal))
                {
                    continue;
                }
                remaining.Add(cell);
                blockers.Add(owner);
            }
            if (remaining.Count == 0)
            {
                ClearWaitRelation(waiter);
                continue;
            }
            _waitBlockedCells[waiter] = remaining;
            _waitFor[waiter] = blockers;
        }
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
