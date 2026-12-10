using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public sealed class ShowcaseVenuePickupQueueTests
{
    [Fact]
    public void AllVenues_ExposeTwoWalkableQueueCellsPerPickup()
    {
        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            IReadOnlyList<Station> pickups =
                venue.Stations.GetByKind(StationKind.Pickup);
            Assert.True(
                pickups.Count >= 3,
                $"{venue.Id} 至少应提供 3 个上料口。");

            foreach (Station pickup in pickups)
            {
                Assert.Equal(3, pickup.ServiceCapacity);
                IReadOnlyList<GridPosition> queues =
                    venue.Stations.GetQueueCells(pickup.Id);
                Assert.Equal(2, queues.Count);
                Assert.All(
                    queues,
                    cell => Assert.True(venue.Map.IsWalkable(cell)));
                Assert.Equal(queues.Count, queues.Distinct().Count());
            }
        }
    }
}
