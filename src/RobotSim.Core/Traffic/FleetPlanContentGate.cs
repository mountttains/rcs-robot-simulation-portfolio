using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public sealed record FleetPlanContentIssue(
    string Code,
    string Detail);

public sealed record FleetPlanContentValidation(
    IReadOnlyList<FleetPlanContentIssue> Issues)
{
    public bool IsValid => Issues.Count == 0;
}

/// <summary>比较相邻计划快照，阻止不连续或未声明退出的计划替换。</summary>
public static class FleetPlanContentGate
{
    public static FleetPlanContentValidation Validate(
        FleetPlanContentSnapshot previous,
        FleetPlanContentSnapshot next,
        IReadOnlyCollection<string> exitedRobotIds,
        bool requireDisjointActivePaths = true)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(exitedRobotIds);
        var issues = new List<FleetPlanContentIssue>();
        var exited = new HashSet<string>(
            exitedRobotIds,
            StringComparer.Ordinal);

        if (!string.Equals(
                previous.PlanId,
                next.PlanId,
                StringComparison.Ordinal))
        {
            issues.Add(new(
                "plan-id-mismatch",
                "相邻快照必须属于同一计划生命周期的前后版本。"));
        }
        if (next.PlanRevision != previous.PlanRevision + 1)
        {
            issues.Add(new(
                "plan-revision-not-sequential",
                "新计划版本必须恰好比旧计划大 1。"));
        }
        if (next.TrafficRevision < previous.TrafficRevision)
        {
            issues.Add(new(
                "traffic-revision-regressed",
                "新计划交通版本不得回退。"));
        }
        if (next.Tick < previous.Tick)
        {
            issues.Add(new(
                "tick-regressed",
                "新计划 tick 不得回退。"));
        }

        Dictionary<string, FleetPlanRobotContent> before =
            ToUniqueMap(previous.Robots, issues, "previous-duplicate-robot");
        Dictionary<string, FleetPlanRobotContent> after =
            ToUniqueMap(next.Robots, issues, "next-duplicate-robot");
        foreach (string robotId in before.Keys
                     .Order(StringComparer.Ordinal))
        {
            if (!after.TryGetValue(
                    robotId,
                    out FleetPlanRobotContent? nextRobot))
            {
                if (!exited.Contains(robotId))
                {
                    issues.Add(new(
                        "undeclared-robot-exit",
                        $"机器人 {robotId} 从新计划中消失但未声明退出。"));
                }
                else if (before[robotId].WaitForRobotId is not null)
                {
                    issues.Add(new(
                        "unsafe-blocked-exit",
                        $"机器人 {robotId} 仍携带等待边却被声明退出。"));
                }
                continue;
            }

            if (exited.Contains(robotId))
            {
                issues.Add(new(
                    "exited-robot-still-active",
                    $"机器人 {robotId} 已声明退出但仍出现在新计划。"));
            }

            if (!IsContinuation(before[robotId].Cells, nextRobot.Cells)
                && !IsAuthorizedDivergence(
                    before[robotId].Cells,
                    nextRobot))
            {
                issues.Add(new(
                    "path-continuity-broken",
                    $"机器人 {robotId} 的新路径既不是旧路径后继，也未声明退出。"));
            }
        }

        foreach (string exitedRobotId in exited)
        {
            if (!before.ContainsKey(exitedRobotId))
            {
                issues.Add(new(
                    "unknown-exited-robot",
                    $"退出集合包含旧计划中不存在的机器人 {exitedRobotId}。"));
            }
        }

        var waitEdges = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (FleetPlanRobotContent robot in after.Values
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (robot.WaitForRobotId is not { } blocker)
            {
                continue;
            }
            if (!after.ContainsKey(blocker))
            {
                issues.Add(new(
                    "unknown-wait-target",
                    $"机器人 {robot.RobotId} 等待不在新计划中的 {blocker}。"));
                continue;
            }
            if (string.Equals(
                    robot.RobotId,
                    blocker,
                    StringComparison.Ordinal))
            {
                issues.Add(new(
                    "wait-cycle",
                    $"机器人 {robot.RobotId} 等待自身。"));
                continue;
            }
            waitEdges[robot.RobotId] = blocker;
        }

