using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Adapters.Wes;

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
    public static WesCommandExecutionResult Accept(string rcsTaskId) =>
        new(true, "ACCEPTED", "请求已受理。", false, rcsTaskId);

    public static WesCommandExecutionResult Reject(
        string code,
        string message,
        bool retryable = false) =>
        new(false, code, message, retryable, null);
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
    DateTimeOffset CreatedAt);

public enum WesClaimStatus
{
    New = 0,
    Replay = 1,
    Conflict = 2,
    InProgress = 3,
    CapacityExceeded = 4,
}

public sealed record WesClaimResult(
    WesClaimStatus Status,
    WesIdempotencyRecord? Record,
    WesOutboxEntry? Entry)
{
    public bool CanDispatch => Status == WesClaimStatus.New;
}

/// <summary>对外只读任务投影；externalTaskId 只作为映射键。</summary>
public sealed record WesTaskView(
    string ExternalTaskId,
    string RcsTaskId,
    string PickupStationId,
    string DropStationId,
    string State,
    string? AssignedRobotId,
    double CreatedSimTime,
    double? FinishedSimTime);

/// <summary>对外只读机器人投影。</summary>
public sealed record WesRobotView(
    string RobotId,
    Pose2D Pose,
    GridPosition Cell,
    string State,
    double SpeedMps,
    string? CurrentTaskId,
    long Sequence,
    double SampleSimTime);

/// <summary>HTTP 查询共享的不可变外部视图。</summary>
public sealed record WesApplicationSnapshot(
    long Sequence,
    long SampleTick,
    double SampleSimTime,
    IReadOnlyList<WesTaskView> Tasks,
    IReadOnlyList<WesRobotView> Robots,
    MetricsSnapshot Metrics);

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
