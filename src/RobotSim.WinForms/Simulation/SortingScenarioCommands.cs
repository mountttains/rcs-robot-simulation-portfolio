using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 场景所有者线程可执行的封闭强类型命令。
/// </summary>
public abstract record SortingScenarioCommand<T>
{
    public abstract string Operation { get; }

    internal abstract T Execute(
        SortingScenario scenario,
        long version);
}

public readonly record struct ManualTaskCommandResult(
    SortingCommandResult Result,
    string? TaskId);

public readonly record struct AddRobotCommandResult(
    bool Added,
    string? RobotId,
    string? FailureReason);

public readonly record struct RemoveRobotCommandResult(
    bool Removed,
    string? FailureReason);

public readonly record struct ManualTurnCommandResult(
    ManualCommandExecutionResult Result,
    ManualTakeoverDecision Takeover,
    double TurnedDegrees);

public readonly record struct StopForManualTakeoverCommandResult(
    bool Accepted,
    ManualTakeoverDecision Takeover);

public sealed record ConfigureAutoIssueCommand(bool Enabled) :
    SortingScenarioCommand<bool>
{
    public override string Operation =>
        $"configure-auto-issue enabled={Enabled}";

    internal override bool Execute(
        SortingScenario scenario,
        long version)
    {
        scenario.ConfigureAutoIssue(Enabled);
        return true;
    }
}

public sealed record EmergencyStopAllCommand :
    SortingScenarioCommand<bool>
{
    public override string Operation => "emergency-stop-all";

    internal override bool Execute(
        SortingScenario scenario,
        long version)
    {
        scenario.ConfigureAutoIssue(false);
        scenario.StopAll();
        return true;
    }
}

public sealed record SetRobotEmergencyStoppedCommand(
    string RobotId,
    bool Stopped) : SortingScenarioCommand<SortingCommandResult>
{
    public override string Operation =>
        $"single-robot-emergency robot={RobotId} stopped={Stopped}";

    internal override SortingCommandResult Execute(
        SortingScenario scenario,
        long version) =>
        scenario.TrySetRobotEmergencyStopped(RobotId, Stopped);
}

public sealed record StopForManualTakeoverCommand(
    CancelManualDestinationsCommand Command) :
    SortingScenarioCommand<StopForManualTakeoverCommandResult>
{
    public override string Operation =>
        $"cancel-all-manual-destinations source={Command.Source}";

    internal override StopForManualTakeoverCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        bool accepted = scenario.TryStopAllForManualTakeover(
            Command,
            out ManualTakeoverDecision takeover);
        return new(accepted, takeover);
    }
}

public sealed record IssueManualTaskCommand :
    SortingScenarioCommand<ManualTaskCommandResult>
{
    public override string Operation => "create-manual-task";

    internal override ManualTaskCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        SortingCommandResult result =
            scenario.TryIssueManualTask(out string? taskId);
        return new(result, taskId);
    }
}

public sealed record IssueTaskCommand(
    string PickupStationId,
    string DropStationId,
    string? ExternalTaskId = null) :
    SortingScenarioCommand<ManualTaskCommandResult>
{
    public override string Operation =>
        $"issue-task pickup={PickupStationId} drop={DropStationId}" +
        (string.IsNullOrWhiteSpace(ExternalTaskId)
            ? string.Empty
            : $" external={ExternalTaskId}");

    internal override ManualTaskCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        SortingCommandResult result = scenario.TryIssueTask(
            PickupStationId,
            DropStationId,
            out string? taskId);
        return new(result, taskId);
    }
}

public sealed record CancelTaskCommand(
    string TaskId,
    string? ExternalTaskId = null) :
    SortingScenarioCommand<SortingCommandResult>
{
    public override string Operation =>
        $"cancel-task task={TaskId}" +
        (string.IsNullOrWhiteSpace(ExternalTaskId)
            ? string.Empty
            : $" external={ExternalTaskId}");

    internal override SortingCommandResult Execute(
        SortingScenario scenario,
        long version) =>
        scenario.TryCancelTask(TaskId);
}

public sealed record StopRobotForManualInputCommand(string RobotId) :
    SortingScenarioCommand<bool>
{
    public override string Operation =>
        $"stop-robot-for-manual-input robot={RobotId}";

    internal override bool Execute(
        SortingScenario scenario,
        long version)
    {
        scenario.StopRobotForManualInputChange(RobotId);
        return true;
    }
}

public sealed record PutManualCommandCommand(
    string RobotId,
    RobotCommand Command) :
    SortingScenarioCommand<ManualTurnCommandResult>
{
    public override string Operation =>
        $"manual-command robot={RobotId} type={Command.GetType().Name}";

    internal override ManualTurnCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        ManualCommandExecutionResult result =
            scenario.TryPutManualCommandDetailed(
                RobotId,
                Command,
                out ManualTakeoverDecision takeover);
        return new(result, takeover, TurnedDegrees: 0.0);
    }
}

public sealed record ApplyManualDestinationCommand(
    SetManualDestinationCommand Command) :
    SortingScenarioCommand<ManualDestinationCommandResult>
{
    public override string Operation =>
        $"manual-destination robot={Command.RobotId} " +
        $"cell=({Command.TargetCell.Row},{Command.TargetCell.Column}) " +
        $"mode={Command.Mode}";

    internal override ManualDestinationCommandResult Execute(
        SortingScenario scenario,
        long version) =>
        scenario.TryApplyManualDestinationCommand(Command);
}

