using System.Text;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Persistence;

/// <summary>格式化故障证据与只读重放预检结果，供诊断界面展示。</summary>
public static class SimulationFaultEvidenceInspectionFormatter
{
    private const int MaxListedIds = 8;
    private const int MaxListedReplayLines = 64;
    private const int MaxListedHostTraceLines = 16;

    public static string Format(
        SimulationFaultEvidenceDocument document,
        SimulationFaultReplayPlanResult? replayPlan)
    {
        ArgumentNullException.ThrowIfNull(document);

        var detail = new StringBuilder();
        detail.AppendLine($"故障码：{document.Code}");
        detail.AppendLine($"故障消息：{document.Message}");
        detail.AppendLine($"tick：{document.TickCount}");
        detail.AppendLine($"机器人：{FormatIds(document.RobotIds)}");
        detail.AppendLine(
            $"迁移：#{document.FaultTransitionSequence}" +
            $"→#{document.ResetTransitionSequence?.ToString() ?? "-"}");
        detail.AppendLine(
            $"快照机器人：{document.Snapshot?.Robots.Count ?? 0}");
        detail.AppendLine(
            "TASK 绑定：" +
            (document.TaskBindingsIncluded
                ? (document.TaskBindings?.Count ?? 0).ToString(
                    System.Globalization.CultureInfo.InvariantCulture)
                : "未知（旧证据或未采集）"));
        detail.AppendLine(
            "TASK 事件快照：" +
            (document.TaskEventsIncluded
                ? (document.TaskEvents?.Count ?? 0).ToString(
                    System.Globalization.CultureInfo.InvariantCulture)
                : "未知（旧证据或未采集）"));
        bool replayHasActiveTasks =
            document.ReplayContext?.ActiveTasks is not null;
        bool replayHasTaskEvents =
            document.ReplayContext?.TaskEvents is not null;
        var missingEvidence = new List<string>(3);
        if (!document.TaskBindingsIncluded && !replayHasActiveTasks)
        {
            missingEvidence.Add("TASK 绑定");
        }

        if (!document.TaskEventsIncluded && !replayHasTaskEvents)
        {
            missingEvidence.Add("TASK 事件");
        }

        if (document.Snapshot is null)
        {
            missingEvidence.Add("Fleet 快照");
        }

        var degradationEvidence = new List<string>(4);
        if (!document.TaskBindingsIncluded && replayHasActiveTasks)
        {
            degradationEvidence.Add("TASK 绑定来自重放上下文");
        }

        if (!document.TaskEventsIncluded && replayHasTaskEvents)
        {
            degradationEvidence.Add("TASK 事件来自重放上下文");
        }

        if (document.SnapshotCapturedLive is false)
        {
            degradationEvidence.Add(
                document.Snapshot is null
                    ? "Fleet 快照采集失败且无可投影版本"
                    : "Fleet 快照为采集失败回退");
        }
        else if (document.SnapshotCapturedLive is not true)
        {
            degradationEvidence.Add("Fleet 快照采集模式未知");
        }

        if (document.EvidenceCaptureError is not null &&
            degradationEvidence.Count == 0)
        {
            degradationEvidence.Add("证据采集存在错误");
        }

        bool isHostException = string.Equals(
            document.Source,
            nameof(SimulationFaultSource.HostException),
            StringComparison.Ordinal);
        if (isHostException
            && document.HostInputTrace is null
            && document.HostInputTraceError is null)
        {
            degradationEvidence.Add("宿主输入轨迹未知（旧证据或未采集）");
        }

        string evidenceCompleteness = missingEvidence.Count > 0
            ? $"不完整（缺 {string.Join("、", missingEvidence)}）"
            : degradationEvidence.Count > 0
                ? $"降级（{string.Join("；", degradationEvidence)}；需人工复核）"
                : "完整";
        detail.AppendLine($"诊断完整性：{evidenceCompleteness}");
        if (document.EvidenceCaptureError is { } captureError)
        {
            detail.AppendLine($"证据采集：{captureError}");
        }

        if (document.HostInputTraceError is { } hostTraceError)
        {
            detail.AppendLine($"宿主输入轨迹错误：{hostTraceError}");
        }
        else if (document.HostInputTrace is { } hostTrace)
        {
            detail.AppendLine(
                $"宿主输入轨迹：{hostTrace.Entries.Count} 条 · " +
                $"失败阶段 {hostTrace.FailurePhase} · " +
                $"失败状态 {hostTrace.RunStateAtFailure} · " +
                $"tick {hostTrace.FaultTickCount} · " +
                $"淘汰 {hostTrace.DroppedEntryCount}");
            foreach (SimulationHostTraceEntryDocument entry in
                     hostTrace.Entries
                         .TakeLast(MaxListedHostTraceLines))
            {
                detail.AppendLine(
                    $"  #{entry.Sequence} {entry.Kind}" +
                    $" tick={entry.TickCount}" +
                    (entry.CommandId is { } commandId
                        ? $" command={commandId}"
                        : string.Empty) +
                    $" · {FormatBoundedMessage(entry.Detail)}");
            }

            if (hostTrace.Entries.Count > MaxListedHostTraceLines)
            {
                detail.AppendLine(
                    $"  … 仅显示最后 {MaxListedHostTraceLines} 条");
            }
        }

        if (document.ReplayAuditReference is { } replayAudit)
        {
            detail.AppendLine(
                $"重放审计：{replayAudit.AuditId} · " +
                $"{replayAudit.Status} · " +
                $"保存 {FormatUtcTicks(replayAudit.SavedAtUtcTicks)} · " +
                $"观察 {replayAudit.ObservedSource}/{replayAudit.ObservedCode} " +
                $"/ tick {replayAudit.ObservedTick}");
        }

        IReadOnlyList<SimulationFaultRobotDocument> snapshotRobots =
            document.Snapshot?.Robots ??
            Array.Empty<SimulationFaultRobotDocument>();
        string[] invalidPoseRobotIds = snapshotRobots
            .Where(robot => robot.HasValidCell is false)
            .Select(robot => robot.RobotId)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (invalidPoseRobotIds.Length > 0)
        {
            detail.AppendLine(
                $"无效位姿机器人：{FormatBoundedIds(invalidPoseRobotIds)}" +
                " · 兼容格 (0,0) 不是真实位置");
        }

        SimulationFaultRobotDocument[] waitingRobots = snapshotRobots
            .Where(robot =>
                robot.WaitingForRobotId is not null ||
                robot.WaitingSinceTick is >= 0 ||
                robot.BlockedCell is not null ||
                robot.BlockedSinceTick is >= 0)
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        if (waitingRobots.Length > 0)
        {
            detail.AppendLine($"等待/阻塞证据：{waitingRobots.Length} 台");
            foreach (SimulationFaultRobotDocument robot in
                     waitingRobots.Take(MaxListedIds))
            {
                string blocker = robot.WaitingForRobotId ??
                    "非机器人/未知";
                string waitingSince = robot.WaitingSinceTick switch
                {
                    >= 0 => robot.WaitingSinceTick.Value
                        .ToString(System.Globalization.CultureInfo.InvariantCulture),
                    null => "未知（旧证据）",
                    _ => "未计时",
                };
                string blocked = robot.BlockedCell is { } cell
                    ? $"({cell.Row}, {cell.Column})"
                    : "无";
                string blockedSince = robot.BlockedSinceTick switch
                {
                    >= 0 => robot.BlockedSinceTick.Value
                        .ToString(System.Globalization.CultureInfo.InvariantCulture),
                    null => "未知（旧证据）",
                    _ => "未计时",
                };
                detail.AppendLine(
                    $"  {robot.RobotId} · 等待 {blocker} " +
                    $"· 自 {waitingSince} · 阻塞格 {blocked} " +
                    $"· 阻塞自 {blockedSince}");
            }

            if (waitingRobots.Length > MaxListedIds)
            {
                detail.AppendLine(
                    $"  … 另有 {waitingRobots.Length - MaxListedIds} 台");
            }
        }

        SimulationFaultRobotDocument[] retreatRobots = snapshotRobots
            .Where(robot => robot.DeadlockRetreatTarget is not null)
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        if (retreatRobots.Length > 0)
        {
            detail.AppendLine($"死锁退让证据：{retreatRobots.Length} 台");
            foreach (SimulationFaultRobotDocument robot in
                     retreatRobots.Take(MaxListedIds))
            {
                if (robot.DeadlockRetreatTarget is not { } target)
                {
                    continue;
                }

                string step = robot.DeadlockRetreatStep is { } stepCell
                    ? $"({stepCell.Row}, {stepCell.Column})"
                    : "未解析";
                detail.AppendLine(
                    $"  {robot.RobotId} · 目标 " +
                    $"({target.Row}, {target.Column}) · 下一步 {step} · " +
                    $"重规划 {(robot.DeadlockRetreatRequiresReplan ? "是" : "否")} · " +
                    $"原因 {robot.DeadlockVictimReason ?? "旧证据未记录"}");
            }

            if (retreatRobots.Length > MaxListedIds)
            {
                detail.AppendLine(
                    $"  … 另有 {retreatRobots.Length - MaxListedIds} 台");
            }
        }

        SimulationFaultRobotDocument[] outcomeRobots = snapshotRobots
            .Where(robot =>
                robot.ExecutionOutcomeKind is not null ||
                robot.ExecutionOutcomeCode is not null ||
                robot.ExecutionOutcomeSequence is not null ||
                robot.ExecutionOutcomeReason is not null ||
                robot.ExecutionOutcomeCell is not null)
            .OrderBy(robot => robot.RobotId, StringComparer.Ordinal)
            .ToArray();
        if (outcomeRobots.Length > 0)
        {
            detail.AppendLine($"执行结果证据：{outcomeRobots.Length} 台");
            foreach (SimulationFaultRobotDocument robot in
                     outcomeRobots.Take(MaxListedIds))
            {
                string cell = robot.ExecutionOutcomeCell is { } outcomeCell
                    ? $"({outcomeCell.Row}, {outcomeCell.Column})"
                    : "未知（旧证据或无效位姿）";
                string reason = robot.ExecutionOutcomeReason is null
                    ? robot.ExecutionOutcomeKind is
                        nameof(PathExecutionOutcomeKind.Failed)
                        or nameof(PathExecutionOutcomeKind.Cancelled)
                        or nameof(PathExecutionOutcomeKind.Rejected)
                        ? "未知（旧证据）"
                        : "无"
                    : FormatBoundedMessage(robot.ExecutionOutcomeReason);
                string retry = robot.ExecutionRetryExhausted
                    ? $" · 重试耗尽 {robot.ExecutionRetryCount} 次"
                    : string.Empty;
                detail.AppendLine(
                    $"  {robot.RobotId} · {robot.State} → " +
                    $"{robot.ExecutionOutcomeKind ?? "未知"} " +
                    $"· 序号 {robot.ExecutionOutcomeSequence?.ToString() ?? "-"} " +
                    $"· 码 {robot.ExecutionOutcomeCode ?? "-"} " +
                    $"· 格 {cell} · 原因 {reason}{retry}");
            }

            if (outcomeRobots.Length > MaxListedIds)
            {
                detail.AppendLine(
                    $"  … 另有 {outcomeRobots.Length - MaxListedIds} 台");
            }
        }

        bool replayFallbackAvailable =
            !document.TaskBindingsIncluded &&
            document.ReplayContext?.ActiveTasks is not null;
        (
            string TaskId,
            string State,
            string RobotId,
            SimulationFaultCellDocument? ExpectedGoalCell)[]
            boundActiveTasks;
        if (document.TaskBindingsIncluded)
        {
            boundActiveTasks =
                (document.TaskBindings ??
                 Array.Empty<SimulationFaultTaskBindingDocument>())
                .Where(binding =>
                    binding is not null &&
                    !binding.IsTerminal &&
                    binding.AssignedRobotId is not null)
                .Select(binding => (
                    binding.TaskId,
                    binding.State,
                    binding.AssignedRobotId!,
                    binding.ExpectedGoalCell))
                .OrderBy(binding => binding.Item3, StringComparer.Ordinal)
                .ThenBy(binding => binding.Item1, StringComparer.Ordinal)
                .ToArray();
        }
        else if (document.ReplayContext?.ActiveTasks is { } replayTasks)
        {
            boundActiveTasks = replayTasks
                .Where(binding =>
                    binding is not null &&
                    binding.AssignedRobotId is not null &&
                    !IsTerminalTaskState(binding.State))
                .Select(binding => (
                    binding.TaskId,
                    binding.State,
                    binding.AssignedRobotId!,
                    (SimulationFaultCellDocument?)null))
                .OrderBy(binding => binding.Item3, StringComparer.Ordinal)
                .ThenBy(binding => binding.Item1, StringComparer.Ordinal)
                .ToArray();
        }
        else
        {
            boundActiveTasks = Array.Empty<(
                string TaskId,
                string State,
                string RobotId,
                SimulationFaultCellDocument? ExpectedGoalCell)>();
        }

        Dictionary<string, SimulationFaultRobotDocument> robotById =
            snapshotRobots
                .Where(robot => robot is not null)
                .GroupBy(robot => robot.RobotId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.First(),
                    StringComparer.Ordinal);
        int bindingDivergenceCount = 0;
        var firstBindingDivergences = new List<string>(MaxListedIds);

        void AddBindingDivergence(string message)
        {
            bindingDivergenceCount++;
            if (firstBindingDivergences.Count < MaxListedIds)
            {
                firstBindingDivergences.Add(message);
            }
        }

        foreach (IGrouping<string, (
                     string TaskId,
                     string State,
                     string RobotId,
                     SimulationFaultCellDocument? ExpectedGoalCell)> group in
                 boundActiveTasks.GroupBy(
                     binding => binding.RobotId,
                     StringComparer.Ordinal))
        {
            if (group.Count() > 1)
            {
                int taskIdCount = group.Count();
                string listedTaskIds = string.Join(
                    ", ",
                    group
                        .Select(binding => binding.TaskId)
                        .Take(MaxListedIds));
                string remainingTaskIds = taskIdCount > MaxListedIds
                    ? $" … 另有 {taskIdCount - MaxListedIds} 单"
                    : string.Empty;
                AddBindingDivergence(
                    $"{group.Key} 同时绑定 " +
                    $"{taskIdCount} 单：{listedTaskIds}" +
                    remainingTaskIds);
            }
        }

        foreach ((
                     string TaskId,
                     string State,
                     string RobotId,
                     SimulationFaultCellDocument? ExpectedGoalCell) binding in
                 boundActiveTasks)
        {
            if (document.Snapshot is not null &&
                !robotById.TryGetValue(
                    binding.RobotId,
                    out SimulationFaultRobotDocument? robot))
            {
                AddBindingDivergence(
                    $"{binding.TaskId} → {binding.RobotId}，" +
                    "但 Fleet 快照无此机器人");
                continue;
            }

            if (document.Snapshot is null ||
                binding.ExpectedGoalCell is not { } expected ||
                !robotById.TryGetValue(
                    binding.RobotId,
                    out SimulationFaultRobotDocument? goalRobot))
            {
                continue;
            }

            if (goalRobot.GoalCell is not { } actualGoal ||
                actualGoal.Row != expected.Row ||
                actualGoal.Column != expected.Column)
            {
                string actualText = goalRobot.GoalCell is { } goal
                    ? $"({goal.Row}, {goal.Column})"
                    : "无";
                AddBindingDivergence(
                    $"{binding.TaskId} {binding.State} → {binding.RobotId}，" +
                    $"期望 ({expected.Row}, {expected.Column})，" +
                    $"Fleet 目标 {actualText}");
            }
        }

        int comparableBindingCount = boundActiveTasks.Count(binding =>
            binding.ExpectedGoalCell is not null);
        int nonComparableBindingCount =
            boundActiveTasks.Length - comparableBindingCount;
        string divergenceStatus;
        if (!document.TaskBindingsIncluded && !replayFallbackAvailable)
        {
            divergenceStatus = "不可用（旧证据或未采集）";
        }
        else if (document.Snapshot is null)
        {
            divergenceStatus = "无法判断（缺少 Fleet 快照）";
        }
        else if (boundActiveTasks.Length == 0)
        {
            divergenceStatus = document.TaskBindingsIncluded
                ? "未发现（无活动绑定）"
                : "旧证据降级（无活动机器人绑定；目标格不可比较）";
        }
        else if (!document.TaskBindingsIncluded)
        {
            divergenceStatus = bindingDivergenceCount > 0
                ? $"旧证据降级：{bindingDivergenceCount} 项机器人引用分叉" +
                  "（目标格不可比较）"
                : $"旧证据降级：未发现机器人引用分叉" +
                  $"（{boundActiveTasks.Length} 个活动绑定；目标格不可比较）";
        }
        else if (comparableBindingCount == 0)
        {
            divergenceStatus =
                $"无法判断（{boundActiveTasks.Length} 个活动绑定无可比目标）";
        }
        else if (bindingDivergenceCount > 0)
        {
            divergenceStatus = $"{bindingDivergenceCount} 项";
            if (nonComparableBindingCount > 0)
            {
                divergenceStatus +=
                    $" · 另有 {nonComparableBindingCount} 个活动绑定无可比目标";
            }
        }
        else
        {
            divergenceStatus =
                $"未发现确定分叉（{comparableBindingCount} 个可比目标" +
                (nonComparableBindingCount > 0
                    ? $"；另有 {nonComparableBindingCount} 个不可比"
                    : string.Empty) +
                "）";
        }

        if (document.SnapshotCapturedLive is not true)
        {
            divergenceStatus += document.SnapshotCapturedLive is false
                ? " · Fleet 快照为回退版本，可能含时点差异"
                : " · Fleet 快照模式未知（旧证据），可能含时点差异";
        }

        detail.AppendLine($"TASK/Fleet 目标分叉：{divergenceStatus}");
        if ((document.TaskBindingsIncluded || replayFallbackAvailable) &&
            document.Snapshot is not null &&
            bindingDivergenceCount > 0)
        {
            foreach (string divergence in firstBindingDivergences)
            {
                detail.AppendLine($"  {divergence}");
            }

            if (bindingDivergenceCount > firstBindingDivergences.Count)
            {
                detail.AppendLine(
                    $"  … 另有 " +
                    $"{bindingDivergenceCount - firstBindingDivergences.Count} 项");
            }
        }

        IReadOnlyList<SimulationFaultInvariantViolationDocument> violations =
            document.InvariantViolations ??
            Array.Empty<SimulationFaultInvariantViolationDocument>();
        detail.AppendLine($"不变量明细：{violations.Count}");
        for (int i = 0; i < violations.Count; i++)
        {
            SimulationFaultInvariantViolationDocument violation = violations[i];
            detail.AppendLine(
                $"[{i + 1}] {violation.Code} · " +
                $"机器人 {FormatIds(violation.RobotIds)}");
            detail.AppendLine($"    {violation.Message}");
        }

        if (document.ReplayContext is { } replay)
        {
            detail.AppendLine(
                $"算法 Profile：{replay.AlgorithmProfileId}");
            detail.AppendLine(
                $"路径规划：{replay.PathPlanner}");
            detail.AppendLine(
                $"交通策略：{replay.TrafficPolicy}");
            detail.AppendLine(
                $"全局交通调度：{DescribeOptionalPolicy(replay.TrafficSchedulerPolicy)}");
            detail.AppendLine(
                $"执行规划：{DescribeOptionalPolicy(replay.ExecutionPlanner)}");
            detail.AppendLine(
                $"死锁受害者：{DescribeOptionalPolicy(replay.DeadlockVictimPolicy)}");
            detail.AppendLine(
                $"准备前沿：{DescribeOptionalPolicy(replay.ExecutionPreparationFrontierPolicy)}");
            detail.AppendLine(
                "TASK 策略：" +
                $"分配 {replay.TaskPolicies.AssignmentPolicy} · " +
                $"回流 {replay.TaskPolicies.ReturnPolicy} · " +
                $"优先级 {replay.TaskPolicies.PriorityPolicy} · " +
                $"抢占 {replay.TaskPolicies.PreemptionPolicy} · " +
                $"失败处置 {replay.TaskPolicies.ExecutionFailurePolicy}");
            detail.AppendLine($"重放机器人：{replay.Robots.Count}");
            detail.AppendLine(
                replay.ExecutionCheckpoint is { } executionCheckpoint
                    ? $"执行检查点：包含 · 交通版本 {executionCheckpoint.Traffic.Revision} · " +
                      $"持有格 {executionCheckpoint.Traffic.Holds.Sum(hold => hold.Cells.Count)} · " +
                      $"活动路径 {executionCheckpoint.Robots.Count(robot => robot.ActivePath.Count > 0)} · " +
                      $"物理现场 {executionCheckpoint.Robots.Count(robot => robot.PhysicalCheckpoint is not null)} 台"
                    : $"执行检查点：未包含 · " +
                      (replay.ExecutionCheckpointError ??
                       "旧证据或现场未采集"));
            detail.AppendLine(
                replay.TaskRepositoryState is { } taskRepositoryState
                    ? $"TASK 仓库：包含 · 任务 {taskRepositoryState.Tasks.Count} · " +
                      $"完成 {taskRepositoryState.Throughput.CompletedTasks} · " +
                      $"失败 {taskRepositoryState.Throughput.FailedTasks} · " +
                      $"取消 {taskRepositoryState.Throughput.CancelledTasks}"
                    : $"TASK 仓库：未包含 · " +
                      (replay.TaskRepositoryStateError ??
                       "旧证据或现场未采集"));
            detail.AppendLine($"活动任务：{replay.ActiveTasks.Count}");
            int deliveredActiveTasks = replay.ActiveTasks.Count(
                task => task.DropCompletedSeconds is not null);
            int legacyReturningTasks = replay.ActiveTasks.Count(
                task => string.Equals(
                        task.State,
                        nameof(TaskState.Returning),
                        StringComparison.Ordinal)
                    && task.DropCompletedSeconds is null);
            detail.AppendLine(
                $"已卸货活动任务：{deliveredActiveTasks}" +
                (legacyReturningTasks > 0
                    ? $" · 旧证据缺交付时刻：{legacyReturningTasks}"
                    : string.Empty));
            detail.AppendLine($"任务事件轨迹：{replay.TaskEvents.Count}");
            int eventsWithDeliveryFact = replay.TaskEvents.Count(
                taskEvent => taskEvent.DropCompletedSeconds is not null);
            detail.AppendLine(
                $"含卸货事实事件：{eventsWithDeliveryFact}");
            detail.AppendLine(
                replay.DroppedTaskEventCount switch
                {
                    { } dropped => $"已淘汰任务事件：{dropped}",
                    null => "已淘汰任务事件：未知（旧证据）",
                });
        }
        else
        {
            detail.AppendLine("重放配置：文件未包含");
            if (document.ReplayContextError is { } replayError)
            {
                detail.AppendLine(replayError);
            }
        }

        if (replayPlan is not null)
        {
            bool statusSaysReady =
                replayPlan.Status ==
                SimulationFaultReplayPrecheckStatus.Ready;
            detail.AppendLine(
                statusSaysReady && replayPlan.IsReady
                    ? "重放预检：可生成计划（只读，不执行仿真）"
                    : statusSaysReady != replayPlan.IsReady
                        ? "重放预检：状态不一致（Status 与 IsReady 冲突）"
                        : $"重放预检：{FormatStatus(replayPlan.Status)}");
            foreach (string error in replayPlan.Errors.Take(MaxListedReplayLines))
            {
                detail.AppendLine($"错误 · {error}");
            }

            if (replayPlan.Errors.Count > MaxListedReplayLines)
            {
                detail.AppendLine(
                    $"… 另有 " +
                    $"{replayPlan.Errors.Count - MaxListedReplayLines} 条重放错误");
            }

            foreach (SimulationFaultReplayDifference difference in
                     replayPlan.Differences.Take(MaxListedReplayLines))
            {
                detail.AppendLine(
                    $"[{difference.Severity}] " +
                    $"{difference.Code} · {difference.Message}");
            }

            if (replayPlan.Differences.Count > MaxListedReplayLines)
            {
                detail.AppendLine(
                    $"… 另有 " +
                    $"{replayPlan.Differences.Count - MaxListedReplayLines} 条重放差异");
            }

            foreach (SimulationFaultReplayPlanStep step in replayPlan.Steps)
            {
                detail.AppendLine(
                    $"{step.Order}. {step.Code} · {step.Description}");
            }
        }

        return detail.ToString().TrimEnd();
    }

