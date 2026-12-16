using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>单台机器人的逻辑执行与死锁恢复检查点。</summary>
public sealed record RobotExecutionCheckpoint(
    string RobotId,
    GridPosition CurrentCell,
    DispatchState DispatchState,
    DeadlockRecoveryCheckpoint DeadlockRecovery,
    PathExecutionCheckpoint Execution,
    RobotPhysicalCheckpoint? Physical,
    RobotDevicePortCheckpoint? DevicePort);

/// <summary>
/// 全队执行检查点。保存逻辑执行状态、可恢复的仿真物理进度和设备最近命令结果。
/// </summary>
public sealed record FleetExecutionCheckpoint
{
    public FleetExecutionCheckpoint(
        long TickCount,
        double SimulatedSeconds,
        TrafficCheckpoint Traffic,
        IReadOnlyList<RobotExecutionCheckpoint> Robots,
        TimeWindowLeaseCheckpoint? TimeWindowLeases = null,
        DynamicTrafficBatchProgressionPolicyCheckpoint?
            DynamicTrafficBatchProgression = null,
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint?
            CompositeDynamicTrafficBatchProgression = null)
    {
        ArgumentNullException.ThrowIfNull(Traffic);
        ArgumentNullException.ThrowIfNull(Robots);
        if (TickCount < 0
            || !double.IsFinite(SimulatedSeconds)
            || SimulatedSeconds < 0.0)
        {
            throw new ArgumentException(
                "执行检查点的时间边界无效。");
        }

        RobotExecutionCheckpoint[] robots = Robots.ToArray();
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (RobotExecutionCheckpoint robot in robots)
        {
            if (robot is null
                || !IsValidRobotId(robot.RobotId)
                || robot.CurrentCell.Row < 0
                || robot.CurrentCell.Column < 0
                || !robotIds.Add(robot.RobotId)
                || !IsRestorableDispatchState(robot.DispatchState)
                || robot.Execution is null
                || !IsRestorableExecutionIntent(robot)
                || (robot.Physical is null) !=
                    (robot.DevicePort is null)
                || robot.Physical is null
                    && robot.Execution.SegmentPhase !=
                        PathExecutionSegmentPhase.Unrequested
                || robot.DevicePort is { } devicePort
                    && !string.Equals(
                        devicePort.RobotId,
                        robot.RobotId,
                        StringComparison.Ordinal)
                || robot.Physical is { } restoredPhysical
                    && !restoredPhysical.HasPendingCommand
                    && restoredPhysical.ActiveMotion != ActiveMotion.None
                    && !HasPhysicalExecutionIntent(robot)
                || robot.Physical is { HasPendingCommand: true }
                    && !HasPhysicalExecutionIntent(robot)
                || robot.DispatchState == DispatchState.Waiting
                    && robot.Execution.WaitingSinceTick < 0
                || robot.DispatchState != DispatchState.Waiting
                    && robot.Execution.WaitingSinceTick >= 0
                || robot.DispatchState == DispatchState.Waiting
                    && robot.Physical is { } waitingPhysical
                    && (waitingPhysical.ActiveMotion != ActiveMotion.None
                        || waitingPhysical.HasPendingCommand))
            {
                throw new ArgumentException(
                    "执行检查点包含非法、重复或不一致的机器人执行现场。");
            }
        }

        string[] holdRobotIds = Traffic.Holds
            .Select(hold => hold.RobotId)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] checkpointRobotIds = robotIds
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!holdRobotIds.SequenceEqual(
            checkpointRobotIds,
            StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "交通检查点持有机器人与执行检查点机器人集合不一致。");
        }

        foreach (RobotExecutionCheckpoint robot in robots)
        {
            TrafficReservationHold trafficHold = Traffic.Holds
                .First(hold => string.Equals(
                    hold.RobotId,
                    robot.RobotId,
                    StringComparison.Ordinal));
            if (!trafficHold.Cells.Contains(robot.CurrentCell))
            {
                throw new ArgumentException(
                    $"执行检查点机器人 {robot.RobotId} 的交通持有格" +
                    "未包含当前格。");
            }
        }

        Dictionary<string, TrafficWaitDependency> waitByRobot =
            Traffic.WaitFor.ToDictionary(
                dependency => dependency.WaitingRobotId,
                StringComparer.Ordinal);
        foreach (RobotExecutionCheckpoint robot in robots)
        {
            bool hasTrafficWait = waitByRobot.TryGetValue(
                robot.RobotId,
                out TrafficWaitDependency? wait);
            if ((robot.DispatchState == DispatchState.Waiting)
                    != hasTrafficWait
                || hasTrafficWait
                    && robot.Execution.WaitingForRobotId is { }
                        blocker
                    && !wait!.BlockingRobotIds.Contains(
                        blocker,
                        StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    "执行检查点的调度等待与交通等待边不一致。");
            }
        }

        this.TickCount = TickCount;
        this.SimulatedSeconds = SimulatedSeconds;
        this.Traffic = Traffic;
        this.Robots = Array.AsReadOnly(robots);
        if (TimeWindowLeases is { } leases &&
            leases.Leases.Any(lease =>
                !robotIds.Contains(lease.RobotId)))
        {
            throw new ArgumentException(
                "时间窗租约检查点包含执行检查点之外的机器人。");
        }
        this.TimeWindowLeases = TimeWindowLeases;
        if (DynamicTrafficBatchProgression is not null
            && CompositeDynamicTrafficBatchProgression is not null)
        {
            throw new ArgumentException(
                "执行检查点不能同时包含单域和多域批次策略。");
        }
        if (CompositeDynamicTrafficBatchProgression is { } composite
            && !ReferenceEquals(composite.Traffic, Traffic))
        {
            throw new ArgumentException(
                "多域批次检查点与执行检查点的共享TRAF不是同一份现场。");
        }
        this.DynamicTrafficBatchProgression =
            DynamicTrafficBatchProgression;
        this.CompositeDynamicTrafficBatchProgression =
            CompositeDynamicTrafficBatchProgression;
    }

    public long TickCount { get; }

    public double SimulatedSeconds { get; }

    public TrafficCheckpoint Traffic { get; }

    public IReadOnlyList<RobotExecutionCheckpoint> Robots { get; }

    public TimeWindowLeaseCheckpoint? TimeWindowLeases { get; }

    public DynamicTrafficBatchProgressionPolicyCheckpoint?
        DynamicTrafficBatchProgression { get; }

    public CompositeDynamicTrafficBatchProgressionPolicyCheckpoint?
        CompositeDynamicTrafficBatchProgression { get; }

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsRestorableDispatchState(
        DispatchState state) =>
        state is DispatchState.Idle
            or DispatchState.AwaitingReservation
            or DispatchState.Executing
            or DispatchState.Waiting
            or DispatchState.Recovering
            or DispatchState.Arrived
            or DispatchState.ManualDirect
            or DispatchState.ExecutionFailed
            or DispatchState.DeadlockRecoveryFailed;

    private static bool IsRestorableExecutionIntent(
        RobotExecutionCheckpoint robot)
    {
        PathExecutionCheckpoint execution = robot.Execution;
        if (execution.ManualTurnStartRadians is not null)
        {
            return robot.DispatchState is
                    DispatchState.Idle or
                    DispatchState.Executing
                && execution.ManualDirectTarget is null
                && execution.ManualForwardRun is null
                && execution.DeadlockRetreat is null
                && !execution.HasActivePath
                && execution.GoalCell is null;
        }

        if (execution.ManualDirectTarget is not null)
        {
            return robot.DispatchState == DispatchState.ManualDirect
                && execution.ManualForwardRun is null
                && execution.DeadlockRetreat is null
                && !execution.HasActivePath
                && execution.GoalCell is null;
        }

        if (execution.DeadlockRetreat is not null)
        {
            return robot.DispatchState == DispatchState.Recovering
                && execution.ManualForwardRun is null;
        }

        if (execution.ManualForwardRun is { } manualForward)
        {
            return robot.DispatchState is not (
                    DispatchState.ManualDirect or
                    DispatchState.Recovering)
                && (!manualForward.IsHoldCommand
                    || manualForward.ReleaseRequested)
                && !execution.HasActivePath
                && execution.GoalCell is null;
        }

        return robot.DispatchState is not (
            DispatchState.ManualDirect or
            DispatchState.Recovering);
    }

    private static bool HasPhysicalExecutionIntent(
        RobotExecutionCheckpoint robot) =>
        robot.Execution.HasActivePath
        || robot.Execution.ManualDirectTarget is not null
        || robot.Execution.ManualForwardRun is not null
        || robot.Execution.DeadlockRetreat is not null
        || robot.Execution.ManualTurnStartRadians is not null;
}
