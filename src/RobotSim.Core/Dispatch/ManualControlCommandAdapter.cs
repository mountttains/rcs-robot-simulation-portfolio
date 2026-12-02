using RobotSim.Core.Map;

namespace RobotSim.Core.Dispatch;

/// <summary>目的地点击最终使用的执行通道。</summary>
public enum ManualDestinationMode
{
    /// <summary>逐格规划并由交通层授予通行资源。</summary>
    PathNavigation = 0,

    /// <summary>沿当前位姿到目标点的人工直线通道。</summary>
    Direct = 1,
}

/// <summary>取消目的地请求的输入来源。</summary>
public enum ManualCancelSource
{
    Escape = 0,
    RightClick = 1,
}

/// <summary>一次明确的路径导航或人工直连目的地命令。</summary>
public readonly record struct SetManualDestinationCommand(
    string RobotId,
    GridPosition TargetCell,
    ManualDestinationMode Mode);

/// <summary>带输入来源的取消全部目的地命令。</summary>
public readonly record struct CancelManualDestinationsCommand(ManualCancelSource Source);

/// <summary>目的地命令的应用层执行结果。</summary>
public readonly record struct ManualDestinationCommandResult(
    bool IsAccepted,
    ManualTakeoverDecision Takeover,
    string? BlockedReason);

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
