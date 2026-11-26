using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

/// <summary>
/// 地图 schema v2 的版本兼容、区域结构与交叉校验。
/// </summary>
/// <remarks>
/// 版本判据分两半：**旧版本必须能读**（否则升级 schema 就等于砸掉用户手上的文件），
/// **未来版本必须拒**（否则用旧程序读新文件会静默丢字段）。这两条各写一条测试，
/// 因为「版本不等就报错」的旧实现会让它们分别以不同方式失败。
/// </remarks>
public class MapSchemaV2Tests
{
    private static ZoneMap CreateZones() => new(new[]
    {
        Zone.Create("Z-A", new[] { new GridPosition(1, 1), new GridPosition(1, 2), new GridPosition(2, 1), new GridPosition(2, 2) }, "矩形区", "Any"),
        Zone.Create("Z-B", new[] { new GridPosition(8, 8), new GridPosition(8, 9), new GridPosition(9, 8) }, "L 形区", null),
    });

    private const string V2WithZones = """
        {
          "schemaVersion": 2,
          "name": "v2 场地",
          "rows": 12,
          "columns": 12,
          "cellSizeMeters": 0.5,
          "obstacles": [ { "row": 6, "column": 6 } ],
          "zones": [
            { "id": "Z-A", "name": "矩形区", "kind": "Any",
              "range": { "row": 1, "column": 1, "rowCount": 2, "columnCount": 2 } },
            { "id": "Z-B", "cells": [ { "row": 8, "column": 8 }, { "row": 8, "column": 9 }, { "row": 9, "column": 8 } ] }
          ]
        }
        """;

    // ---------- 版本兼容 ----------

    [Fact]
    public void V1File_LoadsAndIsFlaggedAsLegacy()
    {
        // v1 文件必须能读，否则升版就是把用户已有的地图文件全废掉。
        const string json = """
            {
              "schemaVersion": 1,
              "name": "旧场地",
              "rows": 10,
              "columns": 10,
              "cellSizeMeters": 0.5,
              "obstacles": [ { "row": 5, "column": 5 } ],
              "stations": [ { "id": "S1", "kind": "Drop", "row": 1, "column": 1 } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success, string.Join(" / ", result.Problems));
        Assert.Equal(1, result.SchemaVersion);
        Assert.True(result.IsLegacyVersion, "v1 文件应被标记为旧版本。");
        Assert.Equal(1, result.Stations!.Count);
        Assert.Equal(1, result.Map!.ObstacleCount);

        // v1 没有区域概念，加载后必须是空表而不是 null——调用方不必写空判断。
        Assert.NotNull(result.Zones);
        Assert.Equal(0, result.Zones!.Count);
    }

    [Fact]
    public void V2File_IsNotFlaggedAsLegacy()
    {
        MapLoadResult result = MapFileService.Parse(V2WithZones);

        Assert.True(result.Success, string.Join(" / ", result.Problems));
        Assert.Equal(2, result.SchemaVersion);
        Assert.False(result.IsLegacyVersion);
    }

    [Fact]
    public void FutureVersion_IsRejectedExplicitly()
    {
        // 拒绝的未来版本不能只报「版本不符」：要让人看得出是「文件比程序新」，
        // 否则使用者第一反应是去改文件版本号，那才是真正的数据事故。
        const string json = """
            { "schemaVersion": 3, "rows": 10, "columns": 10, "cellSizeMeters": 0.5 }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Null(result.Map);
        Assert.Contains(result.Problems, p => p.Contains("高于当前支持版本"));
    }

