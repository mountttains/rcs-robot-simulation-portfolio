using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;
using System.Text.Json.Serialization;

namespace RobotSim.Core.Adapters.Wes;

public static class WesFeatureNames
{
    public const string SceneGeneration = "scene:generation";
    public const string AtomicObservation = "observation:atomic";
    public const string RobotWaitingMetadata = "robots:waiting";
    public const string RobotExecutionRetry = "robots:executionRetry";
    public const string RobotDeadlockMetadata = "robots:deadlock";
    public const string OutboxBackgroundConsumption = "outbox:background";
    public const string SystemStatus = "system:status";
}

public enum WesOperation
{
    CreateTask = 0,
    CancelTask = 1,
}

/// <summary>通过准入后的取消命令；requestId 来自 Idempotency-Key。</summary>
public sealed record AdmittedWesCancelTaskCommand(
    string PrincipalId,
    string Operation,
    string RequestId,
    string ExternalTaskId);

public sealed record WesCancelAdmissionResult(
    bool Accepted,
    string Code,
    bool Retryable,
    string? RequestId,
    AdmittedWesCancelTaskCommand? Command);

/// <summary>可持久化到 outbox 的协议无关命令。</summary>
public sealed record WesOutboxCommand(
    string PrincipalId,
    [property: JsonRequired]
    WesOperation Operation,
    string RequestId,
    string ExternalTaskId,
    string? PickupStationId,
    string? DropStationId,
    int Priority,
    DateTimeOffset? Deadline,
    DateTimeOffset RequestedAt,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>应用层执行结果，不包含任务生命周期状态。</summary>
public sealed record WesCommandExecutionResult(
    bool Accepted,
    string Code,
    string Message,
    bool Retryable,
    string? RcsTaskId)
{
    public static WesCommandExecutionResult Accept(string rcsTaskId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rcsTaskId);
        var result = new WesCommandExecutionResult(
            true,
            WesSuccessCodes.Accepted,
            "请求已受理。",
            false,
            rcsTaskId);
        WesCommandResultValidation.Validate(result);
        return result;
    }

    public static WesCommandExecutionResult Reject(
        string code,
        string message,
        bool retryable = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        var result = new WesCommandExecutionResult(
            false,
            code,
            message,
            retryable,
            null);
        WesCommandResultValidation.Validate(result);
        return result;
    }
}

internal static class WesCommandResultValidation
{
    public const int MaxCodeLength = 128;
    public const int MaxTaskIdLength = 128;

    public static void Validate(WesCommandExecutionResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        bool acceptedCode = string.Equals(
            result.Code,
            WesSuccessCodes.Accepted,
            StringComparison.Ordinal);
        if (!IsCode(result.Code)
            || !WesProtocolText.IsMessage(result.Message)
            || result.RcsTaskId is { } taskId
                && !IsIdentifier(taskId, MaxTaskIdLength)
            || result.Accepted != acceptedCode
            || result.Accepted
                && (result.Retryable ||
                    string.IsNullOrWhiteSpace(result.RcsTaskId))
            || !result.Accepted
                && (result.RcsTaskId is not null ||
                    !WesErrorCatalog.IsKnownError(result.Code) ||
                    !WesErrorCatalog.IsRetryabilityCompatible(
                        result.Code,
                        result.Retryable)))
        {
            throw new ArgumentException(
                "WES 应用结果包含无效状态、错误码、重试标识、消息或任务号。",
                nameof(result));
        }
    }

    private static bool IsCode(string? value) =>
        IsIdentifier(value, MaxCodeLength);

