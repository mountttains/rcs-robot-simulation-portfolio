using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>
/// 人工控制命令的应用层守卫。所有会清空自动路径或启动人工运动的写操作先在这里检查任务绑定。
/// </summary>
/// <remarks>当前由单一所有者线程调用，不提供跨线程同步。</remarks>
public sealed class ManualControlCommandService
{
    private readonly FleetSimulation _fleet;
    private readonly Func<IReadOnlyList<SortingTask>> _tasksProvider;

    public ManualControlCommandService(
        FleetSimulation fleet,
        Func<IReadOnlyList<SortingTask>> tasksProvider)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(tasksProvider);

        _fleet = fleet;
        _tasksProvider = tasksProvider;
    }

    /// <summary>查询指定机器人是否允许被人工接管。</summary>
    public ManualTakeoverDecision EvaluateManualTakeover(string robotId) =>
        ManualTakeoverPolicy.Evaluate(robotId, _tasksProvider());

    /// <summary>
    /// 执行一条已经由 VIEW 翻译好的目的地命令；任务守卫先于任何 Fleet 写操作。
    /// </summary>
    public ManualDestinationCommandResult TryApply(SetManualDestinationCommand command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(command.RobotId);
        if (!Enum.IsDefined(command.Mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(command),
                command.Mode,
                "未知的目的地模式。");
        }

        ManualTakeoverDecision takeover = EvaluateManualTakeover(command.RobotId);
        if (!takeover.IsAllowed)
        {
            return new ManualDestinationCommandResult(false, takeover, null);
        }

        if (command.Mode == ManualDestinationMode.PathNavigation)
        {
            _fleet.SetGoal(command.RobotId, command.TargetCell);
            return new ManualDestinationCommandResult(true, takeover, null);
        }

        bool accepted = _fleet.StartManualDirectMove(
            command.RobotId,
            command.TargetCell,
            out string? blockedReason);
        if (accepted)
        {
            blockedReason = null;
        }
        else if (string.IsNullOrWhiteSpace(blockedReason))
        {
            blockedReason = "人工直连被拒绝。";
        }

        return new ManualDestinationCommandResult(accepted, takeover, blockedReason);
    }

    /// <summary>设置人工路径目标，任务占用时拒绝。</summary>
    public bool TrySetManualGoal(
        string robotId,
        GridPosition goal,
        out ManualTakeoverDecision takeover)
    {
        takeover = EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            return false;
        }

        _fleet.SetGoal(robotId, goal);
        return true;
    }

    /// <summary>启动人工直连，任务占用时拒绝。</summary>
    public bool TryStartManualDirectMove(
        string robotId,
        GridPosition targetCell,
        out ManualTakeoverDecision takeover,
        out string? blockedReason)
    {
        takeover = EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            blockedReason = null;
            return false;
        }

        bool accepted = _fleet.StartManualDirectMove(
            robotId,
            targetCell,
            out blockedReason);
        if (accepted)
        {
            blockedReason = null;
        }
        else if (string.IsNullOrWhiteSpace(blockedReason))
        {
            blockedReason = "人工直连被拒绝。";
        }

        return accepted;
    }

    /// <summary>下发人工底层指令，任务占用时拒绝。</summary>
    public bool TryPutManualCommand(
        string robotId,
        RobotCommand command,
        out ManualTakeoverDecision takeover,
        out string? blockingRobotId)
    {
        ArgumentNullException.ThrowIfNull(command);

        ManualCommandExecutionResult result =
            TryPutManualCommand(robotId, command, out takeover);
        blockingRobotId = result.BlockingRobotId;
        return result.IsAccepted;
    }

    /// <summary>下发 Move/Turn 并同时返回任务守卫与稳定执行结果。</summary>
    public ManualCommandExecutionResult TryPutManualCommand(
        string robotId,
        RobotCommand command,
        out ManualTakeoverDecision takeover)
    {
        ArgumentNullException.ThrowIfNull(command);

        takeover = EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_TASK_BINDING_BLOCKED",
                "机器人有活动任务，需先取消任务。");
        }

        return _fleet.TryPutManualCommand(robotId, command);
    }

    /// <summary>启动人工前进，任务占用时拒绝。</summary>
    public bool TryPutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        out ManualTakeoverDecision takeover,
        out double grantedMeters)
    {
        ManualForwardRunExecutionResult result =
            TryPutManualForwardRun(
                robotId,
                maxDistanceMeters,
                out takeover);
        grantedMeters = result.GrantedMeters;
        return result.IsAccepted;
    }

    /// <summary>手动前进并返回任务守卫与实际行程结果。</summary>
    public ManualForwardRunExecutionResult TryPutManualForwardRun(
        string robotId,
        double maxDistanceMeters,
        out ManualTakeoverDecision takeover)
    {
        takeover = EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            return ManualForwardRunExecutionResult.Rejected(
                "MANUAL_TASK_BINDING_BLOCKED",
                "机器人有活动任务，需先取消任务。");
        }

        return _fleet.TryPutManualForwardRun(
            robotId,
            maxDistanceMeters);
    }

    /// <summary>开始真实键盘长按前进；命令值由设备命令策略提供，不由 UI 用速度计算。</summary>
    public ManualCommandExecutionResult TryBeginManualForwardHold(
        string robotId,
        out ManualTakeoverDecision takeover)
    {
        takeover = EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_TASK_BINDING_BLOCKED",
                "机器人有活动任务，需先取消任务。");
        }

        return _fleet.TryBeginManualForwardHold(robotId);
    }

    /// <summary>启动持续人工转向，任务占用时拒绝。</summary>
    public bool TryBeginManualTurn(
        string robotId,
        int direction,
        out ManualTakeoverDecision takeover)
    {
        return TryBeginManualTurnDetailed(
                robotId,
                direction,
                out takeover)
            .IsAccepted;
    }

    /// <summary>启动持续转向并返回稳定结果。</summary>
    public ManualCommandExecutionResult TryBeginManualTurnDetailed(
        string robotId,
        int direction,
        out ManualTakeoverDecision takeover)
    {
        takeover = EvaluateManualTakeover(robotId);
        if (!takeover.IsAllowed)
        {
            return ManualCommandExecutionResult.Rejected(
                "MANUAL_TASK_BINDING_BLOCKED",
                "机器人有活动任务，需先取消任务。");
        }

        return _fleet.TryBeginManualTurn(robotId, direction);
    }

    /// <summary>停止全部目的地；任一活动任务存在时拒绝。</summary>
    public bool TryStopAll(out ManualTakeoverDecision takeover)
    {
        takeover = ManualTakeoverPolicy.EvaluateAny(_tasksProvider());
        if (!takeover.IsAllowed)
        {
            return false;
        }

        _fleet.StopAll();
        return true;
    }

    /// <summary>消费 VIEW 形成的取消命令；任务占用时仍整体拒绝。</summary>
    public bool TryStopAll(
        CancelManualDestinationsCommand command,
        out ManualTakeoverDecision takeover)
    {
        if (!Enum.IsDefined(command.Source))
        {
            throw new ArgumentOutOfRangeException(
                nameof(command),
                command.Source,
                "未知的取消输入来源。");
        }

        return TryStopAll(out takeover);
    }
}
