using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 区域表的结构性不变量。区域语义尚未定义，这里只钉住「结构与几何」这一层：
/// 什么算合法数据、什么必须在构造期就拒绝。
/// </summary>
public class ZoneMapTests
{
    private static ZoneMap Empty() => ZoneMap.Empty;

    [Fact]
    public void Empty_HasNoZones()
    {
        Assert.Equal(0, Empty().Count);
        Assert.Null(Empty().FindById("Z1"));
        Assert.Null(Empty().FindByCell(new GridPosition(1, 1)));
    }

    [Fact]
    public void Create_SortsAndDeduplicatesCells()
    {
        // 顺序无关、重复无关：同一个区域无论用什么顺序写，加载后必须完全相同，
        // 否则「往返一致」这条判据会因为输入顺序不同而飘。
        Zone zone = Zone.Create(
            "Z1",
            new[]
            {
                new GridPosition(2, 2), new GridPosition(1, 1),
                new GridPosition(2, 2), new GridPosition(1, 2),
            });

        Assert.Equal(3, zone.CellCount);
        Assert.Equal(
            new[] { new GridPosition(1, 1), new GridPosition(1, 2), new GridPosition(2, 2) },
            zone.Cells);
    }

    [Fact]
    public void Create_RejectsEmptyCellSet()
    {
        // 空区域没有意义：它永远不会命中任何格，却会占一个标识。
        Assert.Throws<ArgumentException>(() => Zone.Create("Z1", Array.Empty<GridPosition>()));
    }

    [Fact]
    public void Create_RejectsBlankId()
    {
        Assert.Throws<ArgumentException>(() => Zone.Create("  ", new[] { new GridPosition(1, 1) }));
    }

    [Fact]
    public void Create_TreatsBlankNameAndKindAsUnspecified()
    {
        Zone zone = Zone.Create("Z1", new[] { new GridPosition(1, 1) }, name: "", kind: "   ");

        Assert.Null(zone.Name);
        Assert.Null(zone.Kind);
    }

    [Fact]
    public void ZoneMap_RejectsDuplicateId()
    {
        Zone a = Zone.Create("Z1", new[] { new GridPosition(1, 1) });
        Zone b = Zone.Create("Z1", new[] { new GridPosition(2, 2) });

        Assert.Throws<ArgumentException>(() => new ZoneMap(new[] { a, b }));
    }

    [Fact]
    public void ZoneMap_RejectsOverlapAndNamesBoth()
    {
        Zone a = Zone.Create("Z1", new[] { new GridPosition(5, 5) });
        Zone b = Zone.Create("Z2", new[] { new GridPosition(5, 5) });

        var ex = Assert.Throws<ArgumentException>(() => new ZoneMap(new[] { a, b }));

        // 报错必须同时给出两个区域标识：只说「有重叠」等于让人自己翻文件找。
        Assert.Contains("Z1", ex.Message);
        Assert.Contains("Z2", ex.Message);
        Assert.Contains("(5, 5)", ex.Message);
    }

    [Fact]
    public void ZoneMap_FindByCell_ReturnsOwningZone()
    {
        Zone a = Zone.Create("Z1", new[] { new GridPosition(1, 1), new GridPosition(1, 2) });
        Zone b = Zone.Create("Z2", new[] { new GridPosition(2, 2) });
        var map = new ZoneMap(new[] { a, b });

        Assert.Equal("Z1", map.FindByCell(new GridPosition(1, 2))!.Id);
        Assert.Equal("Z2", map.FindByCell(new GridPosition(2, 2))!.Id);
        Assert.Null(map.FindByCell(new GridPosition(9, 9)));
    }

    [Fact]
    public void Validate_AcceptsZonesOnFreeCells()
    {
        var road = new GridMap(10, 10, 0.5, new[] { new GridPosition(9, 9) });
        Zone zone = Zone.Create("Z1", new[] { new GridPosition(1, 1), new GridPosition(2, 2) });

        Assert.Empty(new ZoneMap(new[] { zone }).Validate(road));
    }