    private static bool IsIdentifier(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

public enum WesIdempotencyState
{
    InProgress = 0,
    Accepted = 1,
    Rejected = 2,
}

/// <summary>持久幂等记录。</summary>
public sealed record WesIdempotencyRecord(
    string Key,
    string RequestHash,
    [property: JsonRequired]
    WesIdempotencyState State,
    string Code,
    string Message,
    bool Retryable,
    string? RcsTaskId,
    DateTimeOffset UpdatedAt);

/// <summary>事务 outbox 中待消费的持久命令。</summary>
public sealed record WesOutboxEntry(
    string OutboxId,
    string IdempotencyKey,
    WesOutboxCommand Command,
    DateTimeOffset CreatedAt,
    string? LeaseOwner = null,
    string? LeaseToken = null,
    DateTimeOffset? LeaseExpiresAt = null);

public enum WesClaimStatus
{
    New = 0,
    Replay = 1,
    Conflict = 2,
    InProgress = 3,
    CapacityExceeded = 4,
}

public sealed record WesClaimResult
{
    public WesClaimResult(
        WesClaimStatus Status,
        WesIdempotencyRecord? Record,
        WesOutboxEntry? Entry)
    {
        bool needsRecord = Status is
            WesClaimStatus.New
            or WesClaimStatus.Replay
            or WesClaimStatus.Conflict
            or WesClaimStatus.InProgress;
        bool needsEntry = Status == WesClaimStatus.New;
        if (!Enum.IsDefined(Status)
            || needsRecord != (Record is not null)
            || needsEntry != (Entry is not null))
        {
            throw new ArgumentException(
                "WES claim 状态与幂等记录/outbox 条目存在性不一致。");
        }

        this.Status = Status;
        this.Record = Record;
        this.Entry = Entry;
    }

    [JsonRequired]
    public WesClaimStatus Status { get; init; }

    [JsonRequired]
    public WesIdempotencyRecord? Record { get; init; }

    [JsonRequired]
    public WesOutboxEntry? Entry { get; init; }

    public bool CanDispatch => Status == WesClaimStatus.New;
}

/// <summary>对外只读任务投影；externalTaskId 只作为映射键。</summary>
/// <remarks>
/// FailureCode/Detail 表示 TASK 最近一次失败或拒绝证据，可出现在仍非终态的任务上；
/// ExecutionFailureCode/Detail 用于区分机器人执行失败，两者不互相替代。
/// </remarks>
public sealed record WesTaskView(
    string ExternalTaskId,
    string RcsTaskId,
    string PickupStationId,
    string DropStationId,
    string State,
    string? AssignedRobotId,
    double CreatedSimTime,
    double? FinishedSimTime,
    int Priority = 0,
    string? FailureCode = null,
    string? FailureDetail = null,
    string? ExecutionFailureCode = null,
    string? ExecutionFailureDetail = null)
{
    /// <summary>任务映射所属的认证主体；只用于服务器查询隔离，不进入对外 JSON。</summary>
    [JsonIgnore]
    public string? OwnerPrincipalId { get; init; }

    /// <summary>WinForms 场景代次；固定车队适配器或旧服务可为 null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SceneGeneration { get; init; }
}

/// <summary>对外只读机器人投影。</summary>
public sealed record WesRobotView(
    string RobotId,
    Pose2D Pose,
    GridPosition Cell,
    string State,
    double SpeedMps,
    string? CurrentTaskId,
    long Sequence,
    double SampleSimTime,
    bool HasValidCell = true,
    string? BlockingRobotId = null,
    long? WaitingSinceTick = null,
    GridPosition? BlockedCell = null,
    long? BlockedSinceTick = null,
    long? SampleTick = null,
    bool ExecutionRetryExhausted = false,
    GridPosition? DeadlockRetreatTarget = null,
    GridPosition? DeadlockRetreatStep = null,
    string? DeadlockVictimReason = null)
{
    /// <summary>WinForms 场景代次；固定车队适配器或旧服务可为 null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SceneGeneration { get; init; }
}

/// <summary>HTTP 查询共享的不可变外部视图。</summary>
public sealed record WesApplicationSnapshot
{
    public const int MaxTasks = 200_000;
    public const int MaxRobots = 10_000;

    private long? _sceneGeneration;

    public WesApplicationSnapshot(
        long sequence,
        long sampleTick,
        double sampleSimTime,
        IReadOnlyList<WesTaskView> tasks,
        IReadOnlyList<WesRobotView> robots,
        MetricsSnapshot metrics)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(robots);
        ArgumentNullException.ThrowIfNull(metrics);
        ValidateCollectionBounds(tasks.Count, robots.Count);
        ValidateSnapshotHeader(sequence, sampleTick, sampleSimTime);

        if (!WesProtocolText.IsIdentifier(metrics.SchemaVersion))
        {
            throw new ArgumentException(
                "指标 schema 版本必须是非空、最多 128 字符且不含控制字符的标识。",
                nameof(metrics));
        }

        const double toleranceSeconds = 1e-9;
        if (metrics.SampleSequence != sequence
            || metrics.SampleTick < 0
            || metrics.SampleTick > sampleTick
            || !double.IsFinite(metrics.SampleSimTime)
            || metrics.SampleSimTime < 0.0
            || metrics.SampleSimTime > sampleSimTime + toleranceSeconds)
        {
            throw new ArgumentException(
                "WES 指标快照序号不一致或采样时间晚于视图。",
                nameof(metrics));
        }

        WesTaskView[] taskArray = tasks.ToArray();
        WesRobotView[] robotArray = robots.ToArray();
        ValidateCollectionBounds(taskArray.Length, robotArray.Length);
        IReadOnlyDictionary<string, WesRobotView> robotById =
            ValidateRobots(robotArray, sampleTick, sampleSimTime);
        IReadOnlyDictionary<string, WesTaskView> taskById =
            ValidateTasks(
                taskArray,
                robotById.Keys.ToHashSet(StringComparer.Ordinal),
                sampleSimTime);
        ValidateTaskBindings(taskById, robotById);
        ValidateSceneGeneration(taskById.Values, robotById.Values);
        _sceneGeneration = taskArray
            .Select(task => task.SceneGeneration)
            .Concat(robotArray.Select(robot => robot.SceneGeneration))
            .FirstOrDefault(generation => generation is not null);

        Sequence = sequence;
        SampleTick = sampleTick;
        SampleSimTime = sampleSimTime;
        Tasks = Array.AsReadOnly(taskArray);
        Robots = Array.AsReadOnly(robotArray);
        Metrics = metrics;
    }

    public long Sequence { get; }

    public long SampleTick { get; }

    public double SampleSimTime { get; }

    public IReadOnlyList<WesTaskView> Tasks { get; }

    public IReadOnlyList<WesRobotView> Robots { get; }

    public MetricsSnapshot Metrics { get; }

    /// <summary>场景代次；固定车队适配器或旧服务可为 null。</summary>
    public long? SceneGeneration
    {
        get => _sceneGeneration;
        init
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            long? itemGeneration = Tasks
                .Select(task => task.SceneGeneration)
                .Concat(Robots.Select(robot => robot.SceneGeneration))
                .FirstOrDefault(generation => generation is not null);
            if (itemGeneration is { } knownGeneration &&
                knownGeneration != value)
            {
                throw new ArgumentException(
                    "WES 快照整体场景代次必须与任务和机器人视图一致。",
                    nameof(value));
            }

            _sceneGeneration = value;
        }
    }

