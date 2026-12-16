using System.Text.Json.Serialization;
using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Persistence;

public sealed record TaskRepositoryExecutionOutcome(
    [property: JsonRequired] string Kind,
    [property: JsonRequired] TaskRepositoryCell? Cell,
    [property: JsonRequired] string? Reason,
    [property: JsonRequired] long Sequence,
    [property: JsonRequired] string? Code,
    long? PathRevision = null,
    long? EventTick = null);

public sealed record TaskRepositoryDeadlockRecoveryCheckpoint(
    [property: JsonRequired] int RecoveryAttempts,
    [property: JsonRequired] long RetreatCooldownUntilTick,
    [property: JsonRequired] long DeadlockSinceTick,
    [property: JsonRequired] long RetryNotBeforeTick,
    TaskRepositoryCell? PostRetreatBarrierCell = null,
    string? PostRetreatBarrierRobotId = null,
    long PostRetreatBarrierUntilTick = 0,
    int FurthestPathIndex = -1,
    TaskRepositoryCell[]? RetreatReentryCells = null,
    long RetreatReentryUntilTick = 0);

public sealed record TaskRepositoryRobotCommandCheckpoint(
    [property: JsonRequired] string Kind,
    double? DistanceMeters,
    double? AngleDegrees);

public sealed record TaskRepositoryCommandSlotCheckpoint(
    [property: JsonRequired]
        TaskRepositoryRobotCommandCheckpoint? Current,
    [property: JsonRequired] long CurrentSequence,
    [property: JsonRequired] long NextSequence,
    [property: JsonRequired] int OverwrittenCount);

public sealed record TaskRepositoryLinearMotionCheckpoint(
    [property: JsonRequired] double MaxSpeedMps,
    [property: JsonRequired] double AccelerationMps2,
    [property: JsonRequired] double SpeedMps,
    [property: JsonRequired] double TraveledMeters,
    [property: JsonRequired] bool IsComplete);

public sealed record TaskRepositoryRotationMotionCheckpoint(
    [property: JsonRequired] double AngularSpeedDegPerSec,
    [property: JsonRequired] double StartRadians,
    [property: JsonRequired] double TargetRadians,
    [property: JsonRequired] double RotatedRadians,
    [property: JsonRequired] double CommandedRadians,
    [property: JsonRequired] double SignedRotatedRadians,
    [property: JsonRequired] double RemainingRadians,
    [property: JsonRequired] double LastStepRadians);

public sealed record TaskRepositoryDevicePortCheckpoint(
    [property: JsonRequired] string RobotId,
    [property: JsonRequired] string LastCommandStatus,
    [property: JsonRequired] string? LastCommandReason);

public sealed record TaskRepositoryRobotPhysicalCheckpoint(
    [property: JsonRequired] double PoseXMeters,
    [property: JsonRequired] double PoseYMeters,
    [property: JsonRequired] double PoseThetaRadians,
    [property: JsonRequired] string ActiveMotion,
    [property: JsonRequired] bool HasPendingCommand,
    [property: JsonRequired] double CommandRemainingMeters,
    [property: JsonRequired]
        TaskRepositoryLinearMotionCheckpoint LinearMotion,
    [property: JsonRequired]
        TaskRepositoryRotationMotionCheckpoint Rotation,
    [property: JsonRequired]
        TaskRepositoryCommandSlotCheckpoint CommandSlot,
    [property: JsonRequired]
        TaskRepositoryDevicePortCheckpoint DevicePort);

public sealed record TaskRepositoryManualDirectCheckpoint(
    [property: JsonRequired] double XMeters,
    [property: JsonRequired] double YMeters);

public sealed record TaskRepositoryManualForwardCheckpoint(
    [property: JsonRequired] int StepRow,
    [property: JsonRequired] int StepColumn,
    [property: JsonRequired] double DirectionX,
    [property: JsonRequired] double DirectionY,
    [property: JsonRequired] TaskRepositoryCell EndCell,
    [property: JsonRequired] double LookaheadMeters,
    [property: JsonRequired] bool IsHoldCommand,
    [property: JsonRequired] bool StopRequested,
    [property: JsonRequired] bool ReleaseRequested);

public sealed record TaskRepositoryDeadlockRetreatCheckpoint(
    [property: JsonRequired] TaskRepositoryCell TargetCell,
    TaskRepositoryCell? StepCell,
    bool RequiresReplan,
    string? SelectionReason);

