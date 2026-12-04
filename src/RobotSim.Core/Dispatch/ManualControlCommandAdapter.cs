using RobotSim.Core.Map;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>目的地点击最终使用的执行通道。</summary>
public enum ManualDestinationMode
{
    /// <summary>逐格规划并由交通层授予通行资源。</summary>
    PathNavigation = 1,

    /// <summary>沿当前位姿到目标点的人工直线通道。</summary>
    Direct = 2,
}

/// <summary>取消目的地请求的输入来源。</summary>
public enum ManualCancelSource
{
    Escape = 1,
    RightClick = 2,
}

/// <summary>一次明确的路径导航或人工直连目的地命令。</summary>
public readonly record struct SetManualDestinationCommand(
    string RobotId,
    GridPosition TargetCell,
    ManualDestinationMode Mode);

/// <summary>带输入来源的取消全部目的地命令。</summary>
public readonly record struct CancelManualDestinationsCommand(ManualCancelSource Source);

/// <summary>目的地命令的应用层执行结果。</summary>
public readonly record struct ManualDestinationCommandResult
{
    public ManualDestinationCommandResult(
        bool isAccepted,
        ManualTakeoverDecision takeover,
        string? blockedReason)
    {
        bool takeoverRejectedWithTask =
            !takeover.IsAllowed
            && !string.IsNullOrWhiteSpace(takeover.BlockingRobotId)
            && !string.IsNullOrWhiteSpace(takeover.BlockingTaskId)
            && takeover.BlockingTaskState is { } blockingState
            && Enum.IsDefined(blockingState)
            && blockingState is not (
                TaskState.Completed
                or TaskState.Failed
                or TaskState.Cancelled);
        if (isAccepted)
        {
            if (!takeover.IsAllowed || blockedReason is not null)
            {
                throw new ArgumentException(
                    "已受理目的地命令不能带有接管拒绝或阻塞原因。");
            }
        }
        else if (takeover.IsAllowed)
        {
            blockedReason = blockedReason is null
                ? throw new ArgumentException(
                    "执行层拒绝必须提供阻塞原因。")
                : ManualResultMetadata.RequireDetail(
                    blockedReason,
                    nameof(blockedReason));
        }
        else if (!takeoverRejectedWithTask)
        {
            throw new ArgumentException(
                "任务接管拒绝必须携带有效阻塞任务。");
        }
        else if (blockedReason is not null)
        {
            throw new ArgumentException(
                "任务接管拒绝应通过 takeover 表达，不得重复提供原因。");
        }

        IsAccepted = isAccepted;
        Takeover = takeover;
        BlockedReason = blockedReason;
    }

    public bool IsAccepted { get; }

    public ManualTakeoverDecision Takeover { get; }

    public string? BlockedReason { get; }
}

/// <summary>把 VIEW 的离散输入翻译为不依赖 WinForms 的语义命令。</summary>
public static class ManualControlCommandAdapter
{
    public static SetManualDestinationCommand CreateDestination(
        string robotId,
        ManualDestinationMode mode,
        GridPosition targetCell)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(nameof(mode), mode, "未知的目的地模式。");
        }

        return new SetManualDestinationCommand(robotId, targetCell, mode);
    }

    public static CancelManualDestinationsCommand CreateCancel(ManualCancelSource source)
    {
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(nameof(source), source, "未知的取消输入来源。");
        }

        return new CancelManualDestinationsCommand(source);
    }
}