    internal static void ValidateCollectionBounds(int taskCount, int robotCount)
    {
        if (taskCount > MaxTasks || robotCount > MaxRobots)
        {
            throw new ArgumentException(
                "WES 快照超过任务或机器人数量上限。");
        }
    }

    internal static void ValidateSnapshotHeader(
        long sequence,
        long sampleTick,
        double sampleSimTime)
    {
        if (sequence < 0 || sampleTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sequence),
                "快照序号和 tick 不能为负。");
        }

        if (!double.IsFinite(sampleSimTime) || sampleSimTime < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleSimTime),
                sampleSimTime,
                "采样仿真时间必须是非负有限值。");
        }
    }

    internal static IReadOnlyDictionary<string, WesTaskView> ValidateTasks(
        IEnumerable<WesTaskView> tasks,
        IReadOnlySet<string> robotIds,
        double sampleSimTime,
        bool requireOwnerPrincipalId = true)
    {
        var externalIds = new HashSet<(string PrincipalId, string ExternalTaskId)>();
        var byRcsId = new Dictionary<string, WesTaskView>(StringComparer.Ordinal);
        const double toleranceSeconds = 1e-9;
        long? sceneGeneration = null;
        int sceneGenerationCount = 0;
        foreach (WesTaskView task in tasks)
        {
            if (task is null)
            {
                throw new ArgumentException(
                    "WES 任务视图不能包含 null 元素。",
                    nameof(tasks));
            }

            bool hasKnownState =
                Enum.TryParse(task.State, ignoreCase: false, out TaskState parsedState)
                && Enum.IsDefined(parsedState)
                && string.Equals(
                    task.State,
                    parsedState.ToString(),
                    StringComparison.Ordinal);
            bool isTerminal = hasKnownState && parsedState is
                TaskState.Completed or
                TaskState.Failed or
                TaskState.Cancelled;
            bool requiresRobotBinding = hasKnownState && parsedState is
                TaskState.Assigned or
                TaskState.ToPickup or
                TaskState.Picking or
                TaskState.ToDrop or
                TaskState.Dropping or
                TaskState.Returning;
            bool forbidsRobotBinding = hasKnownState &&
                (parsedState is
                    TaskState.Created or
                    TaskState.AwaitingReassignment ||
                 isTerminal);
            bool hasFailureCode = !string.IsNullOrWhiteSpace(task.FailureCode);
            bool hasFailureDetail = !string.IsNullOrWhiteSpace(task.FailureDetail);
            bool hasExecutionFailureCode =
                !string.IsNullOrWhiteSpace(task.ExecutionFailureCode);
            bool hasExecutionFailureDetail =
                !string.IsNullOrWhiteSpace(task.ExecutionFailureDetail);
            bool failurePairValid =
                !hasFailureCode && !hasFailureDetail ||
                hasFailureCode &&
                hasFailureDetail &&
                IsProtocolIdentifier(task.FailureCode) &&
                IsProtocolMessage(task.FailureDetail);
            bool executionFailurePairValid =
                !hasExecutionFailureCode && !hasExecutionFailureDetail ||
                hasExecutionFailureCode &&
                hasExecutionFailureDetail &&
                IsProtocolIdentifier(task.ExecutionFailureCode) &&
                IsProtocolMessage(task.ExecutionFailureDetail);
            bool executionFailureBindingValid =
                !hasExecutionFailureCode
                || isTerminal
                || parsedState == TaskState.AwaitingReassignment
                || task.AssignedRobotId is not null;
            bool ownerPrincipalValid = task.OwnerPrincipalId is null
                ? !requireOwnerPrincipalId
                : IsProtocolIdentifier(task.OwnerPrincipalId);
            string externalTaskOwnerKey = requireOwnerPrincipalId
                ? task.OwnerPrincipalId!
                : string.Empty;
            if (!IsProtocolIdentifier(task.ExternalTaskId)
                || !ownerPrincipalValid
                || !IsProtocolIdentifier(task.RcsTaskId)
                || !IsProtocolIdentifier(task.PickupStationId)
                || !IsProtocolIdentifier(task.DropStationId)
                || !hasKnownState
                || !double.IsFinite(task.CreatedSimTime)
                || task.CreatedSimTime < 0.0
                || task.SceneGeneration is < 0
                || task.CreatedSimTime > sampleSimTime + toleranceSeconds
                || task.FinishedSimTime is { } finished
                    && (!double.IsFinite(finished)
                        || finished < task.CreatedSimTime
                        || finished > sampleSimTime + toleranceSeconds)
                || (task.FinishedSimTime is not null) != isTerminal
                || !externalIds.Add(
                    (externalTaskOwnerKey, task.ExternalTaskId))
                || !byRcsId.TryAdd(task.RcsTaskId, task)
                || requiresRobotBinding && task.AssignedRobotId is null
                || forbidsRobotBinding && task.AssignedRobotId is not null
                || task.AssignedRobotId is { } robotId
                    && !robotIds.Contains(robotId)
                || !failurePairValid
                || (parsedState is TaskState.Failed or TaskState.Cancelled)
                    && !hasFailureCode
                || !executionFailurePairValid
                || !executionFailureBindingValid)
            {
                throw new ArgumentException(
                    "WES 任务视图包含未知状态、非法标识/时间/绑定、" +
                    "失败字段不一致、执行失败缺少可见机器人上下文、" +
                    "重复 ID 或失效机器人引用。",
                    nameof(tasks));
            }

            if (task.SceneGeneration is { } generation)
            {
                if (sceneGeneration is { } knownGeneration &&
                    generation != knownGeneration)
                {
                    throw new ArgumentException(
                        "WES 任务视图包含不一致的场景代次。",
                        nameof(tasks));
                }

                sceneGeneration ??= generation;
                sceneGenerationCount++;
            }
        }

        if (sceneGenerationCount != 0 &&
            sceneGenerationCount != byRcsId.Count)
        {
            throw new ArgumentException(
                "WES 任务视图仅部分任务包含场景代次。",
                nameof(tasks));
        }

        return byRcsId;
    }

    internal static IReadOnlyDictionary<string, WesRobotView> ValidateRobots(
        IEnumerable<WesRobotView> robots,
        long sampleTick,
        double sampleSimTime)
    {
        var byId = new Dictionary<string, WesRobotView>(StringComparer.Ordinal);
        const double toleranceSeconds = 1e-9;
        long? sceneGeneration = null;
        int sceneGenerationCount = 0;
        foreach (WesRobotView robot in robots)
        {
            DispatchState parsedState = default;
            bool hasKnownState = robot is not null
                && Enum.TryParse(
                    robot.State,
                    ignoreCase: false,
                    out parsedState)
                && Enum.IsDefined(parsedState)
                && string.Equals(
                    robot.State,
                    parsedState.ToString(),
                    StringComparison.Ordinal);
            bool hasWaitMetadata = robot is not null &&
                (robot.BlockingRobotId is not null ||
                 robot.WaitingSinceTick is not null ||
                 robot.BlockedCell is not null ||
                 robot.BlockedSinceTick is not null);
            if (robot is null
                || !IsProtocolIdentifier(robot.RobotId)
                || !hasKnownState
                || !double.IsFinite(robot.Pose.XMeters)
                || !double.IsFinite(robot.Pose.YMeters)
                || !double.IsFinite(robot.Pose.ThetaRadians)
                || !double.IsFinite(robot.SpeedMps)
                || robot.SpeedMps < 0.0
                || robot.Cell.Row < 0
                || robot.Cell.Column < 0
                || !robot.HasValidCell && robot.Cell != default
                || !robot.HasValidCell
                    && parsedState is not (
                        DispatchState.ExecutionFailed or
                        DispatchState.DeadlockRecoveryFailed)
                || robot.ExecutionRetryExhausted
                    && parsedState != DispatchState.ExecutionFailed
                || robot.DeadlockRetreatTarget is { } retreatTarget
                    && (retreatTarget.Row < 0 || retreatTarget.Column < 0)
                || robot.DeadlockRetreatStep is { } retreatStep
                    && (retreatStep.Row < 0 || retreatStep.Column < 0)
                || robot.DeadlockRetreatTarget is null
                    && (robot.DeadlockRetreatStep is not null ||
                        robot.DeadlockVictimReason is not null)
                || robot.DeadlockRetreatTarget is not null
                    && parsedState != DispatchState.Recovering
                || robot.DeadlockVictimReason is { } victimReason
                    && (!IsDeadlockVictimReason(victimReason))
                || robot.Sequence < 0
                || robot.SceneGeneration is < 0
                || robot.CurrentTaskId is { } taskId
                    && !IsProtocolIdentifier(taskId)
                || robot.BlockingRobotId is { } blockingRobotId
                    && !IsProtocolIdentifier(blockingRobotId)
                || string.Equals(
                    robot.BlockingRobotId,
                    robot.RobotId,
                    StringComparison.Ordinal)
                || robot.WaitingSinceTick is < 0
                || robot.WaitingSinceTick > sampleTick
                || robot.BlockedSinceTick is < 0
                || robot.BlockedSinceTick > sampleTick
                || robot.SampleTick is < 0
                || robot.SampleTick is { } robotSampleTick &&
                    robotSampleTick != sampleTick
                || hasWaitMetadata && robot.SampleTick is null
                || robot.BlockedCell is { } blocked
                    && (blocked.Row < 0 || blocked.Column < 0)
                || (robot.BlockedCell is null) !=
                    (robot.BlockedSinceTick is null)
                || robot.WaitingSinceTick is { } waitingSince
                    && (robot.BlockedCell is null ||
                        robot.BlockedSinceTick < waitingSince)
                || !double.IsFinite(robot.SampleSimTime)
                || robot.SampleSimTime < 0.0
                || robot.SampleSimTime > sampleSimTime + toleranceSeconds
                || !byId.TryAdd(robot.RobotId, robot))
            {
                throw new ArgumentException(
                    "WES 机器人视图包含空值、未知状态、非法标识/数值、" +
                    "未来采样时间或重复 robotId。",
                    nameof(robots));
            }

            if (robot.SceneGeneration is { } generation)
            {
                if (sceneGeneration is { } knownGeneration &&
                    generation != knownGeneration)
                {
                    throw new ArgumentException(
                        "WES 机器人视图包含不一致的场景代次。",
                        nameof(robots));
                }

                sceneGeneration ??= generation;
                sceneGenerationCount++;
            }
        }

        foreach (WesRobotView robot in byId.Values)
        {
            if (robot.BlockingRobotId is { } blockingRobotId &&
                !byId.ContainsKey(blockingRobotId))
            {
                throw new ArgumentException(
                    $"WES 机器人 {robot.RobotId} 的阻塞机器人 " +
                    $"{blockingRobotId} 不存在。",
                    nameof(robots));
            }
        }

        if (sceneGenerationCount != 0 &&
            sceneGenerationCount != byId.Count)
        {
            throw new ArgumentException(
                "WES 机器人视图仅部分机器人包含场景代次。",
                nameof(robots));
        }

        return byId;
    }

    private static bool IsProtocolIdentifier(string? value) =>
        WesProtocolText.IsIdentifier(value);

    private static bool IsProtocolMessage(string? value) =>
        WesProtocolText.IsMessage(value);

    private static bool IsDeadlockVictimReason(string value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 512
        && !value.Any(char.IsControl)
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    internal static void ValidateTaskBindings(
        IReadOnlyDictionary<string, WesTaskView> taskById,
        IReadOnlyDictionary<string, WesRobotView> robotById)
    {
        foreach (WesTaskView task in taskById.Values)
        {
            if (task.State is
                    nameof(TaskState.Completed) or
                    nameof(TaskState.Failed) or
                    nameof(TaskState.Cancelled) ||
                task.AssignedRobotId is not { } robotId)
            {
                continue;
            }

            if (!robotById.TryGetValue(robotId, out WesRobotView? robot) ||
                !string.Equals(
                    robot.CurrentTaskId,
                    task.RcsTaskId,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"WES 活动任务 {task.RcsTaskId} 与机器人 {robotId} " +
                    "的 CurrentTaskId 不一致。",
                    "tasks");
            }
        }

        foreach (WesRobotView robot in robotById.Values)
        {
            if (robot.CurrentTaskId is not { } taskId)
            {
                continue;
            }

            if (!taskById.TryGetValue(taskId, out WesTaskView? task) ||
                task.State is
                    nameof(TaskState.Completed) or
                    nameof(TaskState.Failed) or
                    nameof(TaskState.Cancelled) ||
                !string.Equals(
                    task.AssignedRobotId,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                throw new ArgumentException(
                    $"WES 机器人 {robot.RobotId} 的 CurrentTaskId 未指向其活动任务。",
                    "robots");
            }
        }
    }

    internal static void ValidateSceneGeneration(
        IEnumerable<WesTaskView> tasks,
        IEnumerable<WesRobotView> robots)
    {
        long? taskSceneGeneration = tasks
            .Select(task => task.SceneGeneration)
            .FirstOrDefault(value => value is not null);
        long? robotSceneGeneration = robots
            .Select(robot => robot.SceneGeneration)
            .FirstOrDefault(value => value is not null);
        if (taskSceneGeneration is { } taskScene &&
            robotSceneGeneration is { } robotScene &&
            taskScene != robotScene)
        {
            throw new ArgumentException(
                "WES 任务与机器人视图场景代次不一致。");
        }
    }
}

/// <summary>任务、机器人及场景代次来自同一应用快照的只读观测响应。</summary>
public sealed record WesObservationSnapshotView
{
    private long? _sceneGeneration;

    [JsonConstructor]
    public WesObservationSnapshotView(
        long sequence,
        long sampleTick,
        double sampleSimTime,
        IReadOnlyList<WesTaskView> tasks,
        IReadOnlyList<WesRobotView> robots)
    {
        ArgumentNullException.ThrowIfNull(tasks);
        ArgumentNullException.ThrowIfNull(robots);
        WesApplicationSnapshot.ValidateCollectionBounds(
            tasks.Count,
            robots.Count);
        WesApplicationSnapshot.ValidateSnapshotHeader(
            sequence,
            sampleTick,
            sampleSimTime);

        WesTaskView[] taskArray = tasks.ToArray();
        WesRobotView[] robotArray = robots.ToArray();
        WesApplicationSnapshot.ValidateCollectionBounds(
            taskArray.Length,
            robotArray.Length);

        IReadOnlyDictionary<string, WesRobotView> robotById =
            WesApplicationSnapshot.ValidateRobots(
                robotArray,
                sampleTick,
                sampleSimTime);
        IReadOnlyDictionary<string, WesTaskView> taskById =
            WesApplicationSnapshot.ValidateTasks(
                taskArray,
                robotById.Keys.ToHashSet(StringComparer.Ordinal),
                sampleSimTime,
                requireOwnerPrincipalId: false);
        WesApplicationSnapshot.ValidateTaskBindings(taskById, robotById);
        WesApplicationSnapshot.ValidateSceneGeneration(
            taskById.Values,
            robotById.Values);

        Sequence = sequence;
        SampleTick = sampleTick;
        SampleSimTime = sampleSimTime;
        Tasks = Array.AsReadOnly(taskArray);
        Robots = Array.AsReadOnly(robotArray);
        _sceneGeneration = taskArray
            .Select(task => task.SceneGeneration)
            .Concat(robotArray.Select(robot => robot.SceneGeneration))
            .FirstOrDefault(generation => generation is not null);
    }

    public long Sequence { get; }

    public long SampleTick { get; }

    public double SampleSimTime { get; }

    public IReadOnlyList<WesTaskView> Tasks { get; }

    public IReadOnlyList<WesRobotView> Robots { get; }

    public long? SceneGeneration
    {
        get => _sceneGeneration;
        init
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            long? itemGeneration = Tasks
                .Select(task => task.SceneGeneration)
                .Concat(Robots.Select(robot => robot.SceneGeneration))
                .FirstOrDefault(generation => generation is not null);
            if (itemGeneration is { } knownGeneration &&
                knownGeneration != value)
            {
                throw new ArgumentException(
                    "WES 观测快照整体场景代次必须与任务和机器人视图一致。",
                    nameof(value));
            }

            _sceneGeneration = value;
        }
    }

    public void Deconstruct(
        out long sequence,
        out long sampleTick,
        out double sampleSimTime,
        out IReadOnlyList<WesTaskView> tasks,
        out IReadOnlyList<WesRobotView> robots)
    {
        sequence = Sequence;
        sampleTick = SampleTick;
        sampleSimTime = SampleSimTime;
        tasks = Tasks;
        robots = Robots;
    }

    public static WesObservationSnapshotView From(
        WesApplicationSnapshot snapshot,
        string principalId)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (!WesProtocolText.IsIdentifier(principalId))
        {
            throw new ArgumentException(
                "WES 观测查询主体必须是有效协议标识。",
                nameof(principalId));
        }
        WesTaskView[] tasks = snapshot.Tasks
            .Where(task => string.Equals(
                task.OwnerPrincipalId,
                principalId,
                StringComparison.Ordinal))
            .ToArray();
        if (tasks.Length > WesApplicationSnapshot.MaxTasks ||
            snapshot.Robots.Count > WesApplicationSnapshot.MaxRobots)
        {
            throw new InvalidOperationException(
                "WES 原子观测超过任务或机器人数量上限。");
        }

        HashSet<string> visibleTaskIds = tasks
            .Select(task => task.RcsTaskId)
            .ToHashSet(StringComparer.Ordinal);
        WesRobotView[] robots = snapshot.Robots
            .Select(robot =>
                robot.CurrentTaskId is null ||
                visibleTaskIds.Contains(robot.CurrentTaskId)
                    ? robot
                    : robot with { CurrentTaskId = null })
            .ToArray();
        return new WesObservationSnapshotView(
            snapshot.Sequence,
            snapshot.SampleTick,
            snapshot.SampleSimTime,
            Array.AsReadOnly(tasks),
            Array.AsReadOnly(robots))
        {
            SceneGeneration = snapshot.SceneGeneration,
        };
    }
}

