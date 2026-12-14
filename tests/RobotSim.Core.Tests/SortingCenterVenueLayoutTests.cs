using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 默认分拣中心场地：固定 30×30 底图、双 T 形工作带、外侧站点。
/// </summary>
public class SortingCenterVenueLayoutTests
{
    [Fact]
    public void ApplicationDefaultVenue_IsSortingCenter()
    {
        Assert.Equal("sorting-center", ShowcaseVenue.Default.Id);
    }

    [Fact]
    public void DefaultVenue_HasFivePickupsAndTenDrops()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;

        Assert.Equal(5, venue.Stations.GetByKind(StationKind.Pickup).Count);
        Assert.Equal(10, venue.Stations.GetByKind(StationKind.Drop).Count);
    }

    [Fact]
    public void StaticVenues_OnlyWorkAreasAreWalkable_AndStationsHaveServiceCells()
    {
        foreach (ShowcaseVenue venue in ShowcaseVenue.All.Where(
            candidate => candidate.GenerationSeed is null))
        {
            var allowed = venue.Lanes
                .SelectMany(lane => lane.Expand())
                .ToHashSet();

            for (int row = 0; row < venue.Map.Rows; row++)
            {
                for (int column = 0; column < venue.Map.Columns; column++)
                {
                    var cell = new RobotSim.Core.Map.GridPosition(row, column);
                    if (!allowed.Contains(cell))
                    {
                        Assert.False(
                            venue.Map.IsWalkable(cell),
                            $"{venue.Id} 的深色格 {cell} 不应可通行。");
                    }
                }
            }

            foreach (Station station in venue.Stations.Stations)
            {
                GridPosition serviceCell =
                    StationServiceCell.Resolve(venue.Map, station);
                Assert.True(venue.Map.IsWalkable(serviceCell));
                if (station.Kind is StationKind.Pickup or StationKind.Drop)
                {
                    Assert.False(venue.Map.IsWalkable(station.Cell));
                    Assert.NotEqual(station.Cell, serviceCell);
                }
            }
        }
    }

    [Fact]
    public void SortingCenterVenue_UsesOriginalDoubleTWorkAreas()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        HashSet<RobotSim.Core.Map.GridPosition> workCells = venue.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();

        Assert.Equal(3, venue.Lanes.Count);
        Assert.Contains(
            venue.Lanes,
            lane => lane.StartRow == 2 &&
                    lane.StartColumn == 2 &&
                    lane.RowCount == 27 &&
                    lane.ColumnCount == 4);
        Assert.NotEmpty(workCells);
        Assert.All(workCells, cell => Assert.True(venue.Map.IsWalkable(cell)));
    }

    [Fact]
    public void ReturnAisleVariant_UsesWiderLeftTrunkAndRightReturnAisle()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(
            "sorting-center-return-aisle");
        HashSet<RobotSim.Core.Map.GridPosition> workCells = venue.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();

        Assert.Equal(4, venue.Lanes.Count);
        Assert.Contains(
            venue.Lanes,
            lane => lane.StartRow == 2 &&
                    lane.StartColumn == 2 &&
                    lane.RowCount == 27 &&
                    lane.ColumnCount == 6);
        Assert.Contains(
            venue.Lanes,
            lane => lane.StartRow == 5 &&
                    lane.StartColumn == 25 &&
                    lane.RowCount == 19 &&
                    lane.ColumnCount == 3);
        Assert.NotEmpty(workCells);
        Assert.All(workCells, cell => Assert.True(venue.Map.IsWalkable(cell)));
    }

    [Fact]
    public void SortingCenterVenue_HasThreeLeftAndTwoRightPickupsOutsideWorkAreas()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        HashSet<RobotSim.Core.Map.GridPosition> workCells = venue.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();

        IReadOnlyList<Station> pickups =
            venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            venue.Stations.GetByKind(StationKind.Drop);

        Assert.Equal(3, pickups.Count(station => station.Cell.Column == 1));
        Assert.Equal(2, pickups.Count(station => station.Cell.Column == 28));
        Assert.True(drops.Count >= 10);
        Assert.All(pickups, station => Assert.DoesNotContain(station.Cell, workCells));
        Assert.All(drops, station => Assert.DoesNotContain(station.Cell, workCells));
    }
}