    [Fact]
    public void Validate_ReportsObstacleCell()
    {
        // 区域被用来框定「可用范围」；范围内含不可通行格，任何按区域生效的规则
        // 都会给机器人提出做不到的要求，所以直接判不相容。
        var road = new GridMap(10, 10, 0.5, new[] { new GridPosition(2, 2) });
        Zone zone = Zone.Create("Z1", new[] { new GridPosition(1, 1), new GridPosition(2, 2) });

        IReadOnlyList<string> problems = new ZoneMap(new[] { zone }).Validate(road);

        Assert.Single(problems);
        Assert.Contains("Z1", problems[0]);
        Assert.Contains("(2, 2)", problems[0]);
    }

    [Fact]
    public void Validate_ReportsOutOfBoundsCell()
    {
        var road = new GridMap(10, 10, 0.5);
        Zone zone = Zone.Create("Z1", new[] { new GridPosition(50, 1) });

        IReadOnlyList<string> problems = new ZoneMap(new[] { zone }).Validate(road);

        Assert.Single(problems);
        Assert.Contains("超出地图范围", problems[0]);
    }

    [Fact]
    public void Validate_ReportsEachBrokenZoneOnce()
    {
        // 一个区域可能踩到多个障碍格，但只需要报一条：同一个区域报十遍不增加信息量。
        var road = new GridMap(10, 10, 0.5, new[]
        {
            new GridPosition(1, 1), new GridPosition(1, 2),
        });
        Zone zone = Zone.Create("Z1", new[] { new GridPosition(1, 1), new GridPosition(1, 2) });

        Assert.Single(new ZoneMap(new[] { zone }).Validate(road));
    }

    [Fact]
    public void Validate_IsDeterministicAcrossRuns()
    {
        // 问题清单按区域标识排序，保证同一份数据每次得到同样的提示顺序。
        var road = new GridMap(10, 10, 0.5, new[]
        {
            new GridPosition(1, 1), new GridPosition(2, 2),
        });

        Zone b = Zone.Create("Z-B", new[] { new GridPosition(2, 2) });
        Zone a = Zone.Create("Z-A", new[] { new GridPosition(1, 1) });
        var zones = new ZoneMap(new[] { b, a });

        Assert.Equal(new[] { "Z-A", "Z-B" }, zones.Validate(road).Select(p => p.Split(' ')[1]));
    }

    [Fact]
    public void ZoneRange_ExpandCoversRectangleInRowMajorOrder()
    {
        var rect = new ZoneRect(2, 3, 2, 2);

        Assert.Equal(
            new[]
            {
                new GridPosition(2, 3), new GridPosition(2, 4),
                new GridPosition(3, 3), new GridPosition(3, 4),
            },
            rect.Expand());
    }

    [Fact]
    public void ShowcaseZones_AreTwoDisjointZonesOnDefaultMap()
    {
        ZoneMap zones = SortingShowcaseZones.Create();

        Assert.Equal(2, zones.Count);
        Assert.Empty(zones.Validate(PathfindingTestMaps.CreateWallWithGap()));
        Assert.NotNull(zones.FindById(SortingShowcaseZones.PickupZoneId));
        Assert.NotNull(zones.FindById(SortingShowcaseZones.DropZoneId));
    }

    [Fact]
    public void ShowcaseZones_ContainTheirStations()
    {
        // 区域与站点是两套独立定义，最容易出的错是「站点挪了、区域忘了挪」。
        // 用测试钉住「每个上货站都在上货区内、每个卸货站都在卸货区内」。
        ZoneMap zones = SortingShowcaseZones.Create();
        StationMap stations = SortingShowcaseLayout.Create();

        foreach (Station pickup in stations.GetByKind(StationKind.Pickup))
        {
            Assert.Equal(
                SortingShowcaseZones.PickupZoneId,
                zones.FindByCell(pickup.Cell)?.Id);
        }

        foreach (Station drop in stations.GetByKind(StationKind.Drop))
        {
            Assert.Equal(
                SortingShowcaseZones.DropZoneId,
                zones.FindByCell(drop.Cell)?.Id);
        }
    }
}
