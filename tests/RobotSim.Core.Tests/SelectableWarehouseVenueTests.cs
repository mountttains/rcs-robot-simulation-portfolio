using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public sealed class SelectableWarehouseVenueTests
{
    private static IReadOnlyList<ShowcaseVenue> Warehouses =>
        ShowcaseVenue.Selectable
            .Where(venue => venue.Id.StartsWith(
                "warehouse-",
                StringComparison.Ordinal))
            .ToArray();

    [Fact]
    public void SelectableVenues_UseSortingCenterAndWarehouseNames()
    {
        Assert.Equal(
            new[] { "sorting-center", "warehouse-a", "warehouse-b", "warehouse-c" },
            ShowcaseVenue.Selectable.Select(venue => venue.Id));
        Assert.Equal(
            new[] { "分拣中心", "仓库 A", "仓库 B", "仓库 C" },
            ShowcaseVenue.Selectable.Select(venue => venue.Name));
    }

    [Fact]
    public void WarehouseVenues_HaveDistinctObstacleLayouts()
    {
        IReadOnlyList<ShowcaseVenue> warehouses = Warehouses;
        Assert.Equal(3, warehouses.Count);

        for (int first = 0; first < warehouses.Count; first++)
        {
            for (int second = first + 1;
                 second < warehouses.Count;
                 second++)
            {
                Assert.False(
                    warehouses[first].Map.Obstacles
                        .ToHashSet()
                        .SetEquals(warehouses[second].Map.Obstacles),
                    $"{warehouses[first].Id} 与 {warehouses[second].Id} 不应使用相同障碍布局。");
            }
        }
    }

    [Fact]
    public void WarehouseAAndC_KeepRequestedShelfIslands()
    {
        Assert.Equal(0, ShelfIslandCount(FindWarehouse("warehouse-a")));
        Assert.Equal(5, ShelfIslandCount(FindWarehouse("warehouse-c")));
    }

    [Fact]
    public void WarehouseVenues_HaveConnectedWalkableCellsWithoutDeadEnds()
    {
        foreach (ShowcaseVenue venue in Warehouses)
        {
            GridPosition[] walkable = WalkableCells(venue.Map);
            Assert.NotEmpty(walkable);
            Assert.Equal(
                walkable.Length,
                ReachableCells(venue.Map, walkable[0]).Count);

            Assert.All(
                walkable,
                cell =>
                {
                    int walkableNeighbors = Neighbors(cell)
                        .Count(venue.Map.IsWalkable);
                    Assert.True(
                        walkableNeighbors >= 2,
                        $"{venue.Id} 的可通行格 {cell} 只有 {walkableNeighbors} 个出口，形成死路。");
                });
        }
    }

    [Fact]
    public void WarehouseVenues_HaveBothSidePickupsAndWalkableQueues()
    {
        foreach (ShowcaseVenue venue in Warehouses)
        {
            IReadOnlyList<Station> pickups =
                venue.Stations.GetByKind(StationKind.Pickup);
            Assert.Contains(
                pickups,
                station => station.Cell.Column < venue.Map.Columns / 2);
            Assert.Contains(
                pickups,
                station => station.Cell.Column > venue.Map.Columns / 2);

            foreach (Station pickup in pickups)
            {
                Assert.All(
                    venue.Stations.GetQueueCells(pickup.Id),
                    cell => Assert.True(
                        venue.Map.IsWalkable(cell),
                        $"{venue.Id} 的 {pickup.Id} 队列格 {cell} 不可通行。"));
                Assert.True(
                    venue.Map.IsWalkable(
                        StationServiceCell.Resolve(
                            venue.Map,
                            pickup)));
            }
        }
    }

    private static GridPosition[] WalkableCells(GridMap map)
    {
        var cells = new List<GridPosition>();
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell))
                {
                    cells.Add(cell);
                }
            }
        }

        return cells.ToArray();
    }

    private static ShowcaseVenue FindWarehouse(string id) =>
        Warehouses.Single(venue => string.Equals(
            venue.Id,
            id,
            StringComparison.Ordinal));

    private static int ShelfIslandCount(ShowcaseVenue venue)
    {
        var workArea = venue.Lanes
            .SelectMany(lane => lane.Expand())
            .ToHashSet();
        var remaining = venue.Map.Obstacles
            .Where(workArea.Contains)
            .ToHashSet();
        int islandCount = 0;
        while (remaining.Count > 0)
        {
            islandCount++;
            var pending = new Queue<GridPosition>();
            GridPosition start = remaining.First();
            remaining.Remove(start);
            pending.Enqueue(start);

            while (pending.Count > 0)
            {
                foreach (GridPosition neighbor in Neighbors(pending.Dequeue()))
                {
                    if (remaining.Remove(neighbor))
                    {
                        pending.Enqueue(neighbor);
                    }
                }
            }
        }

        return islandCount;
    }

    private static HashSet<GridPosition> ReachableCells(
        GridMap map,
        GridPosition origin)
    {
        var visited = new HashSet<GridPosition> { origin };
        var pending = new Queue<GridPosition>();
        pending.Enqueue(origin);
        while (pending.Count > 0)
        {
            foreach (GridPosition neighbor in Neighbors(pending.Dequeue()))
            {
                if (map.IsWalkable(neighbor) && visited.Add(neighbor))
                {
                    pending.Enqueue(neighbor);
                }
            }
        }

        return visited;
    }

    private static IEnumerable<GridPosition> Neighbors(GridPosition cell)
    {
        yield return new GridPosition(cell.Row - 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column + 1);
        yield return new GridPosition(cell.Row + 1, cell.Column);
        yield return new GridPosition(cell.Row, cell.Column - 1);
    }
}