/// <summary>WES 指标摘要的稳定文本枚举定义，不直接暴露 STAT 枚举数值。</summary>
public sealed record WesMetricDefinitionView
{
    [JsonConstructor]
    public WesMetricDefinitionView(
        string metricId,
        string displayName,
        string unit,
        string timeBasis,
        string aggregation,
        string source,
        string maturity,
        string? numerator,
        string? denominator,
        string description)
    {
        string normalizedMetricId = WesProtocolText.RequireIdentifier(
            metricId,
            nameof(metricId));
        string normalizedDisplayName = WesProtocolText.RequireMessage(
            displayName,
            nameof(displayName));
        string normalizedUnit =
            WesProtocolText.RequireIdentifier(unit, nameof(unit));
        string normalizedTimeBasis = WesProtocolText.RequireIdentifier(
            timeBasis,
            nameof(timeBasis));
        string normalizedAggregation = WesProtocolText.RequireIdentifier(
            aggregation,
            nameof(aggregation));
        string normalizedSource =
            WesProtocolText.RequireIdentifier(source, nameof(source));
        string normalizedMaturity = WesProtocolText.RequireIdentifier(
            maturity,
            nameof(maturity));
        string? normalizedNumerator =
            WesProtocolText.NormalizeOptionalIdentifier(
                numerator,
                nameof(numerator));
        string? normalizedDenominator =
            WesProtocolText.NormalizeOptionalIdentifier(
                denominator,
                nameof(denominator));
        string normalizedDescription = WesProtocolText.RequireMessage(
            description,
            nameof(description));
        if (!IsDefinedEnumName<MetricTimeBasis>(normalizedTimeBasis)
            || !IsDefinedEnumName<MetricAggregation>(normalizedAggregation)
            || !IsDefinedEnumName<MetricSource>(normalizedSource)
            || !IsDefinedEnumName<MetricMaturity>(normalizedMaturity))
        {
            throw new ArgumentException(
                "WES 指标定义包含未知时间基准、聚合、来源或成熟度。");
        }

        MetricId = normalizedMetricId;
        DisplayName = normalizedDisplayName;
        Unit = normalizedUnit;
        TimeBasis = normalizedTimeBasis;
        Aggregation = normalizedAggregation;
        Source = normalizedSource;
        Maturity = normalizedMaturity;
        Numerator = normalizedNumerator;
        Denominator = normalizedDenominator;
        Description = normalizedDescription;
    }

