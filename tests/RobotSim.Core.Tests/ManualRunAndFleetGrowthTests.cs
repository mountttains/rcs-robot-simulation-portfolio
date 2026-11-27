using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 手动长按直行与运行期加车。
/// </summary>
/// <remarks>
/// 这两条都是本轮新增的手动/交互通道，此前完全没有判据。
/// 尤其是「加车到已占用格」——旧实现丢弃了 <c>TryReserve</c> 的返回值，
/// 静默叠车且零报错，靠自动调度的测试永远发现不了。
/// </remarks>
public class ManualRunAndFleetGrowthTests
{
    private const double StepSeconds = 0.05;

    private static FleetSimulation CreateFleet(GridMap map, params (string Id, GridPosition Start, double Theta)[] robots)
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
    public void AddRobot_StartingCellOccupied_Throws()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 20), 0.0));

        WorldPosition center = map.GetCellCenter(new GridPosition(20, 20));

        // 反向实验的核心：同一格再加一台必须抛异常，而不是静默成功。
        Assert.Throws<ArgumentException>(() =>
            fleet.AddRobot(new AgvRobot("R02", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0)));

        Assert.Single(fleet.Robots);
    }

    [Fact]
    public void AddRobot_StartingPoseOutsideMap_Throws()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        // 地图外位姿：旧实现 CellOf 返回 null，于是「不占格」地混进车队，
        // 之后每 tick 的 CellOf 都是 null，行为完全不可预测。
        Assert.Throws<ArgumentException>(() =>
            fleet.AddRobot(new AgvRobot("R01", new Pose2D(-5.0, -5.0, 0.0), 1.5, 2.0, 90.0)));

        Assert.Empty(fleet.Robots);
    }

    [Fact]
    public void AddRobot_LaterRobot_TakesPartInDispatchImmediately()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 20), 0.0));

        WorldPosition center = map.GetCellCenter(new GridPosition(20, 22));
        fleet.AddRobot(new AgvRobot("R02", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));

        fleet.SetGoal("R02", new GridPosition(20, 26));

        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
        }

        AgvSnapshot r02 = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R02");
        Assert.Equal(new GridPosition(20, 26), r02.Cell);

        // 已到达不再是「无法收到目标」的状态：车必须真的动过。
        Assert.NotEqual(DispatchState.Idle, r02.State);
    }

    [Fact]
    public void ManualForwardRun_ReservesWholeRunAndMovesBeyondOneCell()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10), 0.0));

        double startX = fleet.GetSnapshot().Robots[0].Pose.XMeters;

        // 一次下发 3 格：这正是「长按不再一格一顿」的关键。
        Assert.True(fleet.PutManualForwardRun("R01", map.CellSizeMeters * 3.0, out double granted));
        Assert.Equal(3.0 * map.CellSizeMeters, granted, precision: 6);

        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
        }

        double endX = fleet.GetSnapshot().Robots[0].Pose.XMeters;

        Assert.True(
            endX - startX > map.CellSizeMeters * 2.5,
            $"一次下发应走过约 3 格，实际位移 {endX - startX:F3} m。");
    }

    [Fact]
    public void ManualForwardRun_StopsBeforeBlockedCell()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(20, 10), 0.0),
            ("R02", new GridPosition(20, 13), 0.0));

        // 前方 2 格后是 R02。整段只能走到 (20,12)。
        Assert.True(fleet.PutManualForwardRun("R01", map.CellSizeMeters * 5.0, out double granted));
        Assert.True(
            granted < map.CellSizeMeters * 3.0,
            $"被占格之前必须停下，实际下发 {granted:F3} m（3 格为 {map.CellSizeMeters * 3.0:F3} m）。");

        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        AgvSnapshot r01 = snapshot.Robots.First(r => r.RobotId == "R01");
        AgvSnapshot r02 = snapshot.Robots.First(r => r.RobotId == "R02");

        Assert.NotEqual(r01.Cell, r02.Cell);
        Assert.True(r01.Cell.Column < r02.Cell.Column);
    }

    [Fact]
    public void ManualForwardRun_DiagonalHeading_MovesDiagonally()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10), Math.PI / 4.0));

        // 45° 斜向：落点仍是格心（一格对角 = √2 倍格边长），且必须真的斜着走，
        // 也就是行号与列号都在变。这是「斜角直行」的核心判据。
        int startRow = fleet.GetSnapshot().Robots[0].Cell.Row;
        int startColumn = fleet.GetSnapshot().Robots[0].Cell.Column;

        Assert.True(fleet.PutManualForwardRun("R01", map.CellSizeMeters * 3.0, out double granted));
        Assert.True(granted > 0.0);

        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];

        Assert.True(robot.Cell.Row > startRow, $"斜向必须同时改变行号，实际 {startRow} → {robot.Cell.Row}。");
        Assert.True(robot.Cell.Column > startColumn, $"斜向必须同时改变列号，实际 {startColumn} → {robot.Cell.Column}。");

        // 行列增量相等 = 走的是对角线，不是阶梯。
        Assert.Equal(robot.Cell.Row - startRow, robot.Cell.Column - startColumn);
    }

    [Fact]
    public void ManualForwardRun_DiagonalWithObstacleInSideCell_IsRejected()
    {
        // corner-cut 规则的反向实验：斜向一步会擦过两个侧格的公共顶点，
        // 侧格不可通行时这一步必须被拒绝，否则就是「从墙上切过去」。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10), Math.PI / 4.0));

        GridPosition current = fleet.GetSnapshot().Robots[0].Cell;
        var sideCell = new GridPosition(current.Row, current.Column + 1);

        // 直接在侧格上放一台车，模拟「侧格被占」。
        WorldPosition center = map.GetCellCenter(sideCell);
        fleet.AddRobot(new AgvRobot(
            "BLOCK", new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));

        Assert.False(
            fleet.PutManualForwardRun("R01", map.CellSizeMeters * 2.0, out double granted),
            "侧格被占时斜向穿越必须被拒绝。");
        Assert.Equal(0.0, granted);
    }

    [Fact]
    public void ManualForwardRun_UnalignedHeading_IsRejected()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        // 22.5° 不在 8 个格方向上：必须拒绝，而不是就近猜成 0° 或 45°。
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(20, 10), Math.PI / 8.0));

        Assert.False(fleet.PutManualForwardRun("R01", map.CellSizeMeters * 2.0, out double granted));
        Assert.Equal(0.0, granted);

        // 并且要能给出「该转多少度」。
        Assert.False(fleet.IsManualHeadingAligned("R01", out double suggested));
        Assert.True(Math.Abs(Math.Abs(suggested) - 22.5) < 0.5, $"建议转角应约为 ±22.5°，实际 {suggested:F1}°。");
    }

    [Fact]
    public void ManualForwardRun_PartiallyBlocked_StillKeepsOwnCellReserved()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(20, 10), 0.0),
            ("R02", new GridPosition(20, 11), 0.0));

        Assert.False(fleet.PutManualForwardRun("R01", map.CellSizeMeters * 2.0, out _));

        AgvSnapshot r01 = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");
        Assert.NotNull(r01.ReservedPath);
        Assert.Contains(r01.Cell, r01.ReservedPath!);
    }
}
