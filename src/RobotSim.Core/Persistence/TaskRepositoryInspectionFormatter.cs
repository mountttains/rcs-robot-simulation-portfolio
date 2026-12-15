using System.Text;
using RobotSim.Core.Dispatch;

namespace RobotSim.Core.Persistence;

/// <summary>把任务仓库文档格式化为有界只读文本，不修改运行状态。</summary>
public static class TaskRepositoryInspectionFormatter
{
    public const int MaxLines = 1_024;

    public static string Format(TaskRepositoryDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var lines = new List<string>();
        Add(lines, $"格式：{document.SchemaVersion}");
        Add(lines, $"场景：{document.ScenarioId}");
        Add(lines, $"快照版本：{document.SnapshotVersion}");
        Add(
            lines,
            $"tick：{document.TickCount} · 仿真时间：{document.SimulatedSeconds:0.###} s");
        Add(
            lines,
            $"地图：{document.MapRows}×{document.MapColumns} · " +
            $"格尺寸 {document.CellSizeMeters:0.###} m · " +
            $"障碍 {document.ObstacleCount} · 可通行 {document.WalkableCellCount}");
        Add(lines, $"机器人：{document.Robots.Count}");
        Add(lines, $"任务：{document.State.Tasks.Count}");
        Add(
            lines,
            $"终态：完成 {document.State.Throughput.CompletedTasks} · " +
            $"失败 {document.State.Throughput.FailedTasks} · " +
            $"取消 {document.State.Throughput.CancelledTasks}");
        Add(lines, $"任务事件：{document.State.TaskEvents.Events.Length} 条");
        Add(
            lines,
            $"急停保持：{document.State.EmergencyHeldRobotIds.Count} 台");
        Add(
            lines,
            $"公平派发：游标 {document.State.LastAssignedRobotId ?? "无"} · " +
            $"已记录机器人 {document.State.RobotAssignmentCounts.Count} 台");
        Add(
            lines,
            $"TASK 策略：分配 {document.TaskPolicies.AssignmentPolicy} · " +
            $"回流 {document.TaskPolicies.ReturnPolicy} · " +
            $"优先级 {document.TaskPolicies.PriorityPolicy} · " +
            $"抢占 {document.TaskPolicies.PreemptionPolicy} · " +
            $"失败处置 {document.TaskPolicies.ExecutionFailurePolicy}");
        Add(
            lines,
            $"PLAN/TRAF/EXEC：{document.FleetPolicies.PathPlanner} / " +
            $"{document.FleetPolicies.TrafficPolicy} / " +
            $"调度 {document.FleetPolicies.TrafficSchedulerPolicy} / " +
            $"{document.FleetPolicies.ExecutionPlanner}");
        Add(
            lines,
            $"死锁/前沿：{document.FleetPolicies.DeadlockVictimPolicy} / " +
            $"{document.FleetPolicies.ExecutionPreparationFrontierPolicy}");
        Add(
            lines,
            $"算法 Profile：{document.FleetPolicies.AlgorithmProfileId}");
        Add(
            lines,
            $"调度参数：每车任务 {document.DispatchOptions.MaxTasksPerRobot} · " +
            $"超时 {(document.DispatchOptions.NoProgressTimeoutSeconds is { } timeout ? $"{timeout:0.###} s" : "未启用")} · " +
            $"接力 {(document.DispatchOptions.RelayAfterDrop ? "开" : "关")} · " +
            $"空闲离场 " +
            $"{(document.DispatchOptions.EnableIdleEvacuation ? "开" : "关")} " +
            $"{document.DispatchOptions.IdleEvacuationDelayTicks} 拍/" +
            $"{document.DispatchOptions.IdleEvacuationBufferRadiusCells} 格 · " +
            $"待命格 {document.DispatchOptions.StandbyCells.Count}");

        if (document.ExecutionCheckpoint is null)
        {
            Add(lines, "执行检查点：未包含");
            Add(
                lines,
                $"恢复方式：按任务重新规划 · {document.ExecutionCheckpointError}");
        }
        else
        {
            Add(lines, "执行检查点：包含");
            Add(
                lines,
                $"交通版本：{document.ExecutionCheckpoint.Traffic.Revision} · " +
                $"持有项 {document.ExecutionCheckpoint.Traffic.Holds.Count} · " +
                $"等待边 {document.ExecutionCheckpoint.Traffic.WaitFor.Count} · " +
                $"时间窗租约 " +
                $"{document.ExecutionCheckpoint.TimeWindowLeases?.Leases.Count ?? 0}");
            foreach (TaskRepositoryRobotExecutionCheckpoint robot in
                     document.ExecutionCheckpoint.Robots
                         .Take(MaxLines))
            {
                Add(
                    lines,
                    $"{robot.RobotId}：{robot.DispatchState} · " +
                    $"段 {robot.SegmentPhase ?? "Unrequested"}/" +
                    $"{robot.SegmentEndIndex} · " +
                    $"路径 {robot.ActivePath.Count} 格 · " +
                    $"游标 {robot.PathIndex} · " +
                    $"目标 {(robot.GoalCell is { } goal ? $"({goal.Row}, {goal.Column})" : "无")} · " +
                    $"等待 {(robot.WaitingForRobotId ?? "无")} {robot.WaitingSinceTick} · " +
                    $"阻塞 {(robot.BlockedCell is { } blocked ? $"({blocked.Row}, {blocked.Column})" : "无")} {robot.BlockedSinceTick} · " +
                    $"重试 {robot.ExecutionRetryCount} · 失败 {robot.LastFailure} · " +
                    $"最近结果 {robot.LastOutcome?.Kind ?? "无"} · " +
                    $"物理 {(robot.PhysicalCheckpoint is null
                        ? "旧记录未包含"
                        : $"{robot.PhysicalCheckpoint.ActiveMotion}/" +
                          $"{robot.PhysicalCheckpoint.CommandSlot.NextSequence}")} · " +
                    $"人工 {(robot.ManualDirect is not null
                        ? "直连"
                        : robot.ManualForward is not null
                            ? $"前进/{robot.ManualForward.LookaheadMeters:0.###}m"
                            : robot.DeadlockRetreat is not null
                                ? "死锁退让"
                                : robot.ManualTurnStartRadians is not null
                                    ? "转向（恢复时安全停车）"
                                    : "无")}");
                if (lines.Count >= MaxLines)
                {
                    break;
                }
            }
        }

        if (lines.Count == MaxLines)
        {
            lines[^1] = $"… 输出达到 {MaxLines} 行上限，其余内容未展开。";
        }

        return string.Join(Environment.NewLine, lines);
    }

    private static void Add(List<string> lines, string? value)
    {
        if (lines.Count >= MaxLines)
        {
            return;
        }

        lines.Add(value ?? string.Empty);
    }
}
