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
    public void StationEdit_NewPickupDefaultsToCapacityTwo()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        GridPosition cell = FindEditableCell(source);

        StationLayoutEditResult edit = StationLayoutEditor.Apply(
            source,
            cell,
            StationKind.Pickup);

        Assert.True(edit.Success, edit.Problem);
        Station pickup = edit.Stations!.FindByCell(cell)!;
        Assert.Equal(StationKind.Pickup, pickup.Kind);
        Assert.Equal(2, pickup.ServiceCapacity);
        Assert.Single(
            edit.Stations.GetQueueCells(pickup.Id));
    }

    [Fact]
    public void StationEdit_ChangesOnlyOneStationCapacityAndQueues()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        Station pickup = source.Stations.FindById("P1")!;
        IReadOnlyList<GridPosition> originalQueues =
            source.Stations.GetQueueCells("P1");
        int otherCapacity =
            source.Stations.FindById("P2")!.ServiceCapacity;

        StationLayoutEditResult expanded =
            StationLayoutEditor.SetCapacity(
                source,
                pickup.Cell,
                serviceCapacity: 4);

        Assert.True(expanded.Success, expanded.Problem);
        Assert.Equal(
            4,
            expanded.Stations!.FindById("P1")!.ServiceCapacity);
        IReadOnlyList<GridPosition> expandedQueues =
            expanded.Stations.GetQueueCells("P1");
        Assert.Equal(originalQueues.Count + 1, expandedQueues.Count);
        Assert.Equal(
            originalQueues,
            expandedQueues.Take(originalQueues.Count));
        Assert.Equal(
            otherCapacity,
            expanded.Stations.FindById("P2")!.ServiceCapacity);
        ShowcaseVenue expandedDraft = ShowcaseVenue.CreateEditingDraft(
            source,
            source.Map,
            expanded.Stations,
            source.Zones,
            source.Lanes);

        StationLayoutEditResult reduced =
            StationLayoutEditor.SetCapacity(
                expandedDraft,
                expanded.Stations.FindById("P1")!.Cell,
                serviceCapacity: 2);

        Assert.True(reduced.Success, reduced.Problem);
        Assert.Equal(
            originalQueues.Take(1),
            reduced.Stations!.GetQueueCells("P1"));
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

    [Fact]
    public void WorkAreaEdit_RemovesCellAddsObstacleAndKeepsUnion()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        var cell = new GridPosition(3, 5);

        WorkAreaEditResult edit = WorkAreaEditor.Remove(source, cell);

        Assert.True(edit.Success, edit.Problem);
        Assert.True(edit.Map!.IsObstacle(cell));
        ShowcaseVenue draft = ShowcaseVenue.CreateEditingDraft(
            source,
            edit.Map,
            source.Stations,
            source.Zones,
            edit.Lanes!);
        Assert.False(WorkAreaEditor.Contains(draft, cell));
        Assert.Equal("编辑中", draft.MapVariantLabel);
    }

    [Fact]
    public void WorkAreaEdit_RejectsRemovingStationQueueCell()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        GridPosition queueCell = source.Stations
            .GetQueueCells("P1")[0];

        WorkAreaEditResult edit = WorkAreaEditor.Remove(
            source,
            queueCell);

        Assert.False(edit.Success);
        Assert.Contains("不能设为非工作区域", edit.Problem);
    }

    [Fact]
    public void BatchEdit_ChangesManyCellsToWorkAreaInOneResult()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        GridPosition[] cells = source.Map.Obstacles
            .OrderBy(cell => cell.Row)
            .ThenBy(cell => cell.Column)
            .ToArray();
        Assert.True(cells.Length > 1);

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            cells,
            MapCellType.WorkArea);

        Assert.True(edit.Success, edit.Problem);
        Assert.All(cells, cell => Assert.True(edit.Map!.IsWalkable(cell)));
        Assert.All(cells, cell => Assert.True(
            WorkAreaEditor.Contains(
                ShowcaseVenue.CreateEditingDraft(
                    source,
                    edit.Map!,
                    edit.Stations!,
                    source.Zones,
                    edit.Lanes!),
                cell)));
        Assert.Equal(cells.Length, source.Map.Obstacles.Count());
    }

    [Fact]
    public void BatchEdit_CreatesSeveralStationsWithoutChangingBase()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        GridPosition[] cells = FindEditableCells(source, 2);

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            cells,
            MapCellType.Drop);

        Assert.True(edit.Success, edit.Problem);
        Assert.All(cells, cell =>
            Assert.Equal(StationKind.Drop, edit.Stations!.FindByCell(cell)!.Kind));
        Assert.All(cells, cell =>
            Assert.Null(source.Stations.FindByCell(cell)));
    }

    [Fact]
    public void BatchEdit_RejectsWholeBatchWhenASelectedCellIsAQueue()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        GridPosition queueCell = source.Stations.GetQueueCells("P1")[0];
        GridPosition editableCell = FindEditableCell(source);

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            new[] { editableCell, queueCell },
            MapCellType.NonWorkArea);

        Assert.False(edit.Success);
        Assert.Null(edit.Map);
        Assert.Null(edit.Stations);
        Assert.Contains("队列格", edit.Problem);
    }

    [Fact]
    public void BatchEdit_RequiresAtLeastOneSelectedCell()
    {
        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            ShowcaseVenue.Default,
            Array.Empty<GridPosition>(),
            MapCellType.WorkArea);

        Assert.False(edit.Success);
        Assert.Contains("请先选择", edit.Problem);
    }

    [Fact]
    public void BatchEdit_ClearPickupRemovesOnlySelectedPickupAndReleasesQueue()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        Station pickup = source.Stations.FindById("P1")!;
        IReadOnlyList<GridPosition> releasedQueues =
            source.Stations.GetQueueCells(pickup.Id);
        Station drop = source.Stations
            .GetByKind(StationKind.Drop)
            .First();

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            new[] { pickup.Cell, drop.Cell },
            MapCellType.ClearPickup);

        Assert.True(edit.Success, edit.Problem);
        Assert.Null(edit.Stations!.FindByCell(pickup.Cell));
        Assert.Equal(
            StationKind.Drop,
            edit.Stations.FindByCell(drop.Cell)!.Kind);
        Assert.All(releasedQueues, queueCell =>
            Assert.DoesNotContain(
                edit.Stations.Stations,
                station => edit.Stations.GetQueueCells(station.Id)
                    .Contains(queueCell)));
    }

    [Fact]
    public void BatchEdit_ClearPickupRejectsRemovingLastPickup()
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        GridPosition[] pickups = source.Stations
            .GetByKind(StationKind.Pickup)
            .Select(station => station.Cell)
            .ToArray();

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            source,
            pickups,
            MapCellType.ClearPickup);

        Assert.False(edit.Success);
        Assert.Contains("至少需要一个上料口", edit.Problem);
        Assert.Null(edit.Stations);
    }

    [Fact]
    public void BatchEdit_ClearUnrelatedStationAllowsExistingConflictForCleanup()
    {
        ShowcaseVenue invalid = CreateVenueWithServiceQueueConflict(
            out Station serviceOwner,
            out Station queueOwner,
            out string expectedConflict);
        Station unrelated = invalid.Stations
            .GetByKind(StationKind.Pickup)
            .First(station =>
                station.Id != serviceOwner.Id &&
                station.Id != queueOwner.Id);

        MapCellBatchEditResult edit = MapCellBatchEditor.Apply(
            invalid,
            new[] { unrelated.Cell },
            MapCellType.ClearPickup);

        Assert.True(edit.Success, edit.Problem);
        Assert.Null(edit.Stations!.FindById(unrelated.Id));
        Assert.Contains(
            expectedConflict,
            edit.RemainingConflicts!);

        MapCellBatchEditResult cleanup = MapCellBatchEditor.Apply(
            ShowcaseVenue.CreateEditingDraft(
                invalid,
                edit.Map!,
                edit.Stations,
                invalid.Zones,
                edit.Lanes!),
            new[] { queueOwner.Cell },
            MapCellType.ClearPickup);

        Assert.True(cleanup.Success, cleanup.Problem);
        Assert.Empty(cleanup.RemainingConflicts!);
        Assert.Empty(StationGeometryValidator.FindConflicts(
            cleanup.Map!,
            cleanup.Stations!));
    }

    [Fact]
    public void SingleStationEdit_AllowsExistingConflictWithoutAddingAnother()
    {
        ShowcaseVenue invalid = CreateVenueWithServiceQueueConflict(
            out _,
            out _,
            out string expectedConflict);
        GridPosition cell = FindEditableCell(invalid);

        StationLayoutEditResult edit = StationLayoutEditor.Apply(
            invalid,
            cell,
            StationKind.Drop);

        Assert.True(edit.Success, edit.Problem);
        Assert.Equal(
            StationKind.Drop,
            edit.Stations!.FindByCell(cell)!.Kind);
        Assert.Contains(
            expectedConflict,
            edit.RemainingConflicts!);
    }

    [Fact]
    public void CapacityEdit_CanReleaseQueueThatFormsInheritedConflict()
    {
        ShowcaseVenue invalid = CreateVenueWithServiceQueueConflict(
            out _,
            out Station queueOwner,
            out string expectedConflict);

        StationLayoutEditResult edit = StationLayoutEditor.SetCapacity(
            invalid,
            queueOwner.Cell,
            serviceCapacity: 1);

        Assert.True(edit.Success, edit.Problem);
        Assert.Empty(edit.Stations!.GetQueueCells(queueOwner.Id));
        Assert.DoesNotContain(
            expectedConflict,
            edit.RemainingConflicts!);
        Assert.Empty(edit.RemainingConflicts!);
    }

    private static GridPosition FindEditableCell(ShowcaseVenue venue)
        => FindEditableCells(venue, 1)[0];

    private static ShowcaseVenue CreateVenueWithServiceQueueConflict(
        out Station serviceOwner,
        out Station queueOwner,
        out string conflict)
    {
        ShowcaseVenue source = ShowcaseVenue.Default;
        Station[] pickups = source.Stations
            .GetByKind(StationKind.Pickup)
            .ToArray();
        serviceOwner = pickups[0];
        queueOwner = pickups[1];
        string queueOwnerId = queueOwner.Id;
        GridPosition serviceCell =
            StationServiceCell.Resolve(source.Map, serviceOwner);
        List<GridPosition> queue = source.Stations
            .GetQueueCells(queueOwner.Id)
            .ToList();
        if (queue.Count == 0)
        {
            queue.Add(serviceCell);
        }
        else
        {
            queue[0] = serviceCell;
        }

        var queues = source.Stations.Stations.ToDictionary(
            station => station.Id,
            station => station.Id == queueOwnerId
                ? (IReadOnlyList<GridPosition>)queue
                : source.Stations.GetQueueCells(station.Id));
        var invalidStations = new StationMap(
            source.Stations.Stations,
            queues);
        ShowcaseVenue invalid = ShowcaseVenue.CreateEditingDraft(
            source,
            source.Map,
            invalidStations,
            source.Zones,
            source.Lanes);
        conflict = Assert.Single(
            StationGeometryValidator.FindConflicts(
                invalid.Map,
                invalid.Stations));
        return invalid;
    }

    private static GridPosition[] FindEditableCells(
        ShowcaseVenue venue,
        int count)
    {
        HashSet<GridPosition> queueCells = venue.Stations.Stations
            .SelectMany(station =>
                venue.Stations.GetQueueCells(station.Id))
            .ToHashSet();
        List<GridPosition> result = new();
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

                result.Add(cell);
                if (result.Count == count)
                {
                    return result.ToArray();
                }
            }
        }

        throw new InvalidOperationException("测试地图没有足够的可编辑空格。");
    }
}
