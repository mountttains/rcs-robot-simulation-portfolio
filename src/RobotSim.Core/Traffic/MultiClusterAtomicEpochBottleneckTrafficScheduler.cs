using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>组合多个互不重叠局部热点 Atomic Epoch，并保留阶段目标/持有/复位能力。</summary>
public sealed class MultiClusterAtomicEpochBottleneckTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      ITrafficSchedulerReset,
      ITrafficSchedulingRouteHoldPolicy,
      ITrafficSchedulingStagingPolicy,
      ITrafficSchedulingAdmissionReleaseConfirmation,
      ITrafficSchedulingReservationRetentionPolicy
{
    private readonly IReadOnlyList<AtomicEpochBottleneckTrafficScheduler>
        _clusters;

    public MultiClusterAtomicEpochBottleneckTrafficScheduler(
        IReadOnlyList<AtomicEpochBottleneckTrafficScheduler> clusters)
    {
        ArgumentNullException.ThrowIfNull(clusters);
        AtomicEpochBottleneckTrafficScheduler[] snapshot =
            clusters.ToArray();
        if (snapshot.Length == 0
            || snapshot.Any(cluster => cluster is null))
        {
            throw new ArgumentException(
                "多入口簇至少需要一个非 null Atomic Epoch。",
                nameof(clusters));
        }
        _clusters = Array.AsReadOnly(snapshot);
    }

    public string PolicyId =>
        $"{nameof(MultiClusterAtomicEpochBottleneckTrafficScheduler)}" +
        $"({_clusters.Count})";

    public bool AllocatesRoutes => false;

    public IReadOnlyList<AtomicEpochBottleneckTrafficScheduler>
        Clusters => _clusters;

    public bool ShouldHoldRouteAt(string robotId, GridPosition currentCell) =>
        _clusters.Any(cluster =>
            cluster.ShouldHoldRouteAt(robotId, currentCell));

    public bool TryGetStagingStop(
        string robotId,
        GridPosition currentCell,
        GridPosition finalGoal,
        IReadOnlyList<GridPosition> plannedCells,
        out GridPosition stagingCell)
    {
        foreach (AtomicEpochBottleneckTrafficScheduler cluster in _clusters)
        {
            if (cluster.TryGetStagingStop(
                    robotId,
                    currentCell,
                    finalGoal,
                    plannedCells,
                    out stagingCell))
            {
                return true;
            }
        }
        stagingCell = default;
        return false;
    }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TrafficSchedulingPlan[] plans = _clusters
            .Select(cluster => cluster.Schedule(request))
            .ToArray();
        foreach (TrafficSchedulingPlan plan in plans)
        {
            plan.ValidateFor(request);
        }
        TrafficSchedulingDecision[] decisions = request.Robots
            .Select(robot =>
            {
                TrafficSchedulingDecision? deferred = plans
                    .Select(plan => plan.Decisions.Single(decision =>
                        string.Equals(
                            decision.RobotId,
                            robot.RobotId,
                            StringComparison.Ordinal)))
                    .FirstOrDefault(decision =>
                        decision.Action
                        == TrafficSchedulingAction.DeferReservation);
                return deferred ?? new TrafficSchedulingDecision(
                    robot.RobotId,
                    TrafficSchedulingAction.Proceed,
                    robot.IsTrafficDecisionCandidate
                        ? "multi-cluster-all-admitted"
                        : "outside-global-traffic-scheduling",
                    -1);
            })
            .ToArray();
        return new TrafficSchedulingPlan(
            Array.AsReadOnly(decisions));
    }

    public void Reset()
    {
        foreach (AtomicEpochBottleneckTrafficScheduler cluster in _clusters)
        {
            cluster.Reset();
        }
    }

    public void ConfirmAdmissionReleased(
        string robotId,
        GridPosition retainedCell)
    {
        foreach (AtomicEpochBottleneckTrafficScheduler cluster in _clusters)
        {
            cluster.ConfirmAdmissionReleased(robotId, retainedCell);
        }
    }

    public bool TryGetRetainedReservationCell(
        string robotId,
        IReadOnlyList<GridPosition> route,
        int pathIndex,
        out GridPosition retainedCell)
    {
        foreach (AtomicEpochBottleneckTrafficScheduler cluster in _clusters)
        {
            if (cluster.TryGetRetainedReservationCell(
                    robotId,
                    route,
                    pathIndex,
                    out retainedCell))
            {
                return true;
            }
        }
        retainedCell = default;
        return false;
    }

    public EpochBottleneckSnapshot CaptureAggregateSnapshot()
    {
        EpochBottleneckSnapshot[] snapshots = _clusters
            .Select(cluster => cluster.CaptureSnapshot())
            .ToArray();
        return new EpochBottleneckSnapshot(
            snapshots[0].Options,
            null,
            snapshots.Max(item => item.EpochEndTick),
            snapshots.Sum(item => item.AdmittedAwaitingEntry),
            snapshots.Sum(item => item.AdmittedInside),
            snapshots.Sum(item => item.EpochsOpened),
            snapshots.Sum(item => item.AdmittedCount),
            snapshots.Sum(item => item.CompletedCount),
            snapshots.Sum(item => item.DeniedOppositeCount),
            snapshots.Sum(item => item.DeniedCapacityCount),
            snapshots.Sum(item => item.DeniedDrainingCount),
            snapshots.Sum(item => item.DirectionSwitchCount),
            snapshots.Max(item => item.MaxHoldingWaitTicks));
    }

    public IReadOnlyList<AtomicEpochClusterSnapshot>
        CaptureClusterSnapshots() =>
        Array.AsReadOnly(_clusters
            .Select(cluster => cluster.CaptureClusterSnapshot())
            .ToArray());
}
