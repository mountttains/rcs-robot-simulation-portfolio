using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum TrafficBatchDirection
{
    Undecided,
    Forward,
    Reverse,
}

public enum DynamicTrafficBatchJoinOutcome
{
    Joined,
    AlreadyMember,
    UnknownEntryCell,
    CellOccupied,
    CellHasPendingAdvance,
}

public enum DynamicTrafficBatchProposalOutcome
{
    Proposed,
    AlreadyProposed,
    NotMember,
    MemberSuspended,
    TargetNotAllowed,
    TargetAgainstBatchDirection,
    TargetOccupiedByMember,
    TargetHasPendingAdvance,
}

public sealed record DynamicTrafficBatchAdvanceProposal(
    long Token,
    string RobotId,
    GridPosition FromCell,
    GridPosition ToCell,
    TrafficBatchDirection ProposedDirection,
    bool IsExit,
    long ContractRevision,
    long ExpectedPositionVersion);

public sealed record DynamicTrafficBatchProposalResult(
    DynamicTrafficBatchProposalOutcome Outcome,
    DynamicTrafficBatchAdvanceProposal? Proposal = null);

public sealed record DynamicTrafficBatchMemberCheckpoint(
    string RobotId,
    GridPosition CurrentCell,
    int Order,
    TrafficBatchMemberState State,
    long PositionVersion);

public sealed record DynamicTrafficBatchPendingCheckpoint(
    long Token,
    DynamicTrafficBatchAdvanceProposal Proposal);

public sealed record DynamicTrafficBatchEntryClaimCheckpoint(
    string RobotId,
    TrafficBatchDirection Direction);

public sealed record DynamicTrafficBatchProgressionContractCheckpoint(
    string BatchId,
    TrafficBatchDirection Direction,
    long Revision,
    long NextToken,
    long LastCompletedToken,
    IReadOnlyList<DynamicTrafficBatchMemberCheckpoint> Members,
    IReadOnlyList<DynamicTrafficBatchPendingCheckpoint> Pending,
    bool PreserveDirectionWhileMultipleMembers = false,
    bool DeferDirectionFlipUntilEntryDrain = false,
    IReadOnlyList<DynamicTrafficBatchEntryClaimCheckpoint>?
        EntryClaims = null);

/// <summary>
/// ADR-0058第二版实验合同：方向由首个域内推进取得，保持到批次清空；新成员可从任意
/// 未占入口加入，不能越过当前方向逐格推进。合同仍不写TRAF或授予空间。
/// </summary>
public sealed class DynamicTrafficBatchProgressionContract
{
    private readonly Dictionary<GridPosition, int> _cellOrder;
    private readonly HashSet<GridPosition> _entryCells;
    private readonly Dictionary<GridPosition, IReadOnlySet<GridPosition>> _exits;
    private readonly Dictionary<string, Member> _members =
        new(StringComparer.Ordinal);
    private readonly Dictionary<long, PendingAdvance> _pending = new();
    private readonly Dictionary<string, TrafficBatchDirection> _entryClaims =
        new(StringComparer.Ordinal);
    private long _nextToken = 1;
    private long _lastCompletedToken;

