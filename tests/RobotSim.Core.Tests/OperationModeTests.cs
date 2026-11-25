using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

/// <summary>
/// 运行模式验收：MANUAL / AUTO 必须如实反映「谁在驱动运动」。
/// 设计方案 7.2 节要求顶部全局条区分模式，否则接入寻路后无法解释「按了为什么不动」。
/// </summary>
public sealed class OperationModeTests
{
    private static SimulationEngine CreateEngine(GridMap map, GridPosition start) =>
        new(map, new Robot("R01", map, start, Heading.North, RobotDefaults.MaxSpeedMps, 2.0))
        {
            StepSeconds = RobotDefaults.SimulationStepSeconds,
        };

    private static void RunUntilIdle(SimulationEngine engine, int maxSteps = 20000)
    {
        for (int i = 0; i < maxSteps; i++)
        {
            SimulationSnapshot s = engine.GetSnapshot();
            if (s.Robot.State == RobotState.Idle && i > 0)
            {
                return;
            }

            engine.Step();
        }
    }

    [Fact]
    public void 初始为手动模式()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(10, 10));
        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);
    }

    [Fact]
    public void 设目的地后进入自动模式()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(20, 15));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(10, 15)));
        engine.Step();

        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);
    }

    [Fact]
    public void 自动模式到达后回到手动模式()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(20, 15));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(10, 15)));
        engine.Step();
        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);

        RunUntilIdle(engine);

        // 任务完成、无后续规划驱动力，必须退回手动。
        // 若停留在 AUTO，界面会显示「自动」但机器人已经不动，用户无法判断是卡住还是完成。
        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);
    }

    [Fact]
    public void 停止按钮使自动模式退回手动()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(20, 15));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));
        engine.Step();
        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);

        engine.Enqueue(new SimulationCommand.Stop());
        engine.Step();

        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);
    }

    [Fact]
    public void 自动模式中转左转右退回手动并清掉剩余路径()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(20, 15));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));
        engine.Step();

        // 跑到刚落到某个格心的空闲窗口，再按转向。
        for (int i = 0; i < 200 && engine.GetSnapshot().Robot.State != RobotState.Idle; i++)
        {
            engine.Step();
        }

        engine.Enqueue(new SimulationCommand.TurnLeft());
        engine.Step();

        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);

        // 关键：按转向后不应继续自动跑完剩余路线。
        // 路径若没被清掉，机器人会在下一步继续朝旧目标走，表现为「按了左转却继续前进」。
        Assert.False(engine.Robot.HasPendingRouteCells);
    }

    [Fact]
    public void 自动模式中按前进退回手动()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(20, 15));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));
        engine.Step();

        for (int i = 0; i < 200 && engine.GetSnapshot().Robot.State != RobotState.Idle; i++)
        {
            engine.Step();
        }

        engine.Enqueue(new SimulationCommand.MoveForward());
        engine.Step();

        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);
        Assert.False(engine.Robot.HasPendingRouteCells);
    }

    [Fact]
    public void 自动演示路线也进入自动模式()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        SimulationEngine engine = CreateEngine(map, new GridPosition(15, 15));

        IReadOnlyList<GridPosition> route = DemoRoutes.CreateRectangleLoop(map, new GridPosition(15, 15));
        engine.Enqueue(new SimulationCommand.FollowRoute(route));
        engine.Step();

        // 自动演示与点击导航同属「由规划或预设路线驱动」，都应是 AUTO。
        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);
    }

    [Fact]
    public void 规划失败不进入自动模式()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        SimulationEngine engine = CreateEngine(map, new GridPosition(5, 5));

        // 墙在第 15 行，第 3 列是障碍。
        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(15, 3)));
        engine.Step();

        Assert.Equal(PathFailureReason.EndpointBlocked, engine.LastNavigationFailure);
        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);
    }

    [Fact]
    public void 自动模式中改目的地仍保持自动模式()
    {
        SimulationEngine engine = CreateEngine(PathfindingTestMaps.CreateEmpty(), new GridPosition(20, 15));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(5, 15)));
        for (int i = 0; i < 5; i++) { engine.Step(); }
        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);

        // 自动行进中改目的地：这是「换任务」而不是「接管」，模式必须保持 AUTO。
        // 若此处退回 MANUAL，界面会显示手动，但机器人仍在自动跑新路径，状态与事实不符。
        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(25, 20)));
        engine.Step();

        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);

        RunUntilIdle(engine);

        // 新目的地走完后才回手动。
        Assert.Equal(RobotOperationMode.Manual, engine.GetSnapshot().Robot.OperationMode);
        Assert.Equal(new GridPosition(25, 20), engine.GetSnapshot().Robot.Cell);
    }

    [Fact]
    public void 自动模式中改到障碍目的地保持自动且不移动()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        SimulationEngine engine = CreateEngine(map, new GridPosition(5, 5));

        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(10, 5)));
        for (int i = 0; i < 5; i++) { engine.Step(); }
        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);

        GridPosition cellBefore = engine.GetSnapshot().Robot.Cell;

        // 改到一个障碍格：规划失败，本轮不接管新路线。
        engine.Enqueue(new SimulationCommand.NavigateTo(new GridPosition(15, 3)));
        engine.Step();

        // 关键：规划失败不应把已有任务的状态搅乱。
        // 按设计方案 6.3 节「规划失败不清空上一条有效路径」，
        // 机器人继续执行原路径，因此模式仍是 AUTO。
        Assert.Equal(PathFailureReason.EndpointBlocked, engine.LastNavigationFailure);
        Assert.Equal(RobotOperationMode.Auto, engine.GetSnapshot().Robot.OperationMode);

        // 仍在朝原目标推进：剩余路线非空即可证明原任务没被清掉。
        // 不能断言「位置已变化」——刚起步时加速度爬升、5 步内可能还没走出第一格。
        Assert.True(engine.Robot.HasPendingRouteCells || engine.Robot.TargetCell is not null);
    }
}
