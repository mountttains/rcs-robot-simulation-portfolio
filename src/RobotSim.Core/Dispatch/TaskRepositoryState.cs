using System.Globalization;
using System.Text.Json.Serialization;
using RobotSim.Core.Map;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

internal static class TaskRepositoryIdentity
{
    public static string FormatTaskId(long sequence)
    {
        if (sequence <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sequence),
                sequence,
                "任务序号必须为正数。");
        }

        return $"T{sequence.ToString("0000", CultureInfo.InvariantCulture)}";
    }

    public static bool TryParseTaskSequence(
        string? taskId,
        out long sequence)
    {
        sequence = 0;
        if (taskId is null
            || taskId.Length < 5
            || taskId[0] != 'T'
            || !long.TryParse(
                taskId.AsSpan(1),
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out long parsed)
            || parsed <= 0
            || !string.Equals(
                taskId,
                FormatTaskId(parsed),
                StringComparison.Ordinal))
        {
            return false;
        }

        sequence = parsed;
        return true;
    }
}

public readonly record struct TaskRepositoryRestoreResult
{
    private TaskRepositoryRestoreResult(
        bool isAccepted,
        string? reason)
    {
        IsAccepted = isAccepted;
        Reason = reason;
    }

    public bool IsAccepted { get; }

    public string? Reason { get; }

    public static TaskRepositoryRestoreResult Accepted { get; } =
        new(true, null);

    public static TaskRepositoryRestoreResult Reject(string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);
        return new(false, reason);
    }
}

public sealed record TaskRepositoryTaskState(
    SortingTaskSnapshot Task,
    double? StartedSeconds,
    double RemainingDwellSeconds,
    string? ReturnStationId,
    GridPosition? ReturnCell,
    double ProgressSeconds,
    GridPosition? LastSeenCell,
    long LastConsumedExecutionOutcomeSequence,
    string? LastConsumedExecutionOutcomeRobotId,
    string? LastHandledExecutionFailureRobotId,
    long LastHandledExecutionFailureSequence);

public sealed record TaskRepositoryEventWindow(
    TaskEvent[] Events,
    long Sequence,
    long DroppedEventCount);

public sealed record TaskRepositoryThroughputState(
    string[] CountedTaskIds,
    long CycleSampleCount,
    double CycleMeanSeconds,
    int CompletedTasks,
    int FailedTasks,
    int CancelledTasks);

public readonly record struct TaskRepositoryRobotTaskBinding(
    string RobotId,
    string TaskId);

public readonly record struct TaskRepositoryRobotPreemptionCount(
    string RobotId,
    int Count);

public readonly record struct TaskRepositoryRobotPreemptionTime(
    string RobotId,
    double SimulatedSeconds);

public readonly record struct TaskRepositoryRobotAssignmentCount(
    string RobotId,
    int Count);

public sealed record TaskRepositoryState
{
    [JsonConstructor]
    public TaskRepositoryState(
        IReadOnlyList<TaskRepositoryTaskState> Tasks,
        TaskRepositoryEventWindow TaskEvents,
        TaskRepositoryThroughputState Throughput,
        IReadOnlyList<TaskRepositoryRobotTaskBinding> RobotToTask,
        IReadOnlyList<TaskRepositoryRobotPreemptionCount>
            RobotPreemptionCounts,
        IReadOnlyList<TaskRepositoryRobotPreemptionTime>
            RobotLastPreemptionTimes,
        int PreemptionCount,
        long NextTaskSequence,
        IReadOnlyList<string>? EmergencyHeldRobotIds = null,
        string? LastAssignedRobotId = null,
        IReadOnlyList<TaskRepositoryRobotAssignmentCount>?
            RobotAssignmentCounts = null)
    {
        ArgumentNullException.ThrowIfNull(Tasks);
        ArgumentNullException.ThrowIfNull(TaskEvents);
        ArgumentNullException.ThrowIfNull(Throughput);
        ArgumentNullException.ThrowIfNull(RobotToTask);
        ArgumentNullException.ThrowIfNull(RobotPreemptionCounts);
        ArgumentNullException.ThrowIfNull(RobotLastPreemptionTimes);

        this.Tasks = Array.AsReadOnly(Tasks.ToArray());
        this.TaskEvents = TaskEvents;
        this.Throughput = Throughput;
        this.RobotToTask = Array.AsReadOnly(RobotToTask.ToArray());
        this.RobotPreemptionCounts =
            Array.AsReadOnly(RobotPreemptionCounts.ToArray());
        this.RobotLastPreemptionTimes =
            Array.AsReadOnly(RobotLastPreemptionTimes.ToArray());
        this.PreemptionCount = PreemptionCount;
        this.NextTaskSequence = NextTaskSequence;
        this.EmergencyHeldRobotIds = Array.AsReadOnly(
            EmergencyHeldRobotIds?.ToArray() ?? Array.Empty<string>());
        this.LastAssignedRobotId = LastAssignedRobotId;
        this.RobotAssignmentCounts = Array.AsReadOnly(
            RobotAssignmentCounts?.ToArray()
            ?? Array.Empty<TaskRepositoryRobotAssignmentCount>());
    }

    [JsonRequired]
    public IReadOnlyList<TaskRepositoryTaskState> Tasks { get; init; }

    [JsonRequired]
    public TaskRepositoryEventWindow TaskEvents { get; init; }

    [JsonRequired]
    public TaskRepositoryThroughputState Throughput { get; init; }

    [JsonRequired]
    public IReadOnlyList<TaskRepositoryRobotTaskBinding> RobotToTask { get; init; }

    [JsonRequired]
    public IReadOnlyList<TaskRepositoryRobotPreemptionCount>
        RobotPreemptionCounts { get; init; }

    [JsonRequired]
    public IReadOnlyList<TaskRepositoryRobotPreemptionTime>
        RobotLastPreemptionTimes { get; init; }

    [JsonRequired]
    public int PreemptionCount { get; init; }

    [JsonRequired]
    public long NextTaskSequence { get; init; }

    /// <summary>
    /// 因单机急停而暂停任务推进的机器人。缺少该字段的早期任务仓库按空集合读取。
    /// </summary>
    public IReadOnlyList<string> EmergencyHeldRobotIds { get; }

    /// <summary>
    /// 最近一次成功建立任务绑定的机器人。缺少该字段的早期仓库按 null 读取。
    /// </summary>
    public string? LastAssignedRobotId { get; }

    /// <summary>
    /// 每台机器人累计成功获派任务数。缺少该字段的早期仓库按全零读取。
    /// </summary>
    public IReadOnlyList<TaskRepositoryRobotAssignmentCount>
        RobotAssignmentCounts { get; }
}

