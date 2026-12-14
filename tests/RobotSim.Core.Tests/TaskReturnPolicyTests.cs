using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;

namespace RobotSim.Core.Tests;

public class TaskReturnPolicyTests
{
    [Fact]
    public void DefaultPolicy_PrefersNearestUnoccupiedStandbyCell()
    {
        ITaskReturnPolicy policy = TaskReturnPolicyFactory.CreateDefault();
        var request = new TaskReturnRequest(
            DropCell: new GridPosition(10, 10),
            StandbyCells: new[]
            {
                new GridPosition(10, 20),
                new GridPosition(10, 12),
                new GridPosition(10, 14),
            },
            OccupiedCells: new HashSet<GridPosition> { new(10, 12) },
            ChargingStations: Array.Empty<TaskReturnTarget>(),
            ParkingStations: Array.Empty<TaskReturnTarget>());

        TaskReturnTarget? selected = policy.SelectReturnTarget(request);

        Assert.Equal(new GridPosition(10, 14), selected?.Cell);
        Assert.Null(selected?.StationId);
    }

    [Fact]
    public void DefaultPolicy_WhenAllStandbyCellsAreOccupied_UsesNearestCell()
    {
        ITaskReturnPolicy policy = TaskReturnPolicyFactory.CreateDefault();
        var request = new TaskReturnRequest(
            DropCell: new GridPosition(10, 10),
            StandbyCells: new[]
            {
                new GridPosition(10, 20),
                new GridPosition(10, 12),
            },
            OccupiedCells: new HashSet<GridPosition>
            {
                new(10, 20),
                new(10, 12),
            },
            ChargingStations: Array.Empty<TaskReturnTarget>(),
            ParkingStations: Array.Empty<TaskReturnTarget>());

        TaskReturnTarget? selected = policy.SelectReturnTarget(request);

        Assert.Equal(new GridPosition(10, 12), selected?.Cell);
    }

    [Fact]
    public void DefaultPolicy_WithoutStandbyCells_PrefersChargingOverNearerParking()
    {
        ITaskReturnPolicy policy = TaskReturnPolicyFactory.CreateDefault();
        var request = new TaskReturnRequest(
            DropCell: new GridPosition(5, 5),
            StandbyCells: Array.Empty<GridPosition>(),
            OccupiedCells: new HashSet<GridPosition>(),
            ChargingStations: new[]
            {
                new TaskReturnTarget(new GridPosition(5, 20), "C1"),
            },
            ParkingStations: new[]
            {
                new TaskReturnTarget(new GridPosition(5, 6), "PARK1"),
            });

        TaskReturnTarget? selected = policy.SelectReturnTarget(request);

        Assert.Equal(new GridPosition(5, 20), selected?.Cell);
        Assert.Equal("C1", selected?.StationId);
    }
}
