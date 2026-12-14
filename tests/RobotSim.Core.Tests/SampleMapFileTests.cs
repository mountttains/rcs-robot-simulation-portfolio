using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 仓库内的示例地图文件必须能被真实解析器读入，且与 <see cref="SortingShowcaseLayout"/> 一致。
/// </summary>
/// <remarks>
/// 这条测试存在的理由：示例文件是**手写**的 JSON，很容易与代码里的布局悄悄分叉
/// （改了列位置却忘了改文件）。用测试把两者钉在一起，分叉立刻暴露。
/// </remarks>
public class SampleMapFileTests
{
    /// <summary>从测试输出目录回溯到仓库根的示例地图路径。</summary>
    private static string MapPath(string fileName)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);

        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                "docs",
                "maps",
                fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }

            directory = directory.Parent;
        }

        throw new FileNotFoundException($"未能定位 docs/maps/{fileName}。");
    }

    private static string SampleMapPath() => MapPath("sorting-showcase.json");

    [Fact]
    public void SampleFile_LoadsSuccessfully()
    {
        MapLoadResult result = MapFileService.Load(SampleMapPath());

        Assert.True(result.Success, string.Join(" / ", result.Problems));
        Assert.Equal("分拣示例场地", result.Name);
    }

    [Fact]
    public void SampleFile_IsSchemaVersion2_AndNotLegacy()
    {
        // 示例地图是升级后的参照物：它必须已经是当前版本，否则「v2 往返一致」
        // 这类判据拿不到真实样本。
        MapLoadResult result = MapFileService.Load(SampleMapPath());

        Assert.True(result.Success);
        Assert.Equal(MapFileService.CurrentSchemaVersion, result.SchemaVersion);
        Assert.False(result.IsLegacyVersion);
    }

    [Fact]
    public void SampleFile_MatchesShowcaseZones()
    {
        // 与站点同理：区域写在 JSON 里、也写在代码里，两者必须完全一致。
        // 「站点挪了、区域忘了挪」这类分叉只有把两边钉起来才会暴露。
        MapLoadResult result = MapFileService.Load(SampleMapPath());
        Assert.True(result.Success);

        ZoneMap expected = SortingShowcaseZones.Create();

        Assert.Equal(expected.Count, result.Zones!.Count);

        foreach (Zone zone in expected.Zones)
        {
            Zone? actual = result.Zones.FindById(zone.Id);
            Assert.NotNull(actual);
            Assert.Equal(zone.Name, actual!.Name);
            Assert.Equal(zone.Kind, actual.Kind);
            Assert.Equal(zone.Cells, actual.Cells);
        }
    }

    [Fact]
    public void SampleFile_MatchesShowcaseLayout()
    {
        // 文件里的站点集合必须与代码生成的布局完全相同，包括坐标与停留时长。
        MapLoadResult result = MapFileService.Load(SampleMapPath());
        Assert.True(result.Success);

        StationMap expected = SortingShowcaseLayout.Create();

        Assert.Equal(expected.Count, result.Stations!.Count);

        foreach (Station station in expected.Stations)
        {
            Station? actual = result.Stations.FindById(station.Id);
            Assert.NotNull(actual);
            Assert.Equal(station.Kind, actual!.Kind);
            Assert.Equal(station.Cell, actual.Cell);
            Assert.Equal(station.DwellSeconds, actual.DwellSeconds, precision: 9);
        }
    }

    [Fact]
    public void SampleFile_MatchesDefaultWallMap()
    {
        // 障碍必须与代码里的默认地图（第 15 行带缺口的墙）完全一致。
        MapLoadResult result = MapFileService.Load(SampleMapPath());
        Assert.True(result.Success);

        GridMap expected = PathfindingTestMaps.CreateWallWithGap();

        Assert.Equal(expected.Rows, result.Map!.Rows);
        Assert.Equal(expected.Columns, result.Map.Columns);
        Assert.Equal(expected.CellSizeMeters, result.Map.CellSizeMeters, precision: 9);
        Assert.Equal(expected.ObstacleCount, result.Map.ObstacleCount);

        foreach (GridPosition obstacle in expected.Obstacles)
        {
            Assert.True(result.Map.IsObstacle(obstacle), $"{obstacle} 应为障碍格。");
        }
    }

    [Fact]
    public void SampleFile_RoundTripsThroughSerializer()
    {
        // 把加载到的内容重新序列化，再解析一次，结果必须一致。
        // 这条能抓到「读取时静默补默认值」这类不对称问题。
        MapLoadResult first = MapFileService.Load(SampleMapPath());
        Assert.True(first.Success);

        string reserialized = MapFileService.Serialize(first.Map!, first.Stations!, first.Name, first.Zones);
        MapLoadResult second = MapFileService.Parse(reserialized);

        Assert.True(second.Success);
        Assert.Equal(first.Map!.ObstacleCount, second.Map!.ObstacleCount);
        Assert.Equal(first.Stations!.Count, second.Stations!.Count);
        Assert.Equal(first.Zones!.Count, second.Zones!.Count);
        Assert.Equal(first.Name, second.Name);
    }

    [Theory]
    [InlineData("sorting-center.json", "sorting-center")]
    [InlineData("warehouse-a.json", "warehouse-a")]
    [InlineData("warehouse-b.json", "warehouse-b")]
    [InlineData("warehouse-c.json", "warehouse-c")]
    public void BuiltInMapJson_LoadsAndAssemblesToMatchingVenue(
        string fileName,
        string venueId)
    {
        MapLoadResult result = MapFileService.Load(MapPath(fileName));
        Assert.True(result.Success, string.Join(" / ", result.Problems));

        ShowcaseVenue source = Assert.Single(
            ShowcaseVenue.Selectable,
            venue => string.Equals(venue.Id, venueId, StringComparison.Ordinal));
        Assert.Equal(source.Name, result.Name);
        Assert.Equal(source.Map.Rows, result.Map!.Rows);
        Assert.Equal(source.Map.Columns, result.Map.Columns);
        Assert.Equal(
            source.Map.CellSizeMeters,
            result.Map.CellSizeMeters,
            precision: 9);
        Assert.Equal(source.Stations.Count, result.Stations!.Count);
        Assert.Equal(source.Zones.Count, result.Zones!.Count);
        Assert.Same(
            source,
            ShowcaseVenue.FindEquivalentBuiltIn(
                result.Map,
                result.Stations,
                result.Zones));

        var stationCells = source.Stations.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        for (int row = 0; row < source.Map.Rows; row++)
        {
            for (int column = 0; column < source.Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                bool expectObstacle =
                    source.Map.IsObstacle(cell) &&
                    !stationCells.Contains(cell);
                Assert.Equal(expectObstacle, result.Map.IsObstacle(cell));
            }
        }

        foreach (Station station in source.Stations.Stations)
        {
            Station actual = Assert.IsType<Station>(
                result.Stations.FindById(station.Id));
            Assert.Equal(station.Kind, actual.Kind);
            Assert.Equal(station.Cell, actual.Cell);
            Assert.Equal(
                station.DwellSeconds,
                actual.DwellSeconds,
                precision: 9);
            Assert.Equal(
                source.Stations.GetQueueCells(station.Id),
                result.Stations.GetQueueCells(station.Id));
        }

        foreach (Zone zone in source.Zones.Zones)
        {
            Zone actual = Assert.IsType<Zone>(
                result.Zones.FindById(zone.Id));
            Assert.Equal(zone.Name, actual.Name);
            Assert.Equal(zone.Kind, actual.Kind);
            Assert.Equal(zone.Cells, actual.Cells);
        }

        ShowcaseVenue loaded = ShowcaseVenue.CreateLoaded(
            $"test-{venueId}",
            result.Name,
            result.Map,
            result.Stations,
            result.Zones);
        Assert.NotEmpty(loaded.StandbyCells);
    }

    [Fact]
    public void BuiltInMapJson_ObstacleChangeIsNotTreatedAsBuiltIn()
    {
        MapLoadResult result = MapFileService.Load(
            MapPath("sorting-center.json"));
        Assert.True(result.Success, string.Join(" / ", result.Problems));

        var stationCells = result.Stations!.Stations
            .Select(station => station.Cell)
            .ToHashSet();
        GridPosition changedCell = Enumerable.Range(0, result.Map!.Rows)
            .SelectMany(row => Enumerable.Range(0, result.Map.Columns)
                .Select(column => new GridPosition(row, column)))
            .First(cell =>
                result.Map.IsWalkable(cell) &&
                !stationCells.Contains(cell));
        var changedMap = new GridMap(
            result.Map.Rows,
            result.Map.Columns,
            result.Map.CellSizeMeters,
            result.Map.Obstacles.Append(changedCell));

        Assert.Null(ShowcaseVenue.FindEquivalentBuiltIn(
            changedMap,
            result.Stations,
            result.Zones!));
    }
}
