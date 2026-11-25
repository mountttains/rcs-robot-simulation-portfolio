using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 交通控制测试：整段独占、等待关系、死锁检测。
/// 这些判据直接对应设计方案 9.2 的调度正确性要求。
/// </summary>
public class TrafficControllerTests
{
    private static TrafficController CreateController(GridMap? map = null) =>
        new(new IntersectionMap(map ?? PathfindingTestMaps.CreateEmpty()));

    private static GridPosition[] Segment(int row, int fromColumn, int toColumn)
    {
        var cells = new GridPosition[toColumn - fromColumn + 1];
        for (int i = 0; i < cells.Length; i++)
        {
            cells[i] = new GridPosition(row, fromColumn + i);
        }

        return cells;
    }

    [Fact]
    public void TryReserve_EmptySegment_IsGranted()
    {
        TrafficController controller = CreateController();

        ReservationResult result = controller.TryReserve("R01", Array.Empty<GridPosition>());

        Assert.True(result.IsGranted);
    }

    [Fact]
    public void TryReserve_FreeSegment_GrantsAndOccupiesAllCells()
    {
        TrafficController controller = CreateController();
        GridPosition[] segment = Segment(5, 5, 7);

        ReservationResult result = controller.TryReserve("R01", segment);

        Assert.True(result.IsGranted);
        Assert.All(segment, cell => Assert.Equal("R01", controller.Table.GetOwner(cell)));
        Assert.Equal(3, controller.Table.OccupiedCount);
    }

    [Fact]
    public void TryReserve_Conflict_RejectsWholeSegmentAtomically()
    {
        // 核心不变量：任一格冲突则一段都不拿。部分授予会让两台车在中间相遇。
        TrafficController controller = CreateController();
        controller.TryReserve("R02", new[] { new GridPosition(5, 7) });

        GridPosition[] segment = Segment(5, 5, 8);
        ReservationResult result = controller.TryReserve("R01", segment);

        Assert.False(result.IsGranted);
        Assert.Equal(ReservationOutcome.BlockedByOccupancy, result.Outcome);
        Assert.Equal("R02", result.BlockingRobotId);
        Assert.Equal(new GridPosition(5, 7), result.BlockingCell);

        // 关键的原子性判据：前面几格也不能被拿走。
        Assert.Null(controller.Table.GetOwner(new GridPosition(5, 5)));
        Assert.Null(controller.Table.GetOwner(new GridPosition(5, 6)));
    }

    [Fact]
    public void TryReserve_HoldingAndRequestingNewCell_SwapsReservation()
    {
        // 换约语义：持有一格时申请下一格，旧格在新格拿到后才释放。
        // 这是机器人的正常行进方式，禁止它就等于让机器人永远无法前进。
        TrafficController controller = CreateController();
        var cellA = new GridPosition(5, 5);
        var cellB = new GridPosition(5, 6);

        controller.TryReserve("R01", new[] { cellA });
        ReservationResult swap = controller.TryReserve("R01", new[] { cellA, cellB });

        Assert.True(swap.IsGranted);
        Assert.Equal("R01", controller.Table.GetOwner(cellB));

        // 再走一步，cellA 才被释放。
        controller.TryReserve("R01", new[] { cellB });
        Assert.Null(controller.Table.GetOwner(cellA));
        Assert.Equal("R01", controller.Table.GetOwner(cellB));
    }

    [Fact]
    public void Release_FreesAllHeldCells()
    {
        TrafficController controller = CreateController();
        GridPosition[] segment = Segment(5, 5, 7);
        controller.TryReserve("R01", segment);

        Assert.True(controller.Release("R01"));

        Assert.All(segment, cell => Assert.Null(controller.Table.GetOwner(cell)));
        Assert.Equal(0, controller.Table.OccupiedCount);
        Assert.Equal(0, controller.HoldingCount);
    }

    [Fact]
    public void Release_AllowsAnotherRobotToReserve()
    {
        TrafficController controller = CreateController();
        GridPosition[] segment = Segment(5, 5, 6);
        controller.TryReserve("R01", segment);

        Assert.False(controller.TryReserve("R02", segment).IsGranted);

        controller.Release("R01");

        Assert.True(controller.TryReserve("R02", segment).IsGranted);
    }

    [Fact]
    public void Release_UnknownRobot_IsHarmless()
    {
        TrafficController controller = CreateController();

        Assert.True(controller.Release("R99"));
    }

    [Fact]
    public void GetHeldCells_ReturnsReservedSegment()
    {
        TrafficController controller = CreateController();
        GridPosition[] segment = Segment(3, 4, 6);
        controller.TryReserve("R01", segment);

        IReadOnlyList<GridPosition> held = controller.GetHeldCells("R01");

        Assert.Equal(segment, held);
    }

    [Fact]
    public void FindDeadlockCycle_NoWait_ReturnsEmpty()
    {
        TrafficController controller = CreateController();
        controller.TryReserve("R01", Segment(5, 5, 6));

        Assert.Empty(controller.FindDeadlockCycle());
    }

