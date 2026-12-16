using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum TrafficBatchMemberState
{
    Active,
    Suspended,
}

public enum TrafficBatchJoinOutcome
{
    Joined,
    AlreadyMember,
    UnknownEntryCell,
    CellOccupied,
    CellHasPendingAdvance,
    WouldOvertakeExistingMember,
}

public enum TrafficBatchProposalOutcome
{
    Proposed,
    AlreadyProposed,
    NotMember,
    MemberSuspended,
    NoLongerAtObservedCell,
    TargetNotAllowed,
    TargetOccupiedByMember,
    TargetHasPendingAdvance,
}

public enum TrafficBatchCommitOutcome
{
    Committed,
    Exited,
    TrafficCommitRejected,
    UnknownOrCompletedToken,
    ContractChanged,
}

public sealed record TrafficBatchMemberSnapshot(
    string RobotId,
    GridPosition CurrentCell,
    TrafficBatchMemberState State,
    long PositionVersion,
    GridPosition? PendingTargetCell);

public sealed record TrafficBatchAdvanceProposal(
    long Token,
    string RobotId,
    GridPosition FromCell,
    GridPosition ToCell,
    bool IsExit,
    long ContractRevision,
    long ExpectedPositionVersion);

public sealed record TrafficBatchProposalResult(
    TrafficBatchProposalOutcome Outcome,
    TrafficBatchAdvanceProposal? Proposal = null,
    string? Detail = null);

public sealed record TrafficBatchCommitResult(
    TrafficBatchCommitOutcome Outcome,
    string RobotId,
    GridPosition? CurrentCell,
    long ContractRevision);

/// <summary>
/// TRAF批次推进的独立事实合同。它只记录成员当前格与待提交推进提案，不写空间表，
/// 也不授予通行权。调用方只能在真实TRAF移动提交成功后，向确认回调返回成功；
/// 回调失败时不推进位置。空间所有权始终由TRAF独占预约保证。
/// </summary>
public sealed class TrafficBatchProgressionContract
{
    private readonly string _batchId;
    private readonly Dictionary<GridPosition, int> _cellOrder;
    private readonly HashSet<GridPosition> _entryCells;
    private readonly Dictionary<GridPosition, IReadOnlySet<GridPosition>> _exits;
    private readonly Dictionary<string, Member> _members =
        new(StringComparer.Ordinal);
    private readonly Dictionary<long, PendingAdvance> _pending =
        new();
    private long _lastCompletedToken;
    private long _nextToken = 1;

    public TrafficBatchProgressionContract(
        string batchId,
        IReadOnlyList<GridPosition> orderedProgressionCells,
        IReadOnlySet<GridPosition> entryCells,
        IReadOnlyDictionary<GridPosition, IReadOnlySet<GridPosition>> exits)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        ArgumentNullException.ThrowIfNull(orderedProgressionCells);
        ArgumentNullException.ThrowIfNull(entryCells);
        ArgumentNullException.ThrowIfNull(exits);
        if (orderedProgressionCells.Count < 2)
        {
            throw new ArgumentException(
                "批次推进至少需要两个有序格。",
                nameof(orderedProgressionCells));
        }

        _cellOrder = new Dictionary<GridPosition, int>();
        for (int index = 0;
             index < orderedProgressionCells.Count;
             index++)
        {
            if (!_cellOrder.TryAdd(
                    orderedProgressionCells[index],
                    index))
            {
                throw new ArgumentException(
                    "批次推进格不能重复。",
                    nameof(orderedProgressionCells));
            }
        }
        if (entryCells.Count == 0
            || entryCells.Any(cell => !_cellOrder.ContainsKey(cell)))
        {
            throw new ArgumentException(
                "批次入口必须是非空推进格集合。",
                nameof(entryCells));
        }
        _entryCells = entryCells.ToHashSet();
        _exits = new Dictionary<GridPosition, IReadOnlySet<GridPosition>>();
        foreach ((GridPosition from, IReadOnlySet<GridPosition> targets) in exits)
        {
            if (!_cellOrder.ContainsKey(from)
                || targets is null
                || targets.Count == 0
                || targets.Any(target =>
                    _cellOrder.ContainsKey(target)
                    || Math.Abs(target.Row - from.Row)
                        + Math.Abs(target.Column - from.Column) != 1))
            {
                throw new ArgumentException(
                    "批次出口必须从推进域内指向域外非空格。",
                    nameof(exits));
            }
            _exits[from] = targets.ToHashSet();
        }