    private static string FormatIds(IReadOnlyList<string> ids)
    {
        if (ids.Count == 0)
        {
            return "无";
        }

        string listed = string.Join(
            ", ",
            ids.Take(MaxListedIds));
        return ids.Count <= MaxListedIds
            ? listed
            : $"{listed} …（另有 {ids.Count - MaxListedIds} 台）";
    }

    private static string DescribeOptionalPolicy(string? policyId) =>
        policyId ?? "未知（旧证据）";

    private static string FormatBoundedIds(IReadOnlyList<string> ids)
    {
        string listed = string.Join(
            ", ",
            ids.Take(MaxListedIds));
        return ids.Count <= MaxListedIds
            ? $"{ids.Count} 台 · {listed}"
            : $"{ids.Count} 台 · {listed} …（另有 " +
              $"{ids.Count - MaxListedIds} 台）";
    }

    private static string FormatBoundedMessage(string message)
    {
        const int maximumCharacters = 256;
        return message.Length <= maximumCharacters
            ? message
            : message[..(maximumCharacters - 1)] + "…";
    }

    private static bool IsTerminalTaskState(string? state) =>
        Enum.TryParse(state, ignoreCase: false, out TaskState parsed)
        && Enum.IsDefined(parsed)
        && string.Equals(
            state,
            parsed.ToString(),
            StringComparison.Ordinal)
        && parsed is
            TaskState.Completed or
            TaskState.Failed or
            TaskState.Cancelled;

    private static string FormatStatus(
        SimulationFaultReplayPrecheckStatus status) =>
        status switch
        {
            SimulationFaultReplayPrecheckStatus.Ready => "可生成计划",
            SimulationFaultReplayPrecheckStatus.InvalidEvidence => "证据无效",
            SimulationFaultReplayPrecheckStatus.MissingReplayContext => "缺少重放配置",
            SimulationFaultReplayPrecheckStatus.ConfigurationMismatch => "存在阻断差异",
            _ => "未知预检状态",
        };

    private static string FormatUtcTicks(long utcTicks) =>
        utcTicks < DateTime.MinValue.Ticks
        || utcTicks > DateTime.MaxValue.Ticks
            ? "未知"
            : new DateTimeOffset(utcTicks, TimeSpan.Zero)
                .ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm:ss");
}
