using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;
using System.Text.Json;

namespace RobotSim.Core.Tests;

public sealed class DynamicTrafficBatchProgressionTrafficPolicyTests
{
    private static readonly GridPosition[] Corridor =
    {
        new(2, 2),
        new(2, 3),
        new(2, 4),
        new(2, 5),
    };

    [Fact]
    public void ExplicitTrafficPolicy_GatesInitialAndRollingSegments()
    {
        var map = new GridMap(7, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 0));
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.Single().State
                == DispatchState.Arrived)
            {
                break;
            }
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots.Single();
        Assert.Equal(DispatchState.Arrived, robot.State);
        Assert.Equal(new GridPosition(2, 6), robot.Cell);
        Assert.True(
            policy.ConfirmedProgressCount >= 4,
            $"confirmed={policy.ConfirmedProgressCount};" +
            $"batchDeferred={policy.BatchDeferralCount};" +
            $"revision={contract.Revision};members={contract.MemberCount}");
        Assert.Equal(0, policy.BatchDeferralCount);
        Assert.Equal(0, conflicts);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
    }

    [Fact]
    public void PreEntryAgreement_JoinsOnlyOnPhysicalEntryThenCommits()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        GridPosition[] segment =
        {
            new(2, 0),
            new(2, 1),
            Corridor[0],
            Corridor[1],
            Corridor[2],
            Corridor[3],
            new(2, 6),
        };

        Assert.True(policy.TryReserve(
            "R1",
            segment,
            recordWaitRelation: false).IsGranted);
        DynamicTrafficBatchProgressionPolicyCheckpoint beforeEntry =
            policy.CaptureProgressionCheckpoint();
        Assert.Single(beforeEntry.PreEntry);
        Assert.Equal(segment.Skip(2), beforeEntry.PreEntry[0].Cells);
        Assert.Empty(beforeEntry.Approved);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal("R1", inner.Table.GetOwner(Corridor[1]));

        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[0],
                    "R1",
                    HasValidCell: true),
            });

        Assert.Empty(policy.CaptureProgressionCheckpoint().PreEntry);
        Assert.Equal(1, contract.MemberCount);
        Assert.Equal(
            TrafficBatchDirection.Forward,
            contract.ClaimedDirection);
        Assert.Equal(1, policy.ApprovedSegmentCount);
        Assert.Equal(0, policy.ConfirmedProgressCount);

        policy.ObservePositions(
            2,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[1],
                    "R1",
                    HasValidCell: true),
            });

        Assert.Equal(1, policy.ConfirmedProgressCount);
        Assert.Equal(
            Corridor[1],
            contract.CaptureMembers().Single().CurrentCell);
        Assert.Equal(1, policy.ApprovedSegmentCount);
    }

    [Fact]
    public void PreEntryDirection_RejectsOppositeJoinWithoutLeavingMember()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[]
            {
                new GridPosition(2, 0),
                new GridPosition(2, 1),
                Corridor[0],
                Corridor[1],
            },
            recordWaitRelation: false).IsGranted);

        ReservationResult reverse = policy.TryReserve(
            "R2",
            new[] { Corridor[3], Corridor[2] },
            recordWaitRelation: false);

        Assert.Equal(
            ReservationOutcome.RejectedByTrafficBatchProgression,
            reverse.Outcome);
        Assert.Equal(
            "dynamic-batch-direction-changed-before-entry",
            policy.LastBatchDeferralReason);
        Assert.Empty(contract.CaptureMembers());
        Assert.Equal(0, contract.PendingProposalCount);
        Assert.Null(inner.Table.GetOwner(Corridor[3]));
    }

    [Fact]
    public void MemberOccupancy_StillRecordsRealTrafficWaitEdge()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[1], Corridor[2] },
            recordWaitRelation: false).IsGranted);

        ReservationResult blocked = policy.TryReserve(
            "R2",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: true);

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blocked.Outcome);
        Assert.Equal("R1", blocked.BlockingRobotId);
        Assert.Equal(Corridor[1], blocked.BlockingCell);
        Assert.Equal(
            new[] { "R1" },
            inner.GetWaitForEdgesCopy()["R2"]);
        Assert.DoesNotContain(
            contract.CaptureMembers(),
            member => member.RobotId == "R2");
    }

    [Fact]
    public void ExistingMemberMayMoveAwayAgainstEntryDirection()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R2",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R2",
                    Corridor[1],
                    "R2",
                    HasValidCell: true),
            });
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[2], Corridor[3] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            2,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[3],
                    "R1",
                    HasValidCell: true),
            });
        Assert.Equal(
            TrafficBatchDirection.Forward,
            contract.Direction);

        ReservationResult forward = policy.TryReserve(
            "R2",
            new[] { Corridor[1], Corridor[0] },
            recordWaitRelation: false);

        Assert.True(forward.IsGranted);
        Assert.Equal(
            TrafficBatchDirection.Forward,
            contract.Direction);
        Assert.Equal(0, policy.BatchDeferralCount);
    }

    [Fact]
    public void PolicyCheckpoint_RestoresPreEntryAgreement()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var source = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        GridPosition[] segment =
        {
            new(2, 0),
            new(2, 1),
            Corridor[0],
            Corridor[1],
            Corridor[2],
            Corridor[3],
            new(2, 6),
        };
        Assert.True(source.TryReserve(
            "R1",
            segment,
            recordWaitRelation: false).IsGranted);
        DynamicTrafficBatchProgressionPolicyCheckpoint checkpoint =
            source.CaptureProgressionCheckpoint();

        var restoredInner =
            new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract restoredContract =
            CreateContract();
        Assert.True(restoredInner.TryReserve(
            "R1",
            segment,
            recordWaitRelation: false).IsGranted);
        var restored = new DynamicTrafficBatchProgressionTrafficPolicy(
            restoredInner,
            restoredContract,
            Corridor,
            Corridor.ToHashSet());
        restored.RestoreProgressionCheckpoint(checkpoint);
        restored.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[0],
                    "R1",
                    HasValidCell: true),
            });
        restored.ObservePositions(
            2,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[1],
                    "R1",
                    HasValidCell: true),
            });

        Assert.Equal(1, restored.ConfirmedProgressCount);
        Assert.Equal(1, restoredContract.MemberCount);
        Assert.Equal(
            Corridor[1],
            restoredContract.CaptureMembers().Single().CurrentCell);
    }

    [Fact]
    public void RecoveryBypass_ReconcilesEveryObservedStepBeforeReleasingGate()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[2], Corridor[3] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[3],
                    "R1",
                    HasValidCell: true),
            });
        Assert.True(policy.SuspendForRecovery("R1"));

        policy.ObservePositions(
            2,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    new GridPosition(2, 6),
                    "R1",
                    HasValidCell: true),
            });

        Assert.Equal(0, contract.MemberCount);
        Assert.Empty(contract.CaptureMembers());
        Assert.Equal(1, policy.RecoveryBypassCount);
        Assert.True(policy.ResumeAfterRecovery(
            "R1",
            new GridPosition(2, 6)));
        Assert.Equal(0, policy.RecoveryBypassCount);
    }

    [Fact]
    public void RecoveryBypass_FailedReconciliationDoesNotDropBypass()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[2], Corridor[3] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[3],
                    "R1",
                    HasValidCell: true),
            });
        Assert.True(policy.SuspendForRecovery("R1"));

        Assert.False(policy.ResumeAfterRecovery(
            "R1",
            new GridPosition(3, 3)));

        Assert.Equal(1, policy.RecoveryBypassCount);
        Assert.Equal(1, contract.MemberCount);
        Assert.Equal(
            TrafficBatchMemberState.Suspended,
            contract.CaptureMembers().Single().State);
    }

    [Fact]
    public void Rollback_StopsBatchGateWhileKeepingRealTrafficOwnership()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false).IsGranted);
        long revision = inner.Revision;

        Assert.True(policy.TryDisableForRollback());
        Assert.False(policy.TryDisableForRollback());

        Assert.False(policy.IsEnabled);
        Assert.True(policy.RollbackApplied);
        Assert.Equal(
            "dynamic-batch-disabled-for-rollback",
            policy.LastLifecycleReason);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(0, contract.PendingProposalCount);
        Assert.Equal(revision, inner.Revision);
        Assert.Equal(
            new[] { Corridor[0], Corridor[1] },
            inner.GetHeldCells("R1"));
        Assert.Equal("R1", inner.Table.GetOwner(Corridor[0]));
        Assert.Equal("R1", inner.Table.GetOwner(Corridor[1]));
        var restored = new DynamicTrafficBatchProgressionTrafficPolicy(
            new TrafficController(new IntersectionMap(map)),
            CreateContract(),
            Corridor,
            Corridor.ToHashSet());
        restored.RestoreProgressionCheckpoint(
            policy.CaptureProgressionCheckpoint());
        Assert.True(restored.RollbackApplied);
        Assert.False(restored.IsEnabled);
        Assert.Equal(
            policy.LastLifecycleReason,
            restored.LastLifecycleReason);

        Assert.True(policy.TryReserve(
            "R2",
            new[] { Corridor[3] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal("R2", inner.Table.GetOwner(Corridor[3]));
        Assert.True(policy.Release("R1"));
        Assert.Empty(inner.GetHeldCells("R1"));
    }

    [Fact]
    public void Rollback_AlsoDisablesInnerBlockedRequesterTailShrink()
    {
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        var shrink =
            new BlockedRequesterTailShrinkTrafficPolicy(
                inner,
                leafWaiterOnly: true);
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            shrink,
            CreateContract(),
            Corridor,
            Corridor.ToHashSet());

        Assert.True(policy.TryDisableForRollback());

        Assert.True(shrink.RollbackApplied);
        Assert.Equal(0, shrink.ShrinkAttemptCount);
        Assert.Contains(
            ";leaf-waiter-only",
            ((ITrafficPolicyIdentity)shrink).PolicyId,
            StringComparison.Ordinal);
    }

    [Fact]
    public void OppositeReservation_ReopensWhenDirectionHasNoActiveStep()
    {
        var map = new GridMap(8, 8, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[3], Corridor[2] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[2],
                    "R1",
                    HasValidCell: true),
            });
        Assert.Equal(TrafficBatchDirection.Reverse, contract.Direction);
        Assert.True(inner.TryReserve(
            "R2",
            new[] { Corridor[0] },
            recordWaitRelation: false).IsGranted);

        ReservationResult forward = policy.TryReserve(
            "R2",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false);

        Assert.True(forward.IsGranted);
        Assert.Equal("R2", inner.Table.GetOwner(Corridor[0]));
        Assert.Equal("R2", inner.Table.GetOwner(Corridor[1]));
        Assert.Equal(TrafficBatchDirection.Reverse, contract.Direction);
        Assert.Equal(0, policy.BatchDeferralCount);
    }

    [Fact]
    public void OppositeReservation_StillDefersWhileDirectionHasActiveApprovedStep()
    {
        GridPosition[] corridor = Enumerable.Range(2, 5)
            .Select(column => new GridPosition(2, column))
            .ToArray();
        var map = new GridMap(8, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        var contract = new DynamicTrafficBatchProgressionContract(
            "active-direction",
            corridor,
            corridor.ToHashSet(),
            new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
            {
                [corridor[^1]] = new HashSet<GridPosition>
                {
                    new(2, 7),
                },
            });
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            corridor,
            corridor.ToHashSet());
        Assert.True(inner.TryReserve(
            "R2",
            new[] { corridor[0] },
            recordWaitRelation: false).IsGranted);
        Assert.True(policy.TryReserve(
            "R1",
            new[] { corridor[4], corridor[3] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    corridor[3],
                    "R1",
                    HasValidCell: true),
            });
        Assert.True(policy.TryReserve(
            "R1",
            new[] { corridor[3], corridor[2] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(1, policy.ApprovedSegmentCount);

        ReservationResult forward = policy.TryReserve(
            "R2",
            new[] { corridor[0], corridor[1] },
            recordWaitRelation: false);

        Assert.Equal(
            ReservationOutcome.RejectedByTrafficBatchProgression,
            forward.Outcome);
        Assert.Null(inner.Table.GetOwner(corridor[1]));
        Assert.DoesNotContain(
            contract.CaptureMembers(),
            member => member.RobotId == "R2");
        Assert.Equal(1, policy.BatchDeferralCount);
    }

    [Fact]
    public void TwoSameDirectionRobots_FollowThroughExplicitPolicy()
    {
        var map = new GridMap(8, 10, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        GridPosition[] corridor = Enumerable.Range(2, 6)
            .Select(column => new GridPosition(2, column))
            .ToArray();
        var exits = corridor.ToDictionary(
            cell => cell,
            cell =>
            {
                var targets = new HashSet<GridPosition>
                {
                    new(3, cell.Column),
                };
                if (cell == corridor[^1])
                {
                    targets.Add(new GridPosition(2, 8));
                }
                return (IReadOnlySet<GridPosition>)targets;
            });
        var contract = new DynamicTrafficBatchProgressionContract(
            "platoon",
            corridor,
            corridor.ToHashSet(),
            exits);
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            corridor,
            corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy,
            trafficScheduler: new AcyclicTrafficScheduler(int.MaxValue));
        foreach ((string id, int column, GridPosition goal) in new[]
                 {
                     ("R1", 0, new GridPosition(3, 7)),
                     ("R2", 4, new GridPosition(2, 8)),
                 })
        {
            WorldPosition center =
                map.GetCellCenter(new GridPosition(2, column));
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(
                    center.XMeters,
                    center.YMeters,
                    0.0),
                3.0,
                6.0,
                360.0));
            fleet.SetGoal(id, goal);
        }
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 1500; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        Assert.True(
            fleet.GetSnapshot().Robots.All(robot =>
                robot.State == DispatchState.Arrived),
            $"confirmed={policy.ConfirmedProgressCount};" +
            $"deferred={policy.BatchDeferralCount};" +
            $"reason={policy.LastBatchDeferralReason};" +
            $"members={contract.MemberCount};" +
            $"direction={contract.Direction};" +
            $"contract={string.Join(",", contract.CaptureMembers().Select(member => $"{member.RobotId}@{member.CurrentCell}->{member.PendingTargetCell}"))};" +
            $"robots={string.Join(";", fleet.GetSnapshot().Robots
                .Select(robot => $"{robot.RobotId}:{robot.Cell}:{robot.State}"))}");
        Assert.Equal(0, conflicts);
        Assert.True(policy.ConfirmedProgressCount >= 5);
        Assert.Equal(0, policy.BatchDeferralCount);
        Assert.Equal(0, contract.MemberCount);
    }

    [Fact]
    public void AdjacentRobots_AdvanceFrontFirstWithoutSharingCells()
    {
        var open = new HashSet<GridPosition>
        {
            new(2, 2),
            new(2, 3),
            new(2, 4),
            new(2, 5),
            new(2, 6),
            new(3, 5),
        };
        var blocked = new List<GridPosition>();
        for (int row = 0; row < 5; row++)
        {
            for (int column = 0; column < 8; column++)
            {
                var cell = new GridPosition(row, column);
                if (!open.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }
        var map = new GridMap(5, 8, 1.0, blocked);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        GridPosition[] corridor =
        {
            new(2, 2),
            new(2, 3),
            new(2, 4),
            new(2, 5),
        };
        var contract = new DynamicTrafficBatchProgressionContract(
            "adjacent",
            corridor,
            corridor.ToHashSet(),
            new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
            {
                [corridor[^1]] = new HashSet<GridPosition>
                {
                    new(2, 6),
                    new(3, 5),
                },
            });
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            corridor,
            corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy,
            trafficScheduler: new SequentialTrafficScheduler());
        foreach ((string id, int column, GridPosition goal) in new[]
                 {
                     ("REAR", 2, new GridPosition(3, 5)),
                     ("FRONT", 3, new GridPosition(2, 6)),
                 })
        {
            WorldPosition center =
                map.GetCellCenter(new GridPosition(2, column));
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(
                    center.XMeters,
                    center.YMeters,
                    0.0),
                3.0,
                6.0,
                360.0));
            fleet.SetGoal(id, goal);
        }
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 2000; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        Assert.True(
            fleet.GetSnapshot().Robots.All(robot =>
                robot.State == DispatchState.Arrived),
            $"confirmed={policy.ConfirmedProgressCount};" +
            $"deferred={policy.BatchDeferralCount};" +
            $"reason={policy.LastBatchDeferralReason};" +
            $"members={contract.MemberCount};" +
            $"robots={string.Join(";", fleet.GetSnapshot().Robots
                .Select(robot => $"{robot.RobotId}:{robot.Cell}:{robot.State}"))}");
        Assert.Equal(0, conflicts);
        Assert.True(policy.ConfirmedProgressCount >= 7);
        Assert.Equal(0, contract.MemberCount);
    }

    [Fact]
    public void OppositeRobots_DeferredThenReacquireDirectionThroughFleet()
    {
        var map = new GridMap(8, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        GridPosition[] corridor =
        {
            new(3, 2),
            new(3, 3),
            new(3, 4),
            new(3, 5),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            exits[cell] = new HashSet<GridPosition>
            {
                new(cell.Row - 1, cell.Column),
                new(cell.Row + 1, cell.Column),
            };
        }
        ((HashSet<GridPosition>)exits[corridor[0]])
            .Add(new GridPosition(3, 1));
        ((HashSet<GridPosition>)exits[corridor[^1]])
            .Add(new GridPosition(3, 6));
        var contract = new DynamicTrafficBatchProgressionContract(
            "opposite",
            corridor,
            corridor.ToHashSet(),
            exits);
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            corridor,
            corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = true,
                EventReplanTrigger = EventReplanTrigger.Blocked,
                EventReplanCooldownTicks = 10,
                MaxEventReplansPerGoal = 4,
            },
            trafficPolicy: policy,
            trafficScheduler: new AcyclicTrafficScheduler(int.MaxValue));
        foreach ((string id, int column, GridPosition goal) in new[]
                 {
                     ("L", 0, new GridPosition(3, 7)),
                     ("R", 7, new GridPosition(3, 0)),
                 })
        {
            WorldPosition center =
                map.GetCellCenter(new GridPosition(3, column));
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(
                    center.XMeters,
                    center.YMeters,
                    column == 0 ? 0.0 : Math.PI),
                3.0,
                6.0,
                360.0));
            fleet.SetGoal(id, goal);
        }
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 2000; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        Assert.True(
            fleet.GetSnapshot().Robots.All(robot =>
                robot.State == DispatchState.Arrived),
            $"deferred={policy.BatchDeferralCount};" +
            $"confirmed={policy.ConfirmedProgressCount};" +
            $"last={policy.LastBatchDeferralReason};" +
            $"members={contract.MemberCount};" +
            $"robots={string.Join(";", fleet.GetSnapshot().Robots
                .Select(robot => $"{robot.RobotId}:{robot.Cell}:{robot.State}"))}");
        Assert.Equal(0, conflicts);
        Assert.True(policy.BatchDeferralCount > 0);
        Assert.True(policy.ConfirmedProgressCount > 0);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
    }

    [Fact]
    public void StopAndRetargetInsideCorridor_AbortsUnmovedProposalThenResumes()
    {
        var map = new GridMap(7, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 0));
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.Single().Cell.Column >= 3)
            {
                break;
            }
        }
        AgvSnapshot inside = fleet.GetSnapshot().Robots.Single();
        Assert.True(inside.Cell.Column is >= 3 and <= 5);

        fleet.StopRobot("R1");

        AgvSnapshot stopped = fleet.GetSnapshot().Robots.Single();
        Assert.Equal(inside.Cell, stopped.Cell);
        Assert.Equal(new[] { stopped.Cell }, stopped.ReservedPath);
        Assert.Equal(0, policy.ApprovedSegmentCount);
        Assert.Equal(
            DynamicTrafficBatchProposalOutcome.Proposed,
            contract.Suspend("R1", "fault-test"));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        Assert.True(contract.Resume("R1"));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.Single().State
                == DispatchState.Arrived)
            {
                break;
            }
        }

        Assert.Equal(
            DispatchState.Arrived,
            fleet.GetSnapshot().Robots.Single().State);
        Assert.Equal(0, conflicts);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
    }

    [Fact]
    public void UnexpectedPhysicalCell_AbortsOnlyUncommittedBatchProposal()
    {
        var map = new GridMap(8, 8, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal(1, policy.ApprovedSegmentCount);

        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[2],
                    "OTHER",
                    HasValidCell: true),
            });

        Assert.Equal(0, policy.ApprovedSegmentCount);
        Assert.Equal(0, contract.PendingProposalCount);
        Assert.Equal(Corridor[0], contract.CaptureMembers().Single().CurrentCell);
        Assert.Equal("R1", inner.Table.GetOwner(Corridor[0]));
        Assert.Equal("R1", inner.Table.GetOwner(Corridor[1]));
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
        Assert.True(policy.Release("R1"));
        Assert.Empty(inner.GetHeldCells("R1"));
    }

    [Fact]
    public void DeviceFailureInsideCorridor_RetriesAndCompletesAfterRealShrink()
    {
        var map = new GridMap(7, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        CorridorDeviceFailurePort? port = null;
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback with
            {
                FailedRetryCooldownTicks = 1,
                MaxExecutionRetryAttempts = 4,
            },
            trafficPolicy: policy,
            devicePortFactory: robot =>
                port = new CorridorDeviceFailurePort(robot));
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 3));
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 1500; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.Single().State
                == DispatchState.Arrived)
            {
                break;
            }
        }

        Assert.NotNull(port);
        Assert.True(port!.InjectedFailure);
        Assert.Equal(
            DispatchState.Arrived,
            fleet.GetSnapshot().Robots.Single().State);
        Assert.Equal(0, conflicts);
        Assert.Equal(0, policy.ApprovedSegmentCount);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
    }

    [Fact]
    public void RecoveryPort_AllowsReverseRetreatThenReconcilesAndKeepsDirection()
    {
        var map = new GridMap(8, 8, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false).IsGranted);
        policy.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[1],
                    "R1",
                    HasValidCell: true),
            });
        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);

        Assert.True(policy.SuspendForRecovery("R1"));
        Assert.Equal(
            TrafficBatchMemberState.Suspended,
            contract.CaptureMembers().Single().State);
        Assert.True(policy.TryReserve(
            "R1",
            new[] { Corridor[1], Corridor[0] },
            recordWaitRelation: false).IsGranted);
        Assert.Equal("R1", inner.Table.GetOwner(Corridor[0]));

        Assert.True(policy.ResumeAfterRecovery("R1", Corridor[0]));
        Assert.Equal(
            Corridor[0],
            contract.CaptureMembers().Single().CurrentCell);
        Assert.Equal(
            TrafficBatchMemberState.Active,
            contract.CaptureMembers().Single().State);
        Assert.Equal(TrafficBatchDirection.Forward, contract.Direction);
        Assert.Equal(
            ReservationOutcome.Granted,
            policy.TryReserve(
                "R1",
                new[] { Corridor[0], Corridor[1] },
                recordWaitRelation: false).Outcome);
    }

    [Fact]
    public void InterlockingCorridor_DeadlockRecoveryUsesRecoveryPort()
    {
        GridMap map = CreateInterlockingMap();
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        GridPosition[] corridor =
        {
            new(4, 4),
            new(5, 4),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>
        {
            [corridor[0]] = new HashSet<GridPosition>
            {
                new(3, 4),
                new(4, 3),
                new(4, 5),
            },
            [corridor[1]] = new HashSet<GridPosition>
            {
                new(6, 4),
                new(5, 3),
                new(5, 5),
            },
        };
        var contract = new DynamicTrafficBatchProgressionContract(
            "interlock",
            corridor,
            corridor.ToHashSet(),
            exits);
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            corridor,
            corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            trafficPolicy: policy,
            trafficScheduler: new AcyclicTrafficScheduler(int.MaxValue));
        AddRobot(map, fleet, "R01", new GridPosition(4, 2));
        AddRobot(map, fleet, "R02", new GridPosition(5, 6));
        fleet.SetGoal("R01", new GridPosition(6, 4));
        fleet.SetGoal("R02", new GridPosition(3, 4));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 4000; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        Assert.Equal(0, conflicts);
        Assert.All(
            fleet.GetSnapshot().Robots,
            robot => Assert.Equal(DispatchState.Arrived, robot.State));
        Assert.True(
            fleet.GetRuntimeMetrics().DeadlockRecoveryCount > 0);
        Assert.Equal(0, contract.MemberCount);
        Assert.Equal(TrafficBatchDirection.Undecided, contract.Direction);
    }

    [Fact]
    public void ManualTakeover_SuspendsMemberAndAutoGoalResumesIt()
    {
        var map = new GridMap(7, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 0));
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.Single().Cell.Column >= 3)
            {
                break;
            }
        }
        Assert.Equal(
            TrafficBatchDirection.Forward,
            contract.Direction);

        ManualCommandExecutionResult manual =
            fleet.TryPutManualCommand(
                "R1",
                new RobotCommand.Turn(Math.PI));

        Assert.True(manual.IsAccepted);
        Assert.Equal(
            TrafficBatchMemberState.Suspended,
            contract.CaptureMembers().Single().State);
        fleet.SetGoal("R1", new GridPosition(2, 6));
        Assert.Equal(
            TrafficBatchMemberState.Active,
            contract.CaptureMembers().Single().State);
        Assert.Equal(
            TrafficBatchDirection.Forward,
            contract.Direction);
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(fleet.GetSnapshot()).Count;
            if (fleet.GetSnapshot().Robots.Single().State
                == DispatchState.Arrived)
            {
                break;
            }
        }

        Assert.Equal(
            DispatchState.Arrived,
            fleet.GetSnapshot().Robots.Single().State);
        Assert.Equal(0, conflicts);
        Assert.Equal(0, contract.MemberCount);
    }

    [Fact]
    public void PolicyCheckpoint_RestoresApprovedSegmentAfterTrafficRestore()
    {
        var map = new GridMap(8, 8, 1.0);
        var sourceInner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract sourceContract =
            CreateContract();
        var source = new DynamicTrafficBatchProgressionTrafficPolicy(
            sourceInner,
            sourceContract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(source.TryReserve(
            "R1",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false).IsGranted);
        DynamicTrafficBatchProgressionPolicyCheckpoint checkpoint =
            source.CaptureProgressionCheckpoint();

        var restoredInner =
            new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract restoredContract =
            CreateContract();
        var restored = new DynamicTrafficBatchProgressionTrafficPolicy(
            restoredInner,
            restoredContract,
            Corridor,
            Corridor.ToHashSet());
        Assert.True(restoredInner.TryReserve(
            "R1",
            new[] { Corridor[0], Corridor[1] },
            recordWaitRelation: false).IsGranted);
        restored.RestoreProgressionCheckpoint(checkpoint);
        restored.ObservePositions(
            1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    Corridor[1],
                    "R1",
                    HasValidCell: true),
            });

        Assert.Equal(1, restored.ConfirmedProgressCount);
        Assert.Equal(0, restored.ApprovedSegmentCount);
        Assert.Equal(Corridor[1], restoredContract.CaptureMembers()
            .Single().CurrentCell);
        Assert.Equal(
            TrafficBatchDirection.Forward,
            restoredContract.Direction);
        Assert.Throws<ArgumentException>(() =>
            new DynamicTrafficBatchProgressionTrafficPolicy(
                    restoredInner,
                    CreateContract(),
                    Corridor,
                    Corridor.ToHashSet())
                .RestoreProgressionCheckpoint(
                    checkpoint with { PolicyId = "wrong-policy" }));
    }

    [Fact]
    public void FleetCheckpoint_JsonRoundTripPreservesDynamicPolicyAndContract()
    {
        var map = new GridMap(7, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        WorldPosition start = map.GetCellCenter(Corridor[0]);
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        fleet.Step();

        FleetExecutionCheckpoint captured =
            fleet.CaptureExecutionCheckpoint();
        TaskRepositoryExecutionCheckpoint document =
            TaskRepositoryExecutionCheckpoint.Capture(captured);
        string json = JsonSerializer.Serialize(document);
        TaskRepositoryExecutionCheckpoint persisted =
            JsonSerializer.Deserialize<TaskRepositoryExecutionCheckpoint>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                })
            ?? throw new InvalidOperationException(
                "动态批次检查点JSON恢复返回null。");
        FleetExecutionCheckpoint restored = persisted.RestoreRuntime();

        Assert.NotNull(captured.DynamicTrafficBatchProgression);
        DynamicTrafficBatchProgressionPolicyCheckpoint progression =
            Assert.IsType<DynamicTrafficBatchProgressionPolicyCheckpoint>(
                restored.DynamicTrafficBatchProgression);
        Assert.Equal(policy.PolicyId, progression.PolicyId);
        Assert.Equal(
            captured.DynamicTrafficBatchProgression!
                .Contract.Direction,
            progression.Contract.Direction);
        Assert.Equal(
            captured.DynamicTrafficBatchProgression!
                .Contract.Members.Count,
            progression.Contract.Members.Count);
        Assert.Equal(
            captured.DynamicTrafficBatchProgression!
                .Approved.Count,
            progression.Approved.Count);
    }

    [Fact]
    public void FleetCheckpoint_JsonRoundTripPreservesPreEntryAgreement()
    {
        var map = new GridMap(8, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet(),
            registerPreEntryDirectionClaim: true);
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 0));
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        for (int tick = 0; tick < 20; tick++)
        {
            fleet.Step();
            if (policy.CaptureProgressionCheckpoint().PreEntry.Count > 0)
            {
                break;
            }
        }

        DynamicTrafficBatchProgressionPolicyCheckpoint beforeCapture =
            policy.CaptureProgressionCheckpoint();
        Assert.Single(beforeCapture.PreEntry);
        FleetExecutionCheckpoint captured =
            fleet.CaptureExecutionCheckpoint();
        TaskRepositoryExecutionCheckpoint document =
            TaskRepositoryExecutionCheckpoint.Capture(captured);
        string json = JsonSerializer.Serialize(document);
        TaskRepositoryExecutionCheckpoint persisted =
            JsonSerializer.Deserialize<TaskRepositoryExecutionCheckpoint>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                })
            ?? throw new InvalidOperationException(
                "动态批次入口前检查点JSON恢复返回null。");
        FleetExecutionCheckpoint restored = persisted.RestoreRuntime();
        DynamicTrafficBatchProgressionPolicyCheckpoint progression =
            Assert.IsType<DynamicTrafficBatchProgressionPolicyCheckpoint>(
                restored.DynamicTrafficBatchProgression);

        DynamicTrafficBatchPreEntryCheckpoint restoredPreEntry =
            Assert.Single(progression.PreEntry);
        Assert.Equal("R1", restoredPreEntry.RobotId);
        Assert.Equal(
            beforeCapture.PreEntry[0].Cells,
            restoredPreEntry.Cells);
        Assert.Equal(
            beforeCapture.PreEntry[0].Direction,
            restoredPreEntry.Direction);
        Assert.Equal(
            1,
            progression.Contract.EntryClaims?.Count);
        Assert.Equal(
            "R1",
            progression.Contract.EntryClaims![0].RobotId);
        Assert.Equal(
            TrafficBatchDirection.Forward,
            progression.Contract.EntryClaims[0].Direction);
    }

    [Fact]
    public void Rollback_ClearsEntryDirectionClaimWithoutTouchingTraffic()
    {
        var map = new GridMap(7, 9, 1.0);
        var inner = new TrafficController(new IntersectionMap(map));
        DynamicTrafficBatchProgressionContract contract = CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet(),
            registerPreEntryDirectionClaim: true);
        Assert.True(contract.TryClaimEntryDirection(
            "ENTRY",
            TrafficBatchDirection.Forward));
        long revision = inner.Revision;

        Assert.True(policy.TryDisableForRollback());

        Assert.Equal(0, contract.EntryClaimCount);
        Assert.Equal(revision, inner.Revision);
        Assert.Equal(0, inner.HoldingCount);
    }

    [Fact]
    public void FleetRestore_RestoresTrafficThenPolicyAndRollsBackBothOnFailure()
    {
        var map = new GridMap(7, 9, 1.0);
        var intersections = new IntersectionMap(map);
        var inner = new TrafficController(intersections);
        DynamicTrafficBatchProgressionContract contract =
            CreateContract();
        var policy = new DynamicTrafficBatchProgressionTrafficPolicy(
            inner,
            contract,
            Corridor,
            Corridor.ToHashSet());
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        WorldPosition start = map.GetCellCenter(new GridPosition(2, 0));
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(start.XMeters, start.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R1", new GridPosition(2, 6));
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.Single().Cell.Column >= 3)
            {
                break;
            }
        }
        fleet.StopRobot("R1");
        FleetExecutionCheckpoint captured =
            fleet.CaptureExecutionCheckpoint();
        DynamicTrafficBatchProgressionPolicyCheckpoint capturedPolicy =
            Assert.IsType<DynamicTrafficBatchProgressionPolicyCheckpoint>(
                captured.DynamicTrafficBatchProgression);
        Assert.Equal(
            TrafficBatchDirection.Forward,
            capturedPolicy.Contract.Direction);
        Assert.Equal(
            TrafficBatchMemberState.Active,
            capturedPolicy.Contract.Members.Single().State);

        Pose2D capturedPose =
            fleet.GetSnapshot().Robots.Single().Pose;
        var targetIntersections = new IntersectionMap(map);
        var targetInner = new TrafficController(targetIntersections);
        DynamicTrafficBatchProgressionContract targetContract =
            CreateContract();
        var targetPolicy = new DynamicTrafficBatchProgressionTrafficPolicy(
            targetInner,
            targetContract,
            Corridor,
            Corridor.ToHashSet());
        using var targetFleet = new FleetSimulation(
            map,
            targetIntersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: targetPolicy);
        targetFleet.AddRobot(new AgvRobot(
            "R1",
            capturedPose,
            3.0,
            6.0,
            360.0));
        for (int tick = 0; tick < captured.TickCount; tick++)
        {
            targetFleet.Step();
        }

        Assert.True(targetPolicy.SuspendForRecovery("R1"));
        DynamicTrafficBatchProgressionContractCheckpoint corruptContract =
            capturedPolicy.Contract with
            {
                Members = capturedPolicy.Contract.Members
                    .Concat(new[]
                    {
                        capturedPolicy.Contract.Members[0],
                    })
                    .ToArray(),
            };
        var corrupt = new FleetExecutionCheckpoint(
            captured.TickCount,
            captured.SimulatedSeconds,
            captured.Traffic,
            captured.Robots,
            captured.TimeWindowLeases,
            capturedPolicy with
            {
                Contract = corruptContract,
            });
        TrafficCheckpoint trafficBefore =
            targetPolicy.CaptureCheckpoint();
        Assert.Equal(
            captured.Traffic.Holds.Select(hold =>
                $"{hold.RobotId}:{string.Join(",", hold.Cells)}"),
            trafficBefore.Holds.Select(hold =>
                $"{hold.RobotId}:{string.Join(",", hold.Cells)}"));
        Assert.True(
            captured.Traffic.Revision >= trafficBefore.Revision);
        Assert.Empty(trafficBefore.WaitFor);
        Assert.All(
            trafficBefore.Holds,
            hold => Assert.Single(hold.Cells));
        Assert.Equal(
            "R1",
            targetInner.Table.GetOwner(trafficBefore.Holds
                .Single().Cells.Single()));
        DynamicTrafficBatchProgressionPolicyCheckpoint policyBefore =
            targetPolicy.CaptureProgressionCheckpoint();

        Assert.Throws<ArgumentException>(() =>
            targetFleet.RestoreExecutionCheckpoint(corrupt));

        TrafficCheckpoint trafficAfter =
            targetPolicy.CaptureCheckpoint();
        DynamicTrafficBatchProgressionPolicyCheckpoint policyAfter =
            targetPolicy.CaptureProgressionCheckpoint();
        Assert.Equal(trafficBefore.Revision, trafficAfter.Revision);
        Assert.Equal(
            trafficBefore.Holds.Select(hold =>
                $"{hold.RobotId}:{string.Join(",", hold.Cells)}"),
            trafficAfter.Holds.Select(hold =>
                $"{hold.RobotId}:{string.Join(",", hold.Cells)}"));
        Assert.Equal(
            TrafficBatchMemberState.Suspended,
            policyAfter.Contract.Members.Single().State);
        Assert.Equal(
            policyBefore.RecoveryBypassRobotIds,
            policyAfter.RecoveryBypassRobotIds);

        targetFleet.RestoreExecutionCheckpoint(captured);

        DynamicTrafficBatchProgressionPolicyCheckpoint restored =
            targetPolicy.CaptureProgressionCheckpoint();
        Assert.Equal(
            TrafficBatchMemberState.Active,
            restored.Contract.Members.Single().State);
        Assert.Empty(restored.RecoveryBypassRobotIds);
        Assert.Equal(
            capturedPolicy.Contract.Direction,
            restored.Contract.Direction);
        Assert.Equal(
            capturedPolicy.Contract.Members.Single().CurrentCell,
            restored.Contract.Members.Single().CurrentCell);
        Assert.Equal(
            captured.Traffic.Revision,
            targetPolicy.CaptureCheckpoint().Revision);
    }

    private static DynamicTrafficBatchProgressionContract CreateContract() =>
        new(
            "dynamic",
            Corridor,
            Corridor.ToHashSet(),
            new Dictionary<GridPosition, IReadOnlySet<GridPosition>>
            {
                [Corridor[^1]] =
                    new HashSet<GridPosition> { new(2, 6) },
            });

    private static GridMap CreateInterlockingMap()
    {
        var open = new HashSet<GridPosition>();
        for (int column = 2; column <= 4; column++)
        {
            open.Add(new GridPosition(4, column));
        }
        for (int row = 3; row <= 6; row++)
        {
            open.Add(new GridPosition(row, 4));
        }
        for (int column = 4; column <= 6; column++)
        {
            open.Add(new GridPosition(5, column));
        }
        var blocked = new List<GridPosition>();
        for (int row = 0; row < 11; row++)
        {
            for (int column = 0; column < 11; column++)
            {
                var cell = new GridPosition(row, column);
                if (!open.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }
        return new GridMap(11, 11, 0.55, blocked);
    }

    private static void AddRobot(
        GridMap map,
        FleetSimulation fleet,
        string id,
        GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            id,
            new Pose2D(
                center.XMeters,
                center.YMeters,
                0.0),
            3.0,
            6.0,
            360.0));
    }

    private sealed class CorridorDeviceFailurePort(AgvRobot robot)
        : IRobotDevicePort, IDisposable
    {
        private readonly SimulationDeviceAdapter _inner = new(robot);
        public string RobotId => robot.RobotId;
        public bool InjectedFailure { get; private set; }

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            int row = (int)Math.Floor(robot.Pose.YMeters);
            int column = (int)Math.Floor(robot.Pose.XMeters);
            if (!InjectedFailure
                && row == 2
                && column is >= 2 and <= 5)
            {
                InjectedFailure = true;
                return new DeviceCommandResult(
                    DeviceCommandAcceptance.Rejected,
                    "注入域内设备拒绝");
            }
            return _inner.TrySubmit(command);
        }

        public DeviceRobotState CaptureState() => _inner.CaptureState();

        public void Dispose() => _inner.Dispose();
    }
}