        var visited = new HashSet<string>(StringComparer.Ordinal);
        var active = new HashSet<string>(StringComparer.Ordinal);
        foreach (string robotId in waitEdges.Keys
                     .Order(StringComparer.Ordinal))
        {
            if (HasWaitCycle(robotId, waitEdges, visited, active))
            {
                issues.Add(new(
                    "wait-cycle",
                    $"新计划等待图包含经过 {robotId} 的有向环。"));
            }
        }

        if (requireDisjointActivePaths)
        {
            FleetPlanRobotContent[] spatial = after.Values
                .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
                .ToArray();
            for (int left = 0; left < spatial.Length; left++)
            {
                HashSet<GridPosition> occupied = spatial[left].Cells
                    .ToHashSet();
                for (int right = left + 1;
                     right < spatial.Length;
                     right++)
                {
                    GridPosition? overlap = spatial[right].Cells
                        .Where(occupied.Contains)
                        .Select(cell => (GridPosition?)cell)
                        .FirstOrDefault();
                    if (overlap is null)
                    {
                        continue;
                    }

                    issues.Add(new(
                        "active-path-overlap",
                        $"机器人 {spatial[left].RobotId} 与 " +
                        $"{spatial[right].RobotId} 的活动路径在 " +
                        $"{overlap} 相交。"));
                }
            }
        }

        return new FleetPlanContentValidation(
            Array.AsReadOnly(issues
                .Distinct()
                .OrderBy(issue => issue.Code, StringComparer.Ordinal)
                .ThenBy(issue => issue.Detail, StringComparer.Ordinal)
                .ToArray()));
    }

    private static Dictionary<string, FleetPlanRobotContent> ToUniqueMap(
        IReadOnlyList<FleetPlanRobotContent> robots,
        List<FleetPlanContentIssue> issues,
        string duplicateCode)
    {
        var result = new Dictionary<string, FleetPlanRobotContent>(
            StringComparer.Ordinal);
        foreach (FleetPlanRobotContent robot in robots)
        {
            if (!result.TryAdd(robot.RobotId, robot))
            {
                issues.Add(new(
                    duplicateCode,
                    $"计划包含重复机器人 {robot.RobotId}。"));
            }
        }
        return result;
    }

    private static bool IsContinuation(
        IReadOnlyList<GridPosition> previous,
        IReadOnlyList<GridPosition> next)
    {
        if (next.Count == 0)
        {
            return false;
        }

        for (int start = 0; start < previous.Count; start++)
        {
            if (previous[start] != next[0])
            {
                continue;
            }

            int remaining = previous.Count - start;
            if (remaining != next.Count)
            {
                continue;
            }

            bool matches = true;
            for (int offset = 0; offset < remaining; offset++)
            {
                if (previous[start + offset] != next[offset])
                {
                    matches = false;
                    break;
                }
            }
            if (matches)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsAuthorizedDivergence(
        IReadOnlyList<GridPosition> previous,
        FleetPlanRobotContent next)
    {
        if (next.Cells.Count == 0)
        {
            return false;
        }
        bool explicitPlanReplacement =
            next.Source is
                FleetPathInstallSource.Scheduler or
                FleetPathInstallSource.EventReplan or
                FleetPathInstallSource.BatchPlanning or
                FleetPathInstallSource.PreparedPath;
        if (!explicitPlanReplacement)
        {
            // 无活动路径的机器人只提交当前格，作为“尚未规划”的计划事实。
            // 下一拍正式规划从该当前格开始时，应允许计划从占用点向目标扩展；
            // 否则车辆会每拍规划成功，却永远无法取得首条可执行路径。
            return next.Source == FleetPathInstallSource.AutomaticPlanning
                && previous.Count == 1
                && previous[0] == next.Cells[0];
        }

        // 全局调度器的候选路线始终由 Fleet 从机器人实际当前格生成，
        // 起点可能在等待/交通仲裁期间离开上一版计划。不能再要求它仍包含在
        // 旧路径中，否则车辆会每拍选路成功但安装失败。
        if (next.Source == FleetPathInstallSource.Scheduler)
        {
            return true;
        }

        return previous.Contains(next.Cells[0]);
    }

    private static bool HasWaitCycle(
        string robotId,
        IReadOnlyDictionary<string, string> edges,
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
        bool cycle = edges.TryGetValue(robotId, out string? blocker)
            && HasWaitCycle(blocker, edges, visited, active);
        active.Remove(robotId);
        return cycle;
    }
}
