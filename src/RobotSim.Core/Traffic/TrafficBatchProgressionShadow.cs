using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record TrafficBatchObservedRobot(
    string RobotId,
    GridPosition CurrentCell,
    string? CurrentCellOwner,
    bool HasValidCell);

public sealed record TrafficBatchShadowTick(
    long Tick,
    IReadOnlyList<TrafficBatchObservedRobot> Robots);

public interface ITrafficBatchProgressionShadowObserver
{
    void Observe(TrafficBatchShadowTick tick);
}

public sealed record TrafficBatchShadowDefinition(
    string BatchId,
    IReadOnlyList<GridPosition> OrderedProgressionCells,
    IReadOnlySet<GridPosition> EntryCells,
    IReadOnlyDictionary<GridPosition, IReadOnlySet<GridPosition>> Exits);

public sealed record TrafficBatchShadowScopeSnapshot(
    string BatchId,
    TrafficBatchDirection Direction,
    long ContractRevision,
    int MemberCount,
    long JoinedCount,
    long ProposedCount,
    long CommittedCount,
    long ExitedCount,
    long DivergenceCount,
    long OwnerMismatchCount,
    string? FirstDivergence,
    string? LastDivergence,
    IReadOnlyList<TrafficBatchShadowMemberSnapshot> Members);

public sealed record TrafficBatchShadowMemberSnapshot(
    string RobotId,
    GridPosition CurrentCell,
    TrafficBatchMemberState State);

public sealed record TrafficBatchShadowSnapshot(
    long ObservedTicks,
    long JoinedCount,
    long ProposedCount,
    long CommittedCount,
    long ExitedCount,
    long DivergenceCount,
    long OwnerMismatchCount,
    string? FirstDivergence,
    string? LastDivergence,
    IReadOnlyList<TrafficBatchShadowScopeSnapshot> Scopes);

