using System.Globalization;
using System.Text;
using RobotSim.Core.Dispatch;

namespace RobotSim.Core.Persistence;

/// <summary>把任务流快照格式化为有界只读诊断文本。</summary>
public static class TaskFlowSnapshotInspectionFormatter
{
    public const int MaxListedTasks = 200;
    public const int MaxListedEvents = 256;

    public static string Format(TaskFlowSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var text = new StringBuilder();
        text.AppendLine("任务流快照");
        text.Append("格式：").AppendLine(snapshot.SchemaVersion);
        text.Append("场景：").AppendLine(snapshot.ScenarioId);
        text.Append("快照版本：").AppendLine(
            snapshot.SnapshotVersion.ToString(
                CultureInfo.InvariantCulture));
        text.Append("tick：").AppendLine(
            snapshot.TickCount.ToString(
                CultureInfo.InvariantCulture));
        text.Append("仿真时间：").Append(
            snapshot.SimulatedSeconds.ToString(
                "R",
                CultureInfo.InvariantCulture))
            .AppendLine(" s");
        text.Append("任务数：").AppendLine(
            snapshot.Tasks.Count.ToString(
                CultureInfo.InvariantCulture));
        text.Append("事件窗口：").Append(
            snapshot.TaskEvents.Count.ToString(
                CultureInfo.InvariantCulture))
            .Append("，淘汰：")
            .AppendLine(
                snapshot.DroppedTaskEventCount.ToString(
                    CultureInfo.InvariantCulture));

        TaskPolicyProfile policies = snapshot.TaskPolicies;
        text.AppendLine();
        text.AppendLine("TASK 策略");
        text.Append("分配：").AppendLine(policies.AssignmentPolicy);
        text.Append("回流：").AppendLine(policies.ReturnPolicy);
        text.Append("优先级：").AppendLine(policies.PriorityPolicy);
        text.Append("抢占：").AppendLine(policies.PreemptionPolicy);
        text.Append("失败处置：").AppendLine(
            policies.ExecutionFailurePolicy);

        text.AppendLine();
        text.AppendLine("任务");
        foreach (SortingTaskSnapshot task in
                 snapshot.Tasks.Take(MaxListedTasks))
        {
            text.Append(task.TaskId)
                .Append(" · ")
                .Append(task.State)
                .Append(" · ")
                .Append(task.PickupStationId)
                .Append(" → ")
                .Append(task.DropStationId)
                .Append(" · 车辆 ")
                .Append(task.AssignedRobotId ?? "-")
                .Append(" · 优先级 ")
                .Append(task.Priority.ToString(
                    CultureInfo.InvariantCulture))
                .Append(" · 创建 ")
                .Append(task.CreatedSeconds.ToString(
                    "R",
                    CultureInfo.InvariantCulture))
                .Append(" s");
            if (task.FinishedSeconds is { } finished)
            {
                text.Append(" · 完成 ")
                    .Append(finished.ToString(
                        "R",
                        CultureInfo.InvariantCulture))
                    .Append(" s");
            }

            if (task.FailureCode is { } failureCode)
            {
                text.Append(" · 失败 ")
                    .Append(failureCode);
            }

            if (task.ExecutionFailureCode is { } executionFailureCode)
            {
                text.Append(" · 执行失败 ")
                    .Append(executionFailureCode);
            }

            text.AppendLine();
        }

        int omittedTasks = snapshot.Tasks.Count - MaxListedTasks;
        if (omittedTasks > 0)
        {
            text.Append("… 另有 ")
                .Append(omittedTasks.ToString(
                    CultureInfo.InvariantCulture))
                .AppendLine(" 个任务未展开");
        }

        text.AppendLine();
        text.AppendLine("TASK 事件窗口");
        foreach (var taskEvent in
                 snapshot.TaskEvents.Take(MaxListedEvents))
        {
            text.Append('#')
                .Append(taskEvent.Sequence.ToString(
                    CultureInfo.InvariantCulture))
                .Append(" · tick ")
                .Append(taskEvent.TickCount.ToString(
                    CultureInfo.InvariantCulture))
                .Append(" · ")
                .Append(taskEvent.SimulatedSeconds.ToString(
                    "R",
                    CultureInfo.InvariantCulture))
                .Append(" s · ")
                .Append(taskEvent.Kind)
                .Append(" · ")
                .Append(taskEvent.TaskId);
            if (taskEvent.RobotId is { } robotId)
            {
                text.Append(" · ").Append(robotId);
            }

            if (taskEvent.FromState is not null
                || taskEvent.ToState is not null)
            {
                text.Append(" · ")
                    .Append(taskEvent.FromState?.ToString() ?? "-")
                    .Append(" → ")
                    .Append(taskEvent.ToState?.ToString() ?? "-");
            }

            if (taskEvent.Code is { } code)
            {
                text.Append(" · ").Append(code);
            }

            text.AppendLine();
        }

        int omittedEvents =
            snapshot.TaskEvents.Count - MaxListedEvents;
        if (omittedEvents > 0)
        {
            text.Append("… 另有 ")
                .Append(omittedEvents.ToString(
                    CultureInfo.InvariantCulture))
                .AppendLine(" 条事件未展开");
        }

        return text.ToString();
    }
}

