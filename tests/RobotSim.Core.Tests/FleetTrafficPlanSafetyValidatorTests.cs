using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FleetTrafficPlanSafetyValidatorTests
{
    [Fact]
    public void ValidPlan_PassesAllSafetyChecks()
    {
        FleetTrafficPlanCandidate plan = Plan(
            Robot("R01", 0, 0, 0, 1),
            Robot("R02", 1, 0, 1, 1));

        FleetTrafficPlanValidationResult result = Validate(plan);

        Assert.True(
            result.IsValid,
            string.Join(
                " | ",
                result.Issues.Select(issue =>
                    $"{issue.Code}: {issue.Detail}")));
    }

    [Fact]
    public void SameCellOverlap_IsRejected()
    {
        FleetTrafficPlanCandidate plan = Plan(
            Robot("R01", 0, 0, 0, 1),
            Robot("R02", 1, 0, 0, 1));

        FleetTrafficPlanValidationResult result = Validate(plan);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "cell-conflict");
    }

    [Fact]
    public void EdgeSwap_IsRejected()
    {
        FleetTrafficPlanCandidate plan = Plan(
            Robot("R01", 0, 0, 0, 1),
            Robot("R02", 0, 1, 0, 0));

        FleetTrafficPlanValidationResult result = Validate(plan);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "edge-swap-conflict");
    }

    [Fact]
    public void SharedCell_IsAllowedWhenCapacityExceedsOne()
    {
        FleetTrafficPlanCandidate plan = Plan(
            new Dictionary<GridPosition, int>
            {
                [new GridPosition(0, 1)] = 2,
            },
            Robot("R01", 0, 0, 0, 1),
            Robot("R02", 1, 1, 0, 1));

        FleetTrafficPlanValidationResult result = Validate(plan);

        Assert.True(
            result.IsValid,
            string.Join(
                " | ",
                result.Issues.Select(issue =>
                    $"{issue.Code}: {issue.Detail}")));
    }

    [Fact]
    public void WaitForCycle_IsRejected()
    {
        FleetTrafficPlanCandidate plan = Plan(
            Robot("R01", 0, 0, waitFor: "R02"),
            Robot("R02", 1, 0, waitFor: "R01"));

        FleetTrafficPlanValidationResult result = Validate(plan);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "wait-cycle");
    }

    [Fact]
    public void StaleTrafficRevision_IsRejected()
    {
        FleetTrafficPlanCandidate plan = Plan(
            trafficRevision: 4,
            Robot("R01", 0, 0));

        FleetTrafficPlanValidationResult result =
            FleetTrafficPlanSafetyValidator.Validate(
                plan,
                currentMapFingerprint: "map-v1",
                currentTrafficRevision: 5,
                currentTick: 2,
                maxNoProgressTicks: 100);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "traffic-revision-mismatch");
    }

    [Fact]
    public void NoProgressBeyondBudget_IsRejected()
    {
        FleetTrafficPlanCandidate plan = Plan(
            Robot("R01", 0, 0, noProgressTicks: 101));

        FleetTrafficPlanValidationResult result = Validate(plan);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "no-progress-budget-exceeded");
    }

    private static FleetTrafficPlanValidationResult Validate(
        FleetTrafficPlanCandidate plan) =>
        FleetTrafficPlanSafetyValidator.Validate(
            plan,
            currentMapFingerprint: "map-v1",
            currentTrafficRevision: 3,
            currentTick: 5,
            maxNoProgressTicks: 100);

    private static FleetTrafficPlanCandidate Plan(
        params FleetTrafficRobotPlan[] robots) =>
        Plan(
            cellCapacities: null,
            trafficRevision: 3,
            robots);

    private static FleetTrafficPlanCandidate Plan(
        IReadOnlyDictionary<GridPosition, int>? cellCapacities,
        params FleetTrafficRobotPlan[] robots) =>
        Plan(
            cellCapacities,
            trafficRevision: 3,
            robots);

    private static FleetTrafficPlanCandidate Plan(
        long trafficRevision,
        params FleetTrafficRobotPlan[] robots) =>
        Plan(
            cellCapacities: null,
            trafficRevision,
            robots);

    private static FleetTrafficPlanCandidate Plan(
        IReadOnlyDictionary<GridPosition, int>? cellCapacities,
        long trafficRevision,
        params FleetTrafficRobotPlan[] robots) =>
        new(
            planId: "PLAN-1",
            mapFingerprint: "map-v1",
            trafficRevision,
            createdTick: 0,
            validUntilTick: 10,
            robots,
            cellCapacities);

    private static FleetTrafficRobotPlan Robot(
        string robotId,
        int startRow,
        int startColumn,
        int endRow,
        int endColumn,
        long noProgressTicks = 0,
        string? waitFor = null) =>
        new(
            robotId,
            new GridPosition(startRow, startColumn),
            new[]
            {
                new GridPosition(startRow, startColumn),
                new GridPosition(endRow, endColumn),
            },
            noProgressTicks,
            waitFor);

    private static FleetTrafficRobotPlan Robot(
        string robotId,
        int row,
        int column,
        long noProgressTicks = 0,
        string? waitFor = null) =>
        new(
            robotId,
            new GridPosition(row, column),
            new[] { new GridPosition(row, column) },
            noProgressTicks,
            waitFor);
}