/// <summary>
/// ADR-0058只读Sidecar：消费拍末实际位置与TRAF得主并用纯合同回放推进，不申请、
/// 不释放、不放行、不改变Fleet状态。合同分歧只计数供灰度前核对。
/// </summary>
public sealed class TrafficBatchProgressionShadowObserver
    : ITrafficBatchProgressionShadowObserver
{
    private readonly IReadOnlyList<Scope> _scopes;
    private long _observedTicks;
    private long _joined;
    private long _proposed;
    private long _committed;
    private long _exited;
    private long _divergences;
    private long _ownerMismatches;
    private string? _firstDivergence;
    private string? _lastDivergence;

    public TrafficBatchProgressionShadowObserver(
        IReadOnlyList<TrafficBatchShadowDefinition> definitions)
    {
        ArgumentNullException.ThrowIfNull(definitions);
        if (definitions.Count == 0)
        {
            throw new ArgumentException(
                "影子观察至少需要一个批次定义。",
                nameof(definitions));
        }
        TrafficBatchShadowDefinition[] snapshot = definitions.ToArray();
        if (snapshot.Any(item => item is null))
        {
            throw new ArgumentException(
                "影子批次定义不能包含null。",
                nameof(definitions));
        }
        if (snapshot
            .GroupBy(item => item.BatchId, StringComparer.Ordinal)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "影子批次编号不能重复。",
                nameof(definitions));
        }
        _scopes = snapshot
            .Select(item =>
            {
                var contract = new DynamicTrafficBatchProgressionContract(
                    item.BatchId,
                    item.OrderedProgressionCells,
                    item.EntryCells,
                    item.Exits);
                return new Scope(
                    contract,
                    item.OrderedProgressionCells
                        .Select((cell, index) => (cell, index))
                        .ToDictionary(
                            pair => pair.cell,
                            pair => pair.index));
            })
            .ToArray();
    }

    public void Observe(TrafficBatchShadowTick tick)
    {
        ArgumentNullException.ThrowIfNull(tick);
        _observedTicks++;
        var robots = tick.Robots.ToDictionary(
            robot => robot.RobotId,
            StringComparer.Ordinal);
        foreach (Scope scope in _scopes)
        {
            ObserveScope(scope, robots, tick.Tick);
        }
        _joined = _scopes.Sum(scope => scope.Joined);
        _proposed = _scopes.Sum(scope => scope.Proposed);
        _committed = _scopes.Sum(scope => scope.Committed);
        _exited = _scopes.Sum(scope => scope.Exited);
        _divergences = _scopes.Sum(scope => scope.Divergences);
        _ownerMismatches = _scopes.Sum(scope => scope.OwnerMismatches);
        _firstDivergence = _scopes
            .Select(scope => scope.FirstDivergence)
            .FirstOrDefault(item => item is not null);
        _lastDivergence = _scopes
            .Select(scope => scope.LastDivergence)
            .LastOrDefault(item => item is not null);
    }

    public TrafficBatchShadowSnapshot CaptureSnapshot() =>
        new(
            _observedTicks,
            _joined,
            _proposed,
            _committed,
            _exited,
            _divergences,
            _ownerMismatches,
            _firstDivergence,
            _lastDivergence,
            Array.AsReadOnly(_scopes
                .Select(scope => new TrafficBatchShadowScopeSnapshot(
                    scope.Contract.BatchId,
                    scope.Contract.Direction,
                    scope.Contract.Revision,
                    scope.Contract.MemberCount,
                    scope.Joined,
                    scope.Proposed,
                    scope.Committed,
                    scope.Exited,
                    scope.Divergences,
                    scope.OwnerMismatches,
                    scope.FirstDivergence,
                    scope.LastDivergence,
                    Array.AsReadOnly(scope.Contract.CaptureMembers()
                        .Select(member => new TrafficBatchShadowMemberSnapshot(
                            member.RobotId,
                            member.CurrentCell,
                            member.State))
                        .ToArray())))
                .ToArray()));

    private static void ObserveScope(
        Scope scope,
        IReadOnlyDictionary<string, TrafficBatchObservedRobot> robots,
        long tick)
    {
        // 先处理实际已经离域/推进的成员，再允许新的入口成员加入。
        List<DynamicTrafficBatchMemberSnapshot> moving = scope.Contract
            .CaptureMembers()
            .Where(member =>
                robots.TryGetValue(
                    member.RobotId,
                    out TrafficBatchObservedRobot? observed)
                && observed.HasValidCell
                && observed.CurrentCell != member.CurrentCell)
            .ToList();
        TrafficBatchDirection sortDirection = scope.Contract.Direction;
        if (sortDirection == TrafficBatchDirection.Undecided)
        {
            foreach (DynamicTrafficBatchMemberSnapshot member in moving)
            {
                if (!scope.CellOrder.TryGetValue(
                        robots[member.RobotId].CurrentCell,
                        out int targetOrder))
                {
                    continue;
                }
                int delta = targetOrder - member.Order;
                if (delta == 1)
                {
                    sortDirection = TrafficBatchDirection.Forward;
                    break;
                }
                if (delta == -1)
                {
                    sortDirection = TrafficBatchDirection.Reverse;
                    break;
                }
            }
        }
        moving = moving
            .OrderBy(member =>
                sortDirection == TrafficBatchDirection.Reverse
                    ? member.Order
                    : -member.Order)
            .ToList();
        foreach (DynamicTrafficBatchMemberSnapshot member in moving)
        {
            TrafficBatchObservedRobot observed =
                robots[member.RobotId];

            DynamicTrafficBatchProposalResult proposed =
                scope.Contract.TryBeginAdvance(
                    member.RobotId,
                    observed.CurrentCell,
                    tick);
            if (proposed.Outcome
                    != DynamicTrafficBatchProposalOutcome.Proposed
                || proposed.Proposal is not { } proposal)
            {
                scope.Diverge(
                    $"tick={tick}:{member.RobotId} 实际移动到 " +
                    $"{observed.CurrentCell}，合同拒绝 {proposed.Outcome}。");
                continue;
            }
            scope.Proposed++;
            if (!string.Equals(
                    observed.CurrentCellOwner,
                    member.RobotId,
                    StringComparison.Ordinal))
            {
                scope.OwnerMismatches++;
                scope.TrafficCommitRejected(tick, proposal);
                scope.Diverge(
                    $"tick={tick}:{member.RobotId} 实际到达 " +
                    $"{observed.CurrentCell} 但TRAF owner=" +
                    $"{observed.CurrentCellOwner ?? "无"}。");
                continue;
            }

            TrafficBatchCommitResult committed =
                scope.Contract.TryCommitAdvance(
                    proposal.Token,
                    () => true);
            if (committed.Outcome == TrafficBatchCommitOutcome.Exited)
            {
                scope.Committed++;
                scope.Exited++;
            }
            else if (committed.Outcome
                     == TrafficBatchCommitOutcome.Committed)
            {
                scope.Committed++;
            }
            else
            {
                scope.Diverge(
                    $"tick={tick}:{member.RobotId} 合同提交结果 " +
                    $"{committed.Outcome}。");
            }
        }

        foreach (TrafficBatchObservedRobot robot in robots.Values
                     .Where(robot => robot.HasValidCell
                         && scope.CellOrder.ContainsKey(robot.CurrentCell))
                     .OrderByDescending(robot =>
                         scope.CellOrder[robot.CurrentCell])
                     .ThenBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (scope.Contract.CaptureMembers().Any(member =>
                    string.Equals(
                        member.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal)))
            {
                continue;
            }
            DynamicTrafficBatchJoinOutcome joined =
                scope.Contract.TryJoin(
                robot.RobotId,
                robot.CurrentCell,
                tick);
            if (joined == DynamicTrafficBatchJoinOutcome.Joined)
            {
                scope.Joined++;
            }
            else if (joined
                     != DynamicTrafficBatchJoinOutcome.AlreadyMember)
            {
                scope.Diverge(
                    $"tick={tick}:{robot.RobotId} 进入 " +
                    $"{robot.CurrentCell}，合同拒绝 {joined}。");
            }
        }
    }

    private sealed class Scope(
        DynamicTrafficBatchProgressionContract contract,
        IReadOnlyDictionary<GridPosition, int> cellOrder)
    {
        public DynamicTrafficBatchProgressionContract Contract { get; } =
            contract;
        public IReadOnlyDictionary<GridPosition, int> CellOrder { get; } =
            cellOrder;
        public long Joined { get; set; }
        public long Proposed { get; set; }
        public long Committed { get; set; }
        public long Exited { get; set; }
        public long Divergences { get; set; }
        public long OwnerMismatches { get; set; }
        public string? FirstDivergence { get; private set; }
        public string? LastDivergence { get; private set; }

        public void Diverge(string detail)
        {
            Divergences++;
            FirstDivergence ??= detail;
            LastDivergence = detail;
        }

        public void TrafficCommitRejected(
            long tick,
            DynamicTrafficBatchAdvanceProposal proposal)
        {
            // 影子从不触碰真实交通；合同提案必须显式作废，避免占用影子目标。
            Contract.TryAbortAdvance(proposal.Token);
        }
    }
}