    [Fact]
    public void VersionBelowMinimum_IsRejected()
    {
        const string json = """
            { "schemaVersion": 0, "rows": 10, "columns": 10, "cellSizeMeters": 0.5 }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("低于最低支持版本"));
    }

    [Fact]
    public void V1File_WithZones_IsRejected()
    {
        // 不想「静默忽略」：写了 zones 却自称 v1，说明文件被改过但版本号没跟上，
        // 静默忽略会让区域无声消失。
        const string json = """
            {
              "schemaVersion": 1, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [ { "id": "Z1", "cells": [ { "row": 1, "column": 1 } ] } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("不得包含 zones"));
    }

    [Fact]
    public void Save_WritesCurrentSchemaVersion()
    {
        string json = MapFileService.Serialize(new GridMap(10, 10, 0.5), StationMap.Empty);

        Assert.Contains($"\"schemaVersion\": {MapFileService.CurrentSchemaVersion}", json);
        Assert.Equal(2, MapFileService.CurrentSchemaVersion);
    }

    // ---------- v2 往返 ----------

    [Fact]
    public void V2_RoundTripsZonesExactly()
    {
        var map = new GridMap(12, 12, 0.5, new[] { new GridPosition(6, 6) });
        ZoneMap zones = CreateZones();

        string json = MapFileService.Serialize(map, StationMap.Empty, "往返", zones);
        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success, string.Join(" / ", result.Problems));
        Assert.Equal(2, zones.Count);

        foreach (Zone expected in zones.Zones)
        {
            Zone? actual = result.Zones!.FindById(expected.Id);
            Assert.NotNull(actual);
            Assert.Equal(expected.Name, actual!.Name);
            Assert.Equal(expected.Kind, actual.Kind);
            Assert.Equal(expected.Cells, actual.Cells);
        }
    }

    [Fact]
    public void Serialize_RectangularZoneUsesRange_TriangularUsesCells()
    {
        // 矩形写 range 是为了让手写文件短；形状不规则时必须退回 cells，否则丢格。
        var map = new GridMap(12, 12, 0.5);
        string json = MapFileService.Serialize(map, StationMap.Empty, null, CreateZones());

        Assert.Contains("\"range\"", json);
        Assert.Contains("\"cells\"", json);
    }

    [Fact]
    public void V2_WithoutZones_ProducesEmptyZoneMap()
    {
        const string json = """
            { "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5 }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success);
        Assert.Equal(0, result.Zones!.Count);
        Assert.False(result.IsLegacyVersion);
    }

    [Fact]
    public void V2_ZoneKindIsPreservedVerbatim()
    {
        // 语义未定义 => 加载器不得对 kind 做任何解释或取值校验，只能原样保留。
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [ { "id": "Z1", "kind": "完全不认识的标签", "cells": [ { "row": 1, "column": 1 } ] } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success, string.Join(" / ", result.Problems));
        Assert.Equal("完全不认识的标签", result.Zones!.FindById("Z1")!.Kind);
    }

    // ---------- 区域校验 ----------

    [Fact]
    public void ZoneOnObstacle_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "obstacles": [ { "row": 5, "column": 5 } ],
              "zones": [ { "id": "Z1", "cells": [ { "row": 4, "column": 4 }, { "row": 5, "column": 5 } ] } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("Z1") && p.Contains("障碍格"));
    }

    [Fact]
    public void ZoneRangeCoveringObstacle_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "obstacles": [ { "row": 3, "column": 3 } ],
              "zones": [ { "id": "Z1", "range": { "row": 1, "column": 1, "rowCount": 5, "columnCount": 5 } } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("障碍格"));
    }

    [Fact]
    public void ZoneOutOfBounds_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [ { "id": "Z1", "cells": [ { "row": 50, "column": 1 } ] } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("超出地图范围"));
    }

    [Fact]
    public void OverlappingZones_AreRejected()
    {
        // 区域语义未定义，共享格子就无从判定归属；将来任何按区域生效的规则
        // 都会随遍历顺序得到不同结果，因此宁可在加载时拒绝。
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [
                { "id": "Z1", "cells": [ { "row": 2, "column": 2 }, { "row": 2, "column": 3 } ] },
                { "id": "Z2", "cells": [ { "row": 2, "column": 3 } ] }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("重叠"));
    }

    [Fact]
    public void ZonesTouchingAtEdge_AreAccepted()
    {
        // 相邻不算重叠。若把「边贴边」也当重叠，正常的分区就写不出来。
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [
                { "id": "Z1", "range": { "row": 1, "column": 1, "rowCount": 2, "columnCount": 2 } },
                { "id": "Z2", "range": { "row": 1, "column": 3, "rowCount": 2, "columnCount": 2 } }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.True(result.Success, string.Join(" / ", result.Problems));
    }

    [Fact]
    public void DuplicateZoneId_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [
                { "id": "Z1", "cells": [ { "row": 1, "column": 1 } ] },
                { "id": "Z1", "cells": [ { "row": 2, "column": 2 } ] }
              ]
            }
            """;

        Assert.False(MapFileService.Parse(json).Success);
    }

