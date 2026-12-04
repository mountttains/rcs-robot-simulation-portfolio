using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class PathExecutionStateTests
{
    [Fact]
    public void Goal_IsOwnedIndependentlyFromActivePathAndSurvivesPathClear()
    {
        var state = new PathExecutionState();
        var goal = new GridPosition(8, 12);

        state.AssignGoal(goal);
        state.Accept(new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 6),
        });

        Assert.Equal(goal, state.GoalCell);
        Assert.True(state.HasActivePath);

        state.Clear();

        Assert.Equal(goal, state.GoalCell);
        Assert.False(state.HasActivePath);

        state.ClearGoal();

        Assert.Null(state.GoalCell);
    }

    [Fact]
    public void Accept_CopiesRouteAndExposesReadOnlySnapshot()
    {
        var source = new List<GridPosition>
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        var state = new PathExecutionState();

        state.Accept(source);
        source[0] = new GridPosition(9, 9);
        source.Add(new GridPosition(5, 8));

        Assert.True(state.HasActivePath);
        Assert.NotNull(state.ActivePath);
        Assert.Equal(
            new[]
            {
                new GridPosition(5, 5),
                new GridPosition(5, 6),
                new GridPosition(5, 7),
            },
            state.ActivePath);
        Assert.Throws<NotSupportedException>(() =>
        {
            ((IList<GridPosition>)state.ActivePath!)[0] = new GridPosition(1, 1);
        });
    }

    [Fact]
    public void Clear_RemovesActivePath()
    {
        var state = new PathExecutionState();
        state.Accept(new[] { new GridPosition(1, 1), new GridPosition(1, 2) });
        state.AdvanceTo(1);

        state.Clear();

        Assert.False(state.HasActivePath);
        Assert.Null(state.ActivePath);
        Assert.Equal(0, state.PathIndex);
    }

    [Fact]
    public void Accept_RejectsEmptyRouteWithoutReplacingCurrentPath()
    {
        var state = new PathExecutionState();
        state.Accept(new[] { new GridPosition(2, 2) });

        Assert.Throws<ArgumentException>(() =>
        {
            state.Accept(Array.Empty<GridPosition>());
        });

        Assert.Equal(new[] { new GridPosition(2, 2) }, state.ActivePath);
    }

    [Fact]
    public void Cursor_AdvanceIsMonotonicAndRewindIsExplicit()
    {
        var state = new PathExecutionState();
        state.Accept(new[]
        {
            new GridPosition(2, 2),
            new GridPosition(2, 3),
            new GridPosition(2, 4),
        });

        state.AdvanceTo(2);
        Assert.Equal(2, state.PathIndex);
        Assert.Throws<ArgumentOutOfRangeException>(() => state.AdvanceTo(1));
        Assert.Equal(2, state.PathIndex);

        state.RewindTo(1);
        Assert.Equal(1, state.PathIndex);
        Assert.Throws<ArgumentOutOfRangeException>(() => state.RewindTo(2));
        Assert.Equal(1, state.PathIndex);
    }

    [Fact]
    public void SegmentLifecycle_TurnsThenMovesThenSettlesAtSegmentEnd()
    {
        var state = new PathExecutionState();
        state.Accept(new[]
        {
            new GridPosition(3, 3),
            new GridPosition(3, 4),
            new GridPosition(3, 5),
            new GridPosition(3, 6),
        });

        state.BeginSegment(2);
        state.MarkTurning();

        Assert.True(state.NeedsTurn);
        Assert.False(state.SegmentMoving);
        Assert.Equal(2, state.SegmentEndIndex);

        state.CompleteTurn();
        state.MarkMoving();

        Assert.False(state.NeedsTurn);
        Assert.True(state.SegmentMoving);

        state.CompleteSegment();

        Assert.Equal(2, state.PathIndex);
        Assert.False(state.NeedsTurn);
        Assert.False(state.SegmentMoving);
        Assert.Equal(0, state.SegmentEndIndex);
    }

    [Fact]
    public void SegmentPhase_AllowsGrantedDirectMoveAndRejectsInvalidTransitions()
    {
        var state = new PathExecutionState();
        state.Accept(new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            new GridPosition(6, 6),
        });

        state.BeginSegment(1);
        Assert.Equal(PathExecutionSegmentPhase.Granted, state.SegmentPhase);

        state.MarkMoving();
        Assert.Equal(PathExecutionSegmentPhase.Moving, state.SegmentPhase);
        Assert.Throws<InvalidOperationException>(() => state.BeginSegment(2));
        Assert.Throws<InvalidOperationException>(() => state.MarkTurning());

        state.CompleteSegment();
        Assert.Equal(PathExecutionSegmentPhase.Unrequested, state.SegmentPhase);

        state.BeginSegment(2);
        state.MarkTurning();
        Assert.Equal(PathExecutionSegmentPhase.Turning, state.SegmentPhase);
        Assert.Throws<InvalidOperationException>(() => state.CompleteSegment());
        Assert.Throws<InvalidOperationException>(() => state.MarkMoving());

        state.CompleteTurn();
        Assert.Equal(PathExecutionSegmentPhase.Granted, state.SegmentPhase);
        state.MarkMoving();
        Assert.Equal(PathExecutionSegmentPhase.Moving, state.SegmentPhase);
    }

    [Fact]
    public void WaitingAttribution_IsOwnedAndClearedByExecutionState()
    {
        var state = new PathExecutionState();

        state.RecordWaitingFor("R02");
        state.BeginWaiting(90);
        state.BeginWaiting(120);

        Assert.Equal("R02", state.WaitingForRobotId);
        Assert.Equal(90, state.WaitingSinceTick);

        state.ClearWaiting();

        Assert.Null(state.WaitingForRobotId);
        Assert.Equal(-1, state.WaitingSinceTick);
    }

    [Fact]
    public void BlockedCellTracking_ResetsOnlyWhenCellChangesAndCanBeCleared()
    {
        var state = new PathExecutionState();
        var firstCell = new GridPosition(4, 7);
        var secondCell = new GridPosition(4, 8);

        state.ObserveBlockedCell(firstCell, tick: 100);
        state.ObserveBlockedCell(firstCell, tick: 125);

        Assert.Equal(firstCell, state.BlockedCell);
        Assert.Equal(100, state.BlockedSinceTick);

        state.ObserveBlockedCell(secondCell, tick: 140);

        Assert.Equal(secondCell, state.BlockedCell);
        Assert.Equal(140, state.BlockedSinceTick);

        state.ClearBlockedCell();

        Assert.Null(state.BlockedCell);
        Assert.Equal(-1, state.BlockedSinceTick);
    }

    [Fact]
    public void ExecutionOutcome_IsPublishedAndClearedWhenANewPathIsAccepted()
    {
        var state = new PathExecutionState();
        var goal = new GridPosition(8, 8);

        state.Accept(new[] { new GridPosition(8, 7), goal });
        state.PublishArrival(goal);

        Assert.Equal(PathExecutionOutcomeKind.Arrived, state.LastOutcome?.Kind);
        Assert.Equal<GridPosition?>(goal, state.LastOutcome?.Cell);
        Assert.Equal(1, state.LastOutcome?.Sequence);

        state.Accept(new[] { new GridPosition(8, 7), new GridPosition(8, 6) });

        Assert.Null(state.LastOutcome);

        state.PublishCancellation("manual-stop", goal);

        Assert.Equal(PathExecutionOutcomeKind.Cancelled, state.LastOutcome?.Kind);
        Assert.Equal("manual-stop", state.LastOutcome?.Reason);
        Assert.Equal(2, state.LastOutcome?.Sequence);

        state.PublishFailure("EXEC_TEST_FAILED", "执行通道测试失败", goal);

        Assert.Equal(PathExecutionOutcomeKind.Failed, state.LastOutcome?.Kind);
        Assert.Equal("EXEC_TEST_FAILED", state.LastOutcome?.Code);
        Assert.Equal("执行通道测试失败", state.LastOutcome?.Reason);
        Assert.Equal(3, state.LastOutcome?.Sequence);

        state.ClearOutcome();

        Assert.Null(state.LastOutcome);
    }

    [Fact]
    public void ReservationShrink_CanBeMarkedAndReset()
    {
        var state = new PathExecutionState();

        Assert.False(state.ReservationShrunk);

        state.MarkReservationShrunk();
        Assert.True(state.ReservationShrunk);

        state.ResetReservationShrink();
        Assert.False(state.ReservationShrunk);
    }

    [Fact]
    public void ExecutionFailureBookkeeping_IsOwnedByExecutionState()
    {
        var state = new PathExecutionState();

        Assert.Equal(0, state.ExecutionRetryCount);
        Assert.Equal(PathFailureReason.None, state.LastFailure);
        Assert.Equal(0, state.ExecutionRetryNotBeforeTick);

        state.IncrementExecutionRetryCount();
        state.IncrementExecutionRetryCount();
        state.RecordFailureReason(PathFailureReason.EndpointBlocked);
        state.DeferExecutionRetryUntil(420);

        Assert.Equal(2, state.ExecutionRetryCount);
        Assert.Equal(PathFailureReason.EndpointBlocked, state.LastFailure);
        Assert.Equal(420, state.ExecutionRetryNotBeforeTick);

        state.ResetExecutionRetryCount();
        state.ClearExecutionRetryDeferral();

        Assert.Equal(0, state.ExecutionRetryCount);
        Assert.Equal(PathFailureReason.EndpointBlocked, state.LastFailure);
        Assert.Equal(0, state.ExecutionRetryNotBeforeTick);

        state.RecordFailureReason(PathFailureReason.Unreachable);
        Assert.Equal(PathFailureReason.Unreachable, state.LastFailure);
    }

    [Fact]
    public void EventDrivenReplanCooldown_IsOwnedAndCheckpointed()
    {
        var state = new PathExecutionState();

        Assert.True(state.CanEventReplan(10, 20));
        state.MarkEventReplan(10);
        Assert.False(state.CanEventReplan(20, 20));
        Assert.True(state.CanEventReplan(30, 20));
        Assert.True(state.CanEventReplan(30, 20, maxEventReplansPerGoal: 2));
        Assert.False(state.CanEventReplan(30, 20, maxEventReplansPerGoal: 1));
        Assert.Equal(10, state.LastEventReplanTick);
        Assert.Equal(1, state.EventReplanCount);

        PathExecutionCheckpoint checkpoint = state.CaptureCheckpoint();
        var restored = new PathExecutionState();
        restored.RestoreCheckpoint(checkpoint);

        Assert.Equal(10, restored.LastEventReplanTick);
        Assert.Equal(1, restored.EventReplanCount);
        Assert.False(restored.CanEventReplan(20, 20));
        Assert.True(restored.CanEventReplan(30, 20));

        restored.Clear();
        Assert.Equal(-1, restored.LastEventReplanTick);
        Assert.Equal(1, restored.EventReplanCount);
        Assert.True(restored.CanEventReplan(30, 20));

        restored.AssignGoal(new GridPosition(2, 2));
        Assert.Equal(0, restored.EventReplanCount);
        Assert.True(restored.CanEventReplan(
            31,
            20,
            maxEventReplansPerGoal: 1));
    }

    [Fact]
    public void ManualDirectTarget_IsOwnedAndClearedByExecutionState()
    {
        var state = new PathExecutionState();
        var target = new WorldPosition(4.25, 7.75);

        state.SetManualDirectTarget(target);

        Assert.Equal<WorldPosition?>(target, state.ManualDirectTarget);

        state.ClearManualDirectTarget();

        Assert.Null(state.ManualDirectTarget);
    }

    [Fact]
    public void ManualForwardRun_IsOwnedUpdatedAndClearedByExecutionState()
    {
        var state = new PathExecutionState();
        var run = new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (1.0, 0.0),
            EndCell: new GridPosition(4, 9),
            LookaheadMeters: 2.4);

        state.BeginManualForwardRun(run);
        Assert.Equal<ManualForwardRunState?>(run, state.ManualForwardRun);

        ManualForwardRunState updated = run with
        {
            EndCell = new GridPosition(4, 7),
            LookaheadMeters = 0.0,
        };
        state.UpdateManualForwardRun(updated);
        Assert.Equal<ManualForwardRunState?>(updated, state.ManualForwardRun);

        state.ClearManualForwardRun();
        Assert.Null(state.ManualForwardRun);
    }

    [Fact]
    public void DeadlockRetreat_IsOwnedAndClearedByExecutionState()
    {
        var state = new PathExecutionState();
        var retreat = new DeadlockRetreatState(
            Target: new GridPosition(3, 4),
            Step: new GridPosition(4, 4),
            RequiresReplan: true);

        state.BeginDeadlockRetreat(retreat);

        Assert.Equal<DeadlockRetreatState?>(retreat, state.DeadlockRetreat);

        state.ClearDeadlockRetreat();

        Assert.Null(state.DeadlockRetreat);
    }
}
