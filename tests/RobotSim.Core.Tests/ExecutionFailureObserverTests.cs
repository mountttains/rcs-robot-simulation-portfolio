using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ExecutionFailureObserverTests
{
    [Fact]
    public void Observe_ReportsRejectedOutcomeWhileRobotRemainsIdle()
    {
        var observer = new ExecutionFailureObserver();
        AgvSnapshot robot = CreateRobot(new PathExecutionOutcome(
            PathExecutionOutcomeKind.Rejected,
            new GridPosition(5, 5),
            "设备拒绝手动指令。",
            sequence: 1,
            code: "DEVICE_REJECTED"));

        ObservedExecutionFailure observed =
            Assert.Single(observer.Observe(new[] { robot }));

        Assert.Equal("R01", observed.RobotId);
        Assert.Equal(PathExecutionOutcomeKind.Rejected, observed.Outcome.Kind);
        Assert.Equal("DEVICE_REJECTED", observed.Outcome.Code);
        Assert.Equal(DispatchState.Idle, robot.State);
    }

    [Fact]
    public void Observe_ReportsOnlyNewerFailureSequences()
    {
        var observer = new ExecutionFailureObserver();
        AgvSnapshot first = CreateRobot(new PathExecutionOutcome(
            PathExecutionOutcomeKind.Failed,
            new GridPosition(5, 5),
            "设备超时。",
            sequence: 1,
            code: "DEVICE_TIMED_OUT"));

        Assert.Single(observer.Observe(new[] { first }));
        Assert.Empty(observer.Observe(new[] { first }));

        AgvSnapshot second = CreateRobot(new PathExecutionOutcome(
            PathExecutionOutcomeKind.Rejected,
            new GridPosition(5, 5),
            "设备拒绝手动指令。",
            sequence: 2,
            code: "DEVICE_REJECTED"));
        ObservedExecutionFailure observed =
            Assert.Single(observer.Observe(new[] { second }));

        Assert.Equal(2, observed.Outcome.Sequence);
        Assert.Equal("DEVICE_REJECTED", observed.Outcome.Code);
        Assert.Empty(observer.Observe(new[] { second }));
    }

    [Fact]
    public void Observe_IgnoresArrivalAndResetAllowsReusedSequenceAfterSceneRebuild()
    {
        var observer = new ExecutionFailureObserver();
        AgvSnapshot arrived = CreateRobot(new PathExecutionOutcome(
            PathExecutionOutcomeKind.Arrived,
            new GridPosition(5, 5),
            sequence: 1));
        AgvSnapshot failed = CreateRobot(new PathExecutionOutcome(
            PathExecutionOutcomeKind.Failed,
            new GridPosition(5, 5),
            "设备断开。",
            sequence: 2,
            code: "DEVICE_DISCONNECTED"));

        Assert.Empty(observer.Observe(new[] { arrived }));
        Assert.Single(observer.Observe(new[] { failed }));

        observer.Reset();
        AgvSnapshot rebuiltSceneRobot = CreateRobot(new PathExecutionOutcome(
            PathExecutionOutcomeKind.Failed,
            new GridPosition(5, 5),
            "设备断开。",
            sequence: 1,
            code: "DEVICE_DISCONNECTED"));

        Assert.Single(observer.Observe(new[] { rebuiltSceneRobot }));
    }

    private static AgvSnapshot CreateRobot(PathExecutionOutcome outcome) =>
        new(
            "R01",
            new Pose2D(1.0, 1.0, 0.0),
            DispatchState.Idle,
            new GridPosition(5, 5),
            SpeedMps: 0.0,
            GoalCell: null,
            WaitingForRobotId: null,
            RemainingPath: Array.Empty<GridPosition>(),
            ExecutionOutcome: outcome);
}