    [Fact]
    public void ZoneWithBothCellsAndRange_IsRejected()
    {
        // 两种形状都给时无法判定以哪个为准，静默择一等于替使用者做决定。
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [
                { "id": "Z1",
                  "cells": [ { "row": 1, "column": 1 } ],
                  "range": { "row": 1, "column": 1, "rowCount": 1, "columnCount": 1 } }
              ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("同时给了 cells 与 range"));
    }

    [Fact]
    public void ZoneWithoutGeometry_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [ { "id": "Z1", "name": "空区域" } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("缺少格子定义"));
    }

    [Fact]
    public void ZoneMissingId_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [ { "cells": [ { "row": 1, "column": 1 } ] } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("缺少 id 的区域"));
    }

    [Theory]
    [InlineData(0, 2)]
    [InlineData(-1, 2)]
    [InlineData(2, 0)]
    [InlineData(2, -3)]
    public void ZoneRangeWithNonPositiveSpan_IsRejected(int rowCount, int columnCount)
    {
        string json = $$"""
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [
                { "id": "Z1", "range": { "row": 1, "column": 1, "rowCount": {{rowCount}}, "columnCount": {{columnCount}} } }
              ]
            }
            """;

        Assert.False(MapFileService.Parse(json).Success);
    }

    [Fact]
    public void ZoneRangeMissingFields_IsRejected()
    {
        const string json = """
            {
              "schemaVersion": 2, "rows": 10, "columns": 10, "cellSizeMeters": 0.5,
              "zones": [ { "id": "Z1", "range": { "row": 1, "rowCount": 2, "columnCount": 2 } } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(json);

        Assert.False(result.Success);
        Assert.Contains(result.Problems, p => p.Contains("range 缺少 row/column"));
    }

    // ---------- 坏文件保护 ----------

    [Fact]
    public void BadV2File_DoesNotDestroyCallerMap()
    {
        // v2 引入了新校验分支，最容易出的事故是「区域校验失败但地图已经换掉了」。
        // 这里用一份**结构合法、区域非法**的文件，专门打这条路。
        var current = new GridMap(20, 20, 0.5, new[] { new GridPosition(9, 9) });
        int originalRows = current.Rows;
        int originalObstacles = current.ObstacleCount;

        const string badJson = """
            {
              "schemaVersion": 2, "rows": 30, "columns": 30, "cellSizeMeters": 1.0,
              "obstacles": [ { "row": 9, "column": 9 } ],
              "zones": [ { "id": "Z1", "range": { "row": 8, "column": 8, "rowCount": 4, "columnCount": 4 } } ]
            }
            """;

        MapLoadResult result = MapFileService.Parse(badJson);

        Assert.False(result.Success);
        Assert.Null(result.Map);
        Assert.Null(result.Stations);
        Assert.Null(result.Zones);
        Assert.Equal(originalRows, current.Rows);
        Assert.Equal(originalObstacles, current.ObstacleCount);
    }

    [Fact]
    public void Load_BadV2File_KeepsExistingFileIntact()
    {
        // 落盘层面的同一条判据：坏文件不能把已有文件写坏。
        string path = Path.Combine(Path.GetTempPath(), $"v2-bad-{Guid.NewGuid():N}.json");
        try
        {
            MapFileService.Save(path, new GridMap(10, 10, 0.5), StationMap.Empty, "原文件");
            string before = File.ReadAllText(path);

            File.WriteAllText(path, "{ \"schemaVersion\": 2, \"rows\": 10, \"columns\": 10 }");

            MapLoadResult result = MapFileService.Load(path);
            Assert.False(result.Success);

            // 校验失败不得回写：文件内容必须还是调用方刚写进去的那份坏数据，
            // 更不能被「修好一半」。
            Assert.Equal("{ \"schemaVersion\": 2, \"rows\": 10, \"columns\": 10 }", File.ReadAllText(path));
            Assert.NotEqual(before, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
