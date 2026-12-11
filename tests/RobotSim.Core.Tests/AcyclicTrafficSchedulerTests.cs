using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class AcyclicTrafficSchedulerTests
{
    [Fact]
    public void ClaimThatWouldCloseWaitCycle_IsDeferred()
    {
        var scheduler = new AcyclicTrafficScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                10,
                new[]
                {
                    Candidate(
                        "R01",
                        new GridPosition(0, 0),
                        new GridPosition(0, 1),
                        heldCells:
                        [
                            new GridPosition(0, 0),
                            new GridPosition(1, 1),
                        ]),
                    Candidate(
                        "R02",
                        new GridPosition(0, 1),
                        new GridPosition(1, 1)),
                },
                "map",
                1));

        Assert.Equal(1, scheduler.CyclePreventionCount);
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
    public void IndependentClaims_AreAdmitted()
    {
        var scheduler = new AcyclicTrafficScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                10,
                new[]
                {
                    Candidate(
                        "R01",
                        new GridPosition(0, 0),
                        new GridPosition(0, 1)),
                    Candidate(
                        "R02",
                        new GridPosition(1, 0),
                        new GridPosition(1, 1)),
                },
                "map",
                1));

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
    }

    private static TrafficSchedulingRobotContext Candidate(
        string robotId,
        GridPosition current,
        GridPosition next,
        string? waitFor = null,
        IReadOnlyList<GridPosition>? heldCells = null) =>
        new(
            robotId,
            current,
            true,
            true,
            true,
            new[] { current, next },
            heldCells ?? new[] { current },
            waitFor is null ? -1 : 1,
            0,
            1,
            waitForRobotId: waitFor);
}
