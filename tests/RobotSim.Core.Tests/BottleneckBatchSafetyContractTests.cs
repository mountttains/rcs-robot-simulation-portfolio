using RobotSim.Core.Traffic;
using RobotSim.Core.Map;

namespace RobotSim.Core.Tests;

public sealed class BottleneckBatchSafetyContractTests
{
    private const BottleneckAppointmentDirection Forward =
        BottleneckAppointmentDirection.Forward;
    private const BottleneckAppointmentDirection Reverse =
        BottleneckAppointmentDirection.Reverse;

    [Fact]
    public void Admission_IsBoundedToOneDirectionCapacityAndValidity()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 2,
            epochEndTick: 20);

        Assert.True(batch.TryAdmit("F1", Forward, tick: 0).Admitted);
        Assert.False(batch.TryAdmit("R1", Reverse, tick: 1).Admitted);
        Assert.True(batch.TryAdmit("F2", Forward, tick: 2).Admitted);
        Assert.False(batch.TryAdmit("F3", Forward, tick: 3).Admitted);
        Assert.False(batch.TryAdmit("F4", Forward, tick: 20).Admitted);
        Assert.Equal(2, batch.MemberCount);
        Assert.Equal(2, batch.AwaitingEntryCount);
    }

    [Fact]
    public void SpatialRejection_LeavesMemberAwaitingWithoutConsumingEntry()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 1,
            epochEndTick: 20);
        Assert.True(batch.TryAdmit("F1", Forward, tick: 0).Admitted);

        BottleneckBatchEnterResult rejected =
            batch.TryEnterAtomically(
                "F1",
                isInsideDomain: true,
                tryReserveSpace: () => false);
        BottleneckBatchEnterResult admitted =
            batch.TryEnterAtomically(
                "F1",
                isInsideDomain: true,
                tryReserveSpace: () => true);

        Assert.False(rejected.Entered);
        Assert.False(rejected.SpatialReservationGranted);
        Assert.True(admitted.Entered);
        Assert.True(admitted.SpatialReservationGranted);
        Assert.Equal(1, batch.InsideCount);
        Assert.Equal(0, batch.AwaitingEntryCount);
    }

    [Fact]
    public void InsideMember_CannotBeRevokedUntilActualExit()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 1,
            epochEndTick: 20);
        batch.TryAdmit("F1", Forward, tick: 0);
        batch.TryEnterAtomically(
            "F1",
            isInsideDomain: true,
            tryReserveSpace: () => true);

        Assert.False(batch.TryRevokeUnentered(
            "F1",
            confirmedOutsideDomain: false));
        Assert.False(batch.TryRevokeUnentered(
            "F1",
            confirmedOutsideDomain: true));
        Assert.True(batch.ConfirmExit("F1"));
        Assert.Equal(0, batch.MemberCount);
        Assert.True(batch.TryAdmit("F2", Forward, tick: 5).Admitted);
    }

    [Fact]
    public void UnenteredMember_CanOnlyBeRevokedWhenConfirmedOutside()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 1,
            epochEndTick: 20);
        batch.TryAdmit("F1", Forward, tick: 0);

        Assert.False(batch.TryRevokeUnentered(
            "F1",
            confirmedOutsideDomain: false));
        Assert.True(batch.TryRevokeUnentered(
            "F1",
            confirmedOutsideDomain: true));
        Assert.Equal(0, batch.MemberCount);
        Assert.True(batch.TryAdmit(
            "F2",
            Forward,
            tick: 1).Admitted);
    }

    [Fact]
    public void OccupantInspection_DetectsBypassAndWrongDirection()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 2,
            epochEndTick: 20);
        batch.TryAdmit("F1", Forward, tick: 0);
        batch.TryEnterAtomically(
            "F1",
            isInsideDomain: true,
            tryReserveSpace: () => true);

        IReadOnlyList<BottleneckBatchViolation> violations =
            batch.InspectActualOccupants(new[]
            {
                new BottleneckBatchOccupant(
                    "F1",
                    Forward,
                    IsInside: true),
                new BottleneckBatchOccupant(
                    "BY",
                    Reverse,
                    IsInside: true),
                new BottleneckBatchOccupant(
                    "F2",
                    Forward,
                    IsInside: false),
            });

        Assert.Contains(
            violations,
            item => item.Code
                == BottleneckBatchViolationCode.UnknownOccupant
                && item.RobotId == "BY");
        Assert.DoesNotContain(
            violations,
            item => item.RobotId == "F2");
        Assert.Single(violations);
    }

    [Fact]
    public void OccupantInspection_DetectsAwaitingMemberInsideAndWrongDirection()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 2,
            epochEndTick: 20);
        batch.TryAdmit("F1", Forward, tick: 0);

        IReadOnlyList<BottleneckBatchViolation> violations =
            batch.InspectActualOccupants(new[]
            {
                new BottleneckBatchOccupant(
                    "F1",
                    Reverse,
                    IsInside: true),
            });

        Assert.Contains(
            violations,
            item => item.Code
                == BottleneckBatchViolationCode.OccupantNotYetEntered);
        Assert.Contains(
            violations,
            item => item.Code
                == BottleneckBatchViolationCode.WrongDirection);
    }

    [Fact]
    public void RealTrafficTableRejection_KeepsMemberAwaitingUntilRetrySucceeds()
    {
        var traffic = new GridReservationTable();
        var entryCell = new GridPosition(4, 3);
        Assert.True(traffic.TryReserve(entryCell, "BLOCKER"));
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 1,
            epochEndTick: 20);
        Assert.True(batch.TryAdmit("F1", Forward, tick: 0).Admitted);

        BottleneckBatchEnterResult rejected =
            batch.TryEnterAtomically(
                "F1",
                isInsideDomain: true,
                tryReserveSpace: () =>
                    traffic.TryReserve(entryCell, "F1"));

        Assert.False(rejected.Entered);
        Assert.False(rejected.SpatialReservationGranted);
        Assert.Equal(1, batch.AwaitingEntryCount);
        Assert.Equal(0, batch.InsideCount);
        Assert.Equal("BLOCKER", traffic.GetOwner(entryCell));

        Assert.True(traffic.Release(entryCell, "BLOCKER"));
        BottleneckBatchEnterResult admitted =
            batch.TryEnterAtomically(
                "F1",
                isInsideDomain: true,
                tryReserveSpace: () =>
                    traffic.TryReserve(entryCell, "F1"));

        Assert.True(admitted.Entered);
        Assert.Equal(0, batch.AwaitingEntryCount);
        Assert.Equal(1, batch.InsideCount);
        Assert.Equal("F1", traffic.GetOwner(entryCell));
    }

    [Fact]
    public void UnfilledBatch_CanExtendValidity_ButFullBatchCannot()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 2,
            epochEndTick: 20);
        Assert.True(batch.TryAdmit("F1", Forward, tick: 0).Admitted);

        Assert.True(batch.TryExtendEpoch(40));
        Assert.True(batch.TryAdmit("F2", Forward, tick: 25).Admitted);
        Assert.False(batch.TryAdmit("F3", Forward, tick: 26).Admitted);
        Assert.False(batch.TryExtendEpoch(60));
        Assert.Equal(40, batch.EpochEndTick);
    }

    [Fact]
    public void UnenteredAuthorizedMember_ReleasesSpaceBeforeRevocation()
    {
        var traffic = new GridReservationTable();
        var hold = new GridPosition(3, 2);
        var entry = new GridPosition(3, 3);
        Assert.True(traffic.TryReserve(hold, "F1"));
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 1,
            epochEndTick: 20);
        batch.TryAdmit("F1", Forward, tick: 0);
        batch.TryEnterAtomically(
            "F1",
            isInsideDomain: true,
            tryReserveSpace: () => traffic.TryReserve(entry, "F1"));

        bool releaseFailed = batch.TryRevokeAuthorizedUnentered(
            "F1",
            () => false);
        bool revoked = batch.TryRevokeAuthorizedUnentered(
            "F1",
            () =>
            {
                bool retained = traffic.TryReserve(hold, "F1");
                bool released = traffic.Release(entry, "F1");
                return retained && released;
            });

        Assert.False(releaseFailed);
        Assert.True(revoked);
        Assert.Equal(0, batch.MemberCount);
        Assert.Equal("F1", traffic.GetOwner(hold));
        Assert.Null(traffic.GetOwner(entry));
    }

    [Fact]
    public void PhysicallyInsideMember_CannotBeRevokedAsUnentered()
    {
        var batch = new BottleneckBatchSafetyContract(
            Forward,
            maxVehicles: 1,
            epochEndTick: 20);
        batch.TryAdmit("F1", Forward, tick: 0);
        batch.TryEnterAtomically(
            "F1",
            isInsideDomain: true,
            tryReserveSpace: () => true);
        Assert.True(batch.ConfirmActualInside("F1"));

        bool revoked = batch.TryRevokeAuthorizedUnentered(
            "F1",
            () => true);

        Assert.False(revoked);
        Assert.Equal(1, batch.InsideCount);
        Assert.True(batch.IsPhysicallyInside("F1"));
    }

    [Fact]
    public void ExpiredUnenteredMember_RequiresHoldingCellReleaseConfirmation()
    {
        var holding = new GridPosition(3, 1);
        GridPosition[] control =
        {
            new(3, 2),
            new(3, 3),
            new(3, 4),
        };
        var traffic = new GridReservationTable();
        Assert.True(traffic.TryReserve(holding, "F1"));
        var scheduler = new AtomicEpochBottleneckTrafficScheduler(
            control,
            new HashSet<GridPosition> { holding },
            new EpochBottleneckOptions(
                EpochTicks: 20,
                MaxVehiclesPerEpoch: 1,
                UnenteredAdmissionTimeoutTicks: 20));
        var context = new TrafficSchedulingRobotContext(
            "F1",
            holding,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                control[0],
                control[1],
            },
            heldCells: new[] { holding },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: control.Length,
            remainingPathCells: new[]
            {
                holding,
                control[0],
                control[1],
                control[2],
            },
            estimatedTicksPerCell: 1);
        var transaction =
            new TableAdmissionTransaction(traffic);

        TrafficSchedulingDecision admitted = Assert.Single(
            scheduler.Schedule(new TrafficSchedulingRequest(
                tick: 0,
                new[] { context },
                admissionTransaction: transaction)).Decisions);
        TrafficSchedulingDecision release = Assert.Single(
            scheduler.Schedule(new TrafficSchedulingRequest(
                tick: 20,
                new[] { context },
                admissionTransaction: transaction)).Decisions);

        Assert.Equal(TrafficSchedulingAction.Proceed, admitted.Action);
        Assert.Equal(TrafficSchedulingAction.DeferReservation, release.Action);
        Assert.Equal(
            "atomic-admission-release-required",
            release.Reason);
        Assert.True(release.RequiresRouteReplan);
        Assert.Equal(
            1,
            scheduler.CaptureSnapshot().AdmittedInside);

        scheduler.ConfirmAdmissionReleased(
            "F1",
            control[0]);
        Assert.Equal(
            1,
            scheduler.CaptureSnapshot().AdmittedInside);
        Assert.Equal(
            0,
            scheduler.CaptureClusterSnapshot()
                .RevokedExpiredUnenteredCount);

        scheduler.ConfirmAdmissionReleased("F1", holding);
        Assert.Equal(
            0,
            scheduler.CaptureSnapshot().AdmittedInside);
        Assert.Equal(
            1,
            scheduler.CaptureClusterSnapshot()
                .RevokedExpiredUnenteredCount);
    }

    [Fact]
    public void OccupiedExit_DelaysAdmissionWithoutMutatingTrafficReservation()
    {
        var holding = new GridPosition(3, 1);
        GridPosition[] control =
        {
            new(3, 2),
            new(3, 3),
            new(3, 4),
        };
        var exit = new GridPosition(3, 5);
        var traffic = new GridReservationTable();
        Assert.True(traffic.TryReserve(holding, "F1"));
        Assert.True(traffic.TryReserve(exit, "BLOCKER"));
        var scheduler = new AtomicEpochBottleneckTrafficScheduler(
            control,
            new HashSet<GridPosition> { holding },
            requireExitClearance: true);
        var forward = new TrafficSchedulingRobotContext(
            "F1",
            holding,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                control[0],
                control[1],
            },
            heldCells: new[] { holding },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: control.Length + 1,
            remainingPathCells: new[]
            {
                holding,
                control[0],
                control[1],
                control[2],
                exit,
            },
            estimatedTicksPerCell: 1);
        var blocker = new TrafficSchedulingRobotContext(
            "BLOCKER",
            exit,
            isTrafficDecisionCandidate: false,
            hasActivePath: false,
            needsReservationRequest: false,
            requestedSegment: null,
            heldCells: new[] { exit },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: 0,
            remainingPathCells: Array.Empty<GridPosition>(),
            estimatedTicksPerCell: 1);
        var transaction =
            new TableAdmissionTransaction(traffic);

        TrafficSchedulingDecision delayed = scheduler
            .Schedule(new TrafficSchedulingRequest(
                tick: 0,
                new[] { forward, blocker },
                admissionTransaction: transaction))
            .Decisions.Single(decision =>
                decision.RobotId == "F1");

        Assert.Equal(
            TrafficSchedulingAction.DeferReservation,
            delayed.Action);
        Assert.Equal("atomic-exit-occupied", delayed.Reason);
        Assert.Equal(0, transaction.Attempts);
        Assert.Equal(1, scheduler.DeniedExitOccupiedCount);
        Assert.Equal(0, scheduler.AdmittedCount);
        Assert.Equal("F1", traffic.GetOwner(holding));
        Assert.Equal("BLOCKER", traffic.GetOwner(exit));

        TrafficSchedulingDecision admitted = Assert.Single(
            scheduler.Schedule(new TrafficSchedulingRequest(
                tick: 1,
                new[] { forward },
                admissionTransaction: transaction)).Decisions);

        Assert.Equal(TrafficSchedulingAction.Proceed, admitted.Action);
        Assert.Equal(1, transaction.Attempts);
        Assert.Equal(1, scheduler.AdmittedCount);
        Assert.Equal("F1", traffic.GetOwner(holding));
        Assert.Equal("BLOCKER", traffic.GetOwner(exit));
    }

    [Fact]
    public void RetainedExit_IsReservedContiguouslyAndPublishedToExecution()
    {
        var holding = new GridPosition(3, 1);
        GridPosition[] control =
        {
            new(3, 2),
            new(3, 3),
            new(3, 4),
        };
        var exit = new GridPosition(3, 5);
        GridPosition[] route =
        {
            holding,
            control[0],
            control[1],
            control[2],
            exit,
        };
        var traffic = new GridReservationTable();
        Assert.True(traffic.TryReserve(holding, "F1"));
        var scheduler = new AtomicEpochBottleneckTrafficScheduler(
            control,
            new HashSet<GridPosition> { holding },
            retainExitReservation: true);
        var forward = new TrafficSchedulingRobotContext(
            "F1",
            holding,
            isTrafficDecisionCandidate: true,
            hasActivePath: true,
            needsReservationRequest: true,
            requestedSegment: new[]
            {
                control[0],
                control[1],
            },
            heldCells: new[] { holding },
            schedulingWaitSinceTick: -1,
            taskPriority: 0,
            remainingPathCellCount: route.Length,
            remainingPathCells: route,
            estimatedTicksPerCell: 1);
        var transaction =
            new TableAdmissionTransaction(traffic);

        TrafficSchedulingDecision admitted = Assert.Single(
            scheduler.Schedule(new TrafficSchedulingRequest(
                tick: 0,
                new[] { forward },
                admissionTransaction: transaction)).Decisions);

        Assert.Equal(TrafficSchedulingAction.Proceed, admitted.Action);
        Assert.Equal(route, transaction.LastCells);
        Assert.Equal(1, scheduler.RetainedAdmissionCount);
        Assert.All(
            route,
            cell => Assert.Equal("F1", traffic.GetOwner(cell)));
        Assert.True(
            scheduler.TryGetRetainedReservationCell(
                "F1",
                route,
                pathIndex: 1,
                out GridPosition retained));
        Assert.Equal(exit, retained);
        Assert.False(
            scheduler.TryGetRetainedReservationCell(
                "F1",
                new[]
                {
                    exit,
                    new GridPosition(3, 6),
                },
                pathIndex: 0,
                out _));
    }

    private sealed class TableAdmissionTransaction(
        GridReservationTable traffic)
        : ITrafficSchedulingAdmissionTransaction
    {
        public int Attempts { get; private set; }
        public IReadOnlyList<GridPosition>? LastCells { get; private set; }

        public bool TryReserve(
            string robotId,
            IReadOnlyList<GridPosition> cells)
        {
            Attempts++;
            LastCells = cells.ToArray();
            if (cells.Any(cell =>
                    traffic.GetOwner(cell) is { } owner
                    && !string.Equals(
                        owner,
                        robotId,
                        StringComparison.Ordinal)))
            {
                return false;
            }
            foreach (GridPosition cell in cells)
            {
                if (traffic.GetOwner(cell) is null
                    && !traffic.TryReserve(cell, robotId))
                {
                    return false;
                }
            }
            return true;
        }
    }
}