public sealed record TaskRepositoryTrafficCheckpoint(
    [property: JsonRequired] long Revision,
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryTrafficHold> Holds,
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryTrafficWait> WaitFor)
{
    public static TaskRepositoryTrafficCheckpoint Capture(
        TrafficCheckpoint checkpoint) =>
        new(
            checkpoint.Revision,
            Array.AsReadOnly(checkpoint.Holds
                .Select(hold => new TaskRepositoryTrafficHold(
                    hold.RobotId,
                    Array.AsReadOnly(hold.Cells
                        .Select(ToCell)
                        .ToArray())))
                .ToArray()),
            Array.AsReadOnly(checkpoint.WaitFor
                .Select(dependency => new TaskRepositoryTrafficWait(
                    dependency.WaitingRobotId,
                    Array.AsReadOnly(
                        dependency.BlockingRobotIds.ToArray())))
                .ToArray()));

    public TrafficCheckpoint RestoreRuntime()
    {
        ArgumentNullException.ThrowIfNull(Holds);
        ArgumentNullException.ThrowIfNull(WaitFor);
        return new TrafficCheckpoint(
            Revision,
            Array.AsReadOnly(Holds
                .Select(hold =>
                {
                    ArgumentNullException.ThrowIfNull(hold);
                    if (hold.Cells is null)
                    {
                        throw new InvalidDataException(
                            "交通检查点持有格缺失。");
                    }

                    return new TrafficReservationHold(
                        hold.RobotId,
                        Array.AsReadOnly(hold.Cells
                            .Select(RequireCell)
                            .ToArray()));
                })
                .ToArray()),
            Array.AsReadOnly(WaitFor
                .Select(dependency =>
                {
                    ArgumentNullException.ThrowIfNull(dependency);
                    if (dependency.BlockingRobotIds is null)
                    {
                        throw new InvalidDataException(
                            "交通检查点等待边缺失。");
                    }

                    return new TrafficWaitDependency(
                        dependency.WaitingRobotId,
                        Array.AsReadOnly(
                            dependency.BlockingRobotIds.ToArray()));
                })
                .ToArray()));
    }

    private static TaskRepositoryCell ToCell(GridPosition cell) =>
        new(cell.Row, cell.Column);

    private static GridPosition RequireCell(
        TaskRepositoryCell? cell)
    {
        if (cell is null || cell.Row < 0 || cell.Column < 0)
        {
            throw new InvalidDataException(
                "交通检查点包含空或负格坐标。");
        }

        return new GridPosition(cell.Row, cell.Column);
    }
}

public sealed record TaskRepositoryTrafficHold(
    [property: JsonRequired] string RobotId,
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryCell> Cells);

public sealed record TaskRepositoryTrafficWait(
    [property: JsonRequired] string WaitingRobotId,
    [property: JsonRequired]
        IReadOnlyList<string> BlockingRobotIds);

public sealed record TaskRepositoryTimeWindowLease(
    [property: JsonRequired] string Token,
    [property: JsonRequired] string RobotId,
    [property: JsonRequired] TaskRepositoryCell Cell,
    [property: JsonRequired] long StartTick,
    [property: JsonRequired] long EndTick,
    [property: JsonRequired] long IssuedTick,
    [property: JsonRequired] long ValidUntilTick,
    [property: JsonRequired] long PathRevision,
    [property: JsonRequired] long Version);

public sealed record TaskRepositoryTimeWindowLeaseCheckpoint(
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryTimeWindowLease> Leases)
{
    public static TaskRepositoryTimeWindowLeaseCheckpoint Capture(
        TimeWindowLeaseCheckpoint checkpoint) =>
        new(Array.AsReadOnly(checkpoint.Leases
            .Select(lease => new TaskRepositoryTimeWindowLease(
                lease.Token,
                lease.RobotId,
                new TaskRepositoryCell(
                    lease.Cell.Row,
                    lease.Cell.Column),
                lease.StartTick,
                lease.EndTick,
                lease.IssuedTick,
                lease.ValidUntilTick,
                lease.PathRevision,
                lease.Version))
            .ToArray()));

    public TimeWindowLeaseCheckpoint RestoreRuntime()
    {
        ArgumentNullException.ThrowIfNull(Leases);
        return new TimeWindowLeaseCheckpoint(Array.AsReadOnly(
            Leases.Select(lease =>
            {
                ArgumentNullException.ThrowIfNull(lease);
                ArgumentNullException.ThrowIfNull(lease.Cell);
                return new TimeWindowLease(
                    lease.Token,
                    lease.RobotId,
                    new GridPosition(
                        lease.Cell.Row,
                        lease.Cell.Column),
                    lease.StartTick,
                    lease.EndTick,
                    lease.IssuedTick,
                    lease.ValidUntilTick,
                    lease.PathRevision,
                    lease.Version);
            }).ToArray()));
    }
}

public sealed record TaskRepositoryRobotExecutionCheckpoint(
    [property: JsonRequired] string RobotId,
    [property: JsonRequired] TaskRepositoryCell CurrentCell,
    [property: JsonRequired] string DispatchState,
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryCell> ActivePath,
    [property: JsonRequired] int PathIndex,
    [property: JsonRequired] TaskRepositoryCell? GoalCell,
    [property: JsonRequired] string? WaitingForRobotId,
    [property: JsonRequired] long WaitingSinceTick,
    [property: JsonRequired] TaskRepositoryCell? BlockedCell,
    [property: JsonRequired] long BlockedSinceTick,
    [property: JsonRequired]
        TaskRepositoryExecutionOutcome? LastOutcome,
    [property: JsonRequired] long OutcomeSequence,
    [property: JsonRequired] int ExecutionRetryCount,
    [property: JsonRequired] string LastFailure,
    [property: JsonRequired] long ExecutionRetryNotBeforeTick,
    [property: JsonRequired] bool ReservationShrunk,
    [property: JsonRequired]
        TaskRepositoryDeadlockRecoveryCheckpoint DeadlockRecovery,
    TaskRepositoryRobotPhysicalCheckpoint? PhysicalCheckpoint = null,
    string? SegmentPhase = null,
    int SegmentEndIndex = 0,
    TaskRepositoryManualDirectCheckpoint? ManualDirect = null,
    TaskRepositoryManualForwardCheckpoint? ManualForward = null,
    TaskRepositoryDeadlockRetreatCheckpoint? DeadlockRetreat = null,
    double? ManualTurnStartRadians = null,
    long LastEventReplanTick = -1,
    int EventReplanCount = 0);

