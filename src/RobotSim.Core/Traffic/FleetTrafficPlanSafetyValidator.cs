using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>一台机器人在联合交通计划中的已确认前缀和等待关系。</summary>
public sealed record FleetTrafficRobotPlan
{
    public FleetTrafficRobotPlan(
        string robotId,
        GridPosition currentCell,
        IReadOnlyList<GridPosition> committedPrefix,
        long noProgressTicks,
        string? waitForRobotId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(committedPrefix);
        if (robotId.Length > 128
            || robotId.Any(char.IsControl)
            || !string.Equals(
                robotId,
                robotId.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "机器人标识必须非空、规范且不超过 128 个字符。",
                nameof(robotId));
        }

        if (committedPrefix.Count == 0)
        {
            throw new ArgumentException(
                "已提交前缀不能为空，至少包含当前格。",
                nameof(committedPrefix));
        }

        if (noProgressTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(noProgressTicks),
                "无进展时长不能为负。");
        }

        if (waitForRobotId is { } blocker
            && (string.IsNullOrWhiteSpace(blocker)
                || blocker.Length > 128
                || blocker.Any(char.IsControl)
                || !string.Equals(
                    blocker,
                    blocker.Trim(),
                    StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "被等待机器人标识必须规范且不超过 128 个字符。",
                nameof(waitForRobotId));
        }

        RobotId = robotId;
        CurrentCell = currentCell;
        CommittedPrefix = Array.AsReadOnly(committedPrefix.ToArray());
        NoProgressTicks = noProgressTicks;
        WaitForRobotId = waitForRobotId;
    }

    public string RobotId { get; }

    public GridPosition CurrentCell { get; }

    public IReadOnlyList<GridPosition> CommittedPrefix { get; }

    public long NoProgressTicks { get; }

    public string? WaitForRobotId { get; }
}

/// <summary>待验证的车队级联合交通计划。</summary>
public sealed record FleetTrafficPlanCandidate
{
    public FleetTrafficPlanCandidate(
        string planId,
        string mapFingerprint,
        long trafficRevision,
        long createdTick,
        long validUntilTick,
        IReadOnlyList<FleetTrafficRobotPlan> robots,
        IReadOnlyDictionary<GridPosition, int>? cellCapacities = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        ArgumentException.ThrowIfNullOrWhiteSpace(mapFingerprint);
        ArgumentNullException.ThrowIfNull(robots);
        if (createdTick < 0
            || validUntilTick < createdTick
            || trafficRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(createdTick),
                "计划 tick、有效期和交通版本必须为非负且有效期不得早于创建时刻。");
        }

        FleetTrafficRobotPlan[] snapshot = robots.ToArray();
        if (snapshot.Length == 0 || snapshot.Any(robot => robot is null))
        {
            throw new ArgumentException(
                "联合计划至少包含一台机器人且不得含 null。",
                nameof(robots));
        }

        var capacities = cellCapacities is null
            ? new Dictionary<GridPosition, int>()
            : new Dictionary<GridPosition, int>(cellCapacities);
        if (capacities.Any(pair => pair.Value < 1))
        {
            throw new ArgumentException(
                "格容量必须为正整数。",
                nameof(cellCapacities));
        }

        PlanId = planId;
        MapFingerprint = mapFingerprint;
        TrafficRevision = trafficRevision;
        CreatedTick = createdTick;
        ValidUntilTick = validUntilTick;
        Robots = Array.AsReadOnly(snapshot);
        CellCapacities = capacities;
    }

    public string PlanId { get; }

    public string MapFingerprint { get; }

    public long TrafficRevision { get; }

    public long CreatedTick { get; }

    public long ValidUntilTick { get; }

    public IReadOnlyList<FleetTrafficRobotPlan> Robots { get; }

    public IReadOnlyDictionary<GridPosition, int> CellCapacities { get; }
}

/// <summary>联合计划安全校验问题。</summary>
public sealed record FleetTrafficPlanIssue(
    string Code,
    string Detail);

