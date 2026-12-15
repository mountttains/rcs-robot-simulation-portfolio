using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 地图文件读写测试。核心判据是「坏文件不得破坏当前地图」——
/// 这条比「能存能读」重要得多：存读一致坏了只是不方便，坏文件覆盖了地图是事故。
/// </summary>
public class MapFileServiceTests
{
    private static GridMap CreateMap() =>
        new(30, 30, 0.55, new[] { new GridPosition(15, 5), new GridPosition(15, 6) });

    private static StationMap CreateStations() => new(new[]
    {
        Station.Create("P1", StationKind.Pickup, new GridPosition(2, 2)),
        Station.Create("D1", StationKind.Drop, new GridPosition(20, 20), 2.0),
    });

    [Fact]
    public void SerializeThenParse_RoundTripsMapAndStations()
    {
        GridMap map = CreateMap();
        StationMap stations = CreateStations();

        string json = MapFileService.Serialize(map, stations, "测试场地");
        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success);
        Assert.NotNull(result.Map);
        Assert.NotNull(result.Stations);

        Assert.Equal(map.Rows, result.Map!.Rows);
        Assert.Equal(map.Columns, result.Map.Columns);
        Assert.Equal(map.CellSizeMeters, result.Map.CellSizeMeters);
        Assert.Equal(map.ObstacleCount, result.Map.ObstacleCount);
        Assert.Equal("测试场地", result.Name);