    [JsonRequired]
    public string MetricId { get; init; }

    [JsonRequired]
    public string DisplayName { get; init; }

    [JsonRequired]
    public string Unit { get; init; }

    [JsonRequired]
    public string TimeBasis { get; init; }

    [JsonRequired]
    public string Aggregation { get; init; }

    [JsonRequired]
    public string Source { get; init; }

    [JsonRequired]
    public string Maturity { get; init; }

    [JsonRequired]
    public string? Numerator { get; init; }

    [JsonRequired]
    public string? Denominator { get; init; }

    [JsonRequired]
    public string Description { get; init; }

    private static bool IsDefinedEnumName<TEnum>(string value)
        where TEnum : struct, Enum =>
        Enum.TryParse(
            value,
            ignoreCase: false,
            out TEnum parsed)
        && Enum.IsDefined(parsed)
        && string.Equals(
            value,
            parsed.ToString(),
            StringComparison.Ordinal);
}

public sealed record WesMetricSampleView
{
    [JsonConstructor]
    public WesMetricSampleView(
        WesMetricDefinitionView Definition,
        double? Value,
        long SampleCount)
    {
        if (Definition is null
            || Value is { } value && !double.IsFinite(value)
            || SampleCount < 0)
        {
            throw new ArgumentException(
                "WES 指标样本必须包含定义、有限值和非负样本数。");
        }

        this.Definition = Definition;
        this.Value = Value;
        this.SampleCount = SampleCount;
    }

