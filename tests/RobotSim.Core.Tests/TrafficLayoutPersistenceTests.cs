using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public sealed class TrafficLayoutPersistenceTests
{
    [Fact]
    public void MapFile_RoundTripsCompleteTrafficLayout()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterCandidate(venue);

        string json = MapFileService.Serialize(
            venue.Map,
            venue.Stations,
            venue.Name,
            venue.Zones,
            layout);
        MapLoadResult loaded =
            MapFileService.Parse(json);

        Assert.True(
            loaded.Success,
            string.Join("；", loaded.Problems));
        Assert.NotNull(loaded.TrafficLayout);
        Assert.Equal(
            layout.LayoutFingerprint,
            loaded.TrafficLayout!.LayoutFingerprint);
        Assert.Equal(12, loaded.TrafficLayout.Lanes.Count);
        Assert.Equal(4, loaded.TrafficLayout.Crossings.Count);
    }

    [Fact]
    public void MapFile_RejectsVersionAndCapacityDrift()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterCandidate(venue);
        string json = MapFileService.Serialize(
            venue.Map,
            venue.Stations,
            venue.Name,
            venue.Zones,
            layout);

        MapLoadResult oldVersion =
            MapFileService.Parse(json.Replace(
                "\"schemaVersion\": 2",
                "\"schemaVersion\": 1",
                StringComparison.Ordinal));
        MapLoadResult badCapacity =
            MapFileService.Parse(json.Replace(
                "\"capacity\": 2",
                "\"capacity\": 0",
                StringComparison.Ordinal));

        Assert.False(oldVersion.Success);
        Assert.Contains(
            oldVersion.Problems,
            problem => problem.Contains(
                "trafficLayout",
                StringComparison.Ordinal));
        Assert.False(badCapacity.Success);
        Assert.Contains(
            badCapacity.Problems,
            problem => problem.Contains(
                "固定交通布局无效",
                StringComparison.Ordinal));
    }

    [Fact]
    public async Task MapVariantStore_PreservesTrafficLayout()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterCandidate(source);
        ShowcaseVenue variant = ShowcaseVenue.CreateVariant(
            "sorting-layout-test-v1",
            "分拣中心布局测试 · v1",
            "固定布局持久化测试。",
            source.MapFamilyId,
            source.MapFamilyName,
            mapVariantNumber: 1,
            sourceVariantId: source.Id,
            source.Map,
            source.Stations,
            source.Zones,
            source.Lanes,
            source.GenerationSeed,
            layout);
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"rcs-traffic-layout-{Guid.NewGuid():N}");
        try
        {
            var store = new JsonMapVariantStore(directory);
            await store.SaveAsync(variant);

            MapVariantCatalogResult catalog =
                await store.LoadAllAsync();

            Assert.Empty(catalog.Problems);
            ShowcaseVenue restored =
                Assert.Single(catalog.Variants);
            Assert.NotNull(restored.TrafficLayout);
            Assert.Equal(
                layout.LayoutFingerprint,
                restored.TrafficLayout!.LayoutFingerprint);
            ShowcaseVenue draft =
                ShowcaseVenue.CreateEditingDraft(
                    restored,
                    restored.Map,
                    restored.Stations,
                    restored.Zones,
                    restored.Lanes);
            Assert.Equal(
                layout.LayoutFingerprint,
                draft.TrafficLayout!.LayoutFingerprint);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void EditingDraft_RegeneratesV5LanesForChangedGeometry()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        MapTrafficLayout original =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(source);
        ShowcaseVenue variant = ShowcaseVenue.CreateVariant(
            "sorting-v5-edit-test",
            "分拣中心 v5 编辑测试",
            "验证几何改变后固定车道随草稿重建。",
            source.MapFamilyId,
            source.MapFamilyName,
            mapVariantNumber: 1,
            sourceVariantId: source.Id,
            source.Map,
            source.Stations,
            source.Zones,
            source.Lanes,
            source.GenerationSeed,
            original);
        FixedTrafficLane first = original.Lanes.First(lane =>
            lane.Axis == FixedTrafficLaneAxis.Column);
        GridPosition changedCell = first.CellAt(
            (first.Minimum + first.Maximum) / 2);
        var changedMap = new GridMap(
            source.Map.Rows,
            source.Map.Columns,
            source.Map.CellSizeMeters,
            source.Map.Obstacles.Append(changedCell));

        ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
            variant,
            changedMap,
            variant.Stations,
            variant.Zones,
            variant.Lanes);

        MapTrafficLayout regenerated =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(changedMap);
        Assert.NotNull(draft.TrafficLayout);
        Assert.Equal(
            regenerated.LayoutFingerprint,
            draft.TrafficLayout!.LayoutFingerprint);
        Assert.Equal(
            GridMapFingerprint.Compute(changedMap),
            draft.TrafficLayout.MapFingerprint);
        Assert.DoesNotContain(
            draft.TrafficLayout.Lanes,
            lane => lane.Contains(changedCell));
    }

    [Fact]
    public void V6_LeavesOnlyIndexOneBidirectionalAndAlternatesFromIndexTwo()
    {
        MapTrafficLayout layout =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV6(
                    ShowcaseVenue.Default);

        Assert.DoesNotContain(
            layout.Lanes,
            lane => lane.Coordinate == 1);
        FixedTrafficLane[] columnTwo = layout.Lanes
            .Where(lane => lane.Coordinate == 2)
            .ToArray();
        FixedTrafficLane[] columnThree = layout.Lanes
            .Where(lane => lane.Coordinate == 3)
            .ToArray();
        Assert.NotEmpty(columnTwo);
        Assert.All(columnTwo, lane => Assert.Equal(-1, lane.Direction));
        Assert.NotEmpty(columnThree);
        Assert.All(columnThree, lane => Assert.Equal(1, lane.Direction));
    }

    [Fact]
    public void EditingDraft_RegeneratesV6ForChangedGeometry()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        MapTrafficLayout original =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV6(source);
        ShowcaseVenue variant = ShowcaseVenue.CreateVariant(
            "sorting-v6-edit-test",
            "分拣中心 v6 编辑测试",
            "验证索引2单向布局随草稿重建。",
            source.MapFamilyId,
            source.MapFamilyName,
            mapVariantNumber: 1,
            sourceVariantId: source.Id,
            source.Map,
            source.Stations,
            source.Zones,
            source.Lanes,
            source.GenerationSeed,
            original);
        HashSet<GridPosition> stationCells = variant.Stations
            .Stations
            .Select(station =>
                StationServiceCell.Resolve(variant.Map, station))
            .Concat(variant.Stations.Stations.SelectMany(station =>
                variant.Stations.GetQueueCells(station.Id)))
            .ToHashSet();
        GridPosition changedCell = original.Lanes
            .Where(lane => lane.Coordinate == 2)
            .SelectMany(lane => Enumerable.Range(
                    lane.Minimum,
                    lane.Maximum - lane.Minimum + 1)
                .Select(lane.CellAt))
            .First(cell => !stationCells.Contains(cell));
        var changedMap = new GridMap(
            source.Map.Rows,
            source.Map.Columns,
            source.Map.CellSizeMeters,
            source.Map.Obstacles.Append(changedCell));

        ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
            variant,
            changedMap,
            variant.Stations,
            variant.Zones,
            variant.Lanes);

        MapTrafficLayout regenerated =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV6(changedMap);
        Assert.NotNull(draft.TrafficLayout);
        Assert.Equal(
            regenerated.LayoutFingerprint,
            draft.TrafficLayout!.LayoutFingerprint);
        Assert.Equal(
            GridMapFingerprint.Compute(changedMap),
            draft.TrafficLayout.MapFingerprint);
        Assert.DoesNotContain(
            draft.TrafficLayout.Lanes,
            lane => lane.Contains(changedCell));
    }

    [Fact]
    public void AutomaticLayout_PrefersVersionDeclaredV6WithinApprovedScale()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        MapTrafficLayout declared =
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV6(source);
        ShowcaseVenue variant = ShowcaseVenue.CreateVariant(
            "sorting-v6-catalog-test",
            "分拣中心 v6 目录测试",
            "验证地图版本声明的布局优先。",
            source.MapFamilyId,
            source.MapFamilyName,
            mapVariantNumber: 1,
            sourceVariantId: source.Id,
            source.Map,
            source.Stations,
            source.Zones,
            source.Lanes,
            source.GenerationSeed,
            declared);

        MapTrafficLayout? twenty =
            TrafficLayoutPresetCatalog.ResolveAutomaticLayout(
                variant,
                robotCount: 20);

        Assert.NotNull(twenty);
        Assert.Equal(
            declared.LayoutFingerprint,
            twenty!.LayoutFingerprint);
        Assert.Null(
            TrafficLayoutPresetCatalog.ResolveAutomaticLayout(
                variant,
                robotCount: 30));
    }

    [Fact]
    public async Task MapImport_RestoresSavedMapVersionDocumentWithWorkAreas()
    {
        string path = FindRepositoryFile(
            Path.Combine(
                "docs",
                "maps",
                "sorting-center-v1.json"));

        MapLoadResult ordinaryResult =
            MapFileService.Parse(File.ReadAllText(path));
        MapVariantDocumentReadResult result =
            await JsonMapVariantStore
                .ReadPortableDocumentAsync(path);

        Assert.True(
            result.Success,
            result.Problem);
        Assert.False(ordinaryResult.Success);
        Assert.Equal(
            "sorting-center-v1",
            result.Venue!.Id);
        Assert.Equal(20, result.Venue.Lanes.Count);
        Assert.Equal(35, result.Venue.Stations.Count);
        Assert.Equal(30, result.Venue.Map.Rows);
        Assert.Equal(30, result.Venue.Map.Columns);
        Assert.NotNull(
            TrafficLayoutPresetCatalog.Resolve(
                result.Venue,
                robotCount: 20));
        Assert.Null(
            TrafficLayoutPresetCatalog.Resolve(
                result.Venue,
                robotCount: 30));
        MapTrafficLayout? explicitLayout =
            TrafficLayoutPresetCatalog.CreateExplicitLayout(
                result.Venue);
        Assert.NotNull(explicitLayout);
        Assert.Equal(
            GridMapFingerprint.Compute(result.Venue.Map),
            explicitLayout!.MapFingerprint);
        Assert.Equal(
            ShowcaseFixedLaneLayouts
                .CreateSortingCenterColumnAlternatingV5(
                    result.Venue)
                .LayoutFingerprint,
            explicitLayout.LayoutFingerprint);
    }

    [Fact]
    public void MapImport_RejectsStringSchemaVersionWithActionableMessage()
    {
        MapLoadResult result = MapFileService.Parse(
            """
            {
              "schemaVersion": "2",
              "rows": 10,
              "columns": 10,
              "cellSizeMeters": 1.0
            }
            """);

        Assert.False(result.Success);
        Assert.Contains(
            result.Problems,
            problem => problem.Contains(
                "schemaVersion 必须是整数 2",
                StringComparison.Ordinal));
    }

    private static string FindRepositoryFile(string relativePath)
    {
        DirectoryInfo? directory =
            new(AppContext.BaseDirectory);
        while (directory is not null)
        {
            string candidate = Path.Combine(
                directory.FullName,
                relativePath);
            if (File.Exists(candidate))
            {
                return candidate;
            }
            directory = directory.Parent;
        }
        throw new FileNotFoundException(
            relativePath);
    }
}