    public DynamicTrafficBatchProgressionContract(
        string batchId,
        IReadOnlyList<GridPosition> orderedProgressionCells,
        IReadOnlySet<GridPosition> entryCells,
        IReadOnlyDictionary<GridPosition, IReadOnlySet<GridPosition>> exits,
        bool preserveDirectionWhileMultipleMembers = false,
        bool deferDirectionFlipUntilEntryDrain = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        ArgumentNullException.ThrowIfNull(orderedProgressionCells);
        ArgumentNullException.ThrowIfNull(entryCells);
        ArgumentNullException.ThrowIfNull(exits);
        BatchId = batchId.Trim();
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
        if (_cellOrder.Count < 2
            || entryCells.Count == 0
            || entryCells.Any(cell => !_cellOrder.ContainsKey(cell)))
        {
            throw new ArgumentException(
                "动态批次需要至少两个推进格和非空域内入口。",
                nameof(entryCells));
        }
        _entryCells = entryCells.ToHashSet();
        PreserveDirectionWhileMultipleMembers =
            preserveDirectionWhileMultipleMembers;
        DeferDirectionFlipUntilEntryDrain =
            deferDirectionFlipUntilEntryDrain;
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
                    "动态批次出口必须从推进域内指向相邻域外格。",
                    nameof(exits));
            }
            _exits[from] = targets.ToHashSet();
        }
    }

    public string BatchId { get; }
    public bool PreserveDirectionWhileMultipleMembers { get; }
    public bool DeferDirectionFlipUntilEntryDrain { get; }
    public TrafficBatchDirection Direction { get; private set; }
    public TrafficBatchDirection ClaimedDirection =>
        Direction != TrafficBatchDirection.Undecided
            ? Direction
            : _entryClaims.Values
                .Concat(_pending.Values.Select(
                    item => item.Proposal.ProposedDirection))
                .FirstOrDefault(direction =>
                    direction != TrafficBatchDirection.Undecided);
    public long Revision { get; private set; }
    public int MemberCount => _members.Count;
    public int PendingProposalCount => _pending.Count;
    public int EntryClaimCount => _entryClaims.Count;
    public bool HasEntryDirectionClaim(string robotId) =>
        _entryClaims.ContainsKey(robotId);

    public void Reset()
    {
        _members.Clear();
        _pending.Clear();
        _entryClaims.Clear();
        Direction = TrafficBatchDirection.Undecided;
        Revision = 0;
        _nextToken = 1;
        _lastCompletedToken = 0;
    }

    public DynamicTrafficBatchProgressionContractCheckpoint
        CaptureCheckpoint() =>
        new(
            BatchId,
            Direction,
            Revision,
            _nextToken,
            _lastCompletedToken,
            Array.AsReadOnly(_members.Values
                .Select(member => new DynamicTrafficBatchMemberCheckpoint(
                    member.RobotId,
                    member.CurrentCell,
                    member.Order,
                    member.State,
                    member.PositionVersion))
                .ToArray()),
            Array.AsReadOnly(_pending.Values
                .Select(item => new DynamicTrafficBatchPendingCheckpoint(
                    item.Proposal.Token,
                    item.Proposal))
                .ToArray()),
            PreserveDirectionWhileMultipleMembers,
            DeferDirectionFlipUntilEntryDrain,
            Array.AsReadOnly(_entryClaims
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new DynamicTrafficBatchEntryClaimCheckpoint(
                    pair.Key,
                    pair.Value))
                .ToArray()));

    public void RestoreCheckpoint(
        DynamicTrafficBatchProgressionContractCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!string.Equals(
                checkpoint.BatchId,
                BatchId,
                StringComparison.Ordinal)
            || !Enum.IsDefined(checkpoint.Direction)
            || checkpoint.Revision < 0
            || checkpoint.NextToken < 1
            || checkpoint.LastCompletedToken < 0
            || checkpoint.LastCompletedToken >= checkpoint.NextToken
            || checkpoint.Members is null
            || checkpoint.Pending is null
            || checkpoint.PreserveDirectionWhileMultipleMembers
                != PreserveDirectionWhileMultipleMembers
            || checkpoint.DeferDirectionFlipUntilEntryDrain
                != DeferDirectionFlipUntilEntryDrain)
        {
            throw new ArgumentException(
                "动态批次检查点标识、方向或版本非法。",
                nameof(checkpoint));
        }

        var members = new Dictionary<string, Member>(
            StringComparer.Ordinal);
        foreach (DynamicTrafficBatchMemberCheckpoint saved in
                 checkpoint.Members)
        {
            if (saved is null
                || !_cellOrder.TryGetValue(
                    saved.CurrentCell,
                    out int actualOrder)
                || actualOrder != saved.Order
                || !Enum.IsDefined(saved.State)
                || saved.PositionVersion < 0
                || string.IsNullOrWhiteSpace(saved.RobotId)
                || !members.TryAdd(
                    saved.RobotId,
                    new Member(
                        saved.RobotId,
                        saved.CurrentCell,
                        saved.Order,
                        saved.State,
                        saved.PositionVersion)))
            {
                throw new ArgumentException(
                    "动态批次检查点包含重复或越界成员。",
                    nameof(checkpoint));
            }
        }
        if (members.Count == 0
            && checkpoint.Direction != TrafficBatchDirection.Undecided
            || members.Values
                .GroupBy(member => member.CurrentCell)
                .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "动态批次检查点方向与成员占用不一致。",
                nameof(checkpoint));
        }

        var pending = new Dictionary<long, PendingAdvance>();
        foreach (DynamicTrafficBatchPendingCheckpoint saved in
                 checkpoint.Pending)
        {
            DynamicTrafficBatchAdvanceProposal? proposal =
                saved?.Proposal;
            if (saved is null
                || proposal is null
                || saved.Token != proposal.Token
                || saved.Token < 1
                || saved.Token >= checkpoint.NextToken
                || pending.ContainsKey(saved.Token)
                || !members.TryGetValue(
                    proposal.RobotId,
                    out Member? member)
                || member.State != TrafficBatchMemberState.Active
                || member.CurrentCell != proposal.FromCell
                || member.PositionVersion
                    != proposal.ExpectedPositionVersion
                || pending.Values.Any(item =>
                    string.Equals(
                        item.Proposal.RobotId,
                        proposal.RobotId,
                        StringComparison.Ordinal))
                || !ProposalTargetIsValid(
                    member,
                    proposal,
                    members,
                    pending.Values.Select(item => item.Proposal)))
            {
                throw new ArgumentException(
                    "动态批次检查点包含非法或过期推进提案。",
                    nameof(checkpoint));
            }
            pending.Add(
                saved.Token,
                new PendingAdvance(proposal, member));
        }
        TrafficBatchDirection[] pendingDirections = pending.Values
            .Select(item => item.Proposal.ProposedDirection)
            .Where(direction =>
                direction != TrafficBatchDirection.Undecided)
            .Distinct()
            .ToArray();
        if (pendingDirections.Length > 1
            && checkpoint.Direction == TrafficBatchDirection.Undecided)
        {
            throw new ArgumentException(
                "动态批次检查点在方向尚未提交时包含多个待提交方向。",
                nameof(checkpoint));
        }

        var entryClaims =
            new Dictionary<string, TrafficBatchDirection>(
                StringComparer.Ordinal);
        IReadOnlyList<DynamicTrafficBatchEntryClaimCheckpoint> claims =
            checkpoint.EntryClaims ??
            Array.Empty<DynamicTrafficBatchEntryClaimCheckpoint>();
        foreach (DynamicTrafficBatchEntryClaimCheckpoint saved in claims)
        {
            if (saved is null
                || string.IsNullOrWhiteSpace(saved.RobotId)
                || !Enum.IsDefined(saved.Direction)
                || saved.Direction == TrafficBatchDirection.Undecided
                || !entryClaims.TryAdd(
                    saved.RobotId,
                    saved.Direction))
            {
                throw new ArgumentException(
                    "动态批次检查点包含重复或非法入口方向承诺。",
                    nameof(checkpoint));
            }
        }

        _members.Clear();
        foreach ((string robotId, Member member) in members)
        {
            _members.Add(robotId, member);
        }
        _pending.Clear();
        foreach ((long token, PendingAdvance item) in pending)
        {
            _pending.Add(token, item);
        }
        _entryClaims.Clear();
        foreach ((string robotId, TrafficBatchDirection claimDirection)
                 in entryClaims)
        {
            _entryClaims.Add(robotId, claimDirection);
        }
        Direction = checkpoint.Direction;
        Revision = checkpoint.Revision;
        _nextToken = checkpoint.NextToken;
        _lastCompletedToken = checkpoint.LastCompletedToken;
    }

    public bool IsConfiguredExit(
        GridPosition from,
        GridPosition to) =>
        _exits.TryGetValue(from, out IReadOnlySet<GridPosition>? exits)
        && exits.Contains(to);

    public DynamicTrafficBatchJoinOutcome TryJoin(
        string robotId,
        GridPosition entryCell,
        long tick)
    {
        ValidateRobotId(robotId);
        ValidateTick(tick);
        if (_members.ContainsKey(robotId))
        {
            return DynamicTrafficBatchJoinOutcome.AlreadyMember;
        }
        if (!_entryCells.Contains(entryCell))
        {
            return DynamicTrafficBatchJoinOutcome.UnknownEntryCell;
        }
        if (IsOccupied(entryCell, exceptRobotId: null))
        {
            return DynamicTrafficBatchJoinOutcome.CellOccupied;
        }
        if (HasPendingTarget(entryCell, exceptRobotId: null))
        {
            return DynamicTrafficBatchJoinOutcome.CellHasPendingAdvance;
        }

        _members.Add(
            robotId,
            new Member(robotId, entryCell, _cellOrder[entryCell]));
        Revision++;
        return DynamicTrafficBatchJoinOutcome.Joined;
    }

    public bool TryClaimEntryDirection(
        string robotId,
        TrafficBatchDirection direction)
    {
        ValidateRobotId(robotId);
        if (direction is not
                (TrafficBatchDirection.Forward
                    or TrafficBatchDirection.Reverse))
        {
            return false;
        }
        if (_entryClaims.TryGetValue(
                robotId,
                out TrafficBatchDirection existing))
        {
            return existing == direction;
        }
        TrafficBatchDirection effective =
            Direction != TrafficBatchDirection.Undecided
                ? Direction
                : ClaimedDirection;
        bool activeOpposingDirection =
            effective != TrafficBatchDirection.Undecided
            && effective != direction
            && (_pending.Values.Any(item =>
                    item.Proposal.ProposedDirection == effective)
                || _entryClaims.Values.Any(claim =>
                    claim == effective));
        if (activeOpposingDirection
            || _entryClaims.Any(pair =>
                !string.Equals(
                    pair.Key,
                    robotId,
                    StringComparison.Ordinal)
                && pair.Value != direction))
        {
            return false;
        }
        _entryClaims[robotId] = direction;
        Revision++;
        return true;
    }

    public bool ReleaseEntryDirectionClaim(string robotId)
    {
        ValidateRobotId(robotId);
        if (!_entryClaims.Remove(robotId))
        {
            return false;
        }
        Revision++;
        return true;
    }

    public DynamicTrafficBatchProposalResult TryBeginAdvance(
        string robotId,
        GridPosition targetCell,
        long tick)
    {
        ValidateRobotId(robotId);
        ValidateTick(tick);
        if (!_members.TryGetValue(robotId, out Member? member))
        {
            return new(DynamicTrafficBatchProposalOutcome.NotMember);
        }
        if (member.State != TrafficBatchMemberState.Active)
        {
            return new(DynamicTrafficBatchProposalOutcome.MemberSuspended);
        }
        if (_pending.Values.Any(item =>
                string.Equals(
                    item.Proposal.RobotId,
                    robotId,
                    StringComparison.Ordinal)))
        {
            return new(DynamicTrafficBatchProposalOutcome.AlreadyProposed);
        }

        int currentOrder = member.Order;
        bool corridorTarget = _cellOrder.TryGetValue(
            targetCell,
            out int targetOrder);
        bool adjacentForward =
            corridorTarget && targetOrder == currentOrder + 1;
        bool adjacentReverse =
            corridorTarget && targetOrder == currentOrder - 1;
        bool configuredExit =
            _exits.TryGetValue(
                member.CurrentCell,
                out IReadOnlySet<GridPosition>? exits)
            && exits.Contains(targetCell);
        if (!adjacentForward && !adjacentReverse && !configuredExit)
        {
            return new(DynamicTrafficBatchProposalOutcome.TargetNotAllowed);
        }
        TrafficBatchDirection proposedDirection =
            configuredExit
                ? TrafficBatchDirection.Undecided
                : adjacentForward
                    ? TrafficBatchDirection.Forward
                    : TrafficBatchDirection.Reverse;
        if (proposedDirection != TrafficBatchDirection.Undecided
            && _entryClaims.Any(pair =>
                !pair.Value.Equals(proposedDirection)))
        {
            return new(
                DynamicTrafficBatchProposalOutcome
                    .TargetAgainstBatchDirection);
        }
        if (proposedDirection != TrafficBatchDirection.Undecided
            && Direction == TrafficBatchDirection.Undecided
            && _pending.Values.Any(item =>
                item.Proposal.ProposedDirection
                    != TrafficBatchDirection.Undecided
                && item.Proposal.ProposedDirection
                    != proposedDirection))
        {
            return new(
                DynamicTrafficBatchProposalOutcome
                    .TargetAgainstBatchDirection);
        }
        if (proposedDirection != TrafficBatchDirection.Undecided
            && Direction != TrafficBatchDirection.Undecided
            && proposedDirection != Direction
            && member.PositionVersion != 0
            && !MovesAwayFromOtherMembers(
                member,
                corridorTarget,
                targetOrder))
        {
            return new(
                DynamicTrafficBatchProposalOutcome
                    .TargetAgainstBatchDirection);
        }
        if (IsOccupied(targetCell, robotId))
        {
            return new(
                DynamicTrafficBatchProposalOutcome.TargetOccupiedByMember);
        }
        if (HasPendingTarget(targetCell, robotId))
        {
            return new(
                DynamicTrafficBatchProposalOutcome.TargetHasPendingAdvance);
        }

        long token = _nextToken;
        if (_nextToken == long.MaxValue)
        {
            throw new InvalidOperationException(
                "动态批次推进令牌已耗尽。");
        }
        _nextToken++;
        var proposal = new DynamicTrafficBatchAdvanceProposal(
            token,
            robotId,
            member.CurrentCell,
            targetCell,
            proposedDirection,
            configuredExit,
            Revision,
            member.PositionVersion);
        _pending.Add(token, new PendingAdvance(proposal, member));
        Revision++;
        return new(
            DynamicTrafficBatchProposalOutcome.Proposed,
            proposal);
    }

    public TrafficBatchCommitResult TryCommitAdvance(
        long token,
        Func<bool> trafficCommit,
        bool allowDirectionChange = true)
    {
        ArgumentNullException.ThrowIfNull(trafficCommit);
        if (token == _lastCompletedToken
            || !_pending.Remove(token, out PendingAdvance? pending))
        {
            return new(
                TrafficBatchCommitOutcome.UnknownOrCompletedToken,
                string.Empty,
                null,
                Revision);
        }
        DynamicTrafficBatchAdvanceProposal proposal =
            pending.Proposal;
        Member member = pending.Member;
        if (!_members.TryGetValue(
                proposal.RobotId,
                out Member? current)
            || !ReferenceEquals(current, member)
            || member.State != TrafficBatchMemberState.Active
            || member.CurrentCell != proposal.FromCell
            || member.PositionVersion != proposal.ExpectedPositionVersion)
        {
            Revision++;
            return new(
                TrafficBatchCommitOutcome.ContractChanged,
                proposal.RobotId,
                current?.CurrentCell,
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
            if (_members.Count == 0)
            {
                Direction = TrafficBatchDirection.Undecided;
            }
            return new(
                TrafficBatchCommitOutcome.Exited,
                proposal.RobotId,
                proposal.ToCell,
                Revision);
        }

        bool opposingStepPending = _pending.Values.Any(item =>
            item.Proposal.ProposedDirection
                != TrafficBatchDirection.Undecided
            && item.Proposal.ProposedDirection
                != proposal.ProposedDirection)
            || _entryClaims.Values.Any(direction =>
                direction != TrafficBatchDirection.Undecided
                && direction != proposal.ProposedDirection);
        if (Direction == TrafficBatchDirection.Undecided
            || proposal.ProposedDirection
                != TrafficBatchDirection.Undecided
                && !opposingStepPending
                && (!PreserveDirectionWhileMultipleMembers
                    || _members.Count <= 1)
                && allowDirectionChange)
        {
            Direction = proposal.ProposedDirection;
        }
        member.CurrentCell = proposal.ToCell;
        member.Order = _cellOrder[proposal.ToCell];
        member.PositionVersion++;
        return new(
            TrafficBatchCommitOutcome.Committed,
            proposal.RobotId,
            member.CurrentCell,
            Revision);
    }

    public bool TryAbortAdvance(long token)
    {
        if (!_pending.Remove(token))
        {
            return false;
        }
        Revision++;
        return true;
    }

    /// <summary>
    /// 撤销同一次准入中刚加入、尚未形成有效提案或物理推进的成员，
    /// 避免真实TRAF拒绝/方向门禁拒绝后留下没有空间事实的“幽灵成员”。
    /// </summary>
    public bool TryCancelUncommittedJoin(string robotId)
    {
        ValidateRobotId(robotId);
        if (!_members.TryGetValue(robotId, out Member? member)
            || member.PositionVersion != 0
            || member.State != TrafficBatchMemberState.Active
            || _pending.Values.Any(item =>
                ReferenceEquals(item.Member, member)))
        {
            return false;
        }
        _members.Remove(robotId);
        if (_members.Count == 0)
        {
            Direction = TrafficBatchDirection.Undecided;
        }
        Revision++;
        return true;
    }

    public DynamicTrafficBatchProposalOutcome Suspend(
        string robotId,
        string reason)
    {
        ValidateRobotId(robotId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        if (!_members.TryGetValue(robotId, out Member? member))
        {
            return DynamicTrafficBatchProposalOutcome.NotMember;
        }
        if (_pending.Values.Any(item => ReferenceEquals(item.Member, member)))
        {
            return DynamicTrafficBatchProposalOutcome.AlreadyProposed;
        }
        member.State = TrafficBatchMemberState.Suspended;
        Revision++;
        return DynamicTrafficBatchProposalOutcome.Proposed;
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

    /// <summary>
    /// 仅用于显式恢复边界已由TRAF确认的实际位置核对。允许挂起成员在域内沿
    /// 原方向恢复到相邻/后续格，或从配置出口离开；不替代空间所有权检查。
    /// </summary>
    public bool TryReconcileRecoveryPosition(
        string robotId,
        GridPosition actualCell)
    {
        ValidateRobotId(robotId);
        if (!_members.TryGetValue(robotId, out Member? member)
            || _pending.Values.Any(item =>
                ReferenceEquals(item.Member, member)))
        {
            return false;
        }
        if (actualCell == member.CurrentCell)
        {
            return true;
        }

        if (_cellOrder.TryGetValue(actualCell, out int actualOrder))
        {
            if (Direction == TrafficBatchDirection.Undecided)
            {
                Direction = actualOrder > member.Order
                    ? TrafficBatchDirection.Forward
                    : TrafficBatchDirection.Reverse;
            }
            member.CurrentCell = actualCell;
            member.Order = actualOrder;
            member.PositionVersion++;
            Revision++;
            return true;
        }

        if (!IsConfiguredExit(member.CurrentCell, actualCell))
        {
            return false;
        }
        _members.Remove(robotId);
        if (_members.Count == 0)
        {
            Direction = TrafficBatchDirection.Undecided;
        }
        Revision++;
        return true;
    }

    public IReadOnlyList<DynamicTrafficBatchMemberSnapshot>
        CaptureMembers() => Array.AsReadOnly(_members.Values
            .OrderBy(member => member.Order)
            .ThenBy(member => member.RobotId, StringComparer.Ordinal)
            .Select(member => new DynamicTrafficBatchMemberSnapshot(
                member.RobotId,
                member.CurrentCell,
                member.Order,
                member.State,
                _pending.Values
                    .FirstOrDefault(item =>
                        ReferenceEquals(item.Member, member))
                    ?.Proposal.ToCell))
            .ToArray());

    private bool IsOccupied(GridPosition cell, string? exceptRobotId) =>
        _members.Values.Any(member =>
            member.CurrentCell == cell
            && !string.Equals(
                member.RobotId,
                exceptRobotId,
                StringComparison.Ordinal));

    private bool ProposalTargetIsValid(
        Member member,
        DynamicTrafficBatchAdvanceProposal proposal,
        IReadOnlyDictionary<string, Member> members,
        IEnumerable<DynamicTrafficBatchAdvanceProposal> otherPending)
    {
        if (proposal.IsExit)
        {
            return proposal.ProposedDirection
                    == TrafficBatchDirection.Undecided
                && IsConfiguredExit(
                    member.CurrentCell,
                    proposal.ToCell)
                && members.Values.All(other =>
                    ReferenceEquals(other, member)
                    || other.CurrentCell != proposal.ToCell)
                && otherPending.All(other =>
                    other.Token == proposal.Token
                    || other.ToCell != proposal.ToCell);
        }
        if (!_cellOrder.TryGetValue(
                proposal.ToCell,
                out int targetOrder)
            || targetOrder != member.Order + 1
                && targetOrder != member.Order - 1)
        {
            return false;
        }
        TrafficBatchDirection step = targetOrder > member.Order
            ? TrafficBatchDirection.Forward
            : TrafficBatchDirection.Reverse;
        return proposal.ProposedDirection == step
            && (Direction == TrafficBatchDirection.Undecided
                || step == Direction)
            && members.Values.All(other =>
                ReferenceEquals(other, member)
                || other.CurrentCell != proposal.ToCell)
            && otherPending.All(other =>
                other.Token == proposal.Token
                || other.ToCell != proposal.ToCell);
    }

    private bool HasPendingTarget(GridPosition cell, string? exceptRobotId) =>
        _pending.Values.Any(item =>
            item.Proposal.ToCell == cell
            && !string.Equals(
                item.Proposal.RobotId,
                exceptRobotId,
                StringComparison.Ordinal));

    private bool MovesAwayFromOtherMembers(
        Member member,
        bool corridorTarget,
        int targetOrder)
    {
        if (!corridorTarget)
        {
            return false;
        }
        return _members.Values
            .Where(other => !ReferenceEquals(other, member))
            .All(other =>
                Math.Abs(targetOrder - other.Order)
                > Math.Abs(member.Order - other.Order));
    }

    private static void ValidateRobotId(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (robotId.Length > 128
            || robotId.Any(char.IsControl))
        {
            throw new ArgumentException(
                "机器人标识无效。",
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
        int order,
        TrafficBatchMemberState state =
            TrafficBatchMemberState.Active,
        long positionVersion = 0)
    {
        public string RobotId { get; } = robotId;
        public GridPosition CurrentCell { get; set; } = currentCell;
        public int Order { get; set; } = order;
        public TrafficBatchMemberState State { get; set; } = state;
        public long PositionVersion { get; set; } = positionVersion;
    }

    private sealed record PendingAdvance(
        DynamicTrafficBatchAdvanceProposal Proposal,
        Member Member);
}

public sealed record DynamicTrafficBatchMemberSnapshot(
    string RobotId,
    GridPosition CurrentCell,
    int Order,
    TrafficBatchMemberState State,
    GridPosition? PendingTargetCell);