    [JsonRequired]
    public WesMetricDefinitionView Definition { get; init; }

    [JsonRequired]
    public double? Value { get; init; }

    [JsonRequired]
    public long SampleCount { get; init; }
}

public sealed record WesThroughputBucketView
{
    [JsonConstructor]
    public WesThroughputBucketView(
        double BucketStartSimTime,
        double WidthSeconds,
        int CompletedTasks)
    {
        if (!double.IsFinite(BucketStartSimTime)
            || BucketStartSimTime < 0.0
            || !double.IsFinite(WidthSeconds)
            || WidthSeconds <= 0.0
            || !double.IsFinite(BucketStartSimTime + WidthSeconds)
            || CompletedTasks < 0)
        {
            throw new ArgumentException(
                "WES 产能分时桶包含非法起点、宽度或完成数。");
        }

        this.BucketStartSimTime = BucketStartSimTime;
        this.WidthSeconds = WidthSeconds;
        this.CompletedTasks = CompletedTasks;
    }

    [JsonRequired]
    public double BucketStartSimTime { get; init; }

    [JsonRequired]
    public double WidthSeconds { get; init; }

    [JsonRequired]
    public int CompletedTasks { get; init; }
}

/// <summary>HTTP 指标摘要 DTO；由内部 STAT 快照单向转换。</summary>
public sealed record WesMetricsSummaryView
{
    private long? _sceneGeneration;