/// <summary>联合计划安全校验结果。</summary>
public sealed record FleetTrafficPlanValidationResult(
    IReadOnlyList<FleetTrafficPlanIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>
/// 车队级联合交通计划的最小安全门禁。
/// </summary>
/// <remarks>
/// 本类只验证计划契约，不规划路径、不占格、不修改机器人。
/// 它覆盖计划版本、路径连续性、同格冲突、同边相向交换、格容量、
/// 等待环和无进展预算；尚未覆盖实际加减速占用和站点服务时间。
/// </remarks>
public static class FleetTrafficPlanSafetyValidator
{
    public static FleetTrafficPlanValidationResult Validate(
        FleetTrafficPlanCandidate plan,
        string currentMapFingerprint,
        long currentTrafficRevision,
        long currentTick,
        long maxNoProgressTicks)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(currentMapFingerprint);
        if (currentTrafficRevision < 0
            || currentTick < 0
            || maxNoProgressTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(currentTick),
                "当前交通版本、tick 和无进展门限必须非负。");
        }

        var issues = new List<FleetTrafficPlanIssue>();
        if (!string.Equals(
                plan.MapFingerprint,
                currentMapFingerprint,
                StringComparison.Ordinal))
        {
            issues.Add(new(
                "map-version-mismatch",
                "计划地图指纹与当前地图不一致。"));
        }
        if (plan.TrafficRevision != currentTrafficRevision)
        {
            issues.Add(new(
                "traffic-revision-mismatch",
                "计划交通版本已过期。"));
        }
        if (currentTick < plan.CreatedTick
            || currentTick > plan.ValidUntilTick)
        {
            issues.Add(new(
                "plan-expired",
                "当前 tick 不在计划有效期内。"));
        }

        FleetTrafficRobotPlan[] robots = plan.Robots.ToArray();
        if (robots
            .GroupBy(robot => robot.RobotId, StringComparer.Ordinal)
            .Any(group => group.Count() > 1))
        {
            issues.Add(new(
                "duplicate-robot",
                "联合计划包含重复机器人。"));
        }

        foreach (FleetTrafficRobotPlan robot in robots)
        {
            ValidatePrefix(robot, issues);
            if (robot.NoProgressTicks > maxNoProgressTicks)
            {
                issues.Add(new(
                    "no-progress-budget-exceeded",
                    $"机器人 {robot.RobotId} 无进展时长 " +
                    $"{robot.NoProgressTicks} 超过预算 {maxNoProgressTicks}。"));
            }
        }

        ValidateWaitGraph(robots, issues);
        ValidateSpatialConflicts(robots, plan.CellCapacities, issues);
        return new FleetTrafficPlanValidationResult(
            Array.AsReadOnly(issues
                .Distinct()
                .OrderBy(issue => issue.Code, StringComparer.Ordinal)
                .ThenBy(issue => issue.Detail, StringComparer.Ordinal)
                .ToArray()));
    }

    private static void ValidatePrefix(
        FleetTrafficRobotPlan robot,
        List<FleetTrafficPlanIssue> issues)
    {
        IReadOnlyList<GridPosition> prefix = robot.CommittedPrefix;
        if (prefix[0] != robot.CurrentCell)
        {
            issues.Add(new(
                "prefix-start-mismatch",
                $"机器人 {robot.RobotId} 的提交前缀未从当前格开始。"));
        }

        for (int index = 0; index < prefix.Count; index++)
        {
            GridPosition cell = prefix[index];
            if (cell.Row < 0 || cell.Column < 0)
            {
                issues.Add(new(
                    "prefix-negative-cell",
                    $"机器人 {robot.RobotId} 的路径包含负坐标。"));
            }
            if (index == 0)
            {
                continue;
            }

            GridPosition previous = prefix[index - 1];
            int distance =
                Math.Abs(cell.Row - previous.Row)
                + Math.Abs(cell.Column - previous.Column);
            if (distance != 1)
            {
                issues.Add(new(
                    "prefix-not-contiguous",
                    $"机器人 {robot.RobotId} 的路径在第 {index} 步不是四邻接移动。"));
            }
        }
    }

    private static void ValidateWaitGraph(
        IReadOnlyList<FleetTrafficRobotPlan> robots,
        List<FleetTrafficPlanIssue> issues)
    {
        var waits = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (FleetTrafficRobotPlan robot in robots)
        {
            if (robot.WaitForRobotId is { } blocker)
            {
                waits.TryAdd(robot.RobotId, blocker);
            }
        }
        HashSet<string> known = robots
            .Select(robot => robot.RobotId)
            .ToHashSet(StringComparer.Ordinal);
        foreach ((string robotId, string blockerId) in waits)
        {
            if (!known.Contains(blockerId))
            {
                issues.Add(new(
                    "unknown-wait-target",
                    $"机器人 {robotId} 等待未知机器人 {blockerId}。"));
            }
            if (string.Equals(
                    robotId,
                    blockerId,
                    StringComparison.Ordinal))
            {
                issues.Add(new(
                    "wait-cycle",
                    $"机器人 {robotId} 等待自身。"));
            }
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (string robotId in waits.Keys.Order(StringComparer.Ordinal))
        {
            if (HasWaitCycle(robotId, waits, visited, active))
            {
                issues.Add(new(
                    "wait-cycle",
                    $"联合计划等待图包含经过 {robotId} 的有向环。"));
            }
        }
    }

    private static bool HasWaitCycle(
        string robotId,
        IReadOnlyDictionary<string, string> waits,
        HashSet<string> visited,
        HashSet<string> active)
    {
        if (active.Contains(robotId))
        {
            return true;
        }
        if (!visited.Add(robotId))
        {
            return false;
        }

        active.Add(robotId);
        bool cycle = waits.TryGetValue(robotId, out string? blocker)
            && waits.ContainsKey(blocker)
            && HasWaitCycle(blocker, waits, visited, active);
        active.Remove(robotId);
        return cycle;
    }

    private static void ValidateSpatialConflicts(
        IReadOnlyList<FleetTrafficRobotPlan> robots,
        IReadOnlyDictionary<GridPosition, int> capacities,
        List<FleetTrafficPlanIssue> issues)
    {
        int steps = robots.Max(robot => robot.CommittedPrefix.Count);
        for (int step = 0; step < steps; step++)
        {
            var occupants = new Dictionary<GridPosition, List<string>>();
            foreach (FleetTrafficRobotPlan robot in robots)
            {
                if (step >= robot.CommittedPrefix.Count)
                {
                    continue;
                }

                GridPosition cell = robot.CommittedPrefix[step];
                if (!occupants.TryGetValue(cell, out List<string>? ids))
                {
                    ids = new List<string>();
                    occupants[cell] = ids;
                }
                ids.Add(robot.RobotId);
            }

            foreach ((GridPosition cell, List<string> ids) in occupants)
            {
                int capacity = capacities.GetValueOrDefault(cell, 1);
                if (ids.Count > capacity)
                {
                    issues.Add(new(
                        ids.Count > 1 && capacity == 1
                            ? "cell-conflict"
                            : "capacity-exceeded",
                        $"第 {step} 步格 {cell} 有机器人 " +
                        $"{string.Join(",", ids)}，容量 {capacity}。"));
                }
            }
        }

        for (int left = 0; left < robots.Count; left++)
        {
            for (int right = left + 1; right < robots.Count; right++)
            {
                FleetTrafficRobotPlan a = robots[left];
                FleetTrafficRobotPlan b = robots[right];
                int common = Math.Min(
                    a.CommittedPrefix.Count,
                    b.CommittedPrefix.Count);
                for (int step = 0; step + 1 < common; step++)
                {
                    if (a.CommittedPrefix[step] == b.CommittedPrefix[step + 1]
                        && a.CommittedPrefix[step + 1] == b.CommittedPrefix[step])
                    {
                        issues.Add(new(
                            "edge-swap-conflict",
                            $"机器人 {a.RobotId} 与 {b.RobotId} 在第 {step} 步相向交换。"));
                    }
                }
            }
        }
    }
}
