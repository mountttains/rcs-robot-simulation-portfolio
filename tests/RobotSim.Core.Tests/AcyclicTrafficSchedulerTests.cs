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
        Assert.Equal(
            new[] { "R01" },
            decisions["R02"].BlockingRobotIds);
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

    [Fact]
    public void RouteSelection_PrefersCandidateWithoutOpposingHeadOn()
    {
        var scheduler = new AcyclicTrafficScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                10,
                new[]
                {
                    new TrafficSchedulingRobotContext(
                        "R01",
                        new GridPosition(5, 5),
                        true,
                        true,
                        false,
                        null,
                        new[] { new GridPosition(5, 5) },
                        -1,
                        0,
                        4,
                        remainingPathCells:
                        [
                            new GridPosition(5, 5),
                            new GridPosition(5, 6),
                            new GridPosition(5, 7),
                        ]),
                    new TrafficSchedulingRobotContext(
                        "R02",
                        new GridPosition(5, 7),
                        true,
                        false,
                        false,
                        null,
                        new[] { new GridPosition(5, 7) },
                        -1,
                        0,
                        4,
                        routeCandidates:
                        [
                            new TrafficRouteCandidate(
                                "direct",
                                "test",
                                [
                                    new GridPosition(5, 7),
                                    new GridPosition(5, 6),
                                    new GridPosition(5, 5),
                                ],
                                0,
                                2.0),
                            new TrafficRouteCandidate(
                                "detour",
                                "test",
                                [
                                    new GridPosition(5, 7),
                                    new GridPosition(4, 7),
                                    new GridPosition(4, 6),
                                    new GridPosition(4, 5),
                                    new GridPosition(5, 5),
                                ],
                                2,
                                3.0),
                        ]),
                },
                "map",
                1));

        TrafficSchedulingDecision r02 = plan.Decisions.Single(
            decision => decision.RobotId == "R02");
        Assert.Equal(1, r02.SelectedRouteIndex);
    }

    [Fact]
    public void WholeFleetHeadOnGate_IsNotReappliedAfterRouteSelection()
    {
        var scheduler = new AcyclicTrafficScheduler();

        Assert.NotNull(scheduler);
        Assert.False(
            typeof(IFleetPlanContentConstraintPolicy).IsAssignableFrom(
                typeof(AcyclicTrafficScheduler)),
            "Acyclic 已在候选路线选择阶段处理相向冲突；跨拍再扫描全队活动路径会" +
            "让旧路径持续阻塞无关车辆。");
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
