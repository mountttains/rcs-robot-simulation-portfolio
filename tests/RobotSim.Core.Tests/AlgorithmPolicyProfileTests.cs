using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class AlgorithmPolicyProfileTests
{
    private static readonly AlgorithmCatalog Catalog = AlgorithmCatalog.Default;

    [Fact]
    public void DefaultProfile_PreservesLegacyProductionImplementations()
    {
        using SortingScenario scenario = CreateScenario(
            AlgorithmProfile.Default);

        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(version: 1);

        Assert.IsType<TrafficController>(scenario.Fleet.Traffic);
        Assert.IsType<ConfiguredDeadlockVictimPolicy>(
            scenario.Fleet.DeadlockVictimPolicy);
        Assert.IsType<DefaultPathExecutionPlanner>(
            scenario.Fleet.ExecutionPlanner);
        Assert.Equal(
            TrafficAlgorithmFactory.ControllerPolicyId,
            snapshot.ExecutionProfile.TrafficPolicy);
        Assert.StartsWith(
            DeadlockAlgorithmFactory.ConfiguredPolicyId,
            snapshot.ExecutionProfile.DeadlockVictimPolicy,
            StringComparison.Ordinal);
        Assert.Contains(
            "rule=LongestWaiting",
            snapshot.ExecutionProfile.DeadlockVictimPolicy,
            StringComparison.Ordinal);
        Assert.Equal(
            ExecutionAlgorithmFactory.DefaultPathExecutionPlannerId,
            snapshot.ExecutionProfile.ExecutionPlanner);
        Assert.Equal(
            ExecutionPreparationFrontierAlgorithmFactory
                .FirstAwaitingPolicyId,
            snapshot.ExecutionProfile
                .ExecutionPreparationFrontierPolicy);
        Assert.Equal(
            AlgorithmProfile.Default.ProfileId,
            snapshot.AlgorithmProfileId);
    }

    [Fact]
    public void CategoryFactories_CreateRegisteredImplementationById()
    {
        var intersections =
            new IntersectionMap(ShowcaseVenue.Default.Map);

        ITrafficPolicy traffic = Catalog.CreateTrafficPolicy(
            TrafficAlgorithmProfile.Default,
            intersections);
        IDeadlockVictimPolicy deadlock =
            Catalog.CreateDeadlockVictimPolicy(
                DeadlockAlgorithmProfile.Default);
        IPathExecutionPlanner execution =
            Catalog.CreateExecutionPlanner(
                ExecutionAlgorithmProfile.Default);
        IExecutionPreparationFrontierPolicy defaultFrontier =
            Catalog.CreateExecutionPreparationFrontierPolicy(
                ExecutionAlgorithmProfile.Default);
        IExecutionPreparationFrontierPolicy longestWaitingFrontier =
            ExecutionPreparationFrontierAlgorithmFactory.Default.Create(
                ExecutionPreparationFrontierAlgorithmFactory
                    .LongestWaitingPolicyId);
        IExecutionPreparationFrontierPolicy priorityFrontier =
            ExecutionPreparationFrontierAlgorithmFactory.Default.Create(
                ExecutionPreparationFrontierAlgorithmFactory
                    .HighestTaskPriorityPolicyId);

        Assert.IsType<TrafficController>(traffic);
        Assert.IsType<ConfiguredDeadlockVictimPolicy>(deadlock);
        Assert.IsType<DefaultPathExecutionPlanner>(execution);
        Assert.IsType<FirstAwaitingExecutionFrontierPolicy>(
            defaultFrontier);
        Assert.IsType<LongestWaitingExecutionFrontierPolicy>(
            longestWaitingFrontier);
        Assert.IsType<HighestTaskPriorityExecutionFrontierPolicy>(
            priorityFrontier);
        Assert.Equal(
            AlgorithmMaturity.CurrentDefault,
            ExecutionPreparationFrontierAlgorithmFactory.Default
                .Get(ExecutionPreparationFrontierAlgorithmFactory
                    .FirstAwaitingPolicyId)
                .Maturity);
        Assert.Equal(
            AlgorithmMaturity.ExperimentalCandidate,
            ExecutionPreparationFrontierAlgorithmFactory.Default
                .Get(ExecutionPreparationFrontierAlgorithmFactory
                    .LongestWaitingPolicyId)
                .Maturity);
        Assert.Equal(
            AlgorithmMaturity.ExperimentalCandidate,
            ExecutionPreparationFrontierAlgorithmFactory.Default
                .Get(ExecutionPreparationFrontierAlgorithmFactory
                    .HighestTaskPriorityPolicyId)
                .Maturity);
    }

    [Fact]
    public void UnknownAndBlankPolicyIds_AreRejectedInEveryCategory()
    {
        var intersections =
            new IntersectionMap(ShowcaseVenue.Default.Map);

        Assert.Throws<ArgumentException>(() =>
            TrafficAlgorithmFactory.Default.Create(
                "UnknownTraffic",
                intersections));
        Assert.Throws<ArgumentException>(() =>
            DeadlockAlgorithmFactory.Default.Create(
                "UnknownDeadlock"));
        Assert.Throws<ArgumentException>(() =>
            ExecutionAlgorithmFactory.Default.Create(
                "UnknownExecution"));
        Assert.Throws<ArgumentException>(() =>
            ExecutionPreparationFrontierAlgorithmFactory.Default.Create(
                "UnknownFrontier"));

        Assert.ThrowsAny<ArgumentException>(() =>
            TrafficAlgorithmFactory.Default.Create(
                (string?)null,
                intersections));
        Assert.ThrowsAny<ArgumentException>(() =>
            DeadlockAlgorithmFactory.Default.Create((string?)null));
        Assert.ThrowsAny<ArgumentException>(() =>
            ExecutionAlgorithmFactory.Default.Create((string?)null));
        Assert.ThrowsAny<ArgumentException>(() =>
            ExecutionPreparationFrontierAlgorithmFactory.Default.Create(
                (string?)null));
    }

    [Fact]
    public void ProfileCombination_EntersSnapshotExperimentAndRecovery()
    {
        AlgorithmProfile profile = AlgorithmProfile.Default
            .WithPathPlannerId("Dijkstra")
            .WithExecutionPreparationFrontierPolicyId(
                ExecutionPreparationFrontierAlgorithmFactory
                    .LongestWaitingPolicyId);
        using SortingScenario scenario = CreateScenario(profile);

        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(version: 1);
        ExperimentManifest manifest = ExperimentRecordExporter.CreateManifest(
            snapshot,
            "EXP-9999",
            new[] { "ADR-0007" },
            recordedAtUtc: DateTimeOffset.Parse(
                "2026-12-08T00:00:00Z"));
        string json =
            ExperimentRecordExporter.Serialize(manifest, snapshot);
        ExperimentRecord record = ExperimentRecordReader.Read(json);
        TaskRepositoryDocument repository =
            scenario.CaptureTaskRepositoryDocument(version: 1);
        SimulationFaultReplayContext replay =
            scenario.CreateFaultReplayContext();

        Assert.Equal(profile.ProfileId, snapshot.AlgorithmProfileId);
        Assert.Equal(profile.ProfileId, manifest.Execution.AlgorithmProfileId);
        Assert.Equal(
            profile.ProfileId,
            record.Snapshot.AlgorithmProfileId);
        Assert.Equal(
            ExecutionPreparationFrontierAlgorithmFactory
                .LongestWaitingPolicyId,
            record.Snapshot.ExecutionProfile
                .ExecutionPreparationFrontierPolicy);
        Assert.Equal(profile.ProfileId, replay.AlgorithmProfileId);
        Assert.Equal(
            profile.ProfileId,
            repository.FleetPolicies.AlgorithmProfileId);
        Assert.Equal(
            TaskRepositoryDocument.CurrentSchemaVersion,
            repository.SchemaVersion);
        Assert.Contains(
            "\"algorithmProfileId\": \"" + profile.ProfileId + "\"",
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Restore_RejectsIncompatibleProfileAndPolicyIdentity()
    {
        using SortingScenario source = CreateScenario(
            AlgorithmProfile.Default);
        TaskRepositoryDocument repository =
            source.CaptureTaskRepositoryDocument(version: 1);
        AlgorithmProfile incompatibleProfile = AlgorithmProfile.Default
            .WithExecutionPreparationFrontierPolicyId(
                ExecutionPreparationFrontierAlgorithmFactory
                    .HighestTaskPriorityPolicyId);
        using SortingScenario target = CreateScenario(incompatibleProfile);

        TaskRepositoryRestoreResult result =
            target.RestoreTaskRepository(repository);

        Assert.False(result.IsAccepted);
        Assert.Contains(
            "策略身份",
            result.Reason ?? string.Empty,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ProfileId_IsDeterministicAndChangesWithAnyComponent()
    {
        AlgorithmProfile first = new(
            "Dijkstra",
            TrafficAlgorithmProfile.Default,
            ExecutionAlgorithmProfile.Default,
            DeadlockAlgorithmProfile.Default,
            TaskAlgorithmProfile.Default);
        AlgorithmProfile same = new(
            "Dijkstra",
            TrafficAlgorithmProfile.Default,
            ExecutionAlgorithmProfile.Default,
            DeadlockAlgorithmProfile.Default,
            TaskAlgorithmProfile.Default);
        AlgorithmProfile changed = first
            .WithExecutionPreparationFrontierPolicyId(
                ExecutionPreparationFrontierAlgorithmFactory
                    .LongestWaitingPolicyId);

        Assert.Equal(first.ProfileId, same.ProfileId);
        Assert.NotEqual(first.ProfileId, changed.ProfileId);
        Assert.StartsWith(
            AlgorithmProfile.ProfileIdPrefix,
            first.ProfileId,
            StringComparison.Ordinal);
    }

    private static SortingScenario CreateScenario(
        AlgorithmProfile profile) =>
        ScenarioCompositionRoot.CreateSortingScenario(
            ShowcaseVenue.Default,
            robotCount: 2,
            accelerationMps2: 2.0,
            angularSpeedDegPerSec: 90.0,
            profile,
            Catalog);
}