        Assert.Equal(stations.Count, result.Stations!.Count);
        Assert.Equal(2.0, result.Stations.FindById("D1")!.DwellSeconds);
    }

    [Fact]
    public void SerializeThenParse_MakesBoundaryStationCellsWalkable()
    {
        var stationCell = new GridPosition(2, 2);
        var structuralObstacle = new GridPosition(4, 4);
        var map = new GridMap(
            6,
            6,
            0.55,
            new[] { stationCell, structuralObstacle });
        var stations = new StationMap(new[]
        {
            Station.Create(
                "P1",
                StationKind.Pickup,
                stationCell),
        });

        string json = MapFileService.Serialize(map, stations);
        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(
            result.Success,
            string.Join("；", result.Problems));
        Assert.True(result.Map!.IsWalkable(stationCell));
        Assert.True(result.Map.IsObstacle(structuralObstacle));
        Assert.Equal(1, result.Map.ObstacleCount);
    }

    [Fact]
    public void SerializeThenParse_PreservesStationServiceCapacity()
    {
        GridMap map = CreateMap();
        var stations = new StationMap(new[]
        {
            Station.Create(
                "P1",
                StationKind.Pickup,
                new GridPosition(3, 3),
                2.0,
                serviceCapacity: 3),
        }, new Dictionary<string, IReadOnlyList<GridPosition>>
        {
            ["P1"] =
            [
                new GridPosition(3, 4),
                new GridPosition(3, 5),
            ],
        });

        string json = MapFileService.Serialize(map, stations);
        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success);
        Station station = Assert.Single(result.Stations!.Stations);
        Assert.Equal(3, station.ServiceCapacity);
        Assert.Equal(
            new[]
            {
                new GridPosition(3, 4),
                new GridPosition(3, 5),
            },
            result.Stations.GetQueueCells(station.Id));
    }

    [Fact]
    public void Serialize_ContainsSchemaVersion()
    {
        string json = MapFileService.Serialize(CreateMap(), StationMap.Empty);

        Assert.Contains("\"schemaVersion\"", json);
        Assert.Contains(MapFileService.CurrentSchemaVersion.ToString(), json);
    }

    [Fact]
    public void Parse_RejectsMissingSchemaVersion()
    {
        const string json = """
            { "rows": 10, "columns": 10, "cellSizeMeters": 0.5 }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("schemaVersion"));
    }

    [Fact]
    public void Parse_RejectsSchemaVersionMismatch()
    {
        const string json = """
            { "schemaVersion": 99, "rows": 10, "columns": 10, "cellSizeMeters": 0.5 }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("99"));
    }

    [Fact]
    public void Parse_RejectsMalformedJson()
    {
        MapLoadResult result = MapFileService.Parse("{ this is not json");

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("JSON 格式错误"));
    }

    [Fact]
    public void Parse_RejectsEmptyContent()
    {
        Assert.False(MapFileService.Parse("").Success);
        Assert.False(MapFileService.Parse("   ").Success);
    }

    [Theory]
    [InlineData(0, 10, 0.5)]
    [InlineData(10, 0, 0.5)]
    [InlineData(10, 10, 0.0)]
    [InlineData(10, 10, -1.0)]
    public void Parse_RejectsInvalidDimensions(int rows, int columns, double cellSize)
    {
        string json = $$"""
            { "schemaVersion": 1, "rows": {{rows}}, "columns": {{columns}}, "cellSizeMeters": {{cellSize}} }
            """;

        Assert.False(MapFileService.Parse(json).Success);
    }

    [Fact]
    public void Parse_RejectsObstacleOutOfBounds()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "obstacles": [ { "row": 50, "column": 50 } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("障碍格无效"));
    }

    [Fact]
    public void Parse_RejectsStationOnObstacle()
    {
        // 站点落在障碍上是语义错误：地图能用，但该站点永远到不了。
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "obstacles": [ { "row": 5, "column": 5 } ],
              "stations": [ { "id": "S1", "kind": "Drop", "row": 5, "column": 5 } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("障碍格"));
    }

    [Fact]
    public void Parse_RejectsUnknownStationKind()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "stations": [ { "id": "S1", "kind": "Teleporter", "row": 1, "column": 1 } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("无法识别"));
    }

    [Fact]
    public void Parse_ReadsOptionalStationServiceCapacity()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "stations": [
                {
                  "id": "P1", "kind": "Pickup", "row": 1, "column": 1,
                  "serviceCapacity": 2,
                  "queueCells": [ { "row": 1, "column": 2 } ]
                }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success);
        Station station = Assert.Single(result.Stations!.Stations);
        Assert.Equal(2, station.ServiceCapacity);
        Assert.Equal(
            new[] { new GridPosition(1, 2) },
            result.Stations.GetQueueCells(station.Id));
    }

    [Fact]
    public void Parse_RejectsInvalidStationServiceCapacity()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "stations": [
                { "id": "P1", "kind": "Pickup", "row": 1, "column": 1, "serviceCapacity": 0 }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("serviceCapacity"));
    }

    [Fact]
    public void Parse_RejectsServiceCapacityWithoutEnoughQueueCells()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "stations": [
                { "id": "P1", "kind": "Pickup", "row": 1, "column": 1, "serviceCapacity": 2 }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("队列格"));
    }

    [Fact]
    public void Parse_RejectsQueueCellOnObstacle()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "obstacles": [ { "row": 1, "column": 2 } ],
              "stations": [
                {
                  "id": "P1", "kind": "Pickup", "row": 1, "column": 1,
                  "serviceCapacity": 2,
                  "queueCells": [ { "row": 1, "column": 2 } ]
                }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("队列格"));
        Assert.Contains(result.Problems, p => p.Contains("障碍格"));
    }

    [Fact]
    public void Parse_RejectsDuplicateStationId()
    {
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "stations": [
                { "id": "S1", "kind": "Drop", "row": 1, "column": 1 },
                { "id": "S1", "kind": "Pickup", "row": 2, "column": 2 }
              ]
            }
            """;

        Assert.False(MapFileService.Parse(json).Success);
    }

    [Fact]
    public void Parse_AcceptsCommentsAndTrailingCommas()
    {
        // 手写地图文件时注释与尾随逗号极常见，允许它们不会降低正确性。
        const string json = """
            {
              // 场地名
              "schemaVersion": 1,
              "rows": 10,
              "columns": 10,
              "cellSizeMeters": 0.5,
              "obstacles": [
                { "row": 5, "column": 5 },
              ],
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success);
        Assert.Equal(1, result.Map!.ObstacleCount);
    }

    [Fact]
    public void Load_MissingFile_FailsWithoutThrowing()
    {
        MapLoadResult result = MapFileService.Load(Path.Combine(Path.GetTempPath(), "no-such-map-file.json"));

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("文件不存在"));
    }

    [Fact]
    public void Load_BadFile_DoesNotDestroyCallerMap()
    {
        // 核心判据：先有一张可用地图，加载坏文件后它必须原封不动。
        // 半加载的地图比读取失败更难排查，所以「全部校验通过才替换」是硬约束。
        GridMap current = CreateMap();
        int originalRows = current.Rows;
        int originalObstacles = current.ObstacleCount;

        string path = Path.Combine(Path.GetTempPath(), $"bad-map-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, "{ \"schemaVersion\": 1, \"rows\": 999 }");

            MapLoadResult result = MapFileService.Load(path);

            Assert.False(result.Success);
            Assert.Null(result.Map);

            // 调用方拿不到新地图，原地图自然不变。这里显式断言一次，防止将来
            // 有人把接口改成「返回部分结果」时悄悄破坏这个保证。
            Assert.Equal(originalRows, current.Rows);
            Assert.Equal(originalObstacles, current.ObstacleCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void SaveThenLoad_RoundTripsViaFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"map-{Guid.NewGuid():N}.json");
        try
        {
            GridMap map = CreateMap();
            StationMap stations = CreateStations();

            MapFileService.Save(path, map, stations, "落盘测试");
            MapLoadResult result = MapFileService.Load(path);

            Assert.True(result.Success);
            Assert.Equal("落盘测试", result.Name);
            Assert.Equal(map.ObstacleCount, result.Map!.ObstacleCount);
            Assert.Equal(stations.Count, result.Stations!.Count);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_DoesNotLeaveTempFileBehind()
    {
        string path = Path.Combine(Path.GetTempPath(), $"map-{Guid.NewGuid():N}.json");
        try
        {
            MapFileService.Save(path, CreateMap(), CreateStations());

            Assert.True(File.Exists(path));
            Assert.False(File.Exists($"{path}.tmp"), "临时文件未被清理，说明原子替换流程有问题。");
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Save_OverwritesExistingFile()
    {
        string path = Path.Combine(Path.GetTempPath(), $"map-{Guid.NewGuid():N}.json");
        try
        {
            MapFileService.Save(path, new GridMap(10, 10, 0.5), StationMap.Empty, "first");
            MapFileService.Save(path, new GridMap(20, 20, 0.5), StationMap.Empty, "second");

            MapLoadResult result = MapFileService.Load(path);

            Assert.True(result.Success);
            Assert.Equal("second", result.Name);
            Assert.Equal(20, result.Map!.Rows);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
