using System.Text.Json.Serialization;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Persistence;

/// <summary>
/// TASK 任务状态与有界事件轨迹的版本化持久化快照。
/// </summary>
/// <remarks>
/// 该快照不包含 Fleet 位姿、交通预约或运行状态，因此不能单独用于重建完整仿真；
/// 它只建立任务流审计与后续恢复所需的稳定数据边界。
/// </remarks>
public sealed record TaskFlowSnapshot
{
    public const string CurrentSchemaVersion = "rcs-task-flow-v1";
    public const int MaxTasks = 200_000;

    [JsonConstructor]
    public TaskFlowSnapshot(
        string SchemaVersion,
        long SnapshotVersion,
        long TickCount,
        double SimulatedSeconds,
        string ScenarioId,
        TaskPolicyProfile TaskPolicies,
        IReadOnlyList<SortingTaskSnapshot> Tasks,
        IReadOnlyList<TaskEvent> TaskEvents,
        long DroppedTaskEventCount)
    {
        ArgumentNullException.ThrowIfNull(TaskPolicies);
        ArgumentNullException.ThrowIfNull(Tasks);
        ArgumentNullException.ThrowIfNull(TaskEvents);
        if (!IsIdentifier(ScenarioId)
            || !string.Equals(
                SchemaVersion,
                CurrentSchemaVersion,
                StringComparison.Ordinal)
            || TickCount < 0
            || SnapshotVersion < 0
            || !double.IsFinite(SimulatedSeconds)
            || SimulatedSeconds < 0.0
            || Tasks.Count > MaxTasks
            || DroppedTaskEventCount < 0)
        {
            throw new ArgumentException(
                "任务流快照包含非法版本、场景、时间或集合边界。");
        }

        SortingTaskSnapshot[] tasks = Tasks.ToArray();
        TaskEvent[] events = TaskEvents.ToArray();
        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        var tasksById = new Dictionary<string, SortingTaskSnapshot>(
            StringComparer.Ordinal);
        foreach (SortingTaskSnapshot task in tasks)
        {
            task.Validate(
                SimulatedSeconds,
                requireDropCompletionForReturning: true);
            if (!taskIds.Add(task.TaskId)
                || !tasksById.TryAdd(task.TaskId, task))
            {
                throw new ArgumentException(
                    "任务流快照包含重复任务编号。",
                    nameof(Tasks));
            }
        }

        long previousEventTick = -1;
        double previousEventTime = -1.0;
        var eventStateByTask = new Dictionary<string, TaskState?>(
            StringComparer.Ordinal);
        var eventCountByTask = new Dictionary<string, int>(
            StringComparer.Ordinal);
        foreach (TaskEvent taskEvent in events)
        {
            if (!taskIds.Contains(taskEvent.TaskId)
                || taskEvent.TickCount > TickCount
                || taskEvent.TickCount < previousEventTick
                || taskEvent.SimulatedSeconds
                    > SimulatedSeconds + 1e-9
                || taskEvent.SimulatedSeconds
                    < previousEventTime - 1e-9)
            {
                throw new ArgumentException(
                    "任务流事件引用了未知任务或时间顺序不合法。",
                    nameof(TaskEvents));
            }

            if (taskEvent.Kind == TaskEventKind.StateChanged
                && (taskEvent.FromState is not { } fromState
                    || taskEvent.ToState is not { } toState
                    || !TaskStateMachine.IsAllowed(fromState, toState)))
            {
                throw new ArgumentException(
                    "任务流状态事件包含不允许的状态迁移。",
                    nameof(TaskEvents));
            }

            if (eventStateByTask.TryGetValue(
                    taskEvent.TaskId,
                    out TaskState? previousState)
                && previousState is { } terminalState
                && IsTerminal(terminalState))
            {
                throw new ArgumentException(
                    "终态任务之后不得继续出现事件。",
                    nameof(TaskEvents));
            }

            if (DroppedTaskEventCount == 0
                && !eventCountByTask.ContainsKey(taskEvent.TaskId)
                && (taskEvent.Kind != TaskEventKind.Created
                    || taskEvent.ToState != TaskState.Created
                    || Math.Abs(
                        taskEvent.SimulatedSeconds
                        - tasksById[taskEvent.TaskId].CreatedSeconds)
                        > 1e-9))
            {
                throw new ArgumentException(
                    "未淘汰事件窗口必须从创建事件开始。",
                    nameof(TaskEvents));
            }

            if (DroppedTaskEventCount == 0
                && eventCountByTask.TryGetValue(
                    taskEvent.TaskId,
                    out _)
                && taskEvent.FromState != previousState)
            {
                throw new ArgumentException(
                    "未淘汰任务事件窗口必须保持连续状态链。",
                    nameof(TaskEvents));
            }

            eventStateByTask[taskEvent.TaskId] = taskEvent.ToState;
            eventCountByTask[taskEvent.TaskId] =
                eventCountByTask.GetValueOrDefault(taskEvent.TaskId) + 1;
            previousEventTick = taskEvent.TickCount;
            previousEventTime = taskEvent.SimulatedSeconds;
        }

        foreach (SortingTaskSnapshot task in tasks)
        {
            if (!eventStateByTask.TryGetValue(
                    task.TaskId,
                    out TaskState? finalState))
            {
                if (DroppedTaskEventCount == 0)
                {
                    throw new ArgumentException(
                        "未淘汰任务事件窗口的末状态必须等于任务快照状态。",
                        nameof(TaskEvents));
                }

                continue;
            }

            if (finalState != task.State)
            {
                throw new ArgumentException(
                    "任务事件末状态必须等于任务快照状态。",
                    nameof(TaskEvents));
            }
        }

        long sequence = events.Length == 0
            ? 0
            : events[^1].Sequence;
        new TaskEventTrace().ValidateState(
            new TaskEventTraceState(
                events,
                sequence,
                DroppedTaskEventCount));

        this.SchemaVersion = SchemaVersion;
        this.SnapshotVersion = SnapshotVersion;
        this.TickCount = TickCount;
        this.SimulatedSeconds = SimulatedSeconds;
        this.ScenarioId = ScenarioId;
        this.TaskPolicies = TaskPolicies;
        this.Tasks = Array.AsReadOnly(tasks);
        this.TaskEvents = Array.AsReadOnly(events);
        this.DroppedTaskEventCount = DroppedTaskEventCount;
    }

