using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class PathExecutionStateTests
{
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
}