public sealed record TaskRepositoryDynamicTrafficBatchProposal(
    long Token,
    string RobotId,
    TaskRepositoryCell FromCell,
    TaskRepositoryCell ToCell,
    string ProposedDirection,
    bool IsExit,
    long ContractRevision,
    long ExpectedPositionVersion);

public sealed record TaskRepositoryDynamicTrafficBatchMember(
    string RobotId,
    TaskRepositoryCell CurrentCell,
    int Order,
    string State,
    long PositionVersion);

public sealed record TaskRepositoryDynamicTrafficBatchPending(
    long Token,
    TaskRepositoryDynamicTrafficBatchProposal Proposal);

public sealed record TaskRepositoryDynamicTrafficBatchEntryClaim(
    string RobotId,
    string Direction);

public sealed record TaskRepositoryDynamicTrafficBatchContract(
    string BatchId,
    string Direction,
    long Revision,
    long NextToken,
    long LastCompletedToken,
    IReadOnlyList<TaskRepositoryDynamicTrafficBatchMember> Members,
    IReadOnlyList<TaskRepositoryDynamicTrafficBatchPending> Pending,
    bool PreserveDirectionWhileMultipleMembers = false,
    bool DeferDirectionFlipUntilEntryDrain = false,
    IReadOnlyList<TaskRepositoryDynamicTrafficBatchEntryClaim>?
        EntryClaims = null);

public sealed record TaskRepositoryDynamicTrafficBatchApproved(
    TaskRepositoryDynamicTrafficBatchProposal Proposal,
    IReadOnlyList<TaskRepositoryCell> Targets,
    IReadOnlyList<TaskRepositoryCell> OriginalSegment);

public sealed record TaskRepositoryDynamicTrafficBatchPreEntry(
    string RobotId,
    IReadOnlyList<TaskRepositoryCell> Cells,
    string Direction);

public sealed record TaskRepositoryDynamicTrafficBatchPolicy(
    string PolicyId,
    TaskRepositoryDynamicTrafficBatchContract Contract,
    IReadOnlyList<TaskRepositoryDynamicTrafficBatchApproved> Approved,
    IReadOnlyList<TaskRepositoryDynamicTrafficBatchPreEntry> PreEntry,
    string? PendingEntryRobotId,
    string PendingEntryDirection,
    IReadOnlyList<string> RecoveryBypassRobotIds,
    bool RollbackApplied = false,
    string? LastLifecycleReason = null)
{
    public DynamicTrafficBatchProgressionPolicyCheckpoint RestoreRuntime()
    {
        ArgumentNullException.ThrowIfNull(Contract);
        ArgumentNullException.ThrowIfNull(Approved);
        ArgumentNullException.ThrowIfNull(PreEntry);
        ArgumentNullException.ThrowIfNull(RecoveryBypassRobotIds);
        if (!TryDirection(
                Contract.Direction,
                out TrafficBatchDirection direction)
            || !TryDirection(
                PendingEntryDirection,
                out TrafficBatchDirection pendingDirection))
        {
            throw new InvalidDataException(
                "动态批次策略检查点方向枚举非法。");
        }
        var members = Contract.Members.Select(member =>
        {
            ArgumentNullException.ThrowIfNull(member);
            if (!Enum.TryParse(
                    member.State,
                    ignoreCase: false,
                    out TrafficBatchMemberState state)
                || !Enum.IsDefined(state))
            {
                throw new InvalidDataException(
                    "动态批次策略检查点成员状态非法。");
            }
            return new DynamicTrafficBatchMemberCheckpoint(
                member.RobotId,
                RequireCell(member.CurrentCell),
                member.Order,
                state,
                member.PositionVersion);
        }).ToArray();
        var pending = Contract.Pending.Select(item =>
        {
            ArgumentNullException.ThrowIfNull(item);
            return new DynamicTrafficBatchPendingCheckpoint(
                item.Token,
                RestoreProposal(item.Proposal));
        }).ToArray();
        var entryClaims = (Contract.EntryClaims ??
                Array.Empty<TaskRepositoryDynamicTrafficBatchEntryClaim>())
            .Select(item =>
            {
                ArgumentNullException.ThrowIfNull(item);
                if (!TryDirection(
                        item.Direction,
                        out TrafficBatchDirection claimDirection))
                {
                    throw new InvalidDataException(
                        "动态批次策略检查点入口claim方向非法。");
                }
                return new DynamicTrafficBatchEntryClaimCheckpoint(
                    item.RobotId,
                    claimDirection);
            })
            .ToArray();
        var contract = new DynamicTrafficBatchProgressionContractCheckpoint(
            Contract.BatchId,
            direction,
            Contract.Revision,
            Contract.NextToken,
            Contract.LastCompletedToken,
            members,
            pending,
            Contract.PreserveDirectionWhileMultipleMembers,
            Contract.DeferDirectionFlipUntilEntryDrain,
            entryClaims);
        var approved = Approved.Select(item =>
        {
            ArgumentNullException.ThrowIfNull(item);
            return new DynamicTrafficBatchApprovedSegmentCheckpoint(
                RestoreProposal(item.Proposal),
                item.Targets.Select(RequireCell).ToArray(),
                item.OriginalSegment.Select(RequireCell).ToArray());
        }).ToArray();
        var preEntry = PreEntry.Select(item =>
        {
            ArgumentNullException.ThrowIfNull(item);
            if (!TryDirection(
                    item.Direction,
                    out TrafficBatchDirection preEntryDirection))
            {
                throw new InvalidDataException(
                    "动态批次策略检查点入口前方向枚举非法。");
            }
            return new DynamicTrafficBatchPreEntryCheckpoint(
                item.RobotId,
                item.Cells.Select(RequireCell).ToArray(),
                preEntryDirection);
        }).ToArray();
        return new DynamicTrafficBatchProgressionPolicyCheckpoint(
            PolicyId,
            contract,
            approved,
            preEntry,
            PendingEntryRobotId,
            pendingDirection,
            RecoveryBypassRobotIds.ToArray(),
            RollbackApplied,
            LastLifecycleReason);
    }

    private static DynamicTrafficBatchAdvanceProposal RestoreProposal(
        TaskRepositoryDynamicTrafficBatchProposal proposal)
    {
        ArgumentNullException.ThrowIfNull(proposal);
        if (!TryDirection(
                proposal.ProposedDirection,
                out TrafficBatchDirection direction))
        {
            throw new InvalidDataException(
                "动态批次策略检查点提案方向非法。");
        }
        return new DynamicTrafficBatchAdvanceProposal(
            proposal.Token,
            proposal.RobotId,
            RequireCell(proposal.FromCell),
            RequireCell(proposal.ToCell),
            direction,
            proposal.IsExit,
            proposal.ContractRevision,
            proposal.ExpectedPositionVersion);
    }

    private static bool TryDirection(
        string value,
        out TrafficBatchDirection direction) =>
        Enum.TryParse(value, ignoreCase: false, out direction)
        && Enum.IsDefined(direction);

    private static GridPosition RequireCell(
        TaskRepositoryCell? cell)
    {
        if (cell is null || cell.Row < 0 || cell.Column < 0)
        {
            throw new InvalidDataException(
                "动态批次策略检查点包含空或负格坐标。");
        }
        return new GridPosition(cell.Row, cell.Column);
    }
}

