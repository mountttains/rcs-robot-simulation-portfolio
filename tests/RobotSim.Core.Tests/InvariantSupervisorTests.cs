using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class InvariantSupervisorTests
{
    [Fact]
    public void UniqueCellsAndIds_AreAcceptedWithoutChangingSnapshot()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)),
            CreateRobot("R02", new GridPosition(1, 2)));
        var supervisor = new InvariantSupervisor();

        IReadOnlyList<InvariantViolation> violations = supervisor.Check(snapshot);

        Assert.Empty(violations);
        Assert.Equal(2, snapshot.Robots.Count);
        Assert.Equal(new GridPosition(1, 1), snapshot.Robots[0].Cell);
        Assert.Equal(new GridPosition(1, 2), snapshot.Robots[1].Cell);
    }

    [Fact]
    public void SameCellConflict_IsReportedAsSystemInvariantViolation()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R02", new GridPosition(3, 4)),
            CreateRobot("R01", new GridPosition(3, 4)));

        IReadOnlyList<InvariantViolation> violations =
            new InvariantSupervisor().Check(snapshot);

        InvariantViolation cellConflict = Assert.Single(
            violations,
            violation => violation.Code == InvariantSupervisor.SameCellConflictCode);
        Assert.Equal(7, cellConflict.TickCount);
        Assert.Equal(0.35, cellConflict.SimulatedSeconds, precision: 9);
        Assert.Equal(new[] { "R01", "R02" }, cellConflict.RobotIds);
        Assert.Contains("(3, 4)", cellConflict.Message);
        Assert.Contains(
            violations,
            violation =>
                violation.Code == InvariantSupervisor.ReservedCellOwnershipCode);
    }

    [Fact]
    public void DuplicateRobotId_IsReportedIndependentlyFromCellConflict()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)),
            CreateRobot("R01", new GridPosition(1, 2)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(snapshot));

        Assert.Equal(InvariantSupervisor.DuplicateRobotIdCode, violation.Code);
        Assert.Equal(new[] { "R01", "R01" }, violation.RobotIds);
    }

    [Fact]
    public void RobotOutsideItsReservedCells_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot(
                "R01",
                new GridPosition(1, 1),
                reservedCells: new[] { new GridPosition(1, 2) }));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(snapshot));

        Assert.Equal(InvariantSupervisor.CurrentCellReservationCode, violation.Code);
        Assert.Equal(new[] { "R01" }, violation.RobotIds);
        Assert.Contains("(1, 1)", violation.Message);
        Assert.Contains("(1, 2)", violation.Message);
    }

    [Fact]
    public void ReservedCellOwnedByMultipleRobots_IsReported()
    {
        var sharedFutureCell = new GridPosition(1, 2);
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot(
                "R01",
                new GridPosition(1, 1),
                reservedCells: new[] { new GridPosition(1, 1), sharedFutureCell }),
            CreateRobot(
                "R02",
                new GridPosition(2, 1),
                reservedCells: new[] { new GridPosition(2, 1), sharedFutureCell }));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(snapshot));

        Assert.Equal(
            InvariantSupervisor.ReservedCellOwnershipCode,
            violation.Code);
        Assert.Equal(new[] { "R01", "R02" }, violation.RobotIds);
        Assert.Contains("(1, 2)", violation.Message);
    }

    [Fact]
    public void RepeatedCellWithinOneRobotReservation_IsNotMultiOwner()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot(
                "R01",
                new GridPosition(1, 1),
                reservedCells: new[]
                {
                    new GridPosition(1, 1),
                    new GridPosition(1, 1),
                    new GridPosition(1, 2),
                }));

        Assert.Empty(new InvariantSupervisor().Check(snapshot));
    }

    [Fact]
    public void ActiveTaskReferencingMissingRobot_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToPickup",
                        IsTerminal: false,
                        AssignedRobotId: "R99"),
                }));

        Assert.Equal(InvariantSupervisor.TaskRobotExistsCode, violation.Code);
        Assert.Equal(new[] { "R99" }, violation.RobotIds);
        Assert.Contains("T0001", violation.Message);
    }

    [Fact]
    public void MultipleActiveTasksBoundToSameRobot_AreReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0002",
                        "ToDrop",
                        IsTerminal: false,
                        AssignedRobotId: "R01"),
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToPickup",
                        IsTerminal: false,
                        AssignedRobotId: "R01"),
                }));

        Assert.Equal(InvariantSupervisor.TaskRobotUniqueCode, violation.Code);
        Assert.Equal(new[] { "R01" }, violation.RobotIds);
        Assert.Contains("T0001, T0002", violation.Message);
    }

    [Fact]
    public void TerminalTaskWithHistoricalMissingRobot_IsIgnored()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        Assert.Empty(new InvariantSupervisor().Check(
            snapshot,
            new[]
            {
                new SimulationTaskBindingSnapshot(
                    "T0001",
                    "Completed",
                    IsTerminal: true,
                    AssignedRobotId: "R99"),
            }));
    }

    [Fact]
    public void TaskEventAfterSnapshotTime_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToPickup",
                        IsTerminal: false,
                        AssignedRobotId: "R01"),
                },
                new[]
                {
                    new SimulationTaskEventSnapshot(
                        Sequence: 1,
                        TickCount: 8,
                        SimulatedSeconds: 0.4,
                        TaskId: "T0001",
                        ToState: "ToPickup",
                        IsTerminalState: false),
                }));

        Assert.Equal(InvariantSupervisor.TaskEventTimeCode, violation.Code);
        Assert.Contains("T0001", violation.Message);
    }

    [Fact]
    public void EventAfterTaskTerminalState_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "Completed",
                        IsTerminal: true,
                        AssignedRobotId: "R01"),
                },
                new[]
                {
                    new SimulationTaskEventSnapshot(
                        Sequence: 1,
                        TickCount: 3,
                        SimulatedSeconds: 0.15,
                        TaskId: "T0001",
                        ToState: "Completed",
                        IsTerminalState: true),
                    new SimulationTaskEventSnapshot(
                        Sequence: 2,
                        TickCount: 4,
                        SimulatedSeconds: 0.2,
                        TaskId: "T0001",
                        ToState: "Completed",
                        IsTerminalState: true),
                }));

        Assert.Equal(
            InvariantSupervisor.TaskEventTerminalTailCode,
            violation.Code);
        Assert.Contains("1 条后续事件", violation.Message);
    }

    [Fact]
    public void LastTaskEventStateMismatch_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToPickup",
                        IsTerminal: false,
                        AssignedRobotId: "R01"),
                },
                new[]
                {
                    new SimulationTaskEventSnapshot(
                        Sequence: 1,
                        TickCount: 3,
                        SimulatedSeconds: 0.15,
                        TaskId: "T0001",
                        ToState: "ToDrop",
                        IsTerminalState: false),
                }));

        Assert.Equal(InvariantSupervisor.TaskEventStateCode, violation.Code);
        Assert.Contains("ToPickup", violation.Message);
        Assert.Contains("ToDrop", violation.Message);
    }

    [Fact]
    public void UnassignedStageWithRobotBinding_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "AwaitingReassignment",
                        IsTerminal: false,
                        AssignedRobotId: "R01"),
                }));

        Assert.Equal(InvariantSupervisor.TaskStageBindingCode, violation.Code);
        Assert.Contains("AwaitingReassignment", violation.Message);
    }

    [Fact]
    public void AssignedStageWithoutRobotBinding_IsReported()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot("R01", new GridPosition(1, 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(
                snapshot,
                new[]
                {
                    new SimulationTaskBindingSnapshot(
                        "T0001",
                        "ToDrop",
                        IsTerminal: false,
                        AssignedRobotId: null),
                }));

        Assert.Equal(InvariantSupervisor.TaskStageBindingCode, violation.Code);
        Assert.Contains("ToDrop", violation.Message);
    }

    [Fact]
    public void ManualDirectTargetMustMatchDispatchState()
    {
        FleetSnapshot missingTarget = CreateSnapshot(
            CreateRobot(
                "R01",
                new GridPosition(1, 1),
                DispatchState.ManualDirect));
        Assert.Contains(
            new InvariantSupervisor().Check(missingTarget),
            violation =>
                violation.Code ==
                InvariantSupervisor.DispatchExecutionConsistencyCode);

        FleetSnapshot staleTarget = CreateSnapshot(
            CreateRobot(
                "R02",
                new GridPosition(1, 2),
                DispatchState.Idle,
                manualDirectTarget: new WorldPosition(0.75, 0.75)));
        Assert.Contains(
            new InvariantSupervisor().Check(staleTarget),
            violation =>
                violation.Code ==
                InvariantSupervisor.DispatchExecutionConsistencyCode);
    }

    [Fact]
    public void ArrivedStateRequiresMatchingExecutionOutcome()
    {
        var cell = new GridPosition(1, 1);
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot(
                "R01",
                cell,
                DispatchState.Arrived,
                executionOutcome: new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Arrived,
                    new GridPosition(1, 2),
                    sequence: 1)));

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(snapshot));

        Assert.Equal(
            InvariantSupervisor.DispatchExecutionConsistencyCode,
            violation.Code);
        Assert.Contains("R01", violation.Message);
    }

    [Fact]
    public void LocalRobotFailure_IsNotUpgradedBySupervisor()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot(
                "R01",
                new GridPosition(1, 1),
                DispatchState.DeadlockRecoveryFailed,
                executionOutcome: new PathExecutionOutcome(
                    PathExecutionOutcomeKind.Failed,
                    new GridPosition(1, 1),
                    "死锁恢复失败",
                    sequence: 1,
                    code: "DEADLOCK_RECOVERY_FAILED")),
            CreateRobot("R02", new GridPosition(1, 2)));

        Assert.Empty(new InvariantSupervisor().Check(snapshot));
    }

    private static FleetSnapshot CreateSnapshot(params AgvSnapshot[] robots) =>
        new(
            Array.AsReadOnly(robots),
            TickCount: 7,
            SimulatedSeconds: 0.35,
            DeadlockCycle: Array.Empty<string>());

    private static AgvSnapshot CreateRobot(
        string id,
        GridPosition cell,
        DispatchState state = DispatchState.Idle,
        IReadOnlyList<GridPosition>? reservedCells = null,
        WorldPosition? manualDirectTarget = null,
        PathExecutionOutcome? executionOutcome = null) =>
        new(
            id,
            new Pose2D(
                (cell.Column + 0.5) * 0.5,
                (cell.Row + 0.5) * 0.5,
                0.0),
            state,
            cell,
            SpeedMps: 0.0,
            GoalCell: null,
            WaitingForRobotId: null,
            RemainingPath: Array.Empty<GridPosition>(),
            ReservedPath: reservedCells ?? new[] { cell },
            ManualDirectTarget: manualDirectTarget,
            ExecutionOutcome: executionOutcome);
}
