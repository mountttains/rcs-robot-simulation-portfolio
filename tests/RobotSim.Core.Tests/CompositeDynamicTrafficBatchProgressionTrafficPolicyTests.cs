using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;
using System.Text.Json;

namespace RobotSim.Core.Tests;

public sealed class CompositeDynamicTrafficBatchProgressionTrafficPolicyTests
{
    private static readonly GridPosition A0 = new(2, 2);
    private static readonly GridPosition A1 = new(3, 2);
    private static readonly GridPosition B0 = new(8, 2);
    private static readonly GridPosition B1 = new(9, 2);

    [Fact]
    public void DistinctDomains_AdmitConcurrentlyAndKeepIndependentMembers()
    {
        var composite = CreateComposite();

        ReservationResult first = composite.TryReserve(
            "R1",
            new[] { A0, A1 });
        ReservationResult second = composite.TryReserve(
            "R2",
            new[] { B0, B1 });

        Assert.True(first.IsGranted);
        Assert.True(second.IsGranted);
        Assert.Equal(2, composite.DomainCount);
        Assert.Single(
            composite.DomainPolicies[0].Contract
                .CaptureMembers());
        Assert.Single(
            composite.DomainPolicies[1].Contract
                .CaptureMembers());
        Assert.Equal(
            0,
            composite.DomainPolicies[0].Contract
                .CaptureMembers().Count(member =>
                    member.RobotId == "R2"));
        Assert.Equal(
            "R2",
            composite.DomainPolicies[1].Contract
                .CaptureMembers().Single().RobotId);
        Assert.Equal(2, composite.Revision);
    }

    [Fact]
    public void SpanningRequest_IsRejectedBeforeWritingEitherDomain()
    {
        var composite = CreateComposite();
        long revision = composite.Revision;

        ReservationResult result = composite.TryReserve(
            "R1",
            new[] { A0, new GridPosition(5, 2), B0 });

        Assert.Equal(
            ReservationOutcome.RejectedByTrafficBatchProgression,
            result.Outcome);
        Assert.Equal(1, composite.SpanningRequestCount);
        Assert.Equal(
            "multi-batch-request-spans-control-domains",
            composite.LastRoutingReason);
        Assert.Equal(revision, composite.Revision);
        Assert.Empty(composite.GetHeldCells("R1"));
        Assert.All(
            composite.DomainPolicies,
            policy => Assert.Empty(
                policy.Contract.CaptureMembers()));
    }

