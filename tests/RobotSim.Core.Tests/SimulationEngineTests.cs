using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 仿真引擎测试：命令队列、固定步长、快照一致性、运动参数重配置。
/// </summary>
public class SimulationEngineTests
{
    private static GridMap CreateMap() => new(30, 30, 0.55);

    private static SimulationEngine CreateEngine(GridPosition start = default, Heading heading = Heading.East)
    {
        var map = CreateMap();
        var robot = new Robot("R1", map, start, heading, maxSpeedMps: 1.5, accelerationMps2: 2.0);
        return new SimulationEngine(map, robot) { StepSeconds = 0.05 };
    }

    [Fact]
    public void Step_ExecutesQueuedCommandBeforeAdvancing()
    {
        var engine = CreateEngine(new GridPosition(5, 5));

        engine.Enqueue(new SimulationCommand.MoveForward());
        engine.Step();

        RobotSnapshot snapshot = engine.GetSnapshot().Robot;
        Assert.Equal(RobotState.Moving, snapshot.State);
        Assert.True(snapshot.SpeedMps > 0.0, "命令应先于运动执行，本 tick 即开始加速");
    }

    [Fact]
    public void Step_AdvancesTickAndSimulatedTime()
    {
        var engine = CreateEngine();
        engine.StepMany(4);

        SimulationSnapshot snapshot = engine.GetSnapshot();

        Assert.Equal(4, snapshot.TickCount);
        Assert.Equal(0.2, snapshot.SimulatedSeconds, 9);
    }

    [Fact]
    public void StepMany_RejectsNegativeSteps()
    {
        var engine = CreateEngine();

        Assert.Throws<ArgumentOutOfRangeException>(() => engine.StepMany(-1));
    }

    [Fact]
    public void TurnCommand_RotatesRobot()
    {
        var engine = CreateEngine(new GridPosition(5, 5), Heading.North);

        engine.Enqueue(new SimulationCommand.TurnRight());
        engine.Step();

        Assert.Equal(Heading.East, engine.GetSnapshot().Robot.Heading);
    }

    [Fact]
    public void StopCommand_ZeroesSpeed()
    {
        var engine = CreateEngine(new GridPosition(5, 5));
        engine.Enqueue(new SimulationCommand.MoveForward());
        engine.StepMany(5);

        engine.Enqueue(new SimulationCommand.Stop());
        engine.Step();

        RobotSnapshot snapshot = engine.GetSnapshot().Robot;
        Assert.Equal(0.0, snapshot.SpeedMps);
        Assert.Equal(RobotState.Idle, snapshot.State);
    }

    [Fact]
    public void FollowRoute_MovesThroughAllCellsInOrder()
    {
        var engine = CreateEngine(new GridPosition(5, 5));
        var route = new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            new GridPosition(5, 7),
            new GridPosition(6, 7),
        };

        engine.Enqueue(new SimulationCommand.FollowRoute(route));
        // 命令是在 Step 内部出队执行的，必须先走一步，机器人才会进入 Moving。
        engine.Step();
        for (int i = 0; i < 5000 && engine.GetSnapshot().Robot.State == RobotState.Moving; i++)
        {
            engine.Step();
        }

        RobotSnapshot snapshot = engine.GetSnapshot().Robot;
        Assert.Equal(RobotState.Idle, snapshot.State);
        Assert.Equal(new GridPosition(6, 7), snapshot.Cell);
    }

    [Fact]
    public void FollowRoute_RejectsNonContiguousRoute()
    {
        var engine = CreateEngine(new GridPosition(5, 5));
        var badRoute = new[]
        {
            new GridPosition(5, 5),
            new GridPosition(5, 8),
        };

        engine.Enqueue(new SimulationCommand.FollowRoute(badRoute));

        Assert.Throws<ArgumentException>(() => engine.Step());
    }

    [Fact]
    public void ConfigureMotion_ChangesSpeedAndAccelerationWithoutTeleport()
    {
        var engine = CreateEngine(new GridPosition(5, 5));
        GridPosition before = engine.GetSnapshot().Robot.Cell;

        engine.Enqueue(new SimulationCommand.ConfigureMotion(MaxSpeedMps: 3.0, AccelerationMps2: 5.0));
        engine.Step();

        RobotSnapshot snapshot = engine.GetSnapshot().Robot;
        Assert.Equal(3.0, snapshot.MaxSpeedMps);
        Assert.Equal(5.0, snapshot.AccelerationMps2);
        Assert.Equal(before, snapshot.Cell);
    }

    [Fact]
    public void ConfigureMotion_AppliesNextStep()
    {
        var engine = CreateEngine(new GridPosition(5, 5));
        engine.Enqueue(new SimulationCommand.ConfigureMotion(MaxSpeedMps: 3.0, AccelerationMps2: 5.0));
        engine.Step();

        engine.Enqueue(new SimulationCommand.MoveForward());
        engine.Step();

        // 首步 v = 5.0 × 0.05 = 0.25 m/s
        Assert.Equal(0.25, engine.GetSnapshot().Robot.SpeedMps, 6);
    }

    [Fact]
    public void GetSnapshot_ReturnsCopiedValues_NotLiveRobot()
    {
        var engine = CreateEngine(new GridPosition(5, 5));
        RobotSnapshot first = engine.GetSnapshot().Robot;

        engine.Enqueue(new SimulationCommand.TurnRight());
        engine.Step();

        // 快照是值拷贝：先前取到的不应被后续推进改写。
        Assert.Equal(Heading.East, first.Heading);
        Assert.Equal(Heading.South, engine.GetSnapshot().Robot.Heading);
    }

    [Fact]
    public void Enqueue_RejectsNull()
    {
        var engine = CreateEngine();

        Assert.Throws<ArgumentNullException>(() => engine.Enqueue(null!));
    }
}
