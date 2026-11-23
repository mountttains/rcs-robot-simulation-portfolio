using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 运动参数在线调整（课题 2「速度、加速度可调」的引擎侧验收）。
/// 重点是调整参数不能破坏正在进行中的路线。
/// </summary>
public class MotionConfigurationTests
{
    private static GridMap CreateMap() => new(30, 30, 0.55);

    private static Robot CreateRobot(GridPosition start, Heading heading) =>
        new("R1", CreateMap(), start, heading, maxSpeedMps: 1.5, accelerationMps2: 2.0);

    [Fact]
    public void ConfigureMotion_UpdatesBothParameters()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);

        robot.ConfigureMotion(maxSpeedMps: 3.0, accelerationMps2: 5.0);

        Assert.Equal(3.0, robot.MaxSpeedMps);
        Assert.Equal(5.0, robot.AccelerationMps2);
    }

    [Fact]
    public void ConfigureMotion_KeepsRouteInProgress()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.StartRoute(new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            new GridPosition(5, 7),
            new GridPosition(5, 8),
        });

        robot.Advance(0.05);
        Assert.Equal(RobotState.Moving, robot.State);

        robot.ConfigureMotion(maxSpeedMps: 3.0, accelerationMps2: 5.0);

        // 关键断言：仍在移动、仍保有后续格子，路线没有被丢弃。
        Assert.Equal(RobotState.Moving, robot.State);
        Assert.True(robot.HasPendingRouteCells, "改参数不应丢弃剩余路线");
    }

    [Fact]
    public void ConfigureMotion_DoesNotTeleport()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.StartRoute(new[] { new GridPosition(5, 5), new GridPosition(5, 6) });
        robot.Advance(0.05);

        WorldPosition before = robot.Position;
        robot.ConfigureMotion(maxSpeedMps: 4.0, accelerationMps2: 8.0);

        Assert.Equal(before, robot.Position);
    }

    [Fact]
    public void ConfigureMotion_LoweringMaxSpeedClampsCurrentSpeed()
    {
        var robot = CreateRobot(new GridPosition(0, 0), Heading.East);
        robot.StartRoute(new[] { new GridPosition(0, 0), new GridPosition(0, 1) });

        // 先加速到接近上限
        for (int i = 0; i < 10; i++)
        {
            robot.Advance(0.05);
        }

        Assert.True(robot.SpeedMps > 0.5);
        robot.ConfigureMotion(maxSpeedMps: 0.3, accelerationMps2: 2.0);

        // 速度必须立即收敛到新上限，否则下一 tick 会先超速再回落。
        Assert.True(robot.SpeedMps <= 0.3 + 1e-9, $"速度 {robot.SpeedMps} 超过新上限 0.3");
    }

    [Fact]
    public void ConfigureMotion_NewAccelerationAffectsSpeedGain()
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);
        robot.ConfigureMotion(maxSpeedMps: 5.0, accelerationMps2: 10.0);
        robot.TryMoveForward();

        robot.Advance(0.05);

        // v = 10.0 × 0.05 = 0.5 m/s
        Assert.Equal(0.5, robot.SpeedMps, 6);
    }

    [Theory]
    [InlineData(0.0, 2.0)]
    [InlineData(-1.0, 2.0)]
    [InlineData(double.NaN, 2.0)]
    [InlineData(1.5, 0.0)]
    [InlineData(1.5, -1.0)]
    [InlineData(1.5, double.PositiveInfinity)]
    public void ConfigureMotion_RejectsInvalidValues(double maxSpeed, double acceleration)
    {
        var robot = CreateRobot(new GridPosition(5, 5), Heading.East);

        Assert.Throws<ArgumentOutOfRangeException>(() => robot.ConfigureMotion(maxSpeed, acceleration));
    }

    [Fact]
    public void Engine_ConfigureMotionThroughCommand_KeepsRoute()
    {
        var map = CreateMap();
        var robot = new Robot("R1", map, new GridPosition(5, 5), Heading.East, 1.5, 2.0);
        var engine = new SimulationEngine(map, robot) { StepSeconds = 0.05 };

        engine.Enqueue(new SimulationCommand.FollowRoute(new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            new GridPosition(5, 7),
            new GridPosition(5, 8),
        }));
        engine.Step();
        engine.StepMany(3);

        engine.Enqueue(new SimulationCommand.ConfigureMotion(MaxSpeedMps: 3.0, AccelerationMps2: 5.0));
        engine.Step();

        // 继续跑，机器人必须仍然抵达路线终点，证明路线未被参数调整打断。
        for (int i = 0; i < 5000 && engine.GetSnapshot().Robot.State == RobotState.Moving; i++)
        {
            engine.Step();
        }

        Assert.Equal(RobotState.Idle, engine.GetSnapshot().Robot.State);
        Assert.Equal(new GridPosition(5, 8), engine.GetSnapshot().Robot.Cell);
    }
}
