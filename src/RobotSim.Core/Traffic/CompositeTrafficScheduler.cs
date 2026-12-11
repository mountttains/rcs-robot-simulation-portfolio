namespace RobotSim.Core.Traffic;

/// <summary>
/// 将多个不分配路线的交通调度器组合为“全部许可才放行”的确定性策略。
/// </summary>
public sealed class CompositeTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity
{
    private readonly IReadOnlyList<ITrafficScheduler> _schedulers;

    public CompositeTrafficScheduler(
        IReadOnlyList<ITrafficScheduler> schedulers)
    {
        ArgumentNullException.ThrowIfNull(schedulers);
        ITrafficScheduler[] snapshot = schedulers.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(scheduler => scheduler is null))
        {
            throw new ArgumentException(
                "组合交通调度器至少需要一个非 null 子调度器。",
                nameof(schedulers));
        }
        if (snapshot.Any(scheduler => scheduler.AllocatesRoutes))
        {
            throw new ArgumentException(
                "当前组合器只接受不分配路线的子调度器。",
                nameof(schedulers));
        }

        _schedulers = Array.AsReadOnly(snapshot);
    }

    public string PolicyId => nameof(CompositeTrafficScheduler);

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        TrafficSchedulingPlan[] plans = _schedulers
            .Select(scheduler => scheduler.Schedule(request))
            .ToArray();
        foreach (TrafficSchedulingPlan plan in plans)
        {
            plan.ValidateFor(request);
        }

        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            TrafficSchedulingDecision[] robotDecisions = plans
                .Select(plan => plan.Decisions.Single(decision =>
                    string.Equals(
                        decision.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal)))
                .ToArray();
            TrafficSchedulingDecision? deferred = robotDecisions
                .FirstOrDefault(decision =>
                    decision.Action ==
                    TrafficSchedulingAction.DeferReservation);
            decisions.Add(deferred ?? new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                robot.IsTrafficDecisionCandidate
                    ? "composite-all-admitted"
                    : "outside-global-traffic-scheduling",
                -1));
        }

        return new TrafficSchedulingPlan(decisions);
    }
}
