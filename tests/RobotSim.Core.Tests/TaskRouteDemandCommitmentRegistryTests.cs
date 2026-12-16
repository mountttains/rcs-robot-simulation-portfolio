using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;

namespace RobotSim.Core.Tests;

public sealed class TaskRouteDemandCommitmentRegistryTests
{
    [Fact]
    public void Snapshot_IsUsableOnlyWhenCompleteAndNotExpired()
    {
        var registry = new TaskRouteDemandCommitmentRegistry();
        registry.Replace(
            new[]
            {
                new GridPosition(2, 2),
                new GridPosition(2, 3),
            },
            pendingTaskCount: 1,
            plannedRouteCount: 2,
            isComplete: true,
            validThroughTick: 11);

        Assert.True(registry.IsUsableAt(10));
        Assert.True(registry.IsUsableAt(11));
        Assert.False(registry.IsUsableAt(12));
        Assert.Equal(1, registry.PendingTaskCount);
        Assert.Equal(2, registry.PlannedRouteCount);
        Assert.Equal(2, registry.Cells.Count);

        registry.Replace(
            Array.Empty<GridPosition>(),
            pendingTaskCount: 1,
            plannedRouteCount: 0,
            isComplete: false,
            validThroughTick: 20);

        Assert.False(registry.IsUsableAt(20));
        Assert.Empty(registry.Cells);
    }
}
