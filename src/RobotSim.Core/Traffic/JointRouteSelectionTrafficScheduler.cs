using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>联合路线选择器声明一次最多允许 EXEC 安装的路径前缀格数。</summary>
public interface IJointRouteCommitPolicy
{
    int CommittedPrefixCells { get; }
}

/// <summary>
/// G1 实验候选：在全局上下文中选择候选路线，并用联合计划安全门禁过滤。
/// </summary>
/// <remarks>
/// 本策略只选择现有规划器已经生成的路线，不生成新路径、不占格、不移动机器人。
/// 它按短时窗比较同格冲突、同边交换、容量和路线重叠；联合计划不安全时，
/// 从低优先级路线候选开始暂缓，直到剩余候选组合通过验证或全部暂缓。
/// </remarks>
public sealed class JointRouteSelectionTrafficScheduler
    : ITrafficScheduler,
      ITrafficSchedulerIdentity,
      IJointRouteCommitPolicy
{
    public const int DefaultHorizonCells = 8;
    public const long DefaultMaxNoProgressTicks = 300;

    private readonly IReadOnlyDictionary<GridPosition, int> _capacities;

    public JointRouteSelectionTrafficScheduler(
        int horizonCells = DefaultHorizonCells,
        int committedPrefixCells = 2,
        IReadOnlyDictionary<GridPosition, int>? capacities = null,
        long maxNoProgressTicks = DefaultMaxNoProgressTicks)
    {
        if (horizonCells < 2 || horizonCells > 64)
        {
            throw new ArgumentOutOfRangeException(
                nameof(horizonCells),
                "联合规划短时窗必须在 2..64 格内。");
        }
        if (maxNoProgressTicks < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxNoProgressTicks),
                "无进展预算必须为正数。");
        }
        if (committedPrefixCells < 2
            || committedPrefixCells > horizonCells)
        {
            throw new ArgumentOutOfRangeException(
                nameof(committedPrefixCells),
                "硬安全与提交前缀必须在 2..horizonCells 格内。");
        }

        var capacityCopy = capacities is null
            ? new Dictionary<GridPosition, int>()
            : new Dictionary<GridPosition, int>(capacities);
        if (capacityCopy.Any(pair => pair.Value < 1))
        {
            throw new ArgumentException(
                "联合规划容量必须为正整数。",
                nameof(capacities));
        }

        HorizonCells = horizonCells;
        CommittedPrefixCells = committedPrefixCells;
        MaxNoProgressTicks = maxNoProgressTicks;
        _capacities = capacityCopy;
    }

    public string PolicyId =>
        nameof(JointRouteSelectionTrafficScheduler);

    public bool AllocatesRoutes => true;

    public int HorizonCells { get; }

    public int CommittedPrefixCells { get; }

    public long MaxNoProgressTicks { get; }

    public TrafficSchedulingPlan Schedule(
        TrafficSchedulingRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        TrafficSchedulingRobotContext[] routeRobots = request.Robots
            .Where(robot =>
                robot.IsTrafficDecisionCandidate
                && robot.RouteCandidates.Count > 0)
            .OrderByDescending(robot => WaitAge(request.Tick, robot))
            .ThenByDescending(robot => robot.TaskPriority)
            .ThenBy(robot => robot.RemainingPathCellCount)
            .ThenBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();

        var selected = new Dictionary<string, int>(
            StringComparer.Ordinal);
        var selectedPaths = new List<IReadOnlyList<GridPosition>>();
        FleetTrafficPlanValidationResult? validation = null;

        foreach (TrafficSchedulingRobotContext robot in routeRobots)
        {
            int? bestIndex = SelectSafeCandidate(
                request,
                robot,
                selected,
                selectedPaths);
            if (bestIndex is null)
            {
                continue;
            }

            selected[robot.RobotId] = bestIndex.Value;
            selectedPaths.Add(
                robot.RouteCandidates[bestIndex.Value].Cells);
            validation = Validate(request, selected);
        }

        validation ??= Validate(request, selected);
        if (!validation.IsValid)
        {
            selected.Clear();
            selectedPaths.Clear();
            validation = Validate(request, selected);
        }

        var decisions = new List<TrafficSchedulingDecision>(
            request.Robots.Count);
        var decided = new HashSet<string>(StringComparer.Ordinal);

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot =>
                         !robot.IsTrafficDecisionCandidate
                         || !robot.NeedsReservationRequest
                         && robot.RouteCandidates.Count == 0)
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.Proceed,
                robot.IsTrafficDecisionCandidate
                    ? "joint-plan-existing-execution"
                    : "outside-global-traffic-scheduling",
                -1));
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in routeRobots)
        {
            bool admitted = selected.TryGetValue(
                robot.RobotId,
                out int selectedIndex);
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                admitted
                    ? TrafficSchedulingAction.Proceed
                    : TrafficSchedulingAction.DeferReservation,
                admitted
                    ? validation!.IsValid
                        ? "joint-plan-route-selected"
                        : "joint-plan-base-unavailable"
                    : "joint-plan-route-deferred",
                admitted ? selectedIndex : 0));
            decided.Add(robot.RobotId);
        }

        foreach (TrafficSchedulingRobotContext robot in request.Robots
                     .Where(robot => !decided.Contains(robot.RobotId))
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            decisions.Add(new TrafficSchedulingDecision(
                robot.RobotId,
                TrafficSchedulingAction.DeferReservation,
                "joint-plan-path-not-ready",
                robot.RouteCandidates.Count > 0 ? 0 : -1));
        }

        return new TrafficSchedulingPlan(decisions);
    }

    private int? SelectSafeCandidate(
        TrafficSchedulingRequest request,
        TrafficSchedulingRobotContext robot,
        IDictionary<string, int> selected,
        IReadOnlyList<IReadOnlyList<GridPosition>> selectedPaths)
    {
        int[] ordered = Enumerable
            .Range(0, robot.RouteCandidates.Count)
            .Select(index =>
            {
                TrafficRouteCandidate candidate =
                    robot.RouteCandidates[index];
                IReadOnlyList<GridPosition> prefix = Prefix(
                    robot.CurrentCell,
                    candidate.Cells,
                    HorizonCells);
                int overlap = selectedPaths.Sum(existing =>
                    CountSameStepOverlap(prefix, existing));
                double seconds = candidate.EstimatedTravelSeconds
                    ?? Math.Max(0, candidate.Cells.Count - 1)
                       + candidate.TurnCount * 0.5;
                return (
                    Index: index,
                    Score: seconds + overlap * 2.0,
                    Cells: candidate.Cells.Count);
            })
            .OrderBy(item => item.Score)
            .ThenBy(item => item.Cells)
            .ThenBy(item => item.Index)
            .Select(item => item.Index)
            .ToArray();

        foreach (int index in ordered)
        {
            selected[robot.RobotId] = index;
            FleetTrafficPlanValidationResult candidateValidation =
                Validate(request, selected);
            if (candidateValidation.IsValid)
            {
                return index;
            }
        }

        selected.Remove(robot.RobotId);
        return null;
    }

    private FleetTrafficPlanValidationResult Validate(
        TrafficSchedulingRequest request,
        IDictionary<string, int> selected)
    {
        var robots = new List<FleetTrafficRobotPlan>(
            request.Robots.Count);
        foreach (TrafficSchedulingRobotContext robot in request.Robots)
        {
            IReadOnlyList<GridPosition> path;
            if (selected.TryGetValue(
                    robot.RobotId,
                    out int selectedIndex))
            {
                path = robot.RouteCandidates[selectedIndex].Cells;
            }
            else if (robot.RemainingPathCells.Count > 0)
            {
                // 同一请求中的活动剩余路径来自同一规划快照；参与联合安全门禁，
                // 防止新候选在活动路径的下一步或共同走廊上与既有计划冲突。
                path = robot.RemainingPathCells;
            }
            else if (robot.RouteCandidates.Count > 0)
            {
                continue;
            }
            else
            {
                path = new[] { robot.CurrentCell };
            }

            long noProgressTicks =
                robot.SchedulingWaitSinceTick >= 0
                    ? request.Tick - robot.SchedulingWaitSinceTick
                    : 0;
            bool replacementPlan =
                selected.ContainsKey(robot.RobotId);
            robots.Add(new FleetTrafficRobotPlan(
                robot.RobotId,
                robot.CurrentCell,
                Prefix(
                    robot.CurrentCell,
                    path,
                    CommittedPrefixCells),
                noProgressTicks,
                // 选中新计划即替换该车旧的等待关系；保留旧边会让已有等待环
                // 永远无法通过新计划打破，最终退化成活锁。
                replacementPlan ? null : robot.WaitForRobotId));
        }

        int maxTicksPerCell = Math.Max(
            1,
            request.Robots.Max(robot => robot.EstimatedTicksPerCell));
        var plan = new FleetTrafficPlanCandidate(
            $"JOINT-{request.Tick}",
            request.MapFingerprint,
            request.TrafficRevision,
            request.Tick,
            request.Tick + (long)HorizonCells * maxTicksPerCell,
            robots,
            _capacities);
        return FleetTrafficPlanSafetyValidator.Validate(
            plan,
            request.MapFingerprint,
            request.TrafficRevision,
            request.Tick,
            MaxNoProgressTicks);
    }

    private IReadOnlyList<GridPosition> Prefix(
        GridPosition currentCell,
        IReadOnlyList<GridPosition> path,
        int maxCells)
    {
        IEnumerable<GridPosition> normalized =
            path.Count > 0 && path[0] == currentCell
                ? path
                : new[] { currentCell }.Concat(path);
        return normalized
            .Take(maxCells)
            .ToArray();
    }

    private static int CountSameStepOverlap(
        IReadOnlyList<GridPosition> left,
        IReadOnlyList<GridPosition> right)
    {
        int steps = Math.Min(left.Count, right.Count);
        int overlap = 0;
        for (int step = 0; step < steps; step++)
        {
            if (left[step] == right[step])
            {
                overlap++;
            }
        }
        return overlap;
    }

    private static long WaitAge(
        long tick,
        TrafficSchedulingRobotContext robot) =>
        robot.SchedulingWaitSinceTick >= 0
            ? tick - robot.SchedulingWaitSinceTick
            : 0;
}
