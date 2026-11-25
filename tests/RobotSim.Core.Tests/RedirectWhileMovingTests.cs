using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 在途改目的地。这是自动模式下最常见的人机交互，也是最容易把「四邻接」破坏掉的场景。
/// </summary>
public sealed class RedirectWhileMovingTests
{
    private static SimulationEngine CreateEngine(GridMap map, GridPosition start, Heading heading) =>
        new(map, new Robot("R01", map, start, heading, RobotDefaults.MaxSpeedMps, 2.0))
        {
            StepSeconds = RobotDefaults.SimulationStepSeconds,
        };

    /// <summary>
    /// 断言机器人任意时刻都落在「行中心线」或「列中心线」上。
    /// </summary>
    /// <remarks>
    /// 这是四邻接的几何充要条件：只有沿单轴运动时，另一个轴才始终对齐格中心。
    /// 一旦两个轴都偏离格中心，就说明发生了斜穿——机器人正沿对角线穿越格子。
    /// 容差取格边长的千分之一，足以吸收浮点累加误差。
    /// </remarks>
    private static void AssertAlwaysOnGridAxis(GridMap map, WorldPosition position, int step)
    {
        double cell = map.CellSizeMeters;
        double tolerance = cell * 1e-3;

        double fracX = (position.XMeters / cell) - 0.5;
        double fracY = (position.YMeters / cell) - 0.5;

        double distXToCenter = Math.Abs(fracX - Math.Round(fracX)) * cell;
        double distYToCenter = Math.Abs(fracY - Math.Round(fracY)) * cell;

        bool onHorizontalLine = distYToCenter <= tolerance;
        bool onVerticalLine = distXToCenter <= tolerance;

        Assert.True(
            onHorizontalLine || onVerticalLine,
            $"第 {step} 步发生斜穿：位置 ({position.XMeters:0.0000}, {position.YMeters:0.0000})，"
            + $"距列中心线 {distXToCenter:0.0000} m、距行中心线 {distYToCenter:0.0000} m，两者同时偏离。");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3)]
    [InlineData(7)]
    [InlineData(15)]
    [InlineData(25)]
    public void 在途改目的地不会斜穿格子(int stepsBeforeRedirect)
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var start = new GridPosition(20, 15);

        SimulationEngine engine = CreateEngine(map, start, Heading.North);

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));
        for (int i = 0; i < stepsBeforeRedirect; i++)
        {
            engine.Step();
            AssertAlwaysOnGridAxis(map, engine.GetSnapshot().Robot.Position, i);
        }

        // 中途改到一个方向完全不同的目的地：旧目标在正北，新目标在东南。
        var newGoal = new GridPosition(25, 20);
        engine.Enqueue(new SimulationCommand.NavigateTo(newGoal));

        for (int i = 0; i < 800; i++)
        {
            engine.Step();

            SimulationSnapshot snapshot = engine.GetSnapshot();
            AssertAlwaysOnGridAxis(map, snapshot.Robot.Position, stepsBeforeRedirect + i);

            Assert.False(map.IsObstacle(snapshot.Robot.Cell));

            if (snapshot.Robot.State == RobotState.Idle && i > 5)
            {
                break;
            }
        }

        Assert.Equal(newGoal, engine.GetSnapshot().Robot.Cell);
        Assert.Equal(RobotState.Idle, engine.GetSnapshot().Robot.State);
    }

    [Fact]
    public void 在途改目的地不会闪回空闲状态()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        SimulationEngine engine = CreateEngine(map, new GridPosition(20, 15), Heading.North);

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));

        // 先跑几步进入移动中。
        for (int i = 0; i < 5; i++) { engine.Step(); }
        Assert.Equal(RobotState.Moving, engine.GetSnapshot().Robot.State);

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(25, 20)));
        engine.Step();

        // 改目的地之后必须仍是移动中。若这里变成 Idle，界面会在自动运行中途闪一帧「空闲」。
        Assert.Equal(RobotState.Moving, engine.GetSnapshot().Robot.State);
    }

    [Fact]
    public void 在途改到已到达的当前格会正常停下()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        SimulationEngine engine = CreateEngine(map, new GridPosition(20, 15), Heading.North);

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));
        for (int i = 0; i < 5; i++) { engine.Step(); }

        // 把目的地设成当前在途目标格：机器人应当走完这一腿就停。
        GridPosition inFlight = engine.Robot.TargetCell!.Value;
        engine.Enqueue(new SimulationCommand.NavigateTo(inFlight));

        for (int i = 0; i < 400; i++)
        {
            engine.Step();
            AssertAlwaysOnGridAxis(map, engine.GetSnapshot().Robot.Position, i);

            if (engine.GetSnapshot().Robot.State == RobotState.Idle && i > 5) { break; }
        }

        SimulationSnapshot final = engine.GetSnapshot();
        Assert.Equal(RobotState.Idle, final.Robot.State);
        Assert.Equal(inFlight, final.Robot.Cell);
    }
}
