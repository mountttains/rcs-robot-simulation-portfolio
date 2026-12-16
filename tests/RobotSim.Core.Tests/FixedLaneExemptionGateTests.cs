using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionGateTests
{
    [Fact]
    public void Grant_ValidRequest_CreatesBoundedSingleVehiclePermit()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        FixedLaneExemptionRequest request = ValidRequest("R01");

        FixedLaneExemptionDecision decision = gate.TryGrant(
            request,
            Array.Empty<string>(),
            tick: 10);

        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            decision.Status);
        Assert.Null(decision.BlockingRobotId);
        FixedLaneExemptionGrantSnapshot grant =
            Assert.IsType<FixedLaneExemptionGrantSnapshot>(
                decision.Grant);
        Assert.Equal(1, grant.Token);
        Assert.Equal("R01", grant.RobotId);
        Assert.Equal("main", grant.LaneId);
        Assert.Equal(-1, grant.ExemptDirection);
        Assert.Equal(10, grant.GrantedTick);
        Assert.Equal(2, grant.MaxReverseCells);
        Assert.Equal(0, grant.UsedReverseCells);
        Assert.False(grant.HasEnteredLane);
        Assert.Equal(new GridPosition(3, 1), grant.CurrentCell);
        Assert.Equal(1, gate.ActiveGrantCount);
        Assert.Equal(1, gate.GrantedCount);
        Assert.Equal(grant, Assert.Single(gate.CaptureGrants()));
    }

    [Fact]
    public void PreEntryGrant_CanBeRevokedBeforePhysicalEntry()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        FixedLaneExemptionDecision decision = gate.TryGrant(
            ValidRequest("R01"),
            Array.Empty<string>(),
            tick: 0);
        FixedLaneExemptionGrantSnapshot snapshot = decision.Grant!;

        bool revoked = gate.TryRevokeBeforeEntry(
            "R01",
            snapshot.CurrentCell);

        Assert.True(revoked);
        Assert.Equal(0, gate.ActiveGrantCount);
        Assert.Equal(1, gate.RevokedBeforeEntryCount);
        FixedLaneTransitionAdmission lateral =
            gate.TryCommitMove(
                "R01",
                snapshot.CurrentCell,
                new GridPosition(3, 2),
                tick: 1);
        FixedLaneTransitionAdmission reverse =
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                tick: 1);
        Assert.True(lateral.Allowed);
        Assert.False(reverse.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.DeniedFixedLaneDirection,
            reverse.Status);
    }

    [Fact]
    public void EnteredGrant_CannotBeRevokedBeforeActualExit()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        FixedLaneExemptionGrantSnapshot snapshot = gate.TryGrant(
            ValidRequest("R01"),
            Array.Empty<string>(),
            tick: 0).Grant!;
        FixedLaneTransitionAdmission entered = gate.TryCommitMove(
            "R01",
            snapshot.CurrentCell,
            new GridPosition(3, 2),
            tick: 1);

        bool revoked = gate.TryRevokeBeforeEntry(
            "R01",
            new GridPosition(3, 2));

        Assert.True(entered.Allowed);
        Assert.False(revoked);
        Assert.Equal(1, gate.ActiveGrantCount);
        Assert.Equal(0, gate.RevokedBeforeEntryCount);
        Assert.True(Assert.Single(gate.CaptureGrants()).HasEnteredLane);
    }

    [Fact]
    public void Grant_RejectsOccupiedLaneAndCompetingPermit()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);

        FixedLaneExemptionDecision occupied = gate.TryGrant(
            ValidRequest("R01"),
            new[] { "R09", "R03" },
            tick: 0);

        Assert.Equal(
            FixedLaneExemptionGrantStatus.LaneOccupied,
            occupied.Status);
        Assert.Equal("R03", occupied.BlockingRobotId);
        Assert.Null(occupied.Grant);

        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            gate.TryGrant(
                ValidRequest("R01"),
                Array.Empty<string>(),
                tick: 1).Status);
        FixedLaneExemptionDecision repeated = gate.TryGrant(
            ValidRequest("R01"),
            Array.Empty<string>(),
            tick: 2);
        FixedLaneExemptionDecision competing = gate.TryGrant(
            ValidRequest("R02", currentColumn: 3, reverseCells: 1),
            Array.Empty<string>(),
            tick: 2);

        Assert.Equal(
            FixedLaneExemptionGrantStatus.AlreadyGranted,
            repeated.Status);
        Assert.NotNull(repeated.Grant);
        Assert.Equal(
            FixedLaneExemptionGrantStatus.ConflictingGrant,
            competing.Status);
        Assert.Equal("R01", competing.BlockingRobotId);
        Assert.Equal(1, gate.ActiveGrantCount);
        Assert.Equal(1, gate.GrantedCount);
        Assert.Equal(2, gate.DeniedGrantCount);
    }

    [Theory]
    [MemberData(nameof(InvalidRouteCases))]
    public void Grant_RejectsRouteOutsideFiniteReverseContract(
        GridPosition current,
        GridPosition[] route,
        FixedLaneExemptionGrantStatus expected)
    {
        MapTrafficLayout layout = CreateLayout(includeSecondLane: expected
            == FixedLaneExemptionGrantStatus.OtherFixedLaneViolation);
        var gate = new FixedLaneExemptionGate(layout);

        FixedLaneExemptionDecision decision = gate.TryGrant(
            new FixedLaneExemptionRequest(
                "R01",
                "main",
                current,
                route),
            Array.Empty<string>(),
            tick: 0);

        Assert.Equal(expected, decision.Status);
        Assert.Null(decision.Grant);
        Assert.Equal(0, gate.ActiveGrantCount);
    }

    public static IEnumerable<object[]>
        InvalidRouteCases()
    {
        yield return new object[]
        {
            new GridPosition(3, 1),
            Route(
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(2, 1),
                new GridPosition(2, 2),
                new GridPosition(2, 3)),
            FixedLaneExemptionGrantStatus.RouteReentersLane,
        };
        yield return new object[]
        {
            new GridPosition(3, 1),
            Route(
                new GridPosition(4, 1),
                new GridPosition(4, 2),
                new GridPosition(3, 2),
                new GridPosition(3, 3)),
            FixedLaneExemptionGrantStatus
                .RouteDoesNotStartAtCurrentCell,
        };
        yield return new object[]
        {
            new GridPosition(3, 0),
            Route(
                new GridPosition(3, 0),
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(2, 1)),
            FixedLaneExemptionGrantStatus
                .RouteApproachExceedsLimit,
        };
        yield return new object[]
        {
            new GridPosition(3, 1),
            Route(
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(1, 2)),
            FixedLaneExemptionGrantStatus.RouteMustExitLane,
        };
        yield return new object[]
        {
            new GridPosition(3, 1),
            Route(
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(4, 2),
                new GridPosition(4, 1)),
            FixedLaneExemptionGrantStatus.RouteContainsNormalDirection,
        };
        yield return new object[]
        {
            new GridPosition(4, 1),
            Route(
                new GridPosition(4, 1),
                new GridPosition(4, 2),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(1, 2),
                new GridPosition(1, 1)),
            FixedLaneExemptionGrantStatus.ReverseDistanceExceeded,
        };
        yield return new object[]
        {
            new GridPosition(3, 1),
            Route(
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(3, 3)),
            FixedLaneExemptionGrantStatus.ReverseMoveRequired,
        };
        yield return new object[]
        {
            new GridPosition(3, 1),
            Route(
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                new GridPosition(1, 2),
                new GridPosition(1, 3),
                new GridPosition(2, 3),
                new GridPosition(2, 4),
                new GridPosition(1, 4),
                new GridPosition(1, 5)),
            FixedLaneExemptionGrantStatus.OtherFixedLaneViolation,
        };
    }

    [Fact]
    public void ActiveGrant_BlocksOtherEntriesAndReleasesAfterActualExit()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        AssertGranted(gate, ValidRequest("R01"));
        var otherEntry = (
            From: new GridPosition(3, 3),
            To: new GridPosition(3, 2));

        FixedLaneTransitionAdmission blocked =
            gate.EvaluateTransition(
                "R02",
                otherEntry.From,
                otherEntry.To);
        Assert.False(blocked.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedLaneReservedForExemption,
            blocked.Status);
        Assert.Equal("R01", blocked.BlockingRobotId);

        FixedLaneTransitionAdmission entry =
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                tick: 1);
        Assert.True(entry.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.AllowedByExemption,
            entry.Status);
        Assert.True(
            Assert.Single(gate.CaptureGrants()).HasEnteredLane);

        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                tick: 2).Allowed);
        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(2, 2),
                new GridPosition(1, 2),
                tick: 3).Allowed);
        FixedLaneExemptionGrantSnapshot bounded =
            Assert.Single(gate.CaptureGrants());
        Assert.Equal(2, bounded.UsedReverseCells);
        Assert.Equal(new GridPosition(1, 2), bounded.CurrentCell);

        FixedLaneTransitionAdmission tooFar =
            gate.EvaluateTransition(
                "R01",
                new GridPosition(1, 2),
                new GridPosition(0, 2));
        Assert.False(tooFar.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedExemptionDistanceExceeded,
            tooFar.Status);

        FixedLaneTransitionAdmission exit =
            gate.EvaluateTransition(
                "R01",
                new GridPosition(1, 2),
                new GridPosition(1, 1));
        Assert.True(exit.Allowed);
        Assert.False(exit.ReleasedGrant);
        Assert.Equal(1, gate.ActiveGrantCount);
        Assert.False(
            gate.EvaluateTransition(
                "R02",
                otherEntry.From,
                otherEntry.To).Allowed);

        FixedLaneTransitionAdmission exited =
            gate.TryCommitMove(
                "R01",
                new GridPosition(1, 2),
                new GridPosition(1, 1),
                tick: 4);
        Assert.True(exited.Allowed);
        Assert.True(exited.ReleasedGrant);
        Assert.Equal(0, gate.ActiveGrantCount);
        Assert.Empty(gate.CaptureGrants());

        FixedLaneTransitionAdmission normal =
            gate.EvaluateTransition(
                "R02",
                otherEntry.From,
                otherEntry.To);
        Assert.True(normal.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.Allowed,
            normal.Status);
    }

    [Fact]
    public void ActiveGrant_DoesNotExpireAndRejectsFlipOrStalePosition()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        AssertGranted(gate, ValidRequest("R01"));
        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                tick: 1).Allowed);
        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                tick: 2).Allowed);

        FixedLaneExemptionDecision competing = gate.TryGrant(
            ValidRequest("R02", currentColumn: 3, reverseCells: 1),
            Array.Empty<string>(),
            tick: 100_000);
        Assert.Equal(
            FixedLaneExemptionGrantStatus.ConflictingGrant,
            competing.Status);
        Assert.Equal("R01", competing.BlockingRobotId);

        FixedLaneTransitionAdmission flipped =
            gate.EvaluateTransition(
                "R01",
                new GridPosition(2, 2),
                new GridPosition(3, 2));
        Assert.False(flipped.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedAgainstExemptionDirection,
            flipped.Status);

        FixedLaneTransitionAdmission stale =
            gate.EvaluateTransition(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2));
        Assert.False(stale.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.DeniedStalePosition,
            stale.Status);
        Assert.Equal(1, gate.ActiveGrantCount);
    }

    [Fact]
    public void Reverse_WithoutPermit_IsStillDeniedByFixedLaneDirection()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);

        FixedLaneTransitionAdmission reverse =
            gate.EvaluateTransition(
                "R02",
                new GridPosition(3, 2),
                new GridPosition(2, 2));
        FixedLaneTransitionAdmission forward =
            gate.EvaluateTransition(
                "R02",
                new GridPosition(2, 2),
                new GridPosition(3, 2));
        FixedLaneTransitionAdmission boundaryReverse =
            gate.EvaluateTransition(
                "R02",
                new GridPosition(9, 2),
                new GridPosition(8, 2));

        Assert.False(reverse.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.DeniedFixedLaneDirection,
            reverse.Status);
        Assert.True(forward.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.Allowed,
            forward.Status);
        Assert.False(boundaryReverse.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus.DeniedFixedLaneDirection,
            boundaryReverse.Status);
    }

    [Fact]
    public void EvaluateRoute_AccumulatesDistanceWithoutReleasingGrant()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        AssertGranted(gate, ValidRequest("R01"));
        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                tick: 1).Allowed);
        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2),
                tick: 2).Allowed);

        FixedLaneTransitionAdmission remaining =
            gate.EvaluateRoute(
                "R01",
                new[]
                {
                    new GridPosition(2, 2),
                    new GridPosition(1, 2),
                    new GridPosition(0, 2),
                });

        Assert.False(remaining.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedExemptionDistanceExceeded,
            remaining.Status);
        FixedLaneExemptionGrantSnapshot grant =
            Assert.Single(gate.CaptureGrants());
        Assert.Equal(1, grant.UsedReverseCells);
        Assert.Equal(new GridPosition(2, 2), grant.CurrentCell);
    }

    [Fact]
    public void PlannedRoute_AllowsHardPrefixBeforeSingleExemptionSuffix()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        GridPosition[] route =
        {
            new GridPosition(5, 1),
            new GridPosition(4, 1),
            new GridPosition(3, 1),
            new GridPosition(3, 2),
            new GridPosition(2, 2),
            new GridPosition(1, 2),
            new GridPosition(1, 1),
            new GridPosition(0, 1),
        };

        FixedLaneExemptionGrantStatus status =
            gate.EvaluatePlannedRouteEligibility(
                "R01",
                route);

        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            status);
        Assert.Equal(0, gate.ActiveGrantCount);
        Assert.Equal(0, gate.GrantedCount);
    }

    [Fact]
    public void Grant_AllowsOneCellApproachThenEntryWithoutCountingApproachAsReverse()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        GridPosition[] route =
        {
            new GridPosition(3, 0),
            new GridPosition(3, 1),
            new GridPosition(3, 2),
            new GridPosition(2, 2),
            new GridPosition(1, 2),
            new GridPosition(1, 1),
        };

        FixedLaneExemptionDecision decision = gate.TryGrant(
            new FixedLaneExemptionRequest(
                "R01",
                "main",
                new GridPosition(3, 0),
                route),
            Array.Empty<string>(),
            tick: 5,
            maxApproachCells: 1);

        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            decision.Status);
        Assert.Equal(
            new GridPosition(3, 0),
            decision.Grant!.CurrentCell);
        FixedLaneTransitionAdmission approach =
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 0),
                new GridPosition(3, 1),
                tick: 6);
        Assert.True(approach.Allowed);
        Assert.False(approach.ReleasedGrant);
        FixedLaneExemptionGrantSnapshot atPreEntry =
            Assert.Single(gate.CaptureGrants());
        Assert.False(atPreEntry.HasEnteredLane);
        Assert.Equal(0, atPreEntry.UsedReverseCells);
        Assert.Equal(
            new GridPosition(3, 1),
            atPreEntry.CurrentCell);

        FixedLaneTransitionAdmission entry =
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                tick: 7);
        Assert.True(entry.Allowed);
        Assert.True(
            Assert.Single(gate.CaptureGrants())
                .HasEnteredLane);
        Assert.Equal(
            0,
            Assert.Single(gate.CaptureGrants())
                .UsedReverseCells);
    }

    [Fact]
    public void UnenteredGrant_AllowsOnlyRegisteredAtomicThroughTraversal()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(
            layout,
            maxConsecutiveReverseCells: 2,
            blockLaneBeforeEntry: false);
        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            gate.TryGrant(
                ValidRequest("R01"),
                Array.Empty<string>(),
                tick: 0).Status);

        FixedLaneTransitionAdmission unregistered =
            gate.EvaluateTransition(
                "R02",
                new GridPosition(2, 2),
                new GridPosition(3, 2));
        Assert.False(unregistered.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedLaneReservedForExemption,
            unregistered.Status);

        GridPosition[] throughRoute =
        {
            new(2, 2),
            new(3, 2),
            new(3, 1),
        };
        gate.ObserveThroughTraversals(new[]
        {
            ("R02", new GridPosition(2, 2)),
        });
        gate.RegisterThroughTraversal(
            "R02",
            "main",
            throughRoute);
        FixedLaneTransitionAdmission registered =
            gate.EvaluateTransition(
                "R02",
                new GridPosition(2, 2),
                new GridPosition(3, 2));
        Assert.True(registered.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .AllowedByRegisteredThroughTraversal,
            registered.Status);

        Assert.True(gate.TryCommitMove(
            "R01",
            new GridPosition(3, 1),
            new GridPosition(3, 2),
            tick: 1).Allowed);
        FixedLaneTransitionAdmission after =
            gate.EvaluateTransition(
                "R03",
                new GridPosition(2, 2),
                new GridPosition(3, 2));
        Assert.False(after.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedLaneReservedForExemption,
            after.Status);
    }

    [Fact]
    public void RecoveryTakeover_SuspendsAuthorityButKeepsLaneReservedUntilExit()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        AssertGranted(gate, ValidRequest("R01"));
        Assert.True(
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                tick: 1).Allowed);

        bool releasedInside =
            gate.ObserveOutsideExemptionAuthority(
                "R01",
                new GridPosition(3, 2));
        FixedLaneExemptionGrantSnapshot suspended =
            Assert.Single(gate.CaptureGrants());
        FixedLaneTransitionAdmission reuse =
            gate.EvaluateTransition(
                "R01",
                new GridPosition(3, 2),
                new GridPosition(2, 2));

        Assert.False(releasedInside);
        Assert.True(suspended.Suspended);
        Assert.Equal(1, gate.ActiveGrantCount);
        Assert.False(reuse.Allowed);
        Assert.Equal(
            FixedLaneTransitionAdmissionStatus
                .DeniedGrantSuspended,
            reuse.Status);

        bool releasedOutside =
            gate.ObserveOutsideExemptionAuthority(
                "R01",
                new GridPosition(3, 1));

        Assert.True(releasedOutside);
        Assert.Equal(0, gate.ActiveGrantCount);
        Assert.Equal(1, gate.ReleasedGrantCount);
    }

    [Fact]
    public void OppositeOccupancyProbe_FailsWhenAdmissionGateIsBypassed()
    {
        MapTrafficLayout layout = CreateLayout();
        var gate = new FixedLaneExemptionGate(layout);
        var occupied = new List<(string LaneId, int Direction)>();

        AssertGranted(gate, ValidRequest("R01"));
        FixedLaneTransitionAdmission entry =
            gate.TryCommitMove(
                "R01",
                new GridPosition(3, 1),
                new GridPosition(3, 2),
                tick: 1);
        Assert.True(entry.Allowed);
        occupied.Add(("main", -1));

        FixedLaneTransitionAdmission other =
            gate.EvaluateTransition(
                "R02",
                new GridPosition(3, 3),
                new GridPosition(3, 2));
        Assert.False(other.Allowed);
        if (other.Allowed)
        {
            occupied.Add(("main", 1));
        }
        Assert.Equal(0, CountOpposingOccupancy(occupied));

        occupied.Add(("main", 1));
        Assert.Equal(1, CountOpposingOccupancy(occupied));
    }

    private static void AssertGranted(
        FixedLaneExemptionGate gate,
        FixedLaneExemptionRequest request)
    {
        FixedLaneExemptionDecision decision = gate.TryGrant(
            request,
            Array.Empty<string>(),
            tick: 0);
        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            decision.Status);
    }

    private static int CountOpposingOccupancy(
        IEnumerable<(string LaneId, int Direction)> occupied) =>
        occupied
            .GroupBy(item => item.LaneId, StringComparer.Ordinal)
            .Count(group => group
                .Select(item => item.Direction)
                .Distinct()
                .Count() > 1);

    private static FixedLaneExemptionRequest ValidRequest(
        string robotId,
        int currentColumn = 1,
        int reverseCells = 2)
    {
        var route = new List<GridPosition>
        {
            new(3, currentColumn),
            new(3, 2),
        };
        for (int row = 2;
             row >= 3 - reverseCells;
             row--)
        {
            route.Add(new GridPosition(row, 2));
        }
        GridPosition last = route[^1];
        route.Add(new GridPosition(
            last.Row,
            currentColumn));
        return new FixedLaneExemptionRequest(
            robotId,
            "main",
            new GridPosition(3, currentColumn),
            route);
    }

    private static GridPosition[] Route(
        params GridPosition[] cells) => cells;

    private static MapTrafficLayout CreateLayout(
        bool includeSecondLane = false)
    {
        var lanes = new List<FixedTrafficLane>
        {
            new(
                "main",
                FixedTrafficLaneAxis.Column,
                coordinate: 2,
                minimum: 1,
                maximum: 8,
                direction: 1),
        };
        if (includeSecondLane)
        {
            lanes.Add(new FixedTrafficLane(
                "other",
                FixedTrafficLaneAxis.Column,
                coordinate: 4,
                minimum: 1,
                maximum: 8,
                direction: 1));
        }
        return new MapTrafficLayout(
            new GridMap(10, 6, 1.0),
            lanes,
            Array.Empty<TrafficCrossingResource>());
    }
}
