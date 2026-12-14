using RobotSim.Core.Map;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class EventReplanTriggerPolicyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AnyWaitCleared_AcceptsEveryClearedBlockingCell(
        bool blockedCellEqualsGoal)
    {
        var goal = new GridPosition(4, 7);
        GridPosition blockedCell = blockedCellEqualsGoal
            ? goal
            : new GridPosition(4, 6);

        Assert.True(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.AnyWaitCleared,
            originalRelationStillExists: false,
            blockedCell,
            goal,
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void AnyWaitCleared_RejectsUnresolvedBlockingRelation()
    {
        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.AnyWaitCleared,
            originalRelationStillExists: true,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void TargetGoalCellCleared_RejectsNonTargetBlockingCell()
    {
        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.TargetGoalCellCleared,
            originalRelationStillExists: false,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void TargetGoalCellCleared_AcceptsTargetBlockingCell()
    {
        var goal = new GridPosition(4, 7);

        Assert.True(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.TargetGoalCellCleared,
            originalRelationStillExists: false,
            goal,
            goal,
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void TargetGoalCellCleared_RejectsUnresolvedTargetBlockingRelation()
    {
        var goal = new GridPosition(4, 7);

        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.TargetGoalCellCleared,
            originalRelationStillExists: true,
            goal,
            goal,
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void PersistentBlock_AcceptsStableRelationAtThreshold()
    {
        Assert.True(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.PersistentBlock,
            originalRelationStillExists: true,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void PersistentBlock_RejectsRelationThatAlreadyCleared()
    {
        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.PersistentBlock,
            originalRelationStillExists: false,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void PersistentBlock_RejectsDurationBelowThreshold()
    {
        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.PersistentBlock,
            originalRelationStillExists: true,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 219,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void CombinedTrigger_AcceptsClearedRelation()
    {
        Assert.True(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.WaitClearedOrPersistentBlock,
            originalRelationStillExists: false,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 101,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void CombinedTrigger_AcceptsPersistentRelationAtThreshold()
    {
        Assert.True(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.WaitClearedOrPersistentBlock,
            originalRelationStillExists: true,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 220,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void CombinedTrigger_RejectsUnresolvedRelationBeforeThreshold()
    {
        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.WaitClearedOrPersistentBlock,
            originalRelationStillExists: true,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 100,
            tick: 219,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void Blocked_AcceptsUnresolvedRelationWithoutWaitingForThreshold()
    {
        Assert.True(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.Blocked,
            originalRelationStillExists: true,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 10,
            tick: 10,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void Blocked_RejectsClearedRelation()
    {
        Assert.False(FleetSimulation.IsEventReplanTriggered(
            EventReplanTrigger.Blocked,
            originalRelationStillExists: false,
            new GridPosition(4, 6),
            new GridPosition(4, 7),
            blockedSinceTick: 10,
            tick: 10,
            persistentBlockTicks: 120));
    }

    [Fact]
    public void UndefinedTrigger_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FleetSimulation.IsEventReplanTriggered(
                (EventReplanTrigger)int.MaxValue,
                originalRelationStillExists: false,
                new GridPosition(4, 7),
                new GridPosition(4, 7),
                blockedSinceTick: 100,
                tick: 220,
                persistentBlockTicks: 120));
    }

    [Fact]
    public void AlwaysReplace_AcceptsIdenticalRemainingPath()
    {
        GridPosition[] path =
        [
            new(4, 6),
            new(4, 7),
        ];

        Assert.True(FleetSimulation.ShouldReplaceEventReplanPath(
            EventReplanReplacementPolicy.AlwaysReplace,
            path,
            path));
    }

    [Fact]
    public void SkipUnchanged_RejectsIdenticalRemainingPath()
    {
        GridPosition[] path =
        [
            new(4, 6),
            new(4, 7),
        ];

        Assert.False(FleetSimulation.ShouldReplaceEventReplanPath(
            EventReplanReplacementPolicy.SkipUnchanged,
            path,
            path.ToArray()));
    }

    [Fact]
    public void SkipUnchanged_AcceptsDifferentRemainingPath()
    {
        GridPosition[] current =
        [
            new(4, 6),
            new(4, 7),
        ];
        GridPosition[] replanned =
        [
            new(4, 6),
            new(3, 6),
            new(3, 7),
            new(4, 7),
        ];

        Assert.True(FleetSimulation.ShouldReplaceEventReplanPath(
            EventReplanReplacementPolicy.SkipUnchanged,
            current,
            replanned));
    }

    [Fact]
    public void UndefinedReplacementPolicy_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FleetSimulation.ShouldReplaceEventReplanPath(
                (EventReplanReplacementPolicy)int.MaxValue,
                Array.Empty<GridPosition>(),
                Array.Empty<GridPosition>()));
    }

    [Fact]
    public void AcceptAnyQuality_AcceptsUnchangedObjectiveCost()
    {
        Assert.True(FleetSimulation.IsEventReplanQualityAccepted(
            EventReplanQualityPolicy.AcceptAny,
            currentObjectiveCost: 100,
            replannedObjectiveCost: 100));
    }

    [Fact]
    public void LowerCostQuality_RejectsEqualOrHigherCost()
    {
        Assert.False(FleetSimulation.IsEventReplanQualityAccepted(
            EventReplanQualityPolicy.RequireLowerObjectiveCost,
            currentObjectiveCost: 100,
            replannedObjectiveCost: 100));
        Assert.False(FleetSimulation.IsEventReplanQualityAccepted(
            EventReplanQualityPolicy.RequireLowerObjectiveCost,
            currentObjectiveCost: 100,
            replannedObjectiveCost: 101));
    }

    [Fact]
    public void LowerCostQuality_AcceptsStrictlyLowerCost()
    {
        Assert.True(FleetSimulation.IsEventReplanQualityAccepted(
            EventReplanQualityPolicy.RequireLowerObjectiveCost,
            currentObjectiveCost: 100,
            replannedObjectiveCost: 99));
    }

    [Fact]
    public void BoundedDetourBudget_ExpandsByAttempt()
    {
        Assert.Equal(
            2,
            FleetSimulation.BoundedDetourExtraCells(
                completedAttempts: 0));
        Assert.Equal(
            4,
            FleetSimulation.BoundedDetourExtraCells(
                completedAttempts: 1));
        Assert.Equal(
            6,
            FleetSimulation.BoundedDetourExtraCells(
                completedAttempts: 2));
        Assert.Equal(
            6,
            FleetSimulation.BoundedDetourExtraCells(
                completedAttempts: 20));
    }

    [Fact]
    public void UndefinedQualityPolicy_IsRejected()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FleetSimulation.IsEventReplanQualityAccepted(
                (EventReplanQualityPolicy)int.MaxValue,
                currentObjectiveCost: 100,
                replannedObjectiveCost: 99));
    }

    [Fact]
    public void PeerPathPressure_AcceptsLowerPressure()
    {
        Assert.True(FleetSimulation.IsPeerPathPressureLower(
            currentOverlapCells: 5,
            currentPressure: 20,
            replannedOverlapCells: 6,
            replannedPressure: 19));
    }

    [Fact]
    public void PeerPathPressure_AcceptsLowerOverlapWhenPressureIsEqual()
    {
        Assert.True(FleetSimulation.IsPeerPathPressureLower(
            currentOverlapCells: 5,
            currentPressure: 20,
            replannedOverlapCells: 4,
            replannedPressure: 20));
    }

    [Fact]
    public void PeerPathPressure_RejectsHigherPressureEvenWithLowerOverlap()
    {
        Assert.False(FleetSimulation.IsPeerPathPressureLower(
            currentOverlapCells: 5,
            currentPressure: 20,
            replannedOverlapCells: 1,
            replannedPressure: 21));
    }

    [Fact]
    public void PeerPathPressure_RejectsNegativeMetrics()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            FleetSimulation.IsPeerPathPressureLower(
                currentOverlapCells: 5,
                currentPressure: 20,
                replannedOverlapCells: -1,
                replannedPressure: 19));
    }
}
