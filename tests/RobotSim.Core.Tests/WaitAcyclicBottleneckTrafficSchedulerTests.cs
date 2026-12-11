using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class WaitAcyclicBottleneckTrafficSchedulerTests
{
    [Fact]
    public void ReservationClosingWaitCycle_IsDeferred()
    {
        var scheduler =
            new WaitAcyclicBottleneckTrafficScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                10,
                new[]
                {
                    Robot(
                        "R01",
                        new GridPosition(0, 0),
                        new[] { new GridPosition(0, 1) },
                        new[]
                        {
                            new GridPosition(0, 0),
                            new GridPosition(1, 1),
                        }),
                    Robot(
                        "R02",
                        new GridPosition(0, 1),
                        new[] { new GridPosition(1, 1) },
                        new[] { new GridPosition(0, 1) }),
                },
                "map",
                1));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(0, scheduler.CyclePreventionCount);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R02"].Action);
    }

    private static TrafficSchedulingRobotContext Robot(
        string robotId,
        GridPosition current,
        IReadOnlyList<GridPosition> requested,
        IReadOnlyList<GridPosition> held) =>
        new(
            robotId,
            current,
            true,
            true,
            true,
            new[] { current }.Concat(requested).ToArray(),
            held,
            -1,
            0,
            requested.Count);
}