        _batchId = batchId.Trim();
    }

    public string BatchId => _batchId;

    public long Revision { get; private set; }

    public int MemberCount => _members.Count;

    public int PendingProposalCount => _pending.Count;

    public IReadOnlyList<TrafficBatchMemberSnapshot> CaptureMembers() =>
        Array.AsReadOnly(_members.Values
            .OrderBy(member => _cellOrder[member.CurrentCell])
            .ThenBy(member => member.RobotId, StringComparer.Ordinal)
            .Select(member => member.ToSnapshot(
                _pending.Values
                    .FirstOrDefault(item =>
                        ReferenceEquals(item.Member, member))
                    ?.Proposal.ToCell))
            .ToArray());

    public TrafficBatchJoinOutcome TryJoin(
        string robotId,
        GridPosition entryCell,
        long tick)
    {
        ValidateRobotId(robotId);
        ValidateTick(tick);
        if (_members.ContainsKey(robotId))
        {
            return TrafficBatchJoinOutcome.AlreadyMember;
        }
        if (!_entryCells.Contains(entryCell))
        {
            return TrafficBatchJoinOutcome.UnknownEntryCell;
        }
        if (IsOccupied(entryCell, exceptRobotId: null))
        {
            return TrafficBatchJoinOutcome.CellOccupied;
        }
        if (HasPendingTarget(entryCell, exceptRobotId: null))
        {
            return TrafficBatchJoinOutcome.CellHasPendingAdvance;
        }

        int entryOrder = _cellOrder[entryCell];
        if (_members.Values.Any(member =>
                _cellOrder[member.CurrentCell] < entryOrder))
        {
            return TrafficBatchJoinOutcome.WouldOvertakeExistingMember;
        }

        _members.Add(
            robotId,
            new Member(
                robotId,
                entryCell,
                TrafficBatchMemberState.Active));
        Revision++;
        return TrafficBatchJoinOutcome.Joined;
    }

    /// <summary>
    /// 只创建下一邻格或已配置出口的推进提案，不授予空间，也不改变成员位置。
    /// </summary>
    public TrafficBatchProposalResult TryBeginAdvance(
        string robotId,
        GridPosition targetCell,
        long tick)
    {
        ValidateRobotId(robotId);
        ValidateTick(tick);
        if (!_members.TryGetValue(robotId, out Member? member))
        {
            return new(TrafficBatchProposalOutcome.NotMember);
        }
        if (member.State != TrafficBatchMemberState.Active)
        {
            return new(TrafficBatchProposalOutcome.MemberSuspended);
        }
        if (_pending.Values.Any(item =>
                string.Equals(
                    item.Proposal.RobotId,
                    robotId,
                    StringComparison.Ordinal)))
        {
            return new(TrafficBatchProposalOutcome.AlreadyProposed);
        }

        GridPosition current = member.CurrentCell;
        int currentOrder = _cellOrder[current];
        bool corridorNext =
            _cellOrder.TryGetValue(targetCell, out int targetOrder)
            && targetOrder == currentOrder + 1;
        bool configuredExit =
            _exits.TryGetValue(current, out IReadOnlySet<GridPosition>? exits)
            && exits.Contains(targetCell);
        if (!corridorNext && !configuredExit)
        {
            return new(TrafficBatchProposalOutcome.TargetNotAllowed);
        }
        if (IsOccupied(targetCell, robotId))
        {
            return new(TrafficBatchProposalOutcome.TargetOccupiedByMember);
        }
        if (HasPendingTarget(targetCell, robotId))
        {
            return new(TrafficBatchProposalOutcome.TargetHasPendingAdvance);
        }

        long token = _nextToken;
        if (_nextToken == long.MaxValue)
        {
            throw new InvalidOperationException(
                "批次推进令牌已耗尽。");
        }
        _nextToken++;
        var proposal = new TrafficBatchAdvanceProposal(
            token,
            robotId,
            current,
            targetCell,
            configuredExit,
            Revision,
            member.PositionVersion);
        _pending.Add(token, new PendingAdvance(proposal, member));
        Revision++;
        return new(
            TrafficBatchProposalOutcome.Proposed,
            proposal);
    }

    /// <summary>
    /// 在调用方提供的真实提交成功后推进批次事实。回调返回 false 时清除提案且
    /// 不移动成员；调用方负责先按Fleet提交边界释放/收缩真实预约。
    /// </summary>
    public TrafficBatchCommitResult TryCommitAdvance(
        long token,
        Func<bool> trafficCommit)
    {
        ArgumentNullException.ThrowIfNull(trafficCommit);
        if (token == _lastCompletedToken)
        {
            return new(
                TrafficBatchCommitOutcome.UnknownOrCompletedToken,
                string.Empty,
                null,
                Revision);
        }
        if (!_pending.Remove(token, out PendingAdvance? pending))
        {
            return new(
                TrafficBatchCommitOutcome.UnknownOrCompletedToken,
                string.Empty,
                null,
                Revision);
        }

        TrafficBatchAdvanceProposal proposal = pending.Proposal;
        Member member = pending.Member;
        if (!_members.TryGetValue(
                proposal.RobotId,
                out Member? currentMember)
            || !ReferenceEquals(currentMember, member)
            || member.State != TrafficBatchMemberState.Active
            || member.CurrentCell != proposal.FromCell
            || member.PositionVersion != proposal.ExpectedPositionVersion)
        {
            Revision++;
            return new(
                TrafficBatchCommitOutcome.ContractChanged,
                proposal.RobotId,
                currentMember?.CurrentCell,
                Revision);
        }

        bool committed;
        try
        {
            committed = trafficCommit();
        }
        catch
        {
            Revision++;
            throw;
        }
        if (!committed)
        {
            Revision++;
            return new(
                TrafficBatchCommitOutcome.TrafficCommitRejected,
                proposal.RobotId,
                member.CurrentCell,
                Revision);
        }

        _lastCompletedToken = Math.Max(_lastCompletedToken, token);
        Revision++;
        if (proposal.IsExit)
        {
            _members.Remove(proposal.RobotId);
            return new(
                TrafficBatchCommitOutcome.Exited,
                proposal.RobotId,
                proposal.ToCell,
                Revision);
        }

        member.CurrentCell = proposal.ToCell;
        member.PositionVersion++;
        return new(
            TrafficBatchCommitOutcome.Committed,
            proposal.RobotId,
            member.CurrentCell,
            Revision);
    }

    /// <summary>调用方已取消或撤销真实交通预约后，显式作废未提交提案。</summary>
    public bool TryAbortAdvance(long token)
    {
        if (!_pending.Remove(token))
        {
            return false;
        }
        Revision++;
        return true;
    }

    public TrafficBatchProposalOutcome Suspend(
        string robotId,
        string reason)
    {
        ValidateRobotId(robotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (!_members.TryGetValue(robotId, out Member? member))
        {
            return TrafficBatchProposalOutcome.NotMember;
        }
        if (_pending.Values.Any(item =>
                ReferenceEquals(item.Member, member)))
        {
            return TrafficBatchProposalOutcome.AlreadyProposed;
        }
        member.State = TrafficBatchMemberState.Suspended;
        Revision++;
        return TrafficBatchProposalOutcome.Proposed;
    }

    public bool Resume(string robotId)
    {
        ValidateRobotId(robotId);
        if (!_members.TryGetValue(robotId, out Member? member)
            || member.State != TrafficBatchMemberState.Suspended)
        {
            return false;
        }
        member.State = TrafficBatchMemberState.Active;
        Revision++;
        return true;
    }

    private bool IsOccupied(
        GridPosition cell,
        string? exceptRobotId) =>
        _members.Values.Any(member =>
            member.CurrentCell == cell
            && !string.Equals(
                member.RobotId,
                exceptRobotId,
                StringComparison.Ordinal));

    private bool HasPendingTarget(
        GridPosition cell,
        string? exceptRobotId) =>
        _pending.Values.Any(item =>
            item.Proposal.ToCell == cell
            && !string.Equals(
                item.Proposal.RobotId,
                exceptRobotId,
                StringComparison.Ordinal));

    private static void ValidateRobotId(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (robotId.Length > 128
            || robotId.Any(char.IsControl)
            || !string.Equals(
                robotId,
                robotId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "机器人标识必须规范、无控制字符且不超过128字符。",
                nameof(robotId));
        }
    }

    private static void ValidateTick(long tick)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
    }

    private sealed class Member(
        string robotId,
        GridPosition currentCell,
        TrafficBatchMemberState state)
    {
        public string RobotId { get; } = robotId;
        public GridPosition CurrentCell { get; set; } = currentCell;
        public TrafficBatchMemberState State { get; set; } = state;
        public long PositionVersion { get; set; }

        public TrafficBatchMemberSnapshot ToSnapshot(
            GridPosition? pendingTargetCell) =>
            new(
                RobotId,
                CurrentCell,
                State,
                PositionVersion,
                pendingTargetCell);
    }

    private sealed record PendingAdvance(
        TrafficBatchAdvanceProposal Proposal,
        Member Member);
}
