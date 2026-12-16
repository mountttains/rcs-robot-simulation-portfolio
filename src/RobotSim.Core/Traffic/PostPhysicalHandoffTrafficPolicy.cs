using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public interface IPostPhysicalHandoffObserver
{
    void ObservePhysicalPositions(
        long tick,
        IReadOnlyList<TrafficBatchObservedRobot> robots,
        Func<PostPhysicalHandoffRequest, bool> isCurrentRequest);
}

public sealed record PostPhysicalHandoffRequest(
    string LeaderRobotId,
    GridPosition BlockingCell,
    string FollowerRobotId,
    IReadOnlyList<GridPosition> Segment);

/// <summary>
/// 记录真实被挡且带连续请求段的后车；Fleet物理推进后只确认前车已驶出并保存证据。
/// 下一拍后车真正被准入并申请同一路径段时，才提交TRAF原子交接，避免提前锁格。
/// </summary>
public sealed class PostPhysicalHandoffTrafficPolicy
    : ITrafficPolicy,
      ITrafficPolicyIdentity,
      IPostPhysicalHandoffObserver,
      ITrafficPolicyCheckpoint
{
    private readonly ITrafficPolicy _inner;
    private readonly IReadOnlySet<GridPosition> _protectedCells;
    private readonly IReadOnlyList<FixedTrafficLane> _declaredLanes;
    private readonly Dictionary<string, PendingHandoff> _pending =
        new(StringComparer.Ordinal);

    public PostPhysicalHandoffTrafficPolicy(
        ITrafficPolicy inner,
        IReadOnlySet<GridPosition>? protectedCells = null,
        IReadOnlyList<FixedTrafficLane>? declaredLanes = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _protectedCells = protectedCells ??
            new HashSet<GridPosition>();
        _declaredLanes = declaredLanes ??
            Array.Empty<FixedTrafficLane>();
    }

    public string PolicyId =>
        $"{nameof(PostPhysicalHandoffTrafficPolicy)}" +
        $"({(_inner as ITrafficPolicyIdentity)?.PolicyId ?? _inner.GetType().Name})";

    public GridReservationTable Table => _inner.Table;
    public int HoldingCount => _inner.HoldingCount;
    public long Revision => _inner.Revision;
    public long DeferredRequestCount { get; private set; }
    public long CommitAttemptCount { get; private set; }
    public long CommitGrantedCount { get; private set; }
    public long ReleasedLeaderCellCount { get; private set; }
    public string? LastOutcome { get; private set; }

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment) =>
        TryReserve(robotId, segment, recordWaitRelation: true);

    public ReservationResult TryReserve(
        string robotId,
        IReadOnlyList<GridPosition> segment,
        bool recordWaitRelation)
    {
        if (recordWaitRelation
            && _inner is IPhysicalTrafficHandoffPolicy transaction
            && _pending.TryGetValue(
                robotId,
                out PendingHandoff? observed)
            && observed.ObservedLeaderCell is { } observedLeaderCell
            && observed.Segment.SequenceEqual(segment))
        {
            _pending.Remove(robotId);
            CommitAttemptCount++;
            TrafficPhysicalHandoffResult committed =
                transaction.TryCommitObservedHandoff(
                    observed.LeaderRobotId,
                    observedLeaderCell,
                    robotId,
                    observed.Segment,
                    recordWaitRelation: true,
                    releaseOnlyRequestedPrefix: true);
            if (committed.Reservation.IsGranted)
            {
                CommitGrantedCount++;
                ReleasedLeaderCellCount +=
                    committed.ReleasedLeaderCells;
                LastOutcome = "post-physical-handoff-granted";
                return committed.Reservation;
            }
            LastOutcome = "handoff-rejected:" +
                committed.Reservation.Outcome;
        }
        else
        {
            _pending.Remove(robotId);
        }
        ReservationResult result = _inner.TryReserve(
            robotId,
            segment,
            recordWaitRelation);
        if (recordWaitRelation
            && result.Outcome == ReservationOutcome.BlockedByOccupancy
            && result.BlockingRobotId is { } leader
            && result.BlockingCell is { } blocked
            && segment.Count > 0)
        {
            _pending[robotId] = new PendingHandoff(
                leader,
                blocked,
                Array.AsReadOnly(segment.ToArray()));
            DeferredRequestCount++;
        }
        return result;
    }

    public void ObservePhysicalPositions(
        long tick,
        IReadOnlyList<TrafficBatchObservedRobot> robots,
        Func<PostPhysicalHandoffRequest, bool> isCurrentRequest)
    {
        ArgumentNullException.ThrowIfNull(robots);
        ArgumentNullException.ThrowIfNull(isCurrentRequest);
        if (_pending.Count == 0)
        {
            return;
        }
        if (_inner is not IPhysicalTrafficHandoffPolicy)
        {
            _pending.Clear();
            return;
        }
        Dictionary<string, TrafficBatchObservedRobot> byId =
            robots.ToDictionary(
                robot => robot.RobotId,
                StringComparer.Ordinal);
        IReadOnlyDictionary<string, IReadOnlyList<string>> waitFor =
            _inner.GetWaitForEdgesCopy();
        foreach ((string followerId, PendingHandoff pending) in
                 _pending.ToArray())
        {
            if (!waitFor.TryGetValue(
                    followerId,
                    out IReadOnlyList<string>? blockers)
                || !blockers.Contains(
                    pending.LeaderRobotId,
                    StringComparer.Ordinal))
            {
                _pending.Remove(followerId);
                LastOutcome = "handoff-skipped-no-wait-edge";
                continue;
            }
            if (!byId.TryGetValue(
                    followerId,
                    out TrafficBatchObservedRobot? follower)
                || !follower.HasValidCell
                || follower.CurrentCell != pending.Segment[0]
                || !string.Equals(
                    follower.CurrentCellOwner,
                    followerId,
                    StringComparison.Ordinal))
            {
                _pending.Remove(followerId);
                LastOutcome = "handoff-skipped-follower-moved";
                continue;
            }
            if (!byId.TryGetValue(
                    pending.LeaderRobotId,
                    out TrafficBatchObservedRobot? leader)
                || leader is null
                || !leader.HasValidCell
                || leader.CurrentCell == pending.BlockingCell
                || !string.Equals(
                    leader.CurrentCellOwner,
                    pending.LeaderRobotId,
                    StringComparison.Ordinal))
            {
                LastOutcome = "leader-not-observed-moving";
                continue;
            }
            var request = new PostPhysicalHandoffRequest(
                pending.LeaderRobotId,
                pending.BlockingCell,
                followerId,
                pending.Segment);
            if (!isCurrentRequest(request))
            {
                _pending.Remove(followerId);
                LastOutcome = "handoff-skipped-request-superseded";
                continue;
            }
            if (pending.Segment.Any(_protectedCells.Contains))
            {
                _pending.Remove(followerId);
                LastOutcome =
                    "handoff-skipped-protected-intersection";
                continue;
            }
            IReadOnlyList<GridPosition> leaderHeld =
                _inner.GetHeldCellsCopy(pending.LeaderRobotId);
            int observedIndex = leaderHeld is null
                ? -1
                : IndexOf(leaderHeld, leader.CurrentCell);
            if (leaderHeld is null
                || observedIndex <= 0)
            {
                _pending.Remove(followerId);
                LastOutcome = "handoff-skipped-no-vacated-prefix";
                continue;
            }
            if (!IsAdjacent(
                    pending.Segment[^1],
                    leader.CurrentCell))
            {
                _pending.Remove(followerId);
                LastOutcome =
                    "handoff-skipped-noncontiguous-frontier";
                continue;
            }
            GridPosition[] releasedPrefix =
                leaderHeld.Take(observedIndex).ToArray();
            if (!IsDeclaredLaneHandoff(
                    releasedPrefix,
                    pending.Segment,
                    leader.CurrentCell))
            {
                _pending.Remove(followerId);
                LastOutcome =
                    "handoff-skipped-undeclared-lane";
                continue;
            }
            _pending[followerId] = pending with
            {
                ObservedLeaderCell = leader.CurrentCell,
            };
            LastOutcome = "post-physical-handoff-ready";
        }
    }

    public bool Release(string robotId)
    {
        _pending.Remove(robotId);
        return _inner.Release(robotId);
    }

    public IReadOnlyList<GridPosition> GetHeldCells(string robotId) =>
        _inner.GetHeldCells(robotId);

    public IReadOnlyList<GridPosition> GetHeldCellsCopy(string robotId) =>
        _inner.GetHeldCellsCopy(robotId);

    public bool RequiresExclusiveReservation(GridPosition cell) =>
        _inner.RequiresExclusiveReservation(cell);

    public IReadOnlyList<string> FindDeadlockCycle() =>
        _inner.FindDeadlockCycle();

    public IReadOnlyDictionary<string, IReadOnlyList<string>>
        GetWaitForEdgesCopy() => _inner.GetWaitForEdgesCopy();

    public TrafficCheckpoint CaptureCheckpoint() =>
        _inner is ITrafficPolicyCheckpoint checkpoint
            ? checkpoint.CaptureCheckpoint()
            : throw new InvalidOperationException(
                "物理后交接内层策略不支持检查点。");

    public void RestoreCheckpoint(TrafficCheckpoint checkpoint)
    {
        if (_inner is not ITrafficPolicyCheckpoint inner)
        {
            throw new InvalidOperationException(
                "物理后交接内层策略不支持检查点恢复。");
        }
        inner.RestoreCheckpoint(checkpoint);
        _pending.Clear();
    }

    public void Reset()
    {
        _pending.Clear();
        _inner.Reset();
        DeferredRequestCount = 0;
        CommitAttemptCount = 0;
        CommitGrantedCount = 0;
        ReleasedLeaderCellCount = 0;
        LastOutcome = null;
    }

    private sealed record PendingHandoff(
        string LeaderRobotId,
        GridPosition BlockingCell,
        IReadOnlyList<GridPosition> Segment)
    {
        public GridPosition? ObservedLeaderCell { get; init; }
    }

    private static int IndexOf(
        IReadOnlyList<GridPosition> cells,
        GridPosition target)
    {
        for (int index = 0; index < cells.Count; index++)
        {
            if (cells[index] == target)
            {
                return index;
            }
        }
        return -1;
    }

    private static bool IsAdjacent(
        GridPosition left,
        GridPosition right) =>
        Math.Abs(left.Row - right.Row)
            + Math.Abs(left.Column - right.Column) == 1;

    private bool IsDeclaredLaneHandoff(
        IReadOnlyList<GridPosition> releasedPrefix,
        IReadOnlyList<GridPosition> followerSegment,
        GridPosition leaderCell)
    {
        if (_declaredLanes.Count == 0
            || releasedPrefix.Count == 0
            || followerSegment.Count < 2)
        {
            return false;
        }
        FixedTrafficLane? lane = _declaredLanes.FirstOrDefault(
            candidate =>
                candidate.Contains(leaderCell)
                && releasedPrefix.All(candidate.Contains)
                && candidate.Contains(followerSegment[^1]));
        if (lane is null)
        {
            return false;
        }
        for (int index = followerSegment.Count - 1;
             index > 0;
             index--)
        {
            if (!lane.Contains(followerSegment[index - 1]))
            {
                break;
            }
            if (!MatchesLaneDirection(
                    followerSegment[index - 1],
                    followerSegment[index],
                    lane))
            {
                return false;
            }
        }
        return MatchesLaneDirection(
            followerSegment[^1],
            leaderCell,
            lane);
    }

    private static bool MatchesLaneDirection(
        GridPosition from,
        GridPosition to,
        FixedTrafficLane lane)
    {
        int delta = lane.Axis == FixedTrafficLaneAxis.Column
            ? to.Row - from.Row
            : to.Column - from.Column;
        int crossDelta = lane.Axis == FixedTrafficLaneAxis.Column
            ? to.Column - from.Column
            : to.Row - from.Row;
        return crossDelta == 0
            && lane.Direction == Math.Sign(delta)
            && Math.Abs(delta) == 1;
    }
}
