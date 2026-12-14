using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public class LoadedMapSceneTests
{
    [Fact]
    public void SampleFile_AssemblesAsVenueWithChargingStandbyCells()
    {
        MapLoadResult load = MapFileService.Load(SampleMapPath());
        Assert.True(load.Success, string.Join(" / ", load.Problems));
        GridMap map = Assert.IsType<GridMap>(load.Map);
        StationMap stations = Assert.IsType<StationMap>(load.Stations);
        ZoneMap zones = Assert.IsType<ZoneMap>(load.Zones);

        ShowcaseVenue venue = ShowcaseVenue.CreateLoaded(
            "file-sorting-showcase",
            load.Name,
            map,
            stations,
            zones);

        Assert.Equal("file-sorting-showcase", venue.Id);
        Assert.Equal("分拣示例场地", venue.Name);
        Assert.Equal(map.ObstacleCount, venue.Map.ObstacleCount);
        Assert.Equal(stations.Count, venue.Stations.Count);
        Assert.Equal(4, venue.StandbyCells.Count);
        Assert.All(
            venue.StandbyCells,
            cell => Assert.Equal(StationKind.Charging, venue.Stations.FindByCell(cell)!.Kind));
        Assert.Empty(venue.Lanes);
        Assert.Null(venue.GenerationSeed);
    }

    [Fact]
    public void LoadedMap_WithoutBusinessStations_UsesFirstWalkableCell()
    {
        var map = new GridMap(4, 5, 0.5, new[] { new GridPosition(0, 0) });

        ShowcaseVenue venue = ShowcaseVenue.CreateLoaded(
            "manual-map",
            "空白手动地图",
            map,
            StationMap.Empty,
            ZoneMap.Empty);

        Assert.Equal(new GridPosition(0, 1), Assert.Single(venue.StandbyCells));
    }

    [Fact]
    public void LoadedMap_UsesParkingCellsWhenChargingIsAbsent()
    {
        var map = new GridMap(5, 5, 0.5);
        var stations = new StationMap(new[]
        {
            Station.Create("PARK1", StationKind.Parking, new GridPosition(3, 3)),
        });

        ShowcaseVenue venue = ShowcaseVenue.CreateLoaded(
            "parking-map",
            null,
            map,
            stations,
            ZoneMap.Empty);

        Assert.Equal(new GridPosition(3, 3), Assert.Single(venue.StandbyCells));
        Assert.Equal("自定义地图", venue.Name);
    }

    [Fact]
    public void LoadedMap_UnreachableStation_IsRejectedBeforeActivation()
    {
        var obstacles = Enumerable.Range(0, 5)
            .Select(row => new GridPosition(row, 2))
            .ToArray();
        var map = new GridMap(5, 5, 0.5, obstacles);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(2, 4)),
        });

        InvalidOperationException exception = Assert.Throws<InvalidOperationException>(
            () => ShowcaseVenue.CreateLoaded(
                "blocked-map",
                "不可达地图",
                map,
                stations,
                ZoneMap.Empty));

        Assert.Contains("不可达", exception.Message);
        Assert.Contains("P1", exception.Message);
    }

    private static string SampleMapPath()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "docs",
                "maps",
                "sorting-showcase.json");
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException("未能定位 docs/maps/sorting-showcase.json。");
    }
}
