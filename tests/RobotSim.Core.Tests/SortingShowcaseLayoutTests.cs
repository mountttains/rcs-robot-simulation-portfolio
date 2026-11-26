using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 示例分拣场地测试：布局必须与默认地图相容，且每个站点都可达。
/// 布局硬编码的数字一旦与地图变化脱节，演示就会莫名其妙跑不通，
/// 因此把它钉死在测试里。
/// </summary>
public class SortingShowcaseLayoutTests
{
    private static GridMap DefaultMap() => PathfindingTestMaps.CreateWallWithGap();

    [Fact]
    public void Create_ProducesStationsOnDefaultMap_WithoutProblems()
    {
        GridMap map = DefaultMap();
        StationMap stations = SortingShowcaseLayout.Create();

        Assert.Empty(SortingShowcaseLayout.Validate(map, stations));
    }

    [Fact]
    public void Create_HasBothPickupAndDropStations()
    {
        StationMap stations = SortingShowcaseLayout.Create();

        Assert.NotEmpty(stations.GetByKind(StationKind.Pickup));
        Assert.NotEmpty(stations.GetByKind(StationKind.Drop));

        // 充电位必须是多个：只有 C1 一个时「最近充电位」等于「全部回同一格」，
        // 多车回流会在那一个格口排队。
        Assert.True(stations.GetByKind(StationKind.Charging).Count > 1);
    }

    [Fact]
    public void Create_PickupsAndDrops_AreOnOppositeSidesOfWall()
    {
        // 默认地图第 15 行是墙。上货在上侧、卸货在下侧，
        // 机器人必须穿缺口，才能暴露交通管控问题。
        StationMap stations = SortingShowcaseLayout.Create();

        foreach (Station pickup in stations.GetByKind(StationKind.Pickup))
        {
            Assert.True(pickup.Cell.Row < 15, $"上货站 {pickup.Id} 应在墙的上侧。");
        }

        foreach (Station drop in stations.GetByKind(StationKind.Drop))
        {
            Assert.True(drop.Cell.Row > 15, $"卸货站 {drop.Id} 应在墙的下侧。");
        }
    }

    [Fact]
    public void EveryStation_IsReachableFromEveryCorner()
    {
        // 「站点能放」不等于「站点能到」。这里对每个站点从四个角各规划一次，
        // 全部必须成功——否则演示时会出现「任务创建成功但车永远到不了」。
        GridMap map = DefaultMap();
        StationMap stations = SortingShowcaseLayout.Create();

        GridPosition[] corners =
        [
            new(2, 2), new(2, 27), new(27, 2), new(27, 27),
        ];

        foreach (Station station in stations.Stations)
        {
            foreach (GridPosition corner in corners)
            {
                PathResult result = Pathfinder.FindPath(map, corner, station.Cell);
                Assert.True(
                    result.Success,
                    $"从 {corner} 到站点 {station.Id}（{station.Cell}）不可达：{result.FailureReason}");
            }
        }
    }

    [Fact]
    public void Create_RespectsDwellConfiguration()
    {
        StationMap stations = SortingShowcaseLayout.Create(pickupDwellSeconds: 1.5, dropDwellSeconds: 3.0);

        Assert.All(stations.GetByKind(StationKind.Pickup), s => Assert.Equal(1.5, s.DwellSeconds));
        Assert.All(stations.GetByKind(StationKind.Drop), s => Assert.Equal(3.0, s.DwellSeconds));
    }

    [Fact]
    public void Create_DropStationsAreNotAlignedWithPickups()
    {
        // 卸货口列位置错开是有意的：路线斜向交叉才能看出调度效果。
        // 若两者对齐，机器人各走各的平行线，拥堵永远不会发生。
        StationMap stations = SortingShowcaseLayout.Create();

        int[] pickupColumns = stations.GetByKind(StationKind.Pickup).Select(s => s.Cell.Column).ToArray();
        int[] dropColumns = stations.GetByKind(StationKind.Drop).Select(s => s.Cell.Column).ToArray();

        Assert.NotEqual(pickupColumns, dropColumns);
    }
}