    [Fact]
    public void FindDeadlockCycle_MutualWait_DetectsCycle()
    {
        // 构造经典死锁：R01 占 A 想进 B，R02 占 B 想进 A。
        // 这就是两个机器人在窄道相向而行时的真实情形。
        TrafficController controller = CreateController();

        var cellA = new GridPosition(5, 5);
        var cellB = new GridPosition(5, 6);

        Assert.True(controller.TryReserve("R01", new[] { cellA }).IsGranted);
        Assert.True(controller.TryReserve("R02", new[] { cellB }).IsGranted);

        // 各自申请对方所在的格：都失败，并建立 R01→R02、R02→R01 的等待关系。
        Assert.False(controller.TryReserve("R01", new[] { cellA, cellB }).IsGranted);
        Assert.False(controller.TryReserve("R02", new[] { cellB, cellA }).IsGranted);

        IReadOnlyList<string> cycle = controller.FindDeadlockCycle();

        Assert.NotEmpty(cycle);
        Assert.Contains("R01", cycle);
        Assert.Contains("R02", cycle);
    }

    [Fact]
    public void FindDeadlockCycle_ChainWaitWithoutCycle_ReturnsEmpty()
    {
        // 单链等待（R01 等 R02，R02 不等人）不是死锁，最终会自然解开。
        TrafficController controller = CreateController();

        var cellA = new GridPosition(5, 5);
        var cellB = new GridPosition(5, 6);

        controller.TryReserve("R02", new[] { cellB });
        controller.TryReserve("R01", new[] { cellA, cellB });

        Assert.Empty(controller.FindDeadlockCycle());
    }

    [Fact]
    public void BreakReservation_ReleasesAndClearsWaitRelation()
    {
        TrafficController controller = CreateController();

        var cellA = new GridPosition(5, 5);
        controller.TryReserve("R01", new[] { cellA });

        Assert.True(controller.BreakReservation("R01"));
        Assert.Null(controller.Table.GetOwner(cellA));
    }

    [Fact]
    public void TryReserve_AfterGrant_ClearsWaitRelation()
    {
        TrafficController controller = CreateController();
        var blocker = new GridPosition(5, 7);
        controller.TryReserve("R02", new[] { blocker });

        // 制造一次等待：R01 先占自己一格，再申请含被占格的一段。
        controller.TryReserve("R01", new[] { new GridPosition(5, 5) });
        ReservationResult blocked = controller.TryReserve("R01", Segment(5, 5, 8));
        Assert.False(blocked.IsGranted);
        Assert.Equal("R02", blocked.BlockingRobotId);

        controller.Release("R02");
        ReservationResult retry = controller.TryReserve("R01", Segment(5, 5, 8));

        Assert.True(retry.IsGranted);
        Assert.Empty(controller.FindDeadlockCycle());
    }

    [Fact]
    public void Reset_ClearsEverything()
    {
        TrafficController controller = CreateController();
        controller.TryReserve("R01", Segment(5, 5, 6));

        controller.Reset();

        Assert.Equal(0, controller.Table.OccupiedCount);
        Assert.Equal(0, controller.HoldingCount);
        Assert.Empty(controller.FindDeadlockCycle());
    }

    [Fact]
    public void RequiresExclusiveReservation_BoundaryCellsAreNotIntersections()
    {
        // 直道与边界（2～3 个邻格）不需要独占，否则吞吐量会塔掉。
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var intersections = new IntersectionMap(map);

        // 四个角只有 2 个邻格，肯定不是路口。
        Assert.False(intersections.IsIntersection(new GridPosition(0, 0)));
        Assert.False(intersections.IsIntersection(new GridPosition(0, 29)));
        Assert.False(intersections.IsIntersection(new GridPosition(29, 0)));
        Assert.False(intersections.IsIntersection(new GridPosition(29, 29)));

        // 边界中间格有 3 个邻格，按阈值算作丁字路口。
        Assert.True(intersections.IsIntersection(new GridPosition(0, 15)));

        // 内部格四邻皆通，是路口。
        Assert.True(intersections.IsIntersection(new GridPosition(15, 15)));
    }

    [Fact]
    public void IntersectionMap_ObstacleIsNeverIntersection()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var intersections = new IntersectionMap(map);

        foreach (GridPosition obstacle in map.Obstacles)
        {
            Assert.False(intersections.IsIntersection(obstacle));
        }
    }

    [Fact]
    public void IntersectionMap_CountWalkableNeighborsMatchesMap()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var intersections = new IntersectionMap(map);

        // 左上角只有右、下两个邻格。
        Assert.Equal(2, intersections.CountWalkableNeighbors(new GridPosition(0, 0)));

        // 内部格四邻皆通。
        Assert.Equal(4, intersections.CountWalkableNeighbors(new GridPosition(15, 15)));
    }
}
