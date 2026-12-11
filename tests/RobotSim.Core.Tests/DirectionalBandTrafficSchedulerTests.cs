using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class DirectionalBandTrafficSchedulerTests
{
    [Fact]
    public void Band_AllowsParallelLanesInSameRowDirection()
    {
        var scheduler = new DirectionalBandTrafficScheduler(
            Band(),
            maxVehiclesInside: 8);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(Pending("R01", 1, 2, 2, 2),
                Pending("R02", 1, 3, 2, 3)));

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
        Assert.Equal(
            BandTrafficDirection.Increasing,
            scheduler.ActiveDirection);
    }

    [Fact]
    public void Band_DefersOppositeRowDirection()
    {
        var scheduler = new DirectionalBandTrafficScheduler(
            Band(),
            maxVehiclesInside: 8);
        TrafficSchedulingPlan first = scheduler.Schedule(
            Request(Pending("R01", 1, 2, 2, 2)));
        TrafficSchedulingPlan second = scheduler.Schedule(
            Request(
                Pending("R01", 2, 2, 3, 2),
                PathRobot(
                    "R02",
                    new GridPosition(4, 3),
                    new GridPosition(3, 3),
                    new GridPosition(2, 3))));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Assert.Single(first.Decisions).Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            second.Decisions.Single(decision =>
                decision.RobotId == "R02").Action);
    }

    [Fact]
    public void Band_HorizontalMovementDoesNotClaimRowDirection()
    {
        var scheduler = new DirectionalBandTrafficScheduler(
            Band(),
            maxVehiclesInside: 8);
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(Pending("R01", 2, 2, 2, 3)));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Assert.Single(plan.Decisions).Action);
        Assert.Equal(
            BandTrafficDirection.Unknown,
            scheduler.ActiveDirection);
    }

    private static GridPosition[] Band() =>
        Enumerable.Range(1, 3)
            .SelectMany(row => Enumerable.Range(2, 2)
                .Select(column => new GridPosition(row, column)))
            .ToArray();

    private static TrafficSchedulingRequest Request(
        params TrafficSchedulingRobotContext[] robots) =>
        new(10, robots, "map", 1);

    private static TrafficSchedulingRobotContext Pending(
        string id,
        int startRow,
        int startColumn,
        int endRow,
        int endColumn) =>
        new(
            id,
            new GridPosition(startRow, startColumn),
            true,
            false,
            true,
            new[]
            {
                new GridPosition(startRow, startColumn),
                new GridPosition(endRow, endColumn),
            },
            new[] { new GridPosition(startRow, startColumn) },
            0,
            0,
            1,
            estimatedTicksPerCell: 1);

    private static TrafficSchedulingRobotContext PathRobot(
        string id,
        params GridPosition[] path) =>
        new(
            id,
            path[0],
            true,
            false,
            true,
            path,
            new[] { path[0] },
            0,
            0,
            path.Length - 1,
            estimatedTicksPerCell: 1);
}
