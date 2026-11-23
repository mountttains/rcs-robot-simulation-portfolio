using RobotSim.Core.Map;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

/// <summary>
/// 课题 2（单机器人运动）的验收测试：速度/加速度推进、路径节点吸附、越节点截断。
/// </summary>
public class RobotMotionTests
{
    private static GridMap CreateMap() => new(30, 30, 0.55);

    private static Robot CreateRobot(GridPosition start, Heading heading) =>
        new("R1", CreateMap(), start, heading, maxSpeedMps: 1.5, accelerationMps2: 2.0);

    [Fact]
    public void Advance_AtMaxSpeed_MovesSpeedTimesDelta()
    {
        var start = new GridPosition(5, 5);
        var robot = CreateRobot(start, Heading.East);

        // 先用足够多步加速到上限，再测匀速位移。
        robot.TryMoveForward();
        for (int i = 0; i < 1000 && robot.State == RobotState.Moving; i++)
        {
            robot.Advance(0.05);
        }

        Assert.Equal(RobotState.Idle, robot.State);
        Assert.Equal(new GridPosition(5, 6), robot.Cell);
        Assert.Equal(0.0, robot.SpeedMps, 9);
    }

    [Fact]
    public void Advance_AcceleratesGradually_NotInstantly()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.TryMoveForward();

        double speedAfterFirstStep = robot.SpeedMps;
        robot.Advance(0.05);

        // v = 0 + 2.0 m/s² × 0.05s = 0.1 m/s，远小于 1.5 m/s 上限。
        Assert.Equal(0.1, robot.SpeedMps, 6);
        Assert.True(speedAfterFirstStep < 1.5);
    }

    [Fact]
    public void Advance_NeverExceedsMaxSpeed()
    {
        var robot = CreateRobot(new GridPosition(0, 0), Heading.East);
        robot.TryMoveForward();

        double maxObserved = 0.0;
        for (int i = 0; i < 200; i++)
        {
            robot.Advance(0.05);
            maxObserved = Math.Max(maxObserved, robot.SpeedMps);
        }

        Assert.True(maxObserved <= 1.5 + 1e-9, $"观测到速度 {maxObserved} 超过 1.5");
    }

    [Fact]
    public void Advance_SnapsExactlyToCellCenter_NoOvershoot()
    {
        var map = CreateMap();
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.TryMoveForward();

        for (int i = 0; i < 1000 && robot.State == RobotState.Moving; i++)
        {
            robot.Advance(0.05);
        }

        WorldPosition expected = map.GetCellCenter(new GridPosition(5, 6));
        Assert.Equal(expected.XMeters, robot.Position.XMeters, 9);
        Assert.Equal(expected.YMeters, robot.Position.YMeters, 9);
    }

    [Fact]
    public void Advance_LargeTimeStep_DoesNotSkipTargetCell()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.TryMoveForward();

        // 单步 10 秒远超 0.55m 所需时间，必须被截断在目标格中心。
        robot.Advance(10.0);

        Assert.Equal(new GridPosition(5, 6), robot.Cell);
        Assert.Equal(0.0, robot.SpeedMps, 9);
    }

    [Fact]
    public void Advance_WhenIdle_DoesNothing()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        WorldPosition before = robot.Position;

        bool reached = robot.Advance(0.05);

        Assert.False(reached);
        Assert.Equal(before, robot.Position);
        Assert.Equal(0.0, robot.SpeedMps);
    }

    [Fact]
    public void Advance_UpdatesHeadingToTravelDirection()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.West);
        robot.StartRoute(new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            new GridPosition(6, 6),
        });

        for (int i = 0; i < 2000 && robot.State == RobotState.Moving; i++)
        {
            robot.Advance(0.05);
        }

        Assert.Equal(RobotState.Idle, robot.State);
        Assert.Equal(Heading.South, robot.Heading);
        Assert.Equal(new GridPosition(6, 6), robot.Cell);
    }

    [Fact]
    public void Advance_RejectsNonPositiveDelta()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);

        Assert.Throws<ArgumentOutOfRangeException>(() => robot.Advance(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => robot.Advance(-0.05));
        Assert.Throws<ArgumentOutOfRangeException>(() => robot.Advance(double.NaN));
    }
}