    [JsonConstructor]
    public WesMetricsSummaryView(
        string schemaVersion,
        long sampleSequence,
        long sampleTick,
        double sampleSimTime,
        IReadOnlyList<WesMetricSampleView> metrics,
        IReadOnlyList<WesThroughputBucketView> throughputBuckets)
    {
        ArgumentNullException.ThrowIfNull(metrics);
        ArgumentNullException.ThrowIfNull(throughputBuckets);
        if (sampleSequence < 0 || sampleTick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleSequence),
                "指标快照序号和 tick 不能为负。");
        }

        if (!double.IsFinite(sampleSimTime) || sampleSimTime < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(sampleSimTime),
                sampleSimTime,
                "指标采样仿真时间必须是非负有限值。");
        }

        WesMetricSampleView[] metricArray = metrics.ToArray();
        WesThroughputBucketView[] bucketArray = throughputBuckets.ToArray();
        ValidateMetrics(metricArray);
        ValidateBuckets(bucketArray, sampleSimTime);

        SchemaVersion = WesProtocolText.RequireIdentifier(
            schemaVersion,
            nameof(schemaVersion));
        SampleSequence = sampleSequence;
        SampleTick = sampleTick;
        SampleSimTime = sampleSimTime;
        Metrics = Array.AsReadOnly(metricArray);
        ThroughputBuckets = Array.AsReadOnly(bucketArray);
    }

    [JsonRequired]
    public string SchemaVersion { get; init; }

    [JsonRequired]
    public long SampleSequence { get; init; }

    [JsonRequired]
    public long SampleTick { get; init; }

    [JsonRequired]
    public double SampleSimTime { get; init; }

    [JsonRequired]
    public IReadOnlyList<WesMetricSampleView> Metrics { get; init; }

    [JsonRequired]
    public IReadOnlyList<WesThroughputBucketView> ThroughputBuckets { get; init; }

    /// <summary>WinForms 场景代次；固定车队适配器或旧服务可为 null。</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public long? SceneGeneration
    {
        get => _sceneGeneration;
        init
        {
            if (value < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(value));
            }

            _sceneGeneration = value;
        }
    }

    public static WesMetricsSummaryView From(
        MetricsSnapshot snapshot,
        long? sceneGeneration = null)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var metrics = snapshot.Metrics
            .Select(sample => new WesMetricSampleView(
                new WesMetricDefinitionView(
                    sample.Definition.MetricId,
                    sample.Definition.DisplayName,
                    sample.Definition.Unit,
                    sample.Definition.TimeBasis.ToString(),
                    sample.Definition.Aggregation.ToString(),
                    sample.Definition.Source.ToString(),
                    sample.Definition.Maturity.ToString(),
                    sample.Definition.Numerator,
                    sample.Definition.Denominator,
                    sample.Definition.Description),
                sample.Value,
                sample.SampleCount))
            .ToArray();
        var buckets = snapshot.ThroughputBuckets
            .Select(bucket => new WesThroughputBucketView(
                bucket.BucketStartSimTime,
                bucket.WidthSeconds,
                bucket.CompletedTasks))
            .ToArray();
        return new WesMetricsSummaryView(
            snapshot.SchemaVersion,
            snapshot.SampleSequence,
            snapshot.SampleTick,
            snapshot.SampleSimTime,
            Array.AsReadOnly(metrics),
            Array.AsReadOnly(buckets))
        {
            SceneGeneration = sceneGeneration,
        };
    }

    private static void ValidateMetrics(IEnumerable<WesMetricSampleView> metrics)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        int count = 0;
        foreach (WesMetricSampleView sample in metrics)
        {
            count++;
            if (sample is null
                || sample.Definition is null
                || string.IsNullOrWhiteSpace(sample.Definition.MetricId)
                || sample.Value is { } value && !double.IsFinite(value)
                || sample.SampleCount < 0
                || !ids.Add(sample.Definition.MetricId))
            {
                throw new ArgumentException(
                    "WES 指标摘要包含空值、非法样本或重复 metricId。",
                    nameof(metrics));
            }
        }

        if (count == 0)
        {
            throw new ArgumentException(
                "WES 指标摘要不能为空。",
                nameof(metrics));
        }
    }

    private static void ValidateBuckets(
        IEnumerable<WesThroughputBucketView> buckets,
        double sampleSimTime)
    {
        const double toleranceSeconds = 1e-9;
        double? previousStart = null;
        double? previousEnd = null;
        foreach (WesThroughputBucketView bucket in buckets)
        {
            double end = bucket is null
                ? double.NaN
                : bucket.BucketStartSimTime + bucket.WidthSeconds;
            if (bucket is null
                || !double.IsFinite(bucket.BucketStartSimTime)
                || bucket.BucketStartSimTime < 0.0
                || bucket.BucketStartSimTime >
                    sampleSimTime + toleranceSeconds
                || !double.IsFinite(bucket.WidthSeconds)
                || bucket.WidthSeconds <= 0.0
                || !double.IsFinite(end)
                || bucket.CompletedTasks < 0
                || previousStart is { } start
                    && bucket.BucketStartSimTime <= start
                || previousEnd is { } previousEndValue
                    && bucket.BucketStartSimTime < previousEndValue)
            {
                throw new ArgumentException(
                    "WES 指标分时桶包含非法时间、负数或乱序区间。",
                    nameof(buckets));
            }

            previousStart = bucket.BucketStartSimTime;
            previousEnd = end;
        }
    }
}

/// <summary>
/// 外部命令进入 RCS 应用层的端口。实现可映射到分拣场景或测试替身。
/// </summary>
public interface IWesApplicationPort
{
    Task<WesCommandExecutionResult> CreateTaskAsync(
        WesOutboxCommand command,
        CancellationToken cancellationToken = default);

    Task<WesCommandExecutionResult> CancelTaskAsync(
        WesOutboxCommand command,
        CancellationToken cancellationToken = default);

    WesApplicationSnapshot CaptureSnapshot();
}
