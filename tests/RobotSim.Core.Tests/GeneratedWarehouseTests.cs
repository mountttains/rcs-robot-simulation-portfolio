using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>随机仓库生成器必须可复现，并且主通道始终可通行。</summary>
public sealed class GeneratedWarehouseTests
{
    [Fact]
    public void SameSeed_ProducesSameWarehouse()
    {
        ShowcaseVenue first = ShowcaseVenue.CreateGeneratedWarehouse(20261201, "随机仓库");
        ShowcaseVenue second = ShowcaseVenue.CreateGeneratedWarehouse(20261201, "随机仓库");

        Assert.Equal(
            first.Map.Obstacles.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column),
            second.Map.Obstacles.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column));
        Assert.Equal(
            first.Stations.Stations.OrderBy(station => station.Id),
            second.Stations.Stations.OrderBy(station => station.Id));
    }

    [Fact]
    public void DifferentSeeds_ProduceDifferentRackLayouts()
    {
        ShowcaseVenue first = ShowcaseVenue.CreateGeneratedWarehouse(20261201, "随机仓库 A");
        ShowcaseVenue second = ShowcaseVenue.CreateGeneratedWarehouse(20261202, "随机仓库 B");

        var firstCells = new HashSet<GridPosition>(first.Map.Obstacles);
        Assert.False(firstCells.SetEquals(second.Map.Obstacles));
    }

    [Fact]
    public void GeneratedWarehouse_HasSolidRacksAndWideClearLanes()
    {
        ShowcaseVenue venue = ShowcaseVenue.CreateGeneratedWarehouse(20261201, "随机仓库");

        Assert.True(venue.Map.ObstacleCount > 100);
        Assert.True(venue.Lanes.Count >= 8);

        foreach (ZoneRect lane in venue.Lanes)
        {
            Assert.All(
                lane.Expand(),
                cell => Assert.True(venue.Map.IsWalkable(cell), $"主通道格 {cell} 不应被货架占用。"));
        }

        Assert.Equal(6, venue.Stations.GetByKind(StationKind.Pickup).Count);
        Assert.Equal(4, venue.Stations.GetByKind(StationKind.Drop).Count);
        Assert.Equal(4, venue.Stations.GetByKind(StationKind.Charging).Count);
    }
}
