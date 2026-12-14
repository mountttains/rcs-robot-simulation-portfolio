using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class ExclusivePathTrafficSchedulerTests
{
    [Fact]
    public void DisjointRoutes_AreAdmittedTogether()
    {
        var scheduler = new ExclusivePathTrafficScheduler();

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                Candidate(
                    "R01",
                    new GridPosition(0, 0),
                    new GridPosition(0, 1)),
                Candidate(
                    "R02",
                    new GridPosition(1, 0),
                    new GridPosition(1, 1))));

        Assert.All(
            plan.Decisions,
            decision => Assert.Equal(
                TrafficSchedulingAction.Proceed,
                decision.Action));
    }

    [Fact]
    public void OverlappingFutureRoutes_AdmitOnlyAgedRobot()
    {
        var scheduler = new ExclusivePathTrafficScheduler();

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                100,
                CandidatePath(
                    "R01",
                    [
                        new GridPosition(0, 0),
                        new GridPosition(0, 1),
                    ],
                    waitSinceTick: 50),
                CandidatePath(
                    "R02",
                    [
                        new GridPosition(1, 0),
                        new GridPosition(1, 1),
                        new GridPosition(0, 1),
                    ],
                    waitSinceTick: 10)));
        Dictionary<string, TrafficSchedulingDecision> decisions =
            plan.Decisions.ToDictionary(
                decision => decision.RobotId,
                StringComparer.Ordinal);

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            decisions["R01"].Action);
        Assert.Equal(
            TrafficSchedulingAction.Proceed,
            decisions["R02"].Action);
    }

    [Fact]
    public void ActiveRemainingPath_ReservesFutureCells()
    {
        var scheduler = new ExclusivePathTrafficScheduler();

        TrafficSchedulingPlan plan = scheduler.Schedule(
            Request(
                Active(
                    "R01",
                    new GridPosition(0, 0),
                    new GridPosition(0, 1),
                    new GridPosition(0, 2)),
                Candidate(
                    "R02",
                    new GridPosition(1, 0),
                    new GridPosition(0, 1))));
        TrafficSchedulingDecision waiting = plan.Decisions.Single(
            decision => decision.RobotId == "R02");

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            waiting.Action);
    }

    private static TrafficSchedulingRequest Request(
        params TrafficSchedulingRobotContext[] robots) =>
        Request(100, robots);

    private static TrafficSchedulingRequest Request(
        long tick,
        params TrafficSchedulingRobotContext[] robots) =>
        new(tick, robots, "map", 1);

    private static TrafficSchedulingRobotContext Candidate(
        string id,
        GridPosition current,
        GridPosition next,
        long waitSinceTick = -1)
    {
        GridPosition[] path = [current, next];
        return new TrafficSchedulingRobotContext(
            id,
            current,
            true,
            false,
            false,
            null,
            new[] { current },
            waitSinceTick,
            0,
            1,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "plain",
                    "test",
                    path,
                    turnCount: 0,
                    estimatedTravelSeconds: 1),
            });
    }

    private static TrafficSchedulingRobotContext CandidatePath(
        string id,
        GridPosition[] path,
        long waitSinceTick = -1) =>
        new(
            id,
            path[0],
            true,
            false,
            false,
            null,
            new[] { path[0] },
            waitSinceTick,
            0,
            path.Length - 1,
            routeCandidates: new[]
            {
                new TrafficRouteCandidate(
                    "plain",
                    "test",
                    path,
                    turnCount: 0,
                    estimatedTravelSeconds: path.Length - 1),
            });

    private static TrafficSchedulingRobotContext Active(
        string id,
        params GridPosition[] path) =>
        new(
            id,
            path[0],
            true,
            true,
            false,
            null,
            new[] { path[0] },
            -1,
            0,
            path.Length - 1,
            remainingPathCells: path);
}
