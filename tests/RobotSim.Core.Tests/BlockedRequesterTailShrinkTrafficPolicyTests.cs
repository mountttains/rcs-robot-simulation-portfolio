using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class BlockedRequesterTailShrinkTrafficPolicyTests
{
    private static readonly GridPosition A = new(0, 0);
    private static readonly GridPosition B = new(1, 0);
    private static readonly GridPosition C = new(2, 0);
    private static readonly GridPosition D = new(3, 0);
    private static readonly GridPosition X = new(0, 2);

    [Fact]
    public void RouteAwareTrim_KeepsRequestedPrefixAndReleasesOnlyStaleSuffix()
    {
        TrafficController controller = CreateController();
        Assert.True(controller.TryReserve(
            "R1",
            new[] { A, B, C, D }).IsGranted);
        Assert.True(controller.TryReserve(
            "R3",
            new[] { X }).IsGranted);

        var policy =
            new BlockedRequesterTailShrinkTrafficPolicy(
                controller,
                routeAwareTailOnly: true);
        ReservationResult blocked = policy.TryReserve(
            "R1",
            new[] { A, B, C, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blocked.Outcome);
        Assert.Equal(1, policy.ShrinkGrantedCount);
        Assert.Equal(1, policy.ReleasedTailCellCount);
        Assert.Equal(
            new[] { A, B, C },
            policy.GetHeldCells("R1"));
        Assert.Null(policy.Table.GetOwner(D));
        Assert.Contains(
            ";route-aware-tail-only",
            ((ITrafficPolicyIdentity)policy).PolicyId,
            StringComparison.Ordinal);
    }

    [Fact]
    public void LeafWaiterOnly_SuppressesBlockerThenAllowsLeafToShrink()
    {
        TrafficController controller = CreateController();
        Assert.True(controller.TryReserve(
            "R1",
            new[] { A, B, C }).IsGranted);
        Assert.True(controller.TryReserve(
            "R3",
            new[] { X }).IsGranted);
        ReservationResult waitingForR1 = controller.TryReserve(
            "R2",
            new[]
            {
                new GridPosition(0, 1),
                new GridPosition(1, 1),
                new GridPosition(1, 0),
            });
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            waitingForR1.Outcome);
        Assert.Contains(
            "R1",
            controller.GetWaitForEdgesCopy()["R2"]);

        var policy =
            new BlockedRequesterTailShrinkTrafficPolicy(
                controller,
                leafWaiterOnly: true);
        ReservationResult blocked =
            policy.TryReserve("R1", new[] { A, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blocked.Outcome);
        Assert.Equal(
            new[] { A, B, C },
            policy.GetHeldCells("R1"));
        Assert.Equal(
            1,
            policy.ShrinkSuppressedByEligibilityCount);
        Assert.Equal(0, policy.ShrinkGrantedCount);

        Assert.True(policy.Release("R2"));
        ReservationResult retried =
            policy.TryReserve("R1", new[] { A, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            retried.Outcome);
        Assert.Equal(new[] { A }, policy.GetHeldCells("R1"));
        Assert.Equal(1, policy.ShrinkGrantedCount);
        Assert.Equal(2, policy.ReleasedTailCellCount);
        Assert.Contains(
            "R3",
            policy.GetWaitForEdgesCopy()["R1"]);
        Assert.Contains(
            ";leaf-waiter-only",
            ((ITrafficPolicyIdentity)policy).PolicyId,
            StringComparison.Ordinal);
    }

    [Fact]
    public void BlockerNotWaitingOnly_SuppressesBlockedChainThenAllowsProgressingBlocker()
    {
        TrafficController controller = CreateController();
        GridPosition next = new(0, 3);
        Assert.True(controller.TryReserve(
            "R1",
            new[] { A, B, C }).IsGranted);
        Assert.True(controller.TryReserve(
            "R3",
            new[] { X }).IsGranted);
        Assert.True(controller.TryReserve(
            "R4",
            new[] { next }).IsGranted);
        ReservationResult blockerWaiting = controller.TryReserve(
            "R3",
            new[] { X, next });
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blockerWaiting.Outcome);
        Assert.Contains(
            "R4",
            controller.GetWaitForEdgesCopy()["R3"]);
        var policy =
            new BlockedRequesterTailShrinkTrafficPolicy(
                controller,
                blockerNotWaitingOnly: true);

        ReservationResult suppressed =
            policy.TryReserve("R1", new[] { A, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            suppressed.Outcome);
        Assert.Equal(
            new[] { A, B, C },
            policy.GetHeldCells("R1"));
        Assert.Equal(
            1,
            policy.ShrinkSuppressedByEligibilityCount);
        Assert.Equal(0, policy.ShrinkGrantedCount);

        Assert.True(policy.Release("R4"));
        ReservationResult allowed =
            policy.TryReserve("R1", new[] { A, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            allowed.Outcome);
        Assert.Equal(new[] { A }, policy.GetHeldCells("R1"));
        Assert.Equal(1, policy.ShrinkGrantedCount);
        Assert.Equal(2, policy.ReleasedTailCellCount);
        Assert.Contains(
            ";blocker-not-waiting-only",
            ((ITrafficPolicyIdentity)policy).PolicyId,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ReciprocalBlocker_AllowsClosedPairButStillSuppressesThirdPartyWaiter()
    {
        TrafficController controller = CreateController();
        GridPosition third = new(0, 4);
        Assert.True(controller.TryReserve(
            "R1",
            new[] { A, B, C }).IsGranted);
        Assert.True(controller.TryReserve(
            "R2",
            new[] { X }).IsGranted);
        Assert.True(controller.TryReserve(
            "R3",
            new[] { third }).IsGranted);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            controller.TryReserve("R1", new[] { A, X }).Outcome);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            controller.TryReserve("R2", new[] { X, B }).Outcome);
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            controller.TryReserve("R3", new[] { third, C }).Outcome);
        var policy =
            new BlockedRequesterTailShrinkTrafficPolicy(
                controller,
                leafWaiterOnly: true,
                allowReciprocalBlockerOnly: true);

        ReservationResult suppressed =
            policy.TryReserve("R1", new[] { A, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            suppressed.Outcome);
        Assert.Equal(
            new[] { A, B, C },
            policy.GetHeldCells("R1"));
        Assert.Equal(
            1,
            policy.ShrinkSuppressedByEligibilityCount);

        Assert.True(policy.Release("R3"));
        ReservationResult allowed =
            policy.TryReserve("R1", new[] { A, X });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            allowed.Outcome);
        Assert.Equal(new[] { A }, policy.GetHeldCells("R1"));
        Assert.Equal(1, policy.ShrinkGrantedCount);
        Assert.Equal(2, policy.ReleasedTailCellCount);
        Assert.Contains(
            ";allow-reciprocal-blocker-only",
            ((ITrafficPolicyIdentity)policy).PolicyId,
            StringComparison.Ordinal);
    }

    private static TrafficController CreateController() =>
        new(new IntersectionMap(new GridMap(8, 8, 1.0)));
}