public sealed record AddRobotCommand :
    SortingScenarioCommand<AddRobotCommandResult>
{
    public override string Operation => "add-robot";

    internal override AddRobotCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        bool added = scenario.TryAddRobot(
            out string? robotId,
            out string? failureReason);
        return new(added, robotId, failureReason);
    }
}

public sealed record RemoveRobotCommand(string RobotId) :
    SortingScenarioCommand<RemoveRobotCommandResult>
{
    public override string Operation => $"remove-robot robot={RobotId}";

    internal override RemoveRobotCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        bool removed = scenario.TryRemoveRobot(
            RobotId,
            out string? failureReason);
        return new(removed, failureReason);
    }
}

public sealed record RequestManualForwardBrakeCommand(string RobotId) :
    SortingScenarioCommand<bool>
{
    public override string Operation =>
        $"manual-forward-brake robot={RobotId}";

    internal override bool Execute(
        SortingScenario scenario,
        long version) =>
        scenario.RequestManualForwardBrake(RobotId);
}

public sealed record EndManualTurnCommand(string RobotId) :
    SortingScenarioCommand<ManualTurnCommandResult>
{
    public override string Operation =>
        $"end-manual-turn robot={RobotId}";

    internal override ManualTurnCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        ManualCommandExecutionResult result =
            scenario.TryEndManualTurnDetailed(
                RobotId,
                out double turnedDegrees);
        return new(result, default, turnedDegrees);
    }
}

public sealed record BeginManualForwardHoldCommand(string RobotId) :
    SortingScenarioCommand<ManualTurnCommandResult>
{
    public override string Operation =>
        $"begin-manual-forward robot={RobotId}";

    internal override ManualTurnCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        ManualCommandExecutionResult result =
            scenario.TryBeginManualForwardHoldDetailed(
                RobotId,
                out ManualTakeoverDecision takeover);
        return new(result, takeover, TurnedDegrees: 0.0);
    }
}

public sealed record BeginManualTurnCommand(
    string RobotId,
    int Direction) :
    SortingScenarioCommand<ManualTurnCommandResult>
{
    public override string Operation =>
        $"begin-manual-turn robot={RobotId} direction={Direction}";

    internal override ManualTurnCommandResult Execute(
        SortingScenario scenario,
        long version)
    {
        ManualCommandExecutionResult result =
            scenario.TryBeginManualTurnDetailed(
                RobotId,
                Direction,
                out ManualTakeoverDecision takeover);
        return new(result, takeover, TurnedDegrees: 0.0);
    }
}

public sealed record ConfigureMotionCommand(
    double SpeedMps,
    double AccelerationMps2,
    double AngularSpeedDegPerSec) :
    SortingScenarioCommand<SortingCommandResult>
{
    public override string Operation =>
        $"configure-motion speed={SpeedMps:0.###} " +
        $"acceleration={AccelerationMps2:0.###} " +
        $"angular={AngularSpeedDegPerSec:0.###}";

    internal override SortingCommandResult Execute(
        SortingScenario scenario,
        long version) =>
        scenario.TryConfigureMotion(
            SpeedMps,
            AccelerationMps2,
            AngularSpeedDegPerSec);
}

public sealed record ReconfigureAllMotionCommand(
    double SpeedMps,
    double AccelerationMps2) :
    SortingScenarioCommand<bool>
{
    public override string Operation =>
        $"reconfigure-scene-motion speed={SpeedMps:0.###} " +
        $"acceleration={AccelerationMps2:0.###}";

    internal override bool Execute(
        SortingScenario scenario,
        long version)
    {
        scenario.ReconfigureMotion(SpeedMps, AccelerationMps2);
        return true;
    }
}

public sealed record CreateFaultReplayContextCommand :
    SortingScenarioCommand<SimulationFaultReplayContext>
{
    public override string Operation => "create-fault-replay-context";

    internal override SimulationFaultReplayContext Execute(
        SortingScenario scenario,
        long version) =>
        scenario.CreateFaultReplayContext();
}

public sealed record CaptureTaskFlowSnapshotCommand :
    SortingScenarioCommand<TaskFlowSnapshot>
{
    public override string Operation => "capture-task-flow-snapshot";

    internal override TaskFlowSnapshot Execute(
        SortingScenario scenario,
        long version) =>
        scenario.CaptureTaskFlowSnapshot(version);
}

public sealed record CaptureTaskRepositoryDocumentCommand :
    SortingScenarioCommand<TaskRepositoryDocument>
{
    public override string Operation => "capture-task-repository";

    internal override TaskRepositoryDocument Execute(
        SortingScenario scenario,
        long version) =>
        scenario.CaptureTaskRepositoryDocument(version);
}

public sealed record RestoreTaskRepositoryCommand(
    TaskRepositoryDocument Document) :
    SortingScenarioCommand<TaskRepositoryRestoreResult>
{
    public override string Operation => "restore-task-repository";

    internal override TaskRepositoryRestoreResult Execute(
        SortingScenario scenario,
        long version) =>
        scenario.RestoreTaskRepository(Document);
}

#if DEBUG
public sealed record CollapseTrackedPosesForDebugCommand :
    SortingScenarioCommand<bool>
{
    public override string Operation => "collapse-tracked-poses-debug";

    internal override bool Execute(
        SortingScenario scenario,
        long version)
    {
        scenario.CollapseTrackedPosesForDebug();
        return true;
    }
}
#endif
