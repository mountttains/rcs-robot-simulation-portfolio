using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class DirectionalLaneTrafficSchedulerTests
{
    [Fact]
    public void NorthboundRoute_PrefersNorthLaneAndPenalizesSouthLane()
    {
        DirectionalLaneTrafficScheduler scheduler = CreateScheduler();

        IReadOnlyDictionary<GridPosition, int> penalties =
            scheduler.CreatePathCellPenalties(
                new GridPosition(20, 4),
                new GridPosition(5, 3));

        Assert.False(penalties.ContainsKey(new GridPosition(10, 2)));
        Assert.Equal(
            scheduler.ReverseDirectionPenalty,
            penalties[new GridPosition(10, 4)]);
    }

    [Fact]
    public void RouteWithWrongWayVerticalMove_IsRejected()
    {
        DirectionalLaneTrafficScheduler scheduler = CreateScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                10,
                new[]
                {
                    Candidate(
                        "R01",
                        new GridPosition(5, 2),
                        new GridPosition(6, 2),
                        new GridPosition(7, 2)),
                },
                "map",
                1));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decision.Action);
    }

    [Fact]
    public void RouteInCorrectLane_IsSelected()
    {
        DirectionalLaneTrafficScheduler scheduler = CreateScheduler();
        TrafficSchedulingPlan plan = scheduler.Schedule(
            new TrafficSchedulingRequest(
                10,
                new[]
                {
                    Candidate(
                        "R01",
                        new GridPosition(20, 2),
                        new GridPosition(19, 2),
                        new GridPosition(18, 2)),
                },
                "map",
                1));

        TrafficSchedulingDecision decision =
            Assert.Single(plan.Decisions);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decision.Action);
        Assert.Equal(0, decision.SelectedRouteIndex);
    }

    [Fact]
    public void FleetPlanWithReverseLaneAndHeadOnEdge_IsRejected()
    {
        DirectionalLaneTrafficScheduler scheduler = CreateScheduler();
        var candidate = new FleetPlanContentSnapshot(
            "PLAN-1",
            2,
            4,
            10,
            new[]
            {
                new FleetPlanRobotContent(
                    "R01",
                    RobotSim.Core.Traffic.FleetPathInstallSource.Scheduler,
                    new[]
                    {
                        new GridPosition(5, 2),
                        new GridPosition(6, 2),
                    }),
                new FleetPlanRobotContent(
                    "R02",
                    RobotSim.Core.Traffic.FleetPathInstallSource.Scheduler,
                    new[]
                    {
                        new GridPosition(6, 2),
                        new GridPosition(5, 2),
                    }),
            });

        FleetPlanContentValidation result = scheduler.Validate(candidate);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "directional-lane-reverse");
        Assert.Contains(
            result.Issues,
            issue => issue.Code == "directional-lane-head-on");
    }

    private static DirectionalLaneTrafficScheduler CreateScheduler() =>
        new(new[]
        {
            new TrafficDirectionalLane(
                "north-2",
                coordinate: 2,
                minimum: 2,
                maximum: 28,
                direction: -1),
            new TrafficDirectionalLane(
                "north-3",
                coordinate: 3,
                minimum: 2,
                maximum: 28,
                direction: -1),
            new TrafficDirectionalLane(
                "south-4",
                coordinate: 4,
                minimum: 2,
                maximum: 28,
                direction: 1),
            new TrafficDirectionalLane(
                "south-5",
                coordinate: 5,
                minimum: 2,
                maximum: 28,
                direction: 1),
        });

    private static TrafficSchedulingRobotContext Candidate(
        string robotId,
        params GridPosition[] cells) =>
        new(
            robotId,
            cells[0],
            true,
            false,
            false,
            null,
            new[] { cells[0] },
            -1,
            0,
            cells.Length - 1,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "plain",
                    "test",
                    cells,
                    turnCount: 0,
                    estimatedTravelSeconds: cells.Length - 1),
            },
            estimatedTicksPerCell: 1);
}
