using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public sealed class MapVariantEditingTests
{
    [Fact]
    public void StationEdit_CreatesImmutableVariantAndKeepsBaseUnchanged()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        int originalStationCount = source.Stations.Count;
        GridPosition cell = FindEditableCell(source);

        StationLayoutEditResult edit = StationLayoutEditor.Apply(
            source,
            cell,
            StationKind.Drop);

        Assert.True(edit.Success, edit.Problem);
        Assert.NotNull(edit.Stations);
        Assert.Equal(originalStationCount, source.Stations.Count);
        Assert.Equal(
            StationKind.Drop,
            edit.Stations!.FindByCell(cell)!.Kind);

        ShowcaseVenue variant = ShowcaseVenue.CreateVariant(
            "sorting-center-v1",
            "分拣中心 · v1",
            "测试站点布局版本",
            source.MapFamilyId,
            source.MapFamilyName,
            mapVariantNumber: 1,
            sourceVariantId: source.Id,
            source.Map,
            edit.Stations,
            source.Zones,
            source.Lanes,
            source.GenerationSeed);

        Assert.Equal("sorting-center", variant.MapFamilyId);
        Assert.Equal("分拣中心", variant.MapFamilyName);
        Assert.Equal("v1", variant.MapVariantLabel);
        Assert.Equal(1, variant.MapVariantNumber);
        Assert.Equal(source.Id, variant.SourceVariantId);
        Assert.Equal(source.Id, source.MapFamilyId);
        Assert.Equal("基准", source.MapVariantLabel);
    }

    [Fact]
    public async Task MapVariantStore_RoundTripsFamilyVersionAndLanes()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            $"rcs-map-variants-{Guid.NewGuid():N}");
        try
        {
            ShowcaseVenue source = ShowcaseVenue.Default;
            StationLayoutEditResult edit = StationLayoutEditor.Apply(
                source,
                FindEditableCell(source),
                StationKind.Drop);
            Assert.True(edit.Success, edit.Problem);
            ShowcaseVenue variant = ShowcaseVenue.CreateVariant(
                "sorting-center-v1",
                "分拣中心 · v1",
                "测试站点布局版本",
                source.MapFamilyId,
                source.MapFamilyName,
                1,
                source.Id,
                source.Map,
                edit.Stations!,
                source.Zones,
                source.Lanes,
                source.GenerationSeed);
            var store = new JsonMapVariantStore(directory);

            await store.SaveAsync(variant);
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => store.SaveAsync(variant));
            File.WriteAllText(
                Path.Combine(directory, "corrupt-variant.json"),
                "{");
            MapVariantCatalogResult loaded = await store.LoadAllAsync();

            Assert.Single(loaded.Problems);
            ShowcaseVenue restored = Assert.Single(loaded.Variants);
            Assert.Equal(variant.Id, restored.Id);
            Assert.Equal(variant.MapFamilyId, restored.MapFamilyId);
            Assert.Equal(variant.MapFamilyName, restored.MapFamilyName);
            Assert.Equal(variant.MapVariantLabel, restored.MapVariantLabel);
            Assert.Equal(variant.MapVariantNumber, restored.MapVariantNumber);
            Assert.Equal(variant.SourceVariantId, restored.SourceVariantId);
            Assert.Equal(variant.Stations.Count, restored.Stations.Count);
            Assert.Equal(variant.Lanes, restored.Lanes);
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
    public void WorkAreaEdit_AddsAdjacentBackgroundCellAndRemovesItsObstacle()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        var cell = new GridPosition(5, 1);
        Assert.False(source.Map.IsWalkable(cell));

        WorkAreaEditResult edit = WorkAreaEditor.Apply(source, cell);

        Assert.True(edit.Success, edit.Problem);
        Assert.True(edit.Map!.IsWalkable(cell));
        Assert.Contains(
            edit.Lanes!,
            lane => lane.StartRow <= cell.Row &&
                    cell.Row < lane.StartRow + lane.RowCount &&
                    lane.StartColumn <= cell.Column &&
                    cell.Column < lane.StartColumn + lane.ColumnCount);
        ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
            source,
            edit.Map,
            source.Stations,
            source.Zones,
            edit.Lanes!);
        Assert.Equal("编辑中", draft.MapVariantLabel);
        Assert.Equal($"{source.MapFamilyId}-draft", draft.Id);
    }

    private static GridPosition FindEditableCell(ShowcaseVenue venue)
    {
        HashSet<GridPosition> queueCells = venue.Stations.Stations
            .SelectMany(station =>
                venue.Stations.GetQueueCells(station.Id))
            .ToHashSet();
        for (int row = 0; row < venue.Map.Rows; row++)
        {
            for (int column = 0; column < venue.Map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (!venue.Map.IsWalkable(cell)
                    || venue.Stations.FindByCell(cell) is not null
                    || queueCells.Contains(cell))
                {
                    continue;
                }

                return cell;
            }
        }

        throw new InvalidOperationException("测试地图没有可编辑空格。");
    }
}
