using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 默认分拣中心场地：固定 30×30 底图、双 T 形工作带、外侧站点。
/// </summary>
public class SortingCenterVenueLayoutTests
{
    [Fact]
    public void ApplicationDefaultVenue_IsRackAisle()
    {
        Assert.Equal("rack-aisle", ShowcaseVenue.Default.Id);
    }

    [Fact]
    public void DefaultVenue_UsesWideWorkAreaAndRequestedStationCounts()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        double width = venue.FocusBounds.RightMeters - venue.FocusBounds.LeftMeters;
        double height = venue.FocusBounds.BottomMeters - venue.FocusBounds.TopMeters;

        Assert.True(width / height > 1.3);
        Assert.Equal(3, venue.Stations.GetByKind(StationKind.Pickup).Count);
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
    public void SortingCenterVenue_UsesDoubleTWorkAreas()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        HashSet<RobotSim.Core.Map.GridPosition> workCells = venue.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();

        Assert.Equal(3, venue.Lanes.Count);
        Assert.NotEmpty(workCells);
        Assert.All(workCells, cell => Assert.True(venue.Map.IsWalkable(cell)));
    }

    [Fact]
    public void SortingCenterVenue_HasThreePickupsAndMoreDropsOutsideWorkAreas()
    {
        ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst("sorting-center");
        HashSet<RobotSim.Core.Map.GridPosition> workCells = venue.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();

        IReadOnlyList<Station> pickups =
            venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            venue.Stations.GetByKind(StationKind.Drop);

        Assert.Equal(3, pickups.Count);
        Assert.True(drops.Count >= 10);
        Assert.All(pickups, station => Assert.DoesNotContain(station.Cell, workCells));
        Assert.All(drops, station => Assert.DoesNotContain(station.Cell, workCells));
    }
}
