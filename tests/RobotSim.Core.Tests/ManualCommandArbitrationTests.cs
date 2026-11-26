using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 手动指令必须经过交通仲裁。
/// </summary>
/// <remarks>
/// <para>
/// 存在这组测试的理由：界面上「选中车 + 按 W」曾经直接把 <see cref="RobotCommand"/>
/// 写进 <see cref="AgvRobot"/>，整条路绕过交通层。表现是两车相距一格时连按两次前进，
/// 中心距从 1.10 m 压到 0.248 m 并判定为同一格——画面上就是一台车从另一台上碾过去。
/// </para>
/// <para>
/// 自动调度有预约保护，所以单测一路全绿；只有手动通道是敞开的。
/// 这类「某一条入口忘了仲裁」的漏洞，靠自动调度的测试永远发现不了。
/// </para>
/// </remarks>
public class ManualCommandArbitrationTests
{
    private const double StepSeconds = 0.05;

    private static FleetSimulation CreateFleet(
        GridMap map,
        params (string Id, GridPosition Start, double Theta)[] robots)
    {
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        foreach ((string id, GridPosition start, double theta) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id, new Pose2D(center.XMeters, center.YMeters, theta), 1.5, 2.0, 90.0));
        }

        return fleet;
    }

    [Fact]
    public void ManualMove_IntoCellHeldByAnotherRobot_IsRejected()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        // R01 停在 (24,9) 不动；R02 在它东边两格，车头朝西（与人工按 W 前进一致）。
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(24, 9), 0.0),
            ("R02", new GridPosition(24, 11), Math.PI));

        fleet.SetGoal("R01", new GridPosition(24, 9));

        // 第一次前进合法：目标格 (24,10) 是空的。
        Assert.True(fleet.PutManualCommand("R02", new RobotCommand.Move(map.CellSizeMeters)));

        for (int i = 0; i < 60; i++)
        {
            fleet.Step();
        }

        // 第二次前进要进入 (24,9)，被 R01 占着，必须拒绝。
        Assert.False(
            fleet.PutManualCommand("R02", new RobotCommand.Move(map.CellSizeMeters)),
            "目标格被他人占用时手动指令必须被拒绝。");

        AgvSnapshot blocked = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
        Assert.Equal(DispatchState.Waiting, blocked.State);
        Assert.Equal("R01", blocked.WaitingForRobotId);
    }

    [Fact]
    public void ManualMove_NeverSharesCellWithAnotherRobot()
    {
        // 反向实验：只要仲裁生效，无论按多少次都不该出现两车同格。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(24, 9), 0.0),
            ("R02", new GridPosition(24, 11), Math.PI));

        fleet.SetGoal("R01", new GridPosition(24, 9));

        double minDistance = double.MaxValue;
        int sharedCellTicks = 0;

        for (int tick = 0; tick < 300; tick++)
        {
            if (tick % 40 == 0)
            {
                fleet.PutManualCommand("R02", new RobotCommand.Move(map.CellSizeMeters));
            }

            fleet.Step();

            FleetSnapshot snapshot = fleet.GetSnapshot();
            AgvSnapshot r01 = snapshot.Robots.First(r => r.RobotId == "R01");
            AgvSnapshot r02 = snapshot.Robots.First(r => r.RobotId == "R02");

            double distance = Math.Sqrt(
                Math.Pow(r01.Pose.XMeters - r02.Pose.XMeters, 2) +
                Math.Pow(r01.Pose.YMeters - r02.Pose.YMeters, 2));

            minDistance = Math.Min(minDistance, distance);

            if (r01.Cell == r02.Cell)
            {
                sharedCellTicks++;
            }
        }

        Assert.Equal(0, sharedCellTicks);

        // 一格是 0.55 m。允许一点点浮点误差，但不允许小于格边长——
        // 小于格边长就意味着画面上两台车已经叠在一起了。
        Assert.True(
            minDistance >= map.CellSizeMeters - 0.01,
            $"两车中心距不得小于格边长 {map.CellSizeMeters}，实际最小 {minDistance:F3} m。");
    }

    [Fact]
    public void ManualMove_AfterBlocked_KeepsOwnCellReserved()
    {
        // 被挡下之后必须仍然占着脚下这一格。否则它会变成「不占位的车」，
        // 后面别的车就能合法开进它站着的位置——这正是三车场景里出现过的洞。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(24, 9), 0.0),
            ("R02", new GridPosition(24, 11), Math.PI));

        fleet.SetGoal("R01", new GridPosition(24, 9));

        fleet.PutManualCommand("R02", new RobotCommand.Move(map.CellSizeMeters));
        for (int i = 0; i < 60; i++)
        {
            fleet.Step();
        }

        Assert.False(fleet.PutManualCommand("R02", new RobotCommand.Move(map.CellSizeMeters)));

        AgvSnapshot r02 = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
        Assert.NotNull(r02.ReservedPath);
        Assert.Contains(r02.Cell, r02.ReservedPath!);
    }

    [Fact]
    public void ManualTurn_IsAlwaysAllowed()
    {
        // 原地转向不改变占据的格，因此不该被交通层挡下。
        // 把它也一起拦掉会让「贴着别的车原地调头」这种完全合法且必要的操作失效。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(24, 9), 0.0),
            ("R02", new GridPosition(24, 10), 0.0));

        fleet.SetGoal("R01", new GridPosition(24, 9));

        Assert.True(fleet.PutManualCommand("R02", new RobotCommand.Turn(90.0)));
    }

    [Fact]
    public void ManualMove_TakesOverFromDispatch()
    {
        // 手动介入后必须放弃原目标：否则调度器会继续按旧路径下发指令，
        // 与手动操作互相覆盖，机器人在两个目标之间来回抖。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 20), 0.0));

        fleet.SetGoal("R01", new GridPosition(20, 26));
        fleet.Step();

        Assert.NotNull(fleet.GetSnapshot().Robots[0].GoalCell);

        fleet.PutManualCommand("R01", new RobotCommand.Move(map.CellSizeMeters));
        fleet.Step();

        Assert.Null(fleet.GetSnapshot().Robots[0].GoalCell);
    }
}
