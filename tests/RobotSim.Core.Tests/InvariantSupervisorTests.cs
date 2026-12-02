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

        InvariantViolation violation = Assert.Single(
            new InvariantSupervisor().Check(snapshot));

        Assert.Equal(InvariantSupervisor.SameCellConflictCode, violation.Code);
        Assert.Equal(7, violation.TickCount);
        Assert.Equal(0.35, violation.SimulatedSeconds, precision: 9);
        Assert.Equal(new[] { "R01", "R02" }, violation.RobotIds);
        Assert.Contains("(3, 4)", violation.Message);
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
    public void LocalRobotFailure_IsNotUpgradedBySupervisor()
    {
        FleetSnapshot snapshot = CreateSnapshot(
            CreateRobot(
                "R01",
                new GridPosition(1, 1),
                DispatchState.DeadlockRecoveryFailed),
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
        IReadOnlyList<GridPosition>? reservedCells = null) =>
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
            ReservedPath: reservedCells ?? new[] { cell });
}
