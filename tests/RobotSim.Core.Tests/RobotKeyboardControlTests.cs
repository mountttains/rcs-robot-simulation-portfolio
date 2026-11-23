using RobotSim.Core.Map;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 课题 3（键盘控制）的验收测试：前进/左转/右转、边界与障碍拒绝、朝向步进映射。
/// </summary>
public class RobotKeyboardControlTests
{
    private static GridMap CreateMap() => new(30, 30, 0.55);

    private static Robot CreateRobot(GridPosition start, Heading heading) =>
        new("R1", CreateMap(), start, heading, maxSpeedMps: 1.5, accelerationMps2: 2.0);

    [Theory]
    [InlineData(Heading.North, Heading.West)]
    [InlineData(Heading.West, Heading.South)]
    [InlineData(Heading.South, Heading.East)]
    [InlineData(Heading.East, Heading.North)]
    public void TurnLeft_RotatesNinetyDegreesCounterClockwise(Heading from, Heading expected)
    {
        Assert.Equal(expected, from.TurnLeft());
    }

    [Theory]
    [InlineData(Heading.North, Heading.East)]
    [InlineData(Heading.East, Heading.South)]
    [InlineData(Heading.South, Heading.West)]
    [InlineData(Heading.West, Heading.North)]
    public void TurnRight_RotatesNinetyDegreesClockwise(Heading from, Heading expected)
    {
        Assert.Equal(expected, from.TurnRight());
    }

    [Fact]
    public void FourTurns_ReturnToOriginalHeading()
    {
        Heading heading = Heading.North;
        for (int i = 0; i < 4; i++)
        {
            heading = heading.TurnRight();
        }

        Assert.Equal(Heading.North, heading);
    }

    [Theory]
    [InlineData(Heading.North, 5, 5, 4, 5)]
    [InlineData(Heading.South, 5, 5, 6, 5)]
    [InlineData(Heading.East, 5, 5, 5, 6)]
    [InlineData(Heading.West, 5, 5, 5, 4)]
    public void Step_ComputesNeighborCell(Heading heading, int row, int column, int expectedRow, int expectedColumn)
    {
        GridPosition next = heading.Step(new GridPosition(row, column));

        Assert.Equal(new GridPosition(expectedRow, expectedColumn), next);
    }

    [Fact]
    public void TurnLeft_WhenIdle_Succeeds()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.North);

        bool turned = robot.TryTurnLeft();

        Assert.True(turned);
        Assert.Equal(Heading.West, robot.Heading);
    }

    [Fact]
    public void TurnRight_WhenIdle_Succeeds()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.North);

        bool turned = robot.TryTurnRight();

        Assert.True(turned);
        Assert.Equal(Heading.East, robot.Heading);
    }

    [Fact]
    public void Turn_WhenMoving_IsRejected()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.TryMoveForward();
        Assert.Equal(RobotState.Moving, robot.State);

        Assert.False(robot.TryTurnLeft());
        Assert.False(robot.TryTurnRight());
        Assert.Equal(Heading.East, robot.Heading);
    }

    [Fact]
    public void MoveForward_StartsLegToNeighborCell()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);

        bool started = robot.TryMoveForward();

        Assert.True(started);
        Assert.Equal(RobotState.Moving, robot.State);
        Assert.Equal(new GridPosition(5, 6), robot.TargetCell);
    }

    [Fact]
    public void MoveForward_AtNorthEdge_IsBlockedAndPositionUnchanged()
    {
        var robot = CreateRobot(new GridPosition(0, 5), Heading.North);
        WorldPosition before = robot.Position;

        bool started = robot.TryMoveForward();

        Assert.False(started);
        Assert.Equal(RobotState.Blocked, robot.State);
        Assert.Equal(new GridPosition(0, 5), robot.Cell);
        Assert.Equal(before, robot.Position);
    }

    [Theory]
    [InlineData(0, Heading.North)]
    [InlineData(29, Heading.South)]
    public void MoveForward_AtVerticalEdge_IsRejected(int line, Heading heading)
    {
        var robot = CreateRobot(new GridPosition(line, 3), heading);

        Assert.False(robot.TryMoveForward());
        Assert.Equal(RobotState.Blocked, robot.State);
    }

    [Fact]
    public void MoveForward_AtHorizontalEdge_IsRejected()
    {
        var robotAtLeft = CreateRobot(new GridPosition(3, 0), Heading.West);
        var robotAtRight = CreateRobot(new GridPosition(3, 29), Heading.East);

        Assert.False(robotAtLeft.TryMoveForward());
        Assert.False(robotAtRight.TryMoveForward());
    }

    [Fact]
    public void ClearBlockedState_RestoresIdle()
    {
        var robot = CreateRobot(new GridPosition(0, 0), Heading.North);
        robot.TryMoveForward();
        Assert.Equal(RobotState.Blocked, robot.State);

        robot.ClearBlockedState();

        Assert.Equal(RobotState.Idle, robot.State);
    }

    [Fact]
    public void MoveForward_AfterClearBlocked_SucceedsWhenPathOpens()
    {
        var robot = CreateRobot(new GridPosition(0, 5), Heading.North);
        Assert.False(robot.TryMoveForward());

        robot.ClearBlockedState();
        robot.TryTurnRight();

        Assert.True(robot.TryMoveForward());
        Assert.Equal(RobotState.Moving, robot.State);
    }
}
