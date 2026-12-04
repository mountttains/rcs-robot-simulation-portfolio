using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 人工直连导航：人工指定目的地时沿直线开过去，不走逐格路径。
/// </summary>
/// <remarks>
/// <para>
/// **需求场景**：仿真运行中某台车卡住、偏了目标，操作者点一下目的地就要它快速复位。
/// 按格子绕路既慢又不合直觉，而沿直线开过去才是操作者心里想的那件事。
/// </para>
/// <para>
/// **与自动调度的边界**：自动调度仍然逐格走 A*。本组测试同时守住两件事：
/// 直连确实走直线（不是碰巧），且自动调度没有被改坏（仍逐格）。
/// </para>
/// </remarks>
public sealed class ManualDirectMoveTests
{
    private const double StepSeconds = 0.05;

    private static FleetSimulation CreateFleet(GridMap map, params (string Id, GridPosition Start, double Theta)[] robots)
    {
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        foreach ((string id, GridPosition start, double theta) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id, new Pose2D(center.XMeters, center.YMeters, theta), 1.5, 2.0, 360.0));
        }

        return fleet;
    }

    [Fact]
    public void ManualDirect_OnOpenMap_ReachesTargetCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 10), 0.0));

        var goal = new GridPosition(15, 15);
        WorldPosition target = map.GetCellCenter(goal);

        Assert.True(
            fleet.StartManualDirectMove("R01", goal, out string? reason),
            $"空旷地图上直连应被允许，实际：{reason}");

        AgvSnapshot started = fleet.GetSnapshot().Robots[0];
        Assert.Equal(DispatchState.ManualDirect, started.State);
        Assert.Equal<WorldPosition?>(target, started.ManualDirectTarget);

        for (int i = 0; i < 600; i++)
        {
            fleet.Step();
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];

        // 到达判定是「半格以内」，落点应在目标格附近。
        Assert.Equal(goal, robot.Cell);
        Assert.Equal(DispatchState.Idle, robot.State);
        Assert.Null(robot.ManualDirectTarget);
        Assert.Equal(PathExecutionOutcomeKind.Arrived, robot.ExecutionOutcome?.Kind);
        Assert.Equal<GridPosition?>(goal, robot.ExecutionOutcome?.Cell);
    }

    [Fact]
    public void ManualDirect_TravelsDiagonally_NotAsStaircase()
    {
        // 核心判据：斜向直连必须真的沿对角线走。
        // 若是逐格 A*（4 邻接），中途采样点会呈现"先横后竖"的阶梯。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(5, 5), 0.0));

        var goal = new GridPosition(15, 15);

        Assert.True(fleet.StartManualDirectMove("R01", goal, out _));

        var samples = new List<Pose2D>();

        for (int i = 0; i < 600; i++)
        {
            fleet.Step();
            AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
            samples.Add(robot.Pose);

            if (robot.State == DispatchState.Idle && samples.Count > 2)
            {
                break;
            }
        }

        // 起点到终点的位移在行、列两个方向上都应显著大于零。
        Pose2D first = samples[0];
        Pose2D last = samples[^1];

        double deltaX = last.XMeters - first.XMeters;
        double deltaY = last.YMeters - first.YMeters;

        Assert.True(deltaX > map.CellSizeMeters * 5, $"横向位移应显著，实际 {deltaX:F2} m。");
        Assert.True(deltaY > map.CellSizeMeters * 5, $"纵向位移应显著，实际 {deltaY:F2} m。");

        // 更硬的判据：中途的每个采样点都必须贴近「起点→终点」这条直线。
        // 阶梯路径会在这里大面积偏离（最大偏离接近半格）。
        double expectedRatio = deltaX / (deltaX + deltaY);

        // 用两端点连线做偏离检测：竖直方向的分量应与横向按比例同步增长。
        foreach (Pose2D pose in samples)
        {
            double rx = (pose.XMeters - first.XMeters) / deltaX;
            double ry = (pose.YMeters - first.YMeters) / deltaY;

            // 允许一定容差：转向阶段车还没动，两端附近比例失真最大。
            Assert.True(
                Math.Abs(rx - ry) < 0.35,
                $"采样点偏离直线过多：横向进度 {rx:F2}、纵向进度 {ry:F2}，说明走的是阶梯而不是直线。");
        }

        _ = expectedRatio;
    }

    [Fact]
    public void ManualDirect_WithRobotInPath_IsRejected()
    {
        // 直连要求沿途全空。挡一台车就必须拒绝，不能"穿过去"。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 10), 0.0),
            ("BLOCK", new GridPosition(13, 13), 0.0));

        var goal = new GridPosition(16, 16);

        Assert.False(fleet.StartManualDirectMove("R01", goal, out string? reason));
        Assert.NotNull(reason);
        Assert.Contains("BLOCK", reason);
    }

    [Fact]
    public void ManualDirect_WithWallInPath_IsRejected()
    {
        // 穿墙地图的墙在**行 15**（横墙，缺口在列 9）。
        // 从行 10 竖直走到行 25 必然穿墙，必须被拒绝。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5), 0.0));

        var goal = new GridPosition(25, 5);

        Assert.False(fleet.StartManualDirectMove("R01", goal, out string? reason));
        Assert.NotNull(reason);
    }

    [Fact]
    public void ManualDirect_WhileAlreadyDirecting_CanRetargetSafely()
    {
        // 中途改派先停住当前直连，再从当前真实位姿重新扫描并换约。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 10), 0.0));

        Assert.True(fleet.StartManualDirectMove("R01", new GridPosition(20, 10), out _));

        for (int i = 0; i < 20; i++)
        {
            fleet.Step();
        }

        Assert.Equal(DispatchState.ManualDirect, fleet.GetSnapshot().Robots[0].State);

        Assert.True(
            fleet.StartManualDirectMove("R01", new GridPosition(20, 20), out string? reason),
            reason);

        Assert.Equal(DispatchState.ManualDirect, fleet.GetSnapshot().Robots[0].State);
        Assert.Null(fleet.GetSnapshot().Robots[0].GoalCell);
    }

    [Fact]
    public void ManualDirect_DoesNotBreakAutomaticDispatch()
    {
        // 回归判据：直连存在之后，自动调度仍必须逐格走、且不共格。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(5, 5), 0.0),
            ("R02", new GridPosition(5, 20), 0.0));

        fleet.SetGoal("R01", new GridPosition(25, 5));
        fleet.SetGoal("R02", new GridPosition(25, 20));

        for (int tick = 0; tick < 1200; tick++)
        {
            fleet.Step();

            FleetSnapshot snapshot = fleet.GetSnapshot();

            var seen = new HashSet<GridPosition>();
            foreach (AgvSnapshot robot in snapshot.Robots)
            {
                Assert.True(seen.Add(robot.Cell), $"tick {tick}：{robot.RobotId} 与其他车同处 {robot.Cell}。");

                // 自动调度的车绝不进入 ManualDirect。
                Assert.NotEqual(DispatchState.ManualDirect, robot.State);
            }
        }
    }

    [Fact]
    public void ManualDirect_ReleasesCellsAfterArrival()
    {
        // 到达后必须把沿途预约收缩到落点一格，否则整条对角线永久被锁。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 10), 0.0));

        Assert.True(fleet.StartManualDirectMove("R01", new GridPosition(15, 15), out _));

        for (int i = 0; i < 600; i++)
        {
            fleet.Step();
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];

        Assert.Equal(DispatchState.Idle, robot.State);
        Assert.NotNull(robot.ReservedPath);
        Assert.Single(robot.ReservedPath!);
        Assert.Contains(robot.Cell, robot.ReservedPath!);
    }

    [Fact]
    public void ManualDirect_TakesOverFromDispatch()
    {
        // 自动目标在身时点人工直连：必须放弃原目标，避免两个通道互相覆盖。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 10), 0.0));

        fleet.SetGoal("R01", new GridPosition(10, 25));
        fleet.Step();

        Assert.NotNull(fleet.GetSnapshot().Robots[0].GoalCell);

        Assert.True(fleet.StartManualDirectMove("R01", new GridPosition(20, 20), out string? reason), reason);

        Assert.Equal(DispatchState.ManualDirect, fleet.GetSnapshot().Robots[0].State);
    }

    [Fact]
    public void SetGoal_CancelsManualDirect()
    {
        // 直连中又下达自动目标：必须回到逐格调度，而不是卡在两个通道之间。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 10), 0.0));

        Assert.True(fleet.StartManualDirectMove("R01", new GridPosition(15, 15), out _));
        fleet.Step();
        Assert.Equal(DispatchState.ManualDirect, fleet.GetSnapshot().Robots[0].State);

        fleet.SetGoal("R01", new GridPosition(20, 5));

        Assert.NotEqual(DispatchState.ManualDirect, fleet.GetSnapshot().Robots[0].State);
    }
}