public sealed record TaskRepositoryCompositeDynamicTrafficBatchPolicy(
    string PolicyId,
    IReadOnlyList<TaskRepositoryDynamicTrafficBatchPolicy> Domains)
{
    public CompositeDynamicTrafficBatchProgressionPolicyCheckpoint
        RestoreRuntime(TrafficCheckpoint traffic)
    {
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentNullException.ThrowIfNull(Domains);
        if (Domains.Count < 2
            || Domains.Any(domain => domain is null)
            || Domains
                .Select(domain => domain.PolicyId)
                .Distinct(StringComparer.Ordinal)
                .Count() != Domains.Count)
        {
            throw new InvalidDataException(
                "多域批次检查点的域数量或策略身份非法。");
        }
        return new CompositeDynamicTrafficBatchProgressionPolicyCheckpoint(
            PolicyId,
            traffic,
            Domains
                .Select(domain => domain.RestoreRuntime())
                .ToArray());
    }
}

public sealed record TaskRepositoryExecutionCheckpoint(
    [property: JsonRequired] long TickCount,
    [property: JsonRequired] double SimulatedSeconds,
    [property: JsonRequired]
        TaskRepositoryTrafficCheckpoint Traffic,
    [property: JsonRequired]
        IReadOnlyList<TaskRepositoryRobotExecutionCheckpoint> Robots,
    TaskRepositoryTimeWindowLeaseCheckpoint? TimeWindowLeases = null,
    TaskRepositoryDynamicTrafficBatchPolicy?
        DynamicTrafficBatchProgression = null,
    TaskRepositoryCompositeDynamicTrafficBatchPolicy?
        CompositeDynamicTrafficBatchProgression = null)
{
    public const int MaxRobots = 10_000;
    public const int MaxPathCells = 200_000;

    public static TaskRepositoryExecutionCheckpoint Capture(
        FleetExecutionCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        TaskRepositoryRobotExecutionCheckpoint[] robots =
            checkpoint.Robots
                .Select(robot => new TaskRepositoryRobotExecutionCheckpoint(
                    robot.RobotId,
                    CaptureCell(robot.CurrentCell),
                    robot.DispatchState.ToString(),
                    Array.AsReadOnly(robot.Execution.ActivePath
                        .Select(CaptureCell)
                        .ToArray()),
                    robot.Execution.PathIndex,
                    CaptureOptionalCell(robot.Execution.GoalCell),
                    robot.Execution.WaitingForRobotId,
                    robot.Execution.WaitingSinceTick,
                    CaptureOptionalCell(robot.Execution.BlockedCell),
                    robot.Execution.BlockedSinceTick,
                    CaptureOutcome(robot.Execution.LastOutcome),
                    robot.Execution.OutcomeSequence,
                    robot.Execution.ExecutionRetryCount,
                    robot.Execution.LastFailure.ToString(),
                    robot.Execution.ExecutionRetryNotBeforeTick,
                    robot.Execution.ReservationShrunk,
                    CaptureDeadlockRecovery(
                        robot.DeadlockRecovery),
                    robot.Physical is null
                        ? null
                        : CapturePhysical(
                            robot.Physical,
                            robot.DevicePort
                                ?? throw new InvalidDataException(
                                    "机器人物理检查点缺少设备端口状态。")),
                    robot.Execution.SegmentPhase.ToString(),
                    robot.Execution.SegmentEndIndex,
                    CaptureManualDirect(
                        robot.Execution.ManualDirectTarget),
                    CaptureManualForward(
                        robot.Execution.ManualForwardRun),
                    CaptureDeadlockRetreat(
                        robot.Execution.DeadlockRetreat),
                    robot.Execution.ManualTurnStartRadians,
                    robot.Execution.LastEventReplanTick,
                    robot.Execution.EventReplanCount))
                .ToArray();
        return new TaskRepositoryExecutionCheckpoint(
            checkpoint.TickCount,
            checkpoint.SimulatedSeconds,
            TaskRepositoryTrafficCheckpoint.Capture(
                checkpoint.Traffic),
            Array.AsReadOnly(robots),
            checkpoint.TimeWindowLeases is null
                ? null
                : TaskRepositoryTimeWindowLeaseCheckpoint.Capture(
                    checkpoint.TimeWindowLeases),
            checkpoint.DynamicTrafficBatchProgression is null
                ? null
                : CaptureDynamicTrafficBatchPolicy(
                    checkpoint.DynamicTrafficBatchProgression),
            checkpoint.CompositeDynamicTrafficBatchProgression is null
                ? null
                : CaptureCompositeDynamicTrafficBatchPolicy(
                    checkpoint
                        .CompositeDynamicTrafficBatchProgression));
    }

    public FleetExecutionCheckpoint RestoreRuntime()
    {
        ArgumentNullException.ThrowIfNull(Robots);
        ArgumentNullException.ThrowIfNull(Traffic);
        if (Robots.Count == 0 || Robots.Count > MaxRobots)
        {
            throw new InvalidDataException(
                "执行检查点机器人数不在 1..10,000 内。");
        }

        RobotExecutionCheckpoint[] robots = Robots
            .Select(robot =>
            {
                ArgumentNullException.ThrowIfNull(robot);
                if (robot.ActivePath is null
                    || robot.ActivePath.Count > MaxPathCells
                    || !TryParseEnum(robot.DispatchState, out DispatchState dispatchState)
                    || !TryParseEnum(robot.LastFailure, out PathFailureReason failure)
                    || robot.SegmentPhase is not null
                        && !TryParseEnum(
                            robot.SegmentPhase,
                            out PathExecutionSegmentPhase _))
                {
                    throw new InvalidDataException(
                        $"执行检查点机器人 {robot.RobotId} 含无效状态或路径。");
                }

                GridPosition[] path = robot.ActivePath
                    .Select(RequireCell)
                    .ToArray();
                PathExecutionOutcome? outcome = RestoreOutcome(robot.LastOutcome);
                PathExecutionSegmentPhase segmentPhase =
                    robot.SegmentPhase is null
                        ? PathExecutionSegmentPhase.Unrequested
                        : Enum.Parse<PathExecutionSegmentPhase>(
                            robot.SegmentPhase,
                            ignoreCase: false);
                var execution = new PathExecutionCheckpoint(
                    RestoreOptionalCell(robot.GoalCell),
                    RestoreManualDirect(robot.ManualDirect),
                    RestoreManualForward(robot.ManualForward),
                    RestoreDeadlockRetreat(robot.DeadlockRetreat),
                    path,
                    robot.PathIndex,
                    segmentPhase,
                    robot.SegmentEndIndex,
                    robot.WaitingForRobotId,
                    robot.WaitingSinceTick,
                    RestoreOptionalCell(robot.BlockedCell),
                    robot.BlockedSinceTick,
                    outcome,
                    robot.OutcomeSequence,
                    robot.ExecutionRetryCount,
                    failure,
                    robot.ExecutionRetryNotBeforeTick,
                    robot.ReservationShrunk,
                    robot.ManualTurnStartRadians,
                    robot.LastEventReplanTick,
                    robot.EventReplanCount);
                TaskRepositoryDeadlockRecoveryCheckpoint deadlock =
                    robot.DeadlockRecovery ??
                    throw new InvalidDataException(
                        $"执行检查点机器人 {robot.RobotId} 缺少死锁恢复状态。");
                var deadlockCheckpoint =
                    new DeadlockRecoveryCheckpoint(
                        deadlock.RecoveryAttempts,
                        deadlock.RetreatCooldownUntilTick,
                        deadlock.DeadlockSinceTick,
                        deadlock.RetryNotBeforeTick,
                        deadlock.PostRetreatBarrierCell is { } barrierCell
                            ? RequireCell(barrierCell)
                            : null,
                        deadlock.PostRetreatBarrierRobotId,
                        deadlock.PostRetreatBarrierUntilTick,
                        deadlock.FurthestPathIndex >= 0
                            ? deadlock.FurthestPathIndex
                            : robot.PathIndex,
                        RestoreOptionalCells(
                            deadlock.RetreatReentryCells),
                        deadlock.RetreatReentryUntilTick);
                DeadlockRecoveryState.ValidateCheckpoint(
                    deadlockCheckpoint);
                RobotPhysicalCheckpoint? physical =
                    RestorePhysical(robot.PhysicalCheckpoint);
                RobotDevicePortCheckpoint? device =
                    robot.PhysicalCheckpoint is null
                        ? null
                        : RestoreDevicePort(
                            robot.PhysicalCheckpoint.DevicePort);
                if ((physical is null) != (device is null)
                    || physical is null
                        && segmentPhase !=
                            PathExecutionSegmentPhase.Unrequested)
                {
                    throw new InvalidDataException(
                        "执行检查点的物理状态、设备状态与段阶段不一致。");
                }

                return new RobotExecutionCheckpoint(
                    robot.RobotId,
                    RequireCell(robot.CurrentCell),
                    dispatchState,
                    deadlockCheckpoint,
                    execution,
                    physical,
                    device);
            })
            .ToArray();
        TrafficCheckpoint restoredTraffic = Traffic.RestoreRuntime();
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint?
            compositeProgressions =
                CompositeDynamicTrafficBatchProgression?
                    .RestoreRuntime(restoredTraffic);
        return new FleetExecutionCheckpoint(
            TickCount,
            SimulatedSeconds,
            restoredTraffic,
            Array.AsReadOnly(robots),
            TimeWindowLeases?.RestoreRuntime(),
            DynamicTrafficBatchProgression?.RestoreRuntime(),
            compositeProgressions);
    }

    private static TaskRepositoryCell CaptureCell(GridPosition cell) =>
        new(cell.Row, cell.Column);

    private static TaskRepositoryDynamicTrafficBatchPolicy
        CaptureDynamicTrafficBatchPolicy(
            DynamicTrafficBatchProgressionPolicyCheckpoint checkpoint) =>
        new(
            checkpoint.PolicyId,
            CaptureDynamicContract(checkpoint.Contract),
            Array.AsReadOnly(checkpoint.Approved
                .Select(item => new TaskRepositoryDynamicTrafficBatchApproved(
                    CaptureDynamicProposal(item.Proposal),
                    Array.AsReadOnly(item.Targets
                        .Select(CaptureCell)
                        .ToArray()),
                    Array.AsReadOnly(item.OriginalSegment
                        .Select(CaptureCell)
                        .ToArray())))
                .ToArray()),
            Array.AsReadOnly(checkpoint.PreEntry
                .Select(item =>
                    new TaskRepositoryDynamicTrafficBatchPreEntry(
                        item.RobotId,
                        Array.AsReadOnly(item.Cells
                            .Select(CaptureCell)
                            .ToArray()),
                        item.Direction.ToString()))
                .ToArray()),
            checkpoint.PendingEntryRobotId,
            checkpoint.PendingEntryDirection.ToString(),
            Array.AsReadOnly(
                checkpoint.RecoveryBypassRobotIds.ToArray()),
            checkpoint.RollbackApplied,
            checkpoint.LastLifecycleReason);

    private static TaskRepositoryCompositeDynamicTrafficBatchPolicy
        CaptureCompositeDynamicTrafficBatchPolicy(
            CompositeDynamicTrafficBatchProgressionPolicyCheckpoint
                checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(checkpoint.DomainProgressions);
        return new(
            checkpoint.PolicyId,
            Array.AsReadOnly(checkpoint.DomainProgressions
                .Select(CaptureDynamicTrafficBatchPolicy)
                .ToArray()));
    }

    private static TaskRepositoryDynamicTrafficBatchContract
        CaptureDynamicContract(
            DynamicTrafficBatchProgressionContractCheckpoint checkpoint) =>
        new(
            checkpoint.BatchId,
            checkpoint.Direction.ToString(),
            checkpoint.Revision,
            checkpoint.NextToken,
            checkpoint.LastCompletedToken,
            Array.AsReadOnly(checkpoint.Members
                .Select(member =>
                    new TaskRepositoryDynamicTrafficBatchMember(
                        member.RobotId,
                        CaptureCell(member.CurrentCell),
                        member.Order,
                        member.State.ToString(),
                        member.PositionVersion))
                .ToArray()),
            Array.AsReadOnly(checkpoint.Pending
                .Select(item =>
                    new TaskRepositoryDynamicTrafficBatchPending(
                        item.Token,
                        CaptureDynamicProposal(item.Proposal)))
                .ToArray()),
            checkpoint.PreserveDirectionWhileMultipleMembers,
            checkpoint.DeferDirectionFlipUntilEntryDrain,
            Array.AsReadOnly((checkpoint.EntryClaims ??
                    Array.Empty<DynamicTrafficBatchEntryClaimCheckpoint>())
                .Select(claim =>
                    new TaskRepositoryDynamicTrafficBatchEntryClaim(
                        claim.RobotId,
                        claim.Direction.ToString()))
                .ToArray()));

    private static TaskRepositoryDynamicTrafficBatchProposal
        CaptureDynamicProposal(
            DynamicTrafficBatchAdvanceProposal proposal) =>
        new(
            proposal.Token,
            proposal.RobotId,
            CaptureCell(proposal.FromCell),
            CaptureCell(proposal.ToCell),
            proposal.ProposedDirection.ToString(),
            proposal.IsExit,
            proposal.ContractRevision,
            proposal.ExpectedPositionVersion);

    private static TaskRepositoryDeadlockRecoveryCheckpoint
        CaptureDeadlockRecovery(
            DeadlockRecoveryCheckpoint checkpoint) =>
        new(
            checkpoint.RecoveryAttempts,
            checkpoint.RetreatCooldownUntilTick,
            checkpoint.DeadlockSinceTick,
            checkpoint.RetryNotBeforeTick,
            CaptureOptionalCell(
                checkpoint.PostRetreatBarrierCell),
            checkpoint.PostRetreatBarrierRobotId,
            checkpoint.PostRetreatBarrierCell is null
                ? 0
                : checkpoint.PostRetreatBarrierUntilTick,
            checkpoint.FurthestPathIndex,
            checkpoint.RetreatReentryCells?
                .Select(CaptureCell)
                .ToArray(),
            checkpoint.RetreatReentryUntilTick);

    private static GridPosition[]? RestoreOptionalCells(
        TaskRepositoryCell[]? cells) =>
        cells?
            .Select(RequireCell)
            .ToArray();

    private static TaskRepositoryCell? CaptureOptionalCell(
        GridPosition? cell) =>
        cell is { } value ? CaptureCell(value) : null;

    private static TaskRepositoryExecutionOutcome? CaptureOutcome(
        PathExecutionOutcome? outcome) =>
        outcome is null
            ? null
            : new TaskRepositoryExecutionOutcome(
                outcome.Kind.ToString(),
                CaptureOptionalCell(outcome.Cell),
                outcome.Reason,
                outcome.Sequence,
                outcome.Code,
                outcome.PathRevision,
                outcome.EventTick);

    private static TaskRepositoryManualDirectCheckpoint?
        CaptureManualDirect(WorldPosition? target) =>
        target is { } value
            ? new TaskRepositoryManualDirectCheckpoint(
                value.XMeters,
                value.YMeters)
            : null;

    private static TaskRepositoryManualForwardCheckpoint?
        CaptureManualForward(ManualForwardRunState? run) =>
        run is { } value
            ? new TaskRepositoryManualForwardCheckpoint(
                value.StepRow,
                value.StepColumn,
                value.Direction.X,
                value.Direction.Y,
                CaptureCell(value.EndCell),
                value.LookaheadMeters,
                value.IsHoldCommand,
                value.StopRequested,
                value.ReleaseRequested)
            : null;

    private static TaskRepositoryDeadlockRetreatCheckpoint?
        CaptureDeadlockRetreat(DeadlockRetreatState? retreat) =>
        retreat is { } value
            ? new TaskRepositoryDeadlockRetreatCheckpoint(
                CaptureCell(value.Target),
                CaptureOptionalCell(value.Step),
                value.RequiresReplan,
                value.SelectionReason)
            : null;

    private static WorldPosition? RestoreManualDirect(
        TaskRepositoryManualDirectCheckpoint? checkpoint) =>
        checkpoint is null
            ? null
            : new WorldPosition(
                checkpoint.XMeters,
                checkpoint.YMeters);

    private static ManualForwardRunState? RestoreManualForward(
        TaskRepositoryManualForwardCheckpoint? checkpoint)
    {
        if (checkpoint is null)
        {
            return null;
        }

        if (checkpoint.EndCell is null)
        {
            throw new InvalidDataException(
                "手动前进检查点缺少预约远端格。");
        }

        return new ManualForwardRunState(
            checkpoint.StepRow,
            checkpoint.StepColumn,
            (checkpoint.DirectionX, checkpoint.DirectionY),
            RequireCell(checkpoint.EndCell),
            checkpoint.LookaheadMeters,
            checkpoint.IsHoldCommand,
            checkpoint.StopRequested,
            checkpoint.ReleaseRequested);
    }

    private static DeadlockRetreatState? RestoreDeadlockRetreat(
        TaskRepositoryDeadlockRetreatCheckpoint? checkpoint)
    {
        if (checkpoint is null)
        {
            return null;
        }

        return new DeadlockRetreatState(
            RequireCell(checkpoint.TargetCell),
            checkpoint.StepCell is null
                ? null
                : RequireCell(checkpoint.StepCell),
            checkpoint.RequiresReplan,
            checkpoint.SelectionReason);
    }

    private static PathExecutionOutcome? RestoreOutcome(
        TaskRepositoryExecutionOutcome? outcome)
    {
        if (outcome is null)
        {
            return null;
        }

        if (!TryParseEnum(outcome.Kind, out PathExecutionOutcomeKind kind))
        {
            throw new InvalidDataException(
                "执行检查点包含未知结果分类。");
        }

        return new PathExecutionOutcome(
            kind,
            RestoreOptionalCell(outcome.Cell),
            outcome.Reason,
            outcome.Sequence,
            outcome.Code,
            outcome.PathRevision,
            outcome.EventTick);
    }

    private static TaskRepositoryRobotPhysicalCheckpoint CapturePhysical(
        RobotPhysicalCheckpoint physical,
        RobotDevicePortCheckpoint devicePort) =>
        new(
            physical.Pose.XMeters,
            physical.Pose.YMeters,
            physical.Pose.ThetaRadians,
            physical.ActiveMotion.ToString(),
            physical.HasPendingCommand,
            physical.CommandRemainingMeters,
            new TaskRepositoryLinearMotionCheckpoint(
                physical.LinearMotion.MaxSpeedMps,
                physical.LinearMotion.AccelerationMps2,
                physical.LinearMotion.SpeedMps,
                physical.LinearMotion.TraveledMeters,
                physical.LinearMotion.IsComplete),
            new TaskRepositoryRotationMotionCheckpoint(
                physical.Rotation.AngularSpeedDegPerSec,
                physical.Rotation.StartRadians,
                physical.Rotation.TargetRadians,
                physical.Rotation.RotatedRadians,
                physical.Rotation.CommandedRadians,
                physical.Rotation.SignedRotatedRadians,
                physical.Rotation.RemainingRadians,
                physical.Rotation.LastStepRadians),
            new TaskRepositoryCommandSlotCheckpoint(
                CaptureCommand(physical.CommandSlot.Current),
                physical.CommandSlot.CurrentSequence,
                physical.CommandSlot.NextSequence,
                physical.CommandSlot.OverwrittenCount),
            new TaskRepositoryDevicePortCheckpoint(
                devicePort.RobotId,
                devicePort.LastCommandStatus.ToString(),
                devicePort.LastCommandReason));

    private static RobotPhysicalCheckpoint? RestorePhysical(
        TaskRepositoryRobotPhysicalCheckpoint? checkpoint)
    {
        if (checkpoint is null)
        {
            return null;
        }

        ArgumentNullException.ThrowIfNull(checkpoint.LinearMotion);
        ArgumentNullException.ThrowIfNull(checkpoint.Rotation);
        ArgumentNullException.ThrowIfNull(checkpoint.CommandSlot);
        ArgumentNullException.ThrowIfNull(checkpoint.DevicePort);
        if (!TryParseEnum(
                checkpoint.ActiveMotion,
                out ActiveMotion activeMotion))
        {
            throw new InvalidDataException(
                "机器人物理检查点包含未知动作阶段。");
        }

        return new RobotPhysicalCheckpoint(
            new Pose2D(
                checkpoint.PoseXMeters,
                checkpoint.PoseYMeters,
                checkpoint.PoseThetaRadians),
            activeMotion,
            checkpoint.HasPendingCommand,
            checkpoint.CommandRemainingMeters,
            new LinearMotionCheckpoint(
                checkpoint.LinearMotion.MaxSpeedMps,
                checkpoint.LinearMotion.AccelerationMps2,
                checkpoint.LinearMotion.SpeedMps,
                checkpoint.LinearMotion.TraveledMeters,
                checkpoint.LinearMotion.IsComplete),
            new RotationMotionCheckpoint(
                checkpoint.Rotation.AngularSpeedDegPerSec,
                checkpoint.Rotation.StartRadians,
                checkpoint.Rotation.TargetRadians,
                checkpoint.Rotation.RotatedRadians,
                checkpoint.Rotation.CommandedRadians,
                checkpoint.Rotation.SignedRotatedRadians,
                checkpoint.Rotation.RemainingRadians,
                checkpoint.Rotation.LastStepRadians),
            new CommandSlotCheckpoint(
                RestoreCommand(checkpoint.CommandSlot.Current),
                checkpoint.CommandSlot.CurrentSequence,
                checkpoint.CommandSlot.NextSequence,
                checkpoint.CommandSlot.OverwrittenCount));
    }

    private static TaskRepositoryRobotCommandCheckpoint? CaptureCommand(
        RobotCommand? command) =>
        command switch
        {
            null => null,
            RobotCommand.Move move => new(
                nameof(RobotCommand.Move),
                move.DistanceMeters,
                null),
            RobotCommand.Turn turn => new(
                nameof(RobotCommand.Turn),
                null,
                turn.AngleDegrees),
            _ => throw new InvalidDataException(
                $"未知机器人命令类型 {command.GetType().Name}。"),
        };

    private static RobotDevicePortCheckpoint RestoreDevicePort(
        TaskRepositoryDevicePortCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        if (!TryParseEnum(
                checkpoint.LastCommandStatus,
                out DeviceCommandAcceptance status))
        {
            throw new InvalidDataException(
                "设备端口检查点包含未知最近命令状态。");
        }

        return new RobotDevicePortCheckpoint(
            checkpoint.RobotId,
            status,
            checkpoint.LastCommandReason);
    }

    private static GridPosition RequireCell(
        TaskRepositoryCell? cell) =>
        RestoreOptionalCell(cell)
        ?? throw new InvalidDataException(
            "执行检查点路径不得包含空格。");

    private static RobotCommand? RestoreCommand(
        TaskRepositoryRobotCommandCheckpoint? checkpoint)
    {
        if (checkpoint is null)
        {
            return null;
        }

        return checkpoint.Kind switch
        {
            nameof(RobotCommand.Move)
                when checkpoint.DistanceMeters is { } distance
                    && checkpoint.AngleDegrees is null =>
                new RobotCommand.Move(distance),
            nameof(RobotCommand.Turn)
                when checkpoint.AngleDegrees is { } angle
                    && checkpoint.DistanceMeters is null =>
                new RobotCommand.Turn(angle),
            _ => throw new InvalidDataException(
                "命令槽检查点的命令类型与参数不一致。"),
        };
    }

    private static GridPosition? RestoreOptionalCell(
        TaskRepositoryCell? cell)
    {
        if (cell is null)
        {
            return null;
        }

        if (cell.Row < 0 || cell.Column < 0)
        {
            throw new InvalidDataException(
                "执行检查点包含负格坐标。");
        }

        return new GridPosition(cell.Row, cell.Column);
    }

    private static bool TryParseEnum<TEnum>(
        string? value,
        out TEnum parsed)
        where TEnum : struct, Enum =>
        Enum.TryParse(value, false, out parsed)
        && Enum.IsDefined(parsed)
        && string.Equals(
            value,
            parsed.ToString(),
            StringComparison.Ordinal);
}
