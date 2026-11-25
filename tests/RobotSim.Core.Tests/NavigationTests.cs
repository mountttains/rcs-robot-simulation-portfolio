using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 课题 6 验收：手动设目的地 → 规划路径 → 沿路径移动 → 到达后回到 Idle。
/// 设计方案 6.3/6.4 节的判据在这里逐条落到测试上。
/// </summary>
public sealed class NavigationTests
{
    private static SimulationEngine CreateEngine(GridMap map, GridPosition start)
    {
        var robot = new Robot(
            "R01",
            map,
            start,
            Heading.North,
            RobotDefaults.MaxSpeedMps,
            accelerationMps2: 2.0);

        return new SimulationEngine(map, robot) { StepSeconds = RobotDefaults.SimulationStepSeconds };
    }

    /// <summary>推进到机器人不再移动或达到步数上限，返回实际推进的步数。</summary>
    private static int RunUntilIdle(SimulationEngine engine, int maxSteps = 20000)
    {
        int steps = 0;
        while (steps < maxSteps)
        {
            SimulationSnapshot snapshot = engine.GetSnapshot();
            if (snapshot.Robot.State == RobotState.Idle && steps > 0)
            {
                return steps;
            }

            engine.Step();
            steps++;
        }

        return steps;
    }

    [Fact]
    public void 前往目的地会规划并最终到达()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var start = new GridPosition(2, 2);
        var goal = new GridPosition(6, 8);

        SimulationEngine engine = CreateEngine(map, start);
        engine.Enqueue(new SimulationCommand.NavigateTo(goal));

        engine.Step();

        // 第一步就应当完成规划并开始动。LastPath 是 UI 绘制路径的来源。
        PathResult? path = engine.LastPath;
        Assert.NotNull(path);
        Assert.True(path.Success, "规划应当成功：" + path);

        RunUntilIdle(engine);

        SimulationSnapshot final = engine.GetSnapshot();
        Assert.Equal(goal, final.Robot.Cell);
        Assert.Equal(RobotState.Idle, final.Robot.State);
    }

    [Fact]
    public void 前往障碍格不移动且保留失败原因()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var start = new GridPosition(5, 5);

        SimulationEngine engine = CreateEngine(map, start);

        // 墙在第 15 行，第 3 列是障碍。
        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(15, 3)));
        engine.Step();

        Assert.Equal(PathFailureReason.EndpointBlocked, engine.LastNavigationFailure);
        Assert.NotNull(engine.LastPath);
        Assert.False(engine.LastPath!.Success);

        SimulationSnapshot snapshot = engine.GetSnapshot();
        Assert.Equal(start, snapshot.Robot.Cell);
        Assert.Equal(RobotState.Idle, snapshot.Robot.State);
    }

    [Fact]
    public void 前往越界格给出越界原因()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        SimulationEngine engine = CreateEngine(map, new GridPosition(5, 5));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(99, 99)));
        engine.Step();

        Assert.Equal(PathFailureReason.OutOfBounds, engine.LastNavigationFailure);
    }

    [Fact]
    public void 不可达目的地不移动且原因明确()
    {
        var obstacles = new List<GridPosition>();
        for (int row = 0; row < PathfindingTestMaps.Rows; row++)
        {
            obstacles.Add(new GridPosition(row, 15));
        }

        var map = new GridMap(
            PathfindingTestMaps.Rows,
            PathfindingTestMaps.Columns,
            PathfindingTestMaps.CellSizeMeters,
            obstacles);

        var start = new GridPosition(5, 5);
        SimulationEngine engine = CreateEngine(map, start);

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 25)));
        engine.Step();

        Assert.Equal(PathFailureReason.Unreachable, engine.LastNavigationFailure);
        Assert.Equal(start, engine.GetSnapshot().Robot.Cell);
    }

    [Fact]
    public void 绕行墙体后到达对侧()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var start = new GridPosition(5, 15);
        var goal = new GridPosition(25, 15);

        SimulationEngine engine = CreateEngine(map, start);
        engine.Enqueue(new SimulationCommand.NavigateTo(goal));
        engine.Step();

        RunUntilIdle(engine);

        Assert.Equal(goal, engine.GetSnapshot().Robot.Cell);

        // 路径必须经过缺口格：这是「绕行而不是穿墙」的直接证据。
        Assert.NotNull(engine.LastPath);
        Assert.Contains(new GridPosition(15, 9), engine.LastPath!.Cells);
    }

    [Fact]
    public void 沿路径执行期间每一步都不落在障碍上()
    {
        GridMap map = PathfindingTestMaps.CreateNarrowCorridor();
        var start = new GridPosition(2, 2);
        var goal = new GridPosition(PathfindingTestMaps.Rows - 3, PathfindingTestMaps.Columns - 3);

        SimulationEngine engine = CreateEngine(map, start);
        engine.Enqueue(new SimulationCommand.NavigateTo(goal));

        for (int step = 0; step < 20000; step++)
        {
            engine.Step();

            SimulationSnapshot snapshot = engine.GetSnapshot();
            GridPosition cell = snapshot.Robot.Cell;
            Assert.False(map.IsObstacle(cell), $"第 {step} 步机器人进入了障碍格 {cell}。");

            if (snapshot.Robot.State == RobotState.Idle && step > 5)
            {
                break;
            }
        }

        Assert.Equal(goal, engine.GetSnapshot().Robot.Cell);
    }

    [Fact]
    public void 已在目的地时导航立即成功且不移动()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var cell = new GridPosition(10, 10);

        SimulationEngine engine = CreateEngine(map, cell);
        engine.Enqueue(new SimulationCommand.NavigateTo(cell));
        engine.Step();

        Assert.NotNull(engine.LastPath);
        Assert.True(engine.LastPath!.Success);
        Assert.Equal(0, engine.LastPath.Cost);

        SimulationSnapshot snapshot = engine.GetSnapshot();
        Assert.Equal(cell, snapshot.Robot.Cell);
        Assert.Equal(RobotState.Idle, snapshot.Robot.State);
    }

    [Fact]
    public void 拒绝穿越障碍的路线()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var robot = new Robot(
            "R01",
            map,
            new GridPosition(14, 3),
            Heading.North,
            RobotDefaults.MaxSpeedMps,
            accelerationMps2: 2.0);

        // 第 15 行除第 9 列外全是障碍，直接朝南下去必然穿过障碍格。
        var blockedRoute = new[]
        {
            new GridPosition(14, 3),
            new GridPosition(15, 3),
            new GridPosition(16, 3),
        };

        bool accepted = robot.StartRoute(blockedRoute);

        Assert.False(accepted);
        Assert.Equal(new GridPosition(14, 3), robot.Cell);
        Assert.Equal(RobotState.Idle, robot.State);
    }
}
