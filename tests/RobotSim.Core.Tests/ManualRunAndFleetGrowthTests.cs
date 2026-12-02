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

    private static FleetSimulation CreateFleet(GridMap map, params (string Id, GridPosition Start, double Theta)[] robots) =>
        CreateFleet(map, 90.0, robots);

    private static FleetSimulation CreateFleet(
        GridMap map,
        double angularSpeedDegPerSec,
        params (string Id, GridPosition Start, double Theta)[] robots)
    {
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        foreach ((string id, GridPosition start, double theta) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id, new Pose2D(center.XMeters, center.YMeters, theta), 1.5, 2.0, angularSpeedDegPerSec));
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

    /// <summary>
    /// 任意朝向都能手动前进：15°、22.5°、37° 这类非八方向不再被拒绝。
    /// </summary>
    /// <remarks>
    /// **这个测试专门证伪旧行为**：旧实现用 <c>TryResolveStep</c> 把朝向吸附到
    /// 0°/45°/90° 八方向，非八方向一律拒绝，于是「用 A 键按住转到 37° 再按 W」
    /// 是完全失效的——按了没反应，用户根本不知道原因。
    /// 机器人本身是连续位姿，八方向是输入策略，不该成为能力上限。
    /// </remarks>
    [Theory]
    [InlineData(15.0)]
    [InlineData(22.5)]
    [InlineData(37.0)]
    [InlineData(63.0)]
    [InlineData(127.0)]
    public void ManualForwardRun_AnyHeading_MovesInOpenArea(double headingDegrees)
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(15, 15), headingDegrees * Math.PI / 180.0));

        (double startX, double startY) = (
            fleet.GetSnapshot().Robots[0].Pose.XMeters,
            fleet.GetSnapshot().Robots[0].Pose.YMeters);

        Assert.True(
            fleet.PutManualForwardRun("R01", map.CellSizeMeters, out double granted),
            $"{headingDegrees}° 朝向上应能前进。");
        Assert.True(granted > 0.0);

        for (int i = 0; i < 200; i++)
        {
            fleet.Step();
        }

        Pose2D end = fleet.GetSnapshot().Robots[0].Pose;
        double traveled = Math.Sqrt(
            Math.Pow(end.XMeters - startX, 2) + Math.Pow(end.YMeters - startY, 2));

        Assert.True(traveled > map.CellSizeMeters * 0.5, $"{headingDegrees}° 应真的走过一段，实际 {traveled:0.###} m。");

        // 位移必须沿朝向：横向偏离不得超过一个小量。
        double headingRadians = headingDegrees * Math.PI / 180.0;
        double along = ((end.XMeters - startX) * Math.Cos(headingRadians)) +
                       ((end.YMeters - startY) * Math.Sin(headingRadians));
        double across = Math.Abs(((end.XMeters - startX) * -Math.Sin(headingRadians)) +
                                 ((end.YMeters - startY) * Math.Cos(headingRadians)));

        Assert.True(along > 0.0, $"{headingDegrees}° 应沿朝向正向前进，实际轴向位移 {along:0.###} m。");
        Assert.True(across < 0.01, $"{headingDegrees}° 应严格沿朝向走，横向偏离 {across:0.####} m。");
    }

    /// <summary>任意朝向扫到障碍或占用格时整体被拒绝，且不越界、不穿过。</summary>
    [Fact]
    public void ManualForwardRun_AnyHeading_StopsBeforeObstacle()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(20, 10), 37.0 * Math.PI / 180.0));

        // 沿 37° 从 (20,10) 走三格会扫到列 12 附近；在那里放一台车。
        WorldPosition blockerCenter = map.GetCellCenter(new GridPosition(21, 12));
        fleet.AddRobot(new AgvRobot(
            "BLOCK", new Pose2D(blockerCenter.XMeters, blockerCenter.YMeters, 0.0), 1.5, 2.0, 90.0));

        fleet.PutManualForwardRun("R01", map.CellSizeMeters * 4.0, out double granted);

        for (int i = 0; i < 300; i++)
        {
            fleet.Step();
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        AgvSnapshot r01 = snapshot.Robots.First(r => r.RobotId == "R01");
        AgvSnapshot blocker = snapshot.Robots.First(r => r.RobotId == "BLOCK");

        Assert.NotEqual(r01.Cell, blocker.Cell);
        Assert.DoesNotContain(blocker.Cell, r01.ReservedPath ?? Array.Empty<GridPosition>());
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

    /// <summary>
    /// 按住前进：跨多格速度连续。
    /// </summary>
    /// <remarks>
    /// **这个测试专门证伪旧行为**：旧实现由界面每帧只发放一格，走完必然停稳再从 0 加速，
    /// 于是每跨一格速度归零一次。现在按下时登记一次前视窗口，之后全程只调 <c>Step()</c>，
    /// 一次都不碰 <c>MaintainManualForwardLookahead</c>——
    /// 若续约仍依赖界面按帧调用，这个测试会立刻失败。
    /// </remarks>
    [Fact]
    public void ManualForwardRun_RollingLookahead_KeepsSpeedAcrossCells()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5), 0.0));

        double startX = fleet.GetSnapshot().Robots[0].Pose.XMeters;
        double lookahead = map.CellSizeMeters * 2.2;

        Assert.True(
            fleet.PutManualForwardRun(
                "R01",
                map.CellSizeMeters,
                lookahead,
                out _));

        double previousSpeed = 0.0;
        double peakSpeed = 0.0;
        int midRunStops = 0;
        bool hasMoved = false;

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();

            FleetSnapshot snapshot = fleet.GetSnapshot();
            AgvSnapshot robot = snapshot.Robots[0];
            double speed = robot.SpeedMps;

            Assert.True(
                previousSpeed - speed <= 2.0 * StepSeconds + 1e-6,
                $"tick {tick} 速度从 {previousSpeed:0.###} 降到 {speed:0.###}，超过加速度上限。");

            previousSpeed = speed;
            peakSpeed = Math.Max(peakSpeed, speed);

            if (speed > 0.05)
            {
                hasMoved = true;
            }
            else if (hasMoved && robot.State == DispatchState.Executing)
            {
                midRunStops++;
            }

            if (robot.Pose.XMeters - startX >= map.CellSizeMeters * 6.0)
            {
                break;
            }
        }

        AgvSnapshot moving = fleet.GetSnapshot().Robots[0];
        Assert.True(
            moving.Pose.XMeters - startX >= map.CellSizeMeters * 6.0,
            $"滚动前视应让车连续走过至少 6 格，实际 {moving.Pose.XMeters - startX:0.###} m。");

        // 单格 0.55 m 的三角曲线峰值只有 sqrt(2·a·s) = sqrt(2×2×0.55) ≈ 1.483 m/s，
        // 越过 1.49 就证明这一条 Move 的目标距离大于一格。
        Assert.True(
            peakSpeed > 1.49,
            $"速度峰值 {peakSpeed:0.###} m/s 未超过单格三角曲线上限 1.483 m/s，说明仍在逐格起步。");

        Assert.Equal(0, midRunStops);
    }

    /// <summary>
    /// 松键后只在有限视窗内刹停，而且预约收缩到脚下这一格。
    /// </summary>
    [Fact]
    public void ManualForwardRun_RollingLookahead_StopsWithinWindowAndShrinksReservation()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5), 0.0));

        double lookahead = map.CellSizeMeters * 2.2;
        Assert.True(
            fleet.PutManualForwardRun("R01", map.CellSizeMeters, lookahead, out _));

        for (int tick = 0; tick < 200; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots[0].Pose.XMeters -
                map.GetCellCenter(new GridPosition(10, 5)).XMeters >= map.CellSizeMeters * 6.0)
            {
                break;
            }
        }

        // 松键：撤销窗口，不再续约。此刻车一般正以接近上限的速度前进。
        double releaseX = fleet.GetSnapshot().Robots[0].Pose.XMeters;
        Assert.True(fleet.ReleaseManualForwardLookahead("R01"));
        Assert.False(fleet.HasManualForwardLookahead("R01"));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots[0].State == DispatchState.Idle)
            {
                break;
            }
        }

        AgvSnapshot stopped = fleet.GetSnapshot().Robots[0];

        Assert.Equal(DispatchState.Idle, stopped.State);
        Assert.Equal(0.0, stopped.SpeedMps, precision: 9);

        // 有界：松键后最多走完「窗口 + 一格」就停。无界滑行会把车一路带到场地尽头。
        double coasted = stopped.Pose.XMeters - releaseX;
        Assert.True(
            coasted <= lookahead + map.CellSizeMeters,
            $"松键后滑行 {coasted:0.###} m，超过「视窗 + 一格」上限 {lookahead + map.CellSizeMeters:0.###} m。");

        // 完成后预约收缩到脚下格：不停留在整条走廊上。
        Assert.NotNull(stopped.ReservedPath);
        Assert.Single(stopped.ReservedPath!);
        Assert.Contains(stopped.Cell, stopped.ReservedPath!);
        Assert.False(fleet.HasManualForwardLookahead("R01"));
    }

    /// <summary>
    /// 松键制动必须从松键时刻按制动力收束，而不是先走完整个滚动前视窗口。
    /// </summary>
    [Fact]
    public void ManualForwardBrake_TrimsToPhysicalStoppingDistance()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5), 0.0));

        Assert.True(
            fleet.PutManualForwardRun(
                "R01",
                map.CellSizeMeters * 8.0,
                map.CellSizeMeters * 8.0,
                out _));

        // 先进入匀速段，确保测试覆盖高速下的松键制动。
        for (int tick = 0; tick < 30; tick++)
        {
            fleet.Step();
        }

        AgvSnapshot beforeBrake = fleet.GetSnapshot().Robots[0];
        Assert.True(beforeBrake.SpeedMps > 1.4, $"松键前应已接近最大速度，实际 {beforeBrake.SpeedMps:0.###} m/s。");

        double releaseX = beforeBrake.Pose.XMeters;
        double theoreticalStoppingDistance =
            (beforeBrake.SpeedMps * beforeBrake.SpeedMps) / (2.0 * 2.0);

        Assert.True(fleet.RequestManualForwardBrake("R01"));
        Assert.False(fleet.HasManualForwardLookahead("R01"));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            AgvSnapshot probe = fleet.GetSnapshot().Robots[0];
            if (probe.SpeedMps == 0.0 && probe.State == DispatchState.Idle)
            {
                break;
            }
        }

        AgvSnapshot stopped = fleet.GetSnapshot().Robots[0];
        double coasted = stopped.Pose.XMeters - releaseX;

        Assert.Equal(0.0, stopped.SpeedMps, precision: 9);
        Assert.True(
            coasted >= theoreticalStoppingDistance - 0.01 &&
            coasted <= theoreticalStoppingDistance + 0.05,
            $"受控制动距离应约等于 v²/(2a)，v={beforeBrake.SpeedMps:0.###}，理论 {theoreticalStoppingDistance:0.###} m，实际 {coasted:0.###} m。");
    }

    /// <summary>点按（不登记窗口）仍然只走约一格，不能被滚动前视顺手放大。</summary>
    [Fact]
    public void ManualForwardRun_WithoutLookahead_StillMovesAboutOneCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5), 0.0));

        double startX = map.GetCellCenter(new GridPosition(10, 5)).XMeters;
        Assert.True(fleet.PutManualForwardRun("R01", map.CellSizeMeters, out _));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots[0].State == DispatchState.Idle)
            {
                break;
            }
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
        double traveled = robot.Pose.XMeters - startX;

        Assert.Equal(DispatchState.Idle, robot.State);
        Assert.True(
            traveled >= map.CellSizeMeters - 1e-6 &&
            traveled <= map.CellSizeMeters * 1.5,
            $"点按应只走约一格，实际走了 {traveled:0.###} m。");
        Assert.Equal(new GridPosition(10, 6), robot.Cell);
    }

    [Fact]
    public void ManualForwardRun_RollingLookahead_StopsBeforeOccupiedCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 5), 0.0),
            ("BLOCK", new GridPosition(10, 12), 0.0));

        Assert.True(
            fleet.PutManualForwardRun(
                "R01",
                map.CellSizeMeters,
                map.CellSizeMeters * 5.0,
                out _));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").State == DispatchState.Idle)
            {
                break;
            }
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        AgvSnapshot robot = snapshot.Robots.First(r => r.RobotId == "R01");

        Assert.Equal(new GridPosition(10, 11), robot.Cell);
        Assert.DoesNotContain(new GridPosition(10, 12), robot.ReservedPath!);
    }

    /// <summary>被挡后窗口仍在：障碍让开时按住的手指还按着，车应自己接着走。</summary>
    [Fact]
    public void ManualForwardRun_BlockedWithWindow_ResumesWhenObstacleLeaves()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 5), 0.0),
            ("BLOCK", new GridPosition(10, 12), 0.0));

        Assert.True(
            fleet.PutManualForwardRun(
                "R01",
                map.CellSizeMeters,
                map.CellSizeMeters * 5.0,
                out _));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").Cell ==
                new GridPosition(10, 11))
            {
                break;
            }
        }

        // 停在阻挡格前，窗口未撤销（用户还按着）。
        Assert.True(fleet.HasManualForwardLookahead("R01"));

        // 障碍让开，不再做任何输入操作。
        Assert.True(fleet.RemoveRobot("BLOCK"));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").Cell ==
                new GridPosition(10, 16))
            {
                break;
            }
        }

        AgvSnapshot resumed = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");
        Assert.Equal(new GridPosition(10, 16), resumed.Cell);
    }

    /// <summary>
    /// 更严的组合：被挡后车已经**完全停稳**（走完视窗、速度归零、窗口仍保留），
    /// 障碍再让开也必须能自动续行——这条路径走的是调度分支里的「重起步」而不是续约。
    /// </summary>
    [Fact]
    public void ManualForwardRun_FullyStoppedWithWindow_ResumesWhenObstacleLeaves()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 5), 0.0),
            ("BLOCK", new GridPosition(10, 9), 0.0));

        Assert.True(
            fleet.PutManualForwardRun(
                "R01",
                map.CellSizeMeters,
                map.CellSizeMeters * 1.5,
                out _));

        // 跑到彻底停下为止：视窗很短，必然在被占格前把余量走完并归零。
        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            AgvSnapshot probe = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");
            if (probe.Cell == new GridPosition(10, 8) && probe.SpeedMps == 0.0)
            {
                break;
            }
        }

        AgvSnapshot parked = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");
        Assert.Equal(new GridPosition(10, 8), parked.Cell);
        Assert.Equal(0.0, parked.SpeedMps, precision: 9);
        Assert.True(fleet.HasManualForwardLookahead("R01"), "被挡停稳不应偷偷撤销前视窗口。");

        Assert.True(fleet.RemoveRobot("BLOCK"));

        for (int tick = 0; tick < 600; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").Cell ==
                new GridPosition(10, 14))
            {
                break;
            }
        }

        AgvSnapshot resumed = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");
        Assert.Equal(new GridPosition(10, 14), resumed.Cell);
    }

    [Fact]
    public void ManualForwardRun_RollingLookahead_DoesNotCornerCutSideCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();

        // 第一步斜向合法；第二步的主格为空，但侧格被占，续约必须在这里停下。
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(20, 10), Math.PI / 4.0),
            ("BLOCK", new GridPosition(22, 11), 0.0));

        Assert.True(
            fleet.PutManualForwardRun(
                "R01",
                map.CellSizeMeters * Math.Sqrt(2.0),
                map.CellSizeMeters * 5.0,
                out _));

        for (int tick = 0; tick < 400; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").State == DispatchState.Idle)
            {
                break;
            }
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");

        Assert.Equal(new GridPosition(21, 11), robot.Cell);

        // 侧格 (21,12)/(22,11) 一个都不能进预约表：那是「切角」的物理证据。
        Assert.DoesNotContain(new GridPosition(22, 11), robot.ReservedPath!);
        Assert.DoesNotContain(new GridPosition(21, 12), robot.ReservedPath!);
    }

    /// <summary>按住持续转向：转过的角度 = 角速度 × 按住时长，且松开后不再继续转。</summary>
    /// <remarks>
    /// **这个测试守住的是「角度是角速度对时间的积分」而不是「一次按键一个固定角」**。
    /// 对同样 45° 的目标，90°/s 与 30°/s 需要的按住时长差三倍——这正是
    /// 「15/30/45/90 是角速度，不是每次转过的角度」这句话的可执行判据。
    /// </remarks>
    [Theory]
    [InlineData(90.0, 0.5)]
    [InlineData(30.0, 1.5)]
    [InlineData(45.0, 1.0)]
    public void BeginManualTurn_HeldForDuration_TurnsAngularSpeedTimesTime(
        double angularSpeedDegPerSec,
        double holdSeconds)
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, angularSpeedDegPerSec, ("R01", new GridPosition(15, 15), 0.0));

        Assert.True(fleet.BeginManualTurn("R01", -1));

        int ticks = (int)Math.Round(holdSeconds / StepSeconds);
        for (int i = 0; i < ticks; i++)
        {
            fleet.Step();
        }

        Assert.True(fleet.EndManualTurn("R01", out double turnedDegrees));

        // 允许一个 tick 的量化误差：按住时长是按 tick 取整的。
        double expected = angularSpeedDegPerSec * holdSeconds;
        double tolerance = angularSpeedDegPerSec * StepSeconds + 0.5;

        Assert.True(
            Math.Abs(Math.Abs(turnedDegrees) - expected) <= tolerance,
            $"{angularSpeedDegPerSec}°/s 按住 {holdSeconds}s 应转约 {expected:0.#}°，实际 {turnedDegrees:0.##}°。");

        // 松开后不再继续转：再推进一段时间，角度必须保持不变。
        double thetaAfterRelease = fleet.GetSnapshot().Robots[0].Pose.ThetaRadians;

        for (int i = 0; i < 40; i++)
        {
            fleet.Step();
        }

        Assert.Equal(thetaAfterRelease, fleet.GetSnapshot().Robots[0].Pose.ThetaRadians, precision: 12);
    }

    /// <summary>松开转向时保留当前真实角度，不吸附到 45°/90°。</summary>
    /// <remarks>
    /// 反向判据：若实现里还有「吸附到最近整角」的逻辑，转出的角度会在容差内
    /// 恰好等于 45 的倍数——这里用「离 45 的倍数有明显偏差」直接证伪它。
    /// </remarks>
    [Fact]
    public void EndManualTurn_KeepsArbitraryAngle_DoesNotSnap()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();

        // 37°/s 下按住 0.6s ≈ 22.2°，离 45° 与 0° 都很远，吸附一定会被抓出来。
        FleetSimulation fleet = CreateFleet(map, 37.0, ("R01", new GridPosition(15, 15), 0.0));

        Assert.True(fleet.BeginManualTurn("R01", 1));

        for (int i = 0; i < 12; i++)
        {
            fleet.Step();
        }

        Assert.True(fleet.EndManualTurn("R01", out double turnedDegrees));

        double thetaDegrees = Pose2D.ToNormalizedDegrees(fleet.GetSnapshot().Robots[0].Pose.ThetaRadians);

        // 22.2° 上下，明显不是任何 45° 的倍数。
        double distanceToRightAngle = Math.Abs((thetaDegrees % 45.0) - 22.5);
        Assert.True(
            thetaDegrees > 15.0 && thetaDegrees < 30.0,
            $"松开后应停在约 22°，实际 {thetaDegrees:0.##}°。");
        Assert.True(
            distanceToRightAngle < 10.0,
            $"角度应落在 45° 倍数之间，实际 {thetaDegrees:0.##}°（离半格点 {distanceToRightAngle:0.#}°）。");

        // 记录在案的角度与位姿角度必须一致（不能一个报 22° 一个停在 45°）。
        Assert.Equal(thetaDegrees, Math.Abs(turnedDegrees), precision: 6);
    }

    /// <summary>按住期间改按反向：角速度立刻反向，净角是两段代数和。</summary>
    [Fact]
    public void BeginManualTurn_LeftThenRight_ReversesDirection()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, 90.0, ("R01", new GridPosition(15, 15), 0.0));

        Assert.True(fleet.BeginManualTurn("R01", -1));
        for (int i = 0; i < 10; i++)
        {
            fleet.Step();
        }

        double afterLeft = fleet.GetSnapshot().Robots[0].Pose.ThetaRadians;

        // 改按右转：方向必须立刻反过来，不能让两个方向叠加成「不动」。
        Assert.True(fleet.BeginManualTurn("R01", 1));
        for (int i = 0; i < 10; i++)
        {
            fleet.Step();
        }

        double afterRight = fleet.GetSnapshot().Robots[0].Pose.ThetaRadians;

        // θ 顺时针为正：左转 0.5s 后应比起点小，再右转 0.5s 应把它加回去。
        double rightDelta = Pose2D.ShortestDeltaRadians(afterLeft, afterRight);
        Assert.True(
            rightDelta > 0.0,
            $"改按右转后应顺时针转，实际增量 {rightDelta * 180.0 / Math.PI:0.##}°。");

        Assert.True(fleet.EndManualTurn("R01", out double turnedDegrees));

        // 两段等长反向，净角应≈0——这正是「有符号净角」而不是「绝对值相加」的判据。
        Assert.True(
            Math.Abs(turnedDegrees) < 1.0,
            $"左右各转 45° 后净角应≈0，实际 {turnedDegrees:0.##}°。");
    }

    /// <summary>
    /// 机器人停在格内偏置位置 + 37° 朝向后设置 A* 目标：能到达，且全程无瞬移。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **这是「切换到自动路径必须从真实位姿重新规划」的核心判据**。
    /// 手动键控允许车停在格内任意一点、任意角度；此时若实现偷偷把位姿吸附到格心或
    /// 整角，位置就会凭空跳一次——本测试逐 tick 记录相邻位姿的最大位移，
    /// 一旦超过「速度上限 × 步长」就判定瞬移。
    /// </para>
    /// <para>
    /// 起点刻意做两件「难看」的事：偏离格心 0.2 倍格边长、朝向 37°。
    /// 两者都不是任何栅格或整角能表达的，正是要验证的输入。
    /// </para>
    /// </remarks>
    [Fact]
    public void SetGoal_FromOffsetPositionAndObliqueHeading_ReachesWithoutTeleport()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();

        const double maxSpeed = 1.5;
        const double acceleration = 2.0;
        const double angularSpeed = 180.0;

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);

        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        Pose2D startPose = new(
            center.XMeters + (map.CellSizeMeters * 0.2),
            center.YMeters - (map.CellSizeMeters * 0.15),
            37.0 * Math.PI / 180.0);

        fleet.AddRobot(new AgvRobot("R01", startPose, maxSpeed, acceleration, angularSpeed));

        Pose2D poseBefore = fleet.GetSnapshot().Robots[0].Pose;

        var goal = new GridPosition(10, 18);
        fleet.SetGoal("R01", goal);

        // 下目标本身不得改动位姿：从真实位姿重新规划，不吸附。
        Assert.Equal(poseBefore.XMeters, fleet.GetSnapshot().Robots[0].Pose.XMeters, precision: 12);
        Assert.Equal(poseBefore.YMeters, fleet.GetSnapshot().Robots[0].Pose.YMeters, precision: 12);
        Assert.Equal(poseBefore.ThetaRadians, fleet.GetSnapshot().Robots[0].Pose.ThetaRadians, precision: 12);

        // 单 tick 允许的最大位移 = 最高速度 × 步长，留 1% 余量吸收积分误差。
        double maxStepMeters = (maxSpeed * StepSeconds) * 1.01;
        double maxObservedStep = 0.0;
        Pose2D previous = poseBefore;

        DriveUntilArrived(
            fleet,
            "R01",
            () =>
            {
                Pose2D current = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01").Pose;
                double step = current.DistanceTo(previous);
                maxObservedStep = Math.Max(maxObservedStep, step);
                previous = current;
            },
            8000);

        AgvSnapshot robot = fleet.GetSnapshot().Robots.First(r => r.RobotId == "R01");
        Assert.Equal(goal, robot.Cell);

        Assert.True(
            maxObservedStep <= maxStepMeters,
            $"出现瞬移：单 tick 最大位移 {maxObservedStep:0.####} m，超过上限 {maxStepMeters:0.####} m。");
    }

    /// <summary>
    /// 手动直连 / 键盘手动 切换到自动路径后，不残留旧目标、旧路径、旧直连目标与旧预约。
    /// </summary>
    /// <remarks>
    /// 覆盖需求里列出的四处切换：AutoPath → ManualKeyboard、AutoPath → ManualDirect、
    /// ManualDirect → AutoPath、ManualKeyboard → AutoPath。
    /// 旧实现曾漏掉 <c>ManualDirectTarget</c>：先直连、再按 W、最后点新目的地，
    /// 车会朝那个已经作废的直连点开过去，因为调度器从没被通知「直连结束了」。
    /// </remarks>
    [Fact]
    public void ModeSwitch_ReleasesStaleIntentAndReservation()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5), 0.0));

        // AutoPath → ManualKeyboard：按 W 前进。
        fleet.SetGoal("R01", new GridPosition(10, 12));
        for (int i = 0; i < 40; i++)
        {
            fleet.Step();
        }

        Assert.True(fleet.PutManualForwardRun("R01", map.CellSizeMeters, out _));

        AgvSnapshot afterKeyboard = fleet.GetSnapshot().Robots[0];
        Assert.Null(afterKeyboard.GoalCell);
        Assert.Empty(afterKeyboard.RemainingPath);

        // 手动Keyboard → AutoPath：切回自动。此时车可能还在动，必须能正常接管。
        var newGoal = new GridPosition(20, 5);
        fleet.SetGoal("R01", newGoal);

        AgvSnapshot afterAuto = fleet.GetSnapshot().Robots[0];
        Assert.Equal(newGoal, afterAuto.GoalCell);
        Assert.Null(afterAuto.WaitingForRobotId);

        // ManualDirect → AutoPath：直连目标必须被清掉，不能留过期意图。
        Assert.True(fleet.StartManualDirectMove("R01", new GridPosition(20, 15), out string? reason), reason);

        for (int i = 0; i < 60; i++)
        {
            fleet.Step();
        }

        Assert.Equal(DispatchState.ManualDirect, fleet.GetSnapshot().Robots[0].State);

        var directThenAutoGoal = new GridPosition(10, 20);
        fleet.SetGoal("R01", directThenAutoGoal);

        // 切回自动后状态不能再停在 ManualDirect（那会让两个通道都不动它）。
        AgvSnapshot afterManualDirect = fleet.GetSnapshot().Robots[0];
        Assert.NotEqual(DispatchState.ManualDirect, afterManualDirect.State);
        Assert.Equal(directThenAutoGoal, afterManualDirect.GoalCell);
        Assert.Null(afterManualDirect.ManualDirectTarget);

        // 最终能真的到达，且旧预约没有把路锁死。
        DriveUntilArrived(fleet, "R01", null, 8000);
        Assert.Equal(directThenAutoGoal, fleet.GetSnapshot().Robots[0].Cell);
    }

    /// <summary>推进到到达或超时；每 tick 回调一次供测试采样位姿。</summary>
    private static void DriveUntilArrived(
        FleetSimulation fleet,
        string robotId,
        Action? onTick,
        int maxTicks)
    {
        for (int i = 0; i < maxTicks; i++)
        {
            fleet.Step();
            onTick?.Invoke();

            if (fleet.GetSnapshot().Robots.First(r => r.RobotId == robotId).State == DispatchState.Arrived)
            {
                return;
            }
        }
    }
}
