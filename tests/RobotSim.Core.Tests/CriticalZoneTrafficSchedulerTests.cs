using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class CriticalZoneTrafficSchedulerTests
{
    [Fact]
    public void Zone_AdmitsOnlyOneNewEntrant()
    {
        var scheduler = new CriticalZoneTrafficScheduler(
            new[]
            {
                new TrafficCriticalZone(
                    "hotspot",
                    new[]
                    {
                        new GridPosition(1, 1),
                        new GridPosition(1, 2),
                    }),
            });
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                Pending("R01", 2, 1, 1, 1),
                Pending("R02", 2, 2, 1, 2)));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            plan.Decisions[0].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            plan.Decisions[1].Action);
    }

    [Fact]
    public void Zone_ExistingOccupantCanLeaveWhileNewEntrantWaits()
    {
        var scheduler = new CriticalZoneTrafficScheduler(
            new[]
            {
                new TrafficCriticalZone(
                    "hotspot",
                    new[]
                    {
                        new GridPosition(1, 1),
                        new GridPosition(1, 2),
                    }),
            });
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                Existing("R01", 1, 1),
                Pending("R02", 2, 2, 1, 2)));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
    }

    [Fact]
    public void VehicleOutsideHotspotsIsNotDelayed()
    {
        var scheduler = new CriticalZoneTrafficScheduler(
            new[]
            {
                new TrafficCriticalZone(
                    "hotspot",
                    new[] { new GridPosition(1, 1) }),
            });
        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(Pending("R01", 5, 5, 5, 6)));

        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            Assert.Single(plan.Decisions).Action);
    }

    private static TrafficSchedulingRequest Request(
        params TrafficSchedulingRobotContext[] robots) =>
        new(10, robots, "map", 1);

    private static TrafficSchedulingRobotContext Pending(
        string id,
        int startRow,
        int startColumn,
        int endRow,
        int endColumn) =>
        PendingPath(
            id,
            new GridPosition(startRow, startColumn),
            new GridPosition(endRow, endColumn));

    private static TrafficSchedulingRobotContext PendingPath(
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

    private static TrafficSchedulingRobotContext Existing(
        string id,
        int row,
        int column) =>
        new(
            id,
            new GridPosition(row, column),
            true,
            false,
            false,
            null,
            new[] { new GridPosition(row, column) },
            0,
            0,
            0,
            estimatedTicksPerCell: 1);
}