    [Fact]
    public void OverlappingDomains_AreRejectedAtConstruction()
    {
        var controller = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        DynamicTrafficBatchProgressionOptions first =
            CreateOptions("A", A0, A1);
        DynamicTrafficBatchProgressionOptions overlap =
            CreateOptions("B", A1, B0);

        Assert.Throws<ArgumentException>(() =>
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                controller,
                new[] { first, overlap }));
    }

    [Fact]
    public void Observation_IsDeliveredToEachIndependentContract()
    {
        var composite = CreateComposite();
        Assert.True(composite.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);
        Assert.True(composite.TryReserve(
            "R2",
            new[] { B0, B1 }).IsGranted);

        composite.ObservePositions(
            tick: 1,
            new[]
            {
                new TrafficBatchObservedRobot(
                    "R1",
                    A1,
                    "R1",
                    HasValidCell: true),
                new TrafficBatchObservedRobot(
                    "R2",
                    B1,
                    "R2",
                    HasValidCell: true),
            });

        Assert.Equal(2, composite.ConfirmedProgressCount);
        Assert.All(
            composite.DomainPolicies,
            policy => Assert.Equal(1, policy.ConfirmedProgressCount));
    }

    [Fact]
    public void Rollback_DisablesEveryDomainButPreservesTrafHolds()
    {
        var composite = CreateComposite();
        Assert.True(composite.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);
        Assert.True(composite.TryReserve(
            "R2",
            new[] { B0, B1 }).IsGranted);
        long revision = composite.Revision;
        GridPosition[][] holds =
        {
            composite.GetHeldCells("R1").ToArray(),
            composite.GetHeldCells("R2").ToArray(),
        };

        Assert.True(composite.TryDisableForRollback());

        Assert.False(composite.IsEnabled);
        Assert.True(composite.RollbackApplied);
        Assert.Equal(revision, composite.Revision);
        Assert.Equal(
            holds[0],
            composite.GetHeldCells("R1"));
        Assert.Equal(
            holds[1],
            composite.GetHeldCells("R2"));
        Assert.All(
            composite.DomainPolicies,
            policy => Assert.Empty(
                policy.Contract.CaptureMembers()));
    }

    [Fact]
    public void Fleet_AdvancesTwoDisjointDomainsInParallel()
    {
        var obstacles = new HashSet<GridPosition>();
        foreach (int row in Enumerable.Range(0, 8))
        {
            foreach (int column in new[] { 1, 3, 5, 7 })
            {
                obstacles.Add(new GridPosition(row, column));
            }
        }
        var map = new GridMap(8, 9, 1.0, obstacles);
        var intersections = new IntersectionMap(map);
        var controller = new TrafficController(intersections);
        GridPosition[] laneA =
        {
            new(2, 2),
            new(3, 2),
        };
        GridPosition[] laneB =
        {
            new(2, 6),
            new(3, 6),
        };
        var policy =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                controller,
                new[]
                {
                    CreateOptions("A", laneA[0], laneA[1]),
                    CreateOptions("B", laneB[0], laneB[1]),
                });
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        AddRobot(fleet, map, "R1", new GridPosition(0, 2));
        AddRobot(fleet, map, "R2", new GridPosition(0, 6));
        fleet.SetGoal("R1", new GridPosition(5, 2));
        fleet.SetGoal("R2", new GridPosition(5, 6));
        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 800; tick++)
        {
            fleet.Step();
            conflicts += supervisor.Check(
                fleet.GetSnapshot()).Count;
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        Assert.Equal(0, conflicts);
        Assert.Equal(4, policy.ConfirmedProgressCount);
        Assert.Equal(
            4,
            metrics.DynamicTrafficBatchConfirmedProgressCount);
        Assert.Equal(
            0,
            metrics.DynamicTrafficBatchMemberCount);
        Assert.True(metrics.DynamicTrafficBatchEnabled);
        Assert.All(
            snapshot.Robots,
            robot => Assert.Equal(
                DispatchState.Arrived,
                robot.State));
        Assert.Empty(
            policy.DomainPolicies[0].Contract
                .CaptureMembers());
        Assert.Empty(
            policy.DomainPolicies[1].Contract
                .CaptureMembers());
    }

    [Fact]
    public void CompositeCheckpoint_RestoresAllDomainsAtInitialTrafficBoundary()
    {
        var source = CreateComposite();
        Assert.True(source.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);
        Assert.True(source.TryReserve(
            "R2",
            new[] { B0, B1 }).IsGranted);
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint checkpoint =
            source.CaptureCompositeCheckpoint();
        var initialTraffic = new TrafficCheckpoint(
            Revision: 2,
            new[]
            {
                new TrafficReservationHold("R1", new[] { A0 }),
                new TrafficReservationHold("R2", new[] { B0 }),
            },
            Array.Empty<TrafficWaitDependency>());
        checkpoint = checkpoint with { Traffic = initialTraffic };
        var targetController = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        Assert.True(targetController.TryReserve(
            "R1",
            new[] { A0 }).IsGranted);
        Assert.True(targetController.TryReserve(
            "R2",
            new[] { B0 }).IsGranted);
        var target =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                targetController,
                new[]
                {
                    CreateOptions("A", A0, A1),
                    CreateOptions("B", B0, B1),
                });

        target.RestoreCompositeCheckpoint(checkpoint);

        Assert.Equal(2, target.Revision);
        Assert.Equal(
            new[] { A0 },
            target.GetHeldCells("R1"));
        Assert.Equal(
            new[] { B0 },
            target.GetHeldCells("R2"));
        Assert.Equal(
            "R1",
            target.DomainPolicies[0].Contract
                .CaptureMembers().Single().RobotId);
        Assert.Equal(
            "R2",
            target.DomainPolicies[1].Contract
                .CaptureMembers().Single().RobotId);
        Assert.All(
            target.DomainPolicies,
            policy => Assert.Equal(1, policy.ApprovedSegmentCount));
    }

    [Fact]
    public void CompositeCheckpoint_CorruptLaterDomainRollsBackEarlierDomain()
    {
        var composite = CreateComposite();
        Assert.True(composite.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);
        Assert.True(composite.TryReserve(
            "R2",
            new[] { B0, B1 }).IsGranted);
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint checkpoint =
            composite.CaptureCompositeCheckpoint();
        var corrupt = checkpoint with
        {
            DomainProgressions = Array.AsReadOnly(new[]
            {
                checkpoint.DomainProgressions[0],
                checkpoint.DomainProgressions[1] with
                {
                    PolicyId = "foreign-domain-policy",
                },
            }),
        };
        composite.Reset();

        Assert.Throws<ArgumentException>(() =>
            composite.RestoreCompositeCheckpoint(corrupt));

        Assert.Empty(composite.GetHeldCells("R1"));
        Assert.Empty(composite.GetHeldCells("R2"));
        Assert.All(
            composite.DomainPolicies,
            policy => Assert.Empty(
                policy.Contract.CaptureMembers()));
    }

    [Fact]
    public void CompositeCheckpoint_RejectsMissingDomainBeforeMutation()
    {
        var composite = CreateComposite();
        Assert.True(composite.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint checkpoint =
            composite.CaptureCompositeCheckpoint();
        var malformed = checkpoint with
        {
            DomainProgressions = Array.AsReadOnly(new[]
            {
                checkpoint.DomainProgressions[0],
            }),
        };

        Assert.Throws<ArgumentException>(() =>
            composite.RestoreCompositeCheckpoint(malformed));

        Assert.Equal(
            "R1",
            composite.DomainPolicies[0].Contract
                .CaptureMembers().Single().RobotId);
        Assert.Equal(
            new[] { A0, A1 },
            composite.GetHeldCells("R1"));
    }

    [Fact]
    public void CompositeMetrics_AggregateTailShrinkAcrossDomainDecorators()
    {
        var controller = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        Assert.True(controller.TryReserve(
            "R3",
            new[] { new GridPosition(2, 0) }).IsGranted);
        var composite =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                controller,
                new[]
                {
                    CreateOptions("A", A0, A1) with
                    {
                        BlockedRequesterTailShrinkOnlyForLeafWaiter =
                            true,
                    },
                    CreateOptions("B", B0, B1) with
                    {
                        BlockedRequesterTailShrinkOnlyForLeafWaiter =
                            true,
                    },
                });
        Assert.True(composite.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);

        ReservationResult blocked = composite.TryReserve(
            "R1",
            new[]
            {
                A0,
                new GridPosition(2, 1),
                new GridPosition(2, 0),
            });

        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blocked.Outcome);
        Assert.Equal(
            1,
            composite.BlockedRequesterTailShrinkAttemptCount);
        Assert.Equal(
            1,
            composite.BlockedRequesterTailShrunkCount);
        Assert.Equal(
            1,
            composite.BlockedRequesterReleasedTailCellCount);
        Assert.Equal(0, composite.BlockedRequesterTailShrinkSuppressedCount);
    }

    [Fact]
    public void FleetCheckpoint_JsonRoundTripPreservesCompositeDomains()
    {
        var obstacles = new HashSet<GridPosition>();
        foreach (int row in Enumerable.Range(0, 8))
        {
            foreach (int column in new[] { 1, 3, 5, 7 })
            {
                obstacles.Add(new GridPosition(row, column));
            }
        }
        var map = new GridMap(8, 9, 1.0, obstacles);
        var intersections = new IntersectionMap(map);
        var controller = new TrafficController(intersections);
        var policy =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                controller,
                new[]
                {
                    CreateOptions(
                        "A",
                        new GridPosition(2, 2),
                        new GridPosition(3, 2)),
                    CreateOptions(
                        "B",
                        new GridPosition(2, 6),
                        new GridPosition(3, 6)),
                });
        using var fleet = new FleetSimulation(
            map,
            intersections,
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        AddRobot(fleet, map, "R1", new GridPosition(0, 2));
        AddRobot(fleet, map, "R2", new GridPosition(0, 6));
        fleet.SetGoal("R1", new GridPosition(5, 2));
        fleet.SetGoal("R2", new GridPosition(5, 6));
        fleet.Step();

        FleetExecutionCheckpoint captured =
            fleet.CaptureExecutionCheckpoint();
        Assert.Null(captured.DynamicTrafficBatchProgression);
        Assert.NotNull(
            captured.CompositeDynamicTrafficBatchProgression);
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
                "多域批次检查点JSON恢复返回null。");

        FleetExecutionCheckpoint restored = persisted.RestoreRuntime();
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint
            composite = Assert.IsType<
                CompositeDynamicTrafficBatchProgressionPolicyCheckpoint>(
                    restored
                        .CompositeDynamicTrafficBatchProgression);

        Assert.Equal(policy.PolicyId, composite.PolicyId);
        Assert.Equal(2, composite.DomainProgressions.Count);
        Assert.Equal(
            captured.CompositeDynamicTrafficBatchProgression!
                .DomainProgressions
                .Select(domain => domain.PolicyId),
            composite.DomainProgressions
                .Select(domain => domain.PolicyId));
        Assert.Equal(
            captured.CompositeDynamicTrafficBatchProgression!
                .DomainProgressions
                .Select(domain => domain.Contract.Members.Count),
            composite.DomainProgressions
                .Select(domain => domain.Contract.Members.Count));
    }

    [Fact]
    public void CompositePersistence_RejectsMissingDomain()
    {
        TrafficCheckpoint traffic = new(
            Revision: 0,
            Array.Empty<TrafficReservationHold>(),
            Array.Empty<TrafficWaitDependency>());
        var malformed =
            new TaskRepositoryCompositeDynamicTrafficBatchPolicy(
                "composite",
                Array.Empty<TaskRepositoryDynamicTrafficBatchPolicy>());

        Assert.Throws<InvalidDataException>(() =>
            malformed.RestoreRuntime(traffic));
    }

    [Fact]
    public void PersistedCompositeCheckpoint_AppliesToTargetFleet()
    {
        var producerController = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        var producer =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                producerController,
                new[]
                {
                    CreateOptions("A", A0, A1),
                    CreateOptions("B", B0, B1),
                });
        Assert.True(producer.TryReserve(
            "R1",
            new[] { A0, A1 }).IsGranted);
        Assert.True(producer.TryReserve(
            "R2",
            new[] { B0, B1 }).IsGranted);
        var initialTraffic = new TrafficCheckpoint(
            Revision: 2,
            new[]
            {
                new TrafficReservationHold("R1", new[] { A0 }),
                new TrafficReservationHold("R2", new[] { B0 }),
            },
            Array.Empty<TrafficWaitDependency>());
        CompositeDynamicTrafficBatchProgressionPolicyCheckpoint prepared =
            producer.CaptureCompositeCheckpoint() with
            {
                Traffic = initialTraffic,
            };

        var sourceController = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        var sourcePolicy =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                sourceController,
                new[]
                {
                    CreateOptions("A", A0, A1),
                    CreateOptions("B", B0, B1),
                });
        using var sourceFleet = CreateFleet(
            sourceController,
            sourcePolicy);
        sourcePolicy.RestoreCompositeCheckpoint(prepared);
        FleetExecutionCheckpoint captured =
            sourceFleet.CaptureExecutionCheckpoint();
        TaskRepositoryExecutionCheckpoint persisted =
            TaskRepositoryExecutionCheckpoint.Capture(captured);
        string json = JsonSerializer.Serialize(persisted);
        persisted =
            JsonSerializer.Deserialize<TaskRepositoryExecutionCheckpoint>(
                json,
                new JsonSerializerOptions
                {
                    PropertyNameCaseInsensitive = true,
                })
            ?? throw new InvalidOperationException(
                "多域目标恢复检查点JSON返回null。");

        var targetController = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        var targetPolicy =
            new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
                targetController,
                new[]
                {
                    CreateOptions("A", A0, A1),
                    CreateOptions("B", B0, B1),
                });
        using var targetFleet = CreateFleet(
            targetController,
            targetPolicy);

        targetFleet.RestoreExecutionCheckpoint(
            persisted.RestoreRuntime());

        Assert.Equal(2, targetPolicy.Revision);
        Assert.Equal(2, targetPolicy.DomainMemberCount);
        Assert.Equal(2, targetPolicy.ApprovedSegmentCount);
        Assert.Equal(
            new[] { A0 },
            targetPolicy.GetHeldCells("R1"));
        Assert.Equal(
            new[] { B0 },
            targetPolicy.GetHeldCells("R2"));
        Assert.Equal(
            "R1",
            targetPolicy.DomainPolicies[0].Contract
                .CaptureMembers().Single().RobotId);
        Assert.Equal(
            "R2",
            targetPolicy.DomainPolicies[1].Contract
                .CaptureMembers().Single().RobotId);

        TaskRepositoryDynamicTrafficBatchPolicy[] corruptDomains =
            persisted
                .CompositeDynamicTrafficBatchProgression!
                .Domains
                .ToArray();
        corruptDomains[1] = corruptDomains[1] with
        {
            PolicyId = "foreign-domain-policy",
        };
        TaskRepositoryExecutionCheckpoint corruptPersisted =
            persisted with
            {
                CompositeDynamicTrafficBatchProgression =
                    new TaskRepositoryCompositeDynamicTrafficBatchPolicy(
                        persisted
                            .CompositeDynamicTrafficBatchProgression
                            .PolicyId,
                        Array.AsReadOnly(corruptDomains)),
            };

        Assert.Throws<ArgumentException>(() =>
            targetFleet.RestoreExecutionCheckpoint(
                corruptPersisted.RestoreRuntime()));
        Assert.Equal(2, targetPolicy.Revision);
        Assert.Equal(2, targetPolicy.DomainMemberCount);
        Assert.Equal(2, targetPolicy.ApprovedSegmentCount);
        Assert.Equal(
            new[] { A0 },
            targetPolicy.GetHeldCells("R1"));
        Assert.Equal(
            new[] { B0 },
            targetPolicy.GetHeldCells("R2"));
    }

    private static FleetSimulation CreateFleet(
        TrafficController controller,
        CompositeDynamicTrafficBatchProgressionTrafficPolicy policy)
    {
        var map = new GridMap(12, 8, 1.0);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            tuning: FleetTuningOptions.IntersectionAwareFallback,
            trafficPolicy: policy);
        AddRobot(fleet, map, "R1", A0);
        AddRobot(fleet, map, "R2", B0);
        return fleet;
    }

    private static CompositeDynamicTrafficBatchProgressionTrafficPolicy
        CreateComposite()
    {
        var controller = new TrafficController(
            new IntersectionMap(new GridMap(12, 8, 1.0)));
        return new CompositeDynamicTrafficBatchProgressionTrafficPolicy(
            controller,
            new[]
            {
                CreateOptions("A", A0, A1),
                CreateOptions("B", B0, B1),
            });
    }

    private static DynamicTrafficBatchProgressionOptions CreateOptions(
        string id,
        GridPosition first,
        GridPosition second)
    {
        GridPosition[] corridor = { first, second };
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: id,
            OrderedProgressionCells: corridor,
            EntryCells: new HashSet<GridPosition>
            {
                first,
            },
            Exits: corridor.ToDictionary(
                cell => cell,
                cell => (IReadOnlySet<GridPosition>)new[]
                    {
                        new GridPosition(cell.Row, cell.Column - 1),
                        new GridPosition(cell.Row, cell.Column + 1),
                        new GridPosition(cell.Row - 1, cell.Column),
                        new GridPosition(cell.Row + 1, cell.Column),
                    }
                    .Where(target => !corridor.Contains(target))
                    .ToHashSet()),
            MinimumRobotCount: 2,
            MaximumRobotCount: 60);
    }

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string robotId,
        GridPosition cell)
    {
        WorldPosition start = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            robotId,
            new Pose2D(
                start.XMeters,
                start.YMeters,
                0.0),
            3.0,
            6.0,
            360.0));
    }
}