    [JsonRequired]
    public string SchemaVersion { get; init; }

    [JsonRequired]
    public long SnapshotVersion { get; init; }

    [JsonRequired]
    public long TickCount { get; init; }

    [JsonRequired]
    public double SimulatedSeconds { get; init; }

    [JsonRequired]
    public string ScenarioId { get; init; }

    [JsonRequired]
    public TaskPolicyProfile TaskPolicies { get; init; }

    [JsonRequired]
    public IReadOnlyList<SortingTaskSnapshot> Tasks { get; init; }

    [JsonRequired]
    public IReadOnlyList<TaskEvent> TaskEvents { get; init; }

    [JsonRequired]
    public long DroppedTaskEventCount { get; init; }

    public static TaskFlowSnapshot Capture(
        SortingRuntimeSnapshot runtime,
        SortingDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        ArgumentNullException.ThrowIfNull(dispatcher);

        return new TaskFlowSnapshot(
            CurrentSchemaVersion,
            runtime.Version,
            runtime.Fleet.TickCount,
            runtime.Fleet.SimulatedSeconds,
            runtime.ExecutionProfile.ScenarioId,
            dispatcher.TaskPolicies,
            runtime.Tasks,
            dispatcher.GetTaskEvents(),
            dispatcher.DroppedTaskEventCount);
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsTerminal(TaskState state) =>
        state is TaskState.Completed
            or TaskState.Failed
            or TaskState.Cancelled;
}

