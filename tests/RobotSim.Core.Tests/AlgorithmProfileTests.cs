using System.Text.Json;
using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class AlgorithmProfileTests
{
    private static readonly AlgorithmCatalog Catalog = AlgorithmCatalog.Default;

    [Fact]
    public void DefaultProfile_AssemblesAStarAndMarksDijkstraExperimental()
    {
        using SortingScenario scenario = CreateScenario(
            AlgorithmProfile.Default);

        Assert.Equal("AStar", scenario.CaptureRuntimeSnapshot(1).PathPlannerId);
        Assert.Equal(
            AlgorithmCatalog.AStarPathPlannerId,
            Catalog.DefaultPathPlannerId);
        Assert.Equal(
            PathPlannerCandidateStatus.CurrentDefault,
            Catalog.GetPathPlanner("AStar").Status);
        Assert.Equal(
            PathPlannerCandidateStatus.ExperimentalCandidate,
            Catalog.GetPathPlanner("Dijkstra").Status);
    }

    [Fact]
    public void DijkstraProfile_AssemblesDijkstra()
    {
        var profile = new AlgorithmProfile("Dijkstra");

        using SortingScenario scenario = CreateScenario(profile);

        Assert.Equal("Dijkstra", scenario.CaptureRuntimeSnapshot(1).PathPlannerId);
        Assert.IsType<DijkstraPathPlanner>(
            ScenarioCompositionRoot.CreatePathPlanner(profile));
    }

    [Fact]
    public void TrafficSchedulerProfile_ChangesIdentityAndAssemblesCandidate()
    {
        AlgorithmProfile baseline = AlgorithmProfile.Default;
        AlgorithmProfile candidate =
            baseline.WithTrafficSchedulerPolicyId(
                TrafficSchedulerAlgorithmFactory.LoadBalancedPolicyId);

        Assert.NotEqual(baseline.ProfileId, candidate.ProfileId);
        Assert.Equal(
            TrafficSchedulerAlgorithmFactory.SequentialPolicyId,
            baseline.Traffic.SchedulerPolicyId);
        Assert.IsType<SequentialTrafficScheduler>(
            Catalog.CreateTrafficScheduler(baseline.Traffic));
        Assert.IsType<LoadBalancedTrafficScheduler>(
            Catalog.CreateTrafficScheduler(candidate.Traffic));

        using SortingScenario scenario = CreateScenario(candidate);
        Assert.Equal(
            nameof(LoadBalancedTrafficScheduler),
            scenario.Fleet.TrafficSchedulerPolicyId);
    }

    [Fact]
    public void FairTaskProfile_AssemblesFairAssignmentPolicy()
    {
        AlgorithmProfile profile =
            AlgorithmProfile.Default.WithTaskAssignmentPolicyId(
                nameof(
                    LeastAssignedNearestIdleRobotAssignmentPolicy));

        using SortingScenario scenario = CreateScenario(profile);
        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(1);

        Assert.Equal(
            nameof(LeastAssignedNearestIdleRobotAssignmentPolicy),
            snapshot.ExecutionProfile.TaskPolicies.AssignmentPolicy);
    }

    [Fact]
    public void UnknownBlankDuplicateAndNullConfiguration_AreRejected()
    {
        Assert.Throws<ArgumentException>(() =>
            new AlgorithmProfile(" "));
        Assert.Throws<ArgumentNullException>(() =>
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 1,
                accelerationMps2: 2.0,
                angularSpeedDegPerSec: 90.0,
                profile: null));
        Assert.Throws<ArgumentException>(() =>
            Catalog.CreatePathPlanner("Unknown"));
        Assert.ThrowsAny<ArgumentException>(() =>
            Catalog.CreatePathPlanner((string?)null));
        Assert.Throws<ArgumentException>(() =>
            new AlgorithmCatalog(new[]
            {
                new PathPlannerRegistration(
                    "AStar",
                    "A*",
                    PathPlannerCandidateStatus.CurrentDefault,
                    () => new AStarPathPlanner()),
                new PathPlannerRegistration(
                    "AStar",
                    "A* duplicate",
                    PathPlannerCandidateStatus.ExperimentalCandidate,
                    () => new AStarPathPlanner()),
            }));
    }

    [Fact]
    public void StoppedState_AllowsProfileSwitchAndScenarioRebuild()
    {
        using SortingScenario before = CreateScenario(AlgorithmProfile.Default);
        ScenarioCompositionResult result =
            ScenarioCompositionRoot.CreateForAlgorithmSelection(
                SimulationRunState.Stopped,
                ShowcaseVenue.Default,
                robotCount: 2,
                accelerationMps2: 2.0,
                angularSpeedDegPerSec: 90.0,
                profile: new AlgorithmProfile("Dijkstra"),
                catalog: Catalog);
        using SortingScenario after =
            result.Scenario ?? throw new InvalidOperationException(
                result.RejectionReason);

        Assert.True(result.Success);
        Assert.NotSame(before, after);
        Assert.Equal("AStar", before.CaptureRuntimeSnapshot(1).PathPlannerId);
        SortingRuntimeSnapshot rebuilt = after.CaptureRuntimeSnapshot(1);
        Assert.Equal("Dijkstra", rebuilt.PathPlannerId);
        Assert.Equal(0, rebuilt.Fleet.TickCount);
        Assert.Empty(rebuilt.Tasks);
    }

    [Fact]
    public void RunningState_RejectsProfileSwitch()
    {
        var runControl = new SimulationRunControl();
        Assert.True(runControl.TryStartNewRun());

        ScenarioCompositionResult result =
            ScenarioCompositionRoot.CreateForAlgorithmSelection(
                runControl.State,
                ShowcaseVenue.Default,
                robotCount: 1,
                accelerationMps2: 2.0,
                angularSpeedDegPerSec: 90.0,
                profile: new AlgorithmProfile("Dijkstra"),
                catalog: Catalog);

        Assert.False(result.Success);
        Assert.Null(result.Scenario);
        Assert.Contains(
            "Stopped",
            result.RejectionReason ?? string.Empty);
    }

    [Fact]
    public void SameVenueSeedAndProfile_ProduceIdenticalSnapshots()
    {
        using SortingScenario first = CreateScenario(AlgorithmProfile.Default);
        using SortingScenario second = CreateScenario(AlgorithmProfile.Default);
        AddIdenticalTasks(first);
        AddIdenticalTasks(second);

        for (int tick = 0; tick < 200; tick++)
        {
            first.Step();
            second.Step();
        }

        SortingRuntimeSnapshot firstSnapshot =
            first.CaptureRuntimeSnapshot(1);
        SortingRuntimeSnapshot secondSnapshot =
            second.CaptureRuntimeSnapshot(1);
        string firstJson = JsonSerializer.Serialize(new
        {
            firstSnapshot.PathPlannerId,
            firstSnapshot.Fleet,
            firstSnapshot.Tasks,
        });
        string secondJson = JsonSerializer.Serialize(new
        {
            secondSnapshot.PathPlannerId,
            secondSnapshot.Fleet,
            secondSnapshot.Tasks,
        });
        Assert.Equal(firstJson, secondJson);
    }

    [Fact]
    public void PathPlannerId_IsInSnapshotAndExperimentRecord()
    {
        using SortingScenario scenario = CreateScenario(
            new AlgorithmProfile("Dijkstra"));
        SortingRuntimeSnapshot snapshot =
            scenario.CaptureRuntimeSnapshot(1);
        ExperimentManifest manifest =
            ExperimentRecordExporter.CreateManifest(
                snapshot,
                "EXP-9999",
                new[] { "ADR-0007" },
                recordedAtUtc: DateTimeOffset.Parse(
                    "2026-12-08T00:00:00Z"));

        string json =
            ExperimentRecordExporter.Serialize(manifest, snapshot);
        ExperimentRecord read = ExperimentRecordReader.Read(json);

        Assert.Equal("Dijkstra", snapshot.PathPlannerId);
        Assert.Equal("Dijkstra", manifest.Execution.PathPlanner);
        Assert.Equal("Dijkstra", read.Snapshot.PathPlannerId);
        Assert.Contains(
            "\"pathPlannerId\": \"Dijkstra\"",
            json,
            StringComparison.Ordinal);
        Assert.Contains(
            "\"pathPlanner\": \"Dijkstra\"",
            json,
            StringComparison.Ordinal);
    }

    [Fact]
    public void QuickComparisonAndMainComposition_UseSharedPathPlannerEntry()
    {
        IPathPlanner quickAStar =
            QuickAlgorithmComparisonRunner.CreateAStarPathPlanner();
        IPathPlanner quickDijkstra =
            QuickAlgorithmComparisonRunner.CreateDijkstraPathPlanner();
        IPathPlanner rootAStar =
            ScenarioCompositionRoot.CreatePathPlanner(
                AlgorithmProfile.Default);
        IPathPlanner rootDijkstra =
            ScenarioCompositionRoot.CreatePathPlanner(
                new AlgorithmProfile("Dijkstra"));

        Assert.IsType<AStarPathPlanner>(quickAStar);
        Assert.IsType<AStarPathPlanner>(rootAStar);
        Assert.IsType<DijkstraPathPlanner>(quickDijkstra);
        Assert.IsType<DijkstraPathPlanner>(rootDijkstra);

        string quickSource = File.ReadAllText(SourcePath(
            "src",
            "RobotSim.Core",
            "Metrics",
            "QuickAlgorithmComparisonRunner.cs"));
        string rootSource = File.ReadAllText(SourcePath(
            "src",
            "RobotSim.Core",
            "Algorithms",
            "ScenarioCompositionRoot.cs"));
        Assert.Contains(
            "ScenarioCompositionRoot.CreatePathPlanner",
            quickSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "catalog.CreatePathPlanner(profile)",
            rootSource,
            StringComparison.Ordinal);
    }

    private static SortingScenario CreateScenario(
        AlgorithmProfile profile) =>
        ScenarioCompositionRoot.CreateSortingScenario(
            ShowcaseVenue.Default,
            2,
            2.0,
            90.0,
            profile,
            Catalog);

    private static void AddIdenticalTasks(SortingScenario scenario)
    {
        string pickup = ShowcaseVenue.Default.Stations
            .GetByKind(StationKind.Pickup)[0]
            .Id;
        string drop = ShowcaseVenue.Default.Stations
            .GetByKind(StationKind.Drop)[0]
            .Id;
        Assert.True(scenario.TryIssueTask(
            pickup,
            drop,
            out _).IsAccepted);
        Assert.True(scenario.TryIssueTask(
            pickup,
            drop,
            out _).IsAccepted);
    }

    private static string SourcePath(params string[] segments)
    {
        string testDirectory = Path.GetDirectoryName(
            ThisFile())!;
        return Path.GetFullPath(Path.Combine(
            new[] { testDirectory, "..", ".." }
                .Concat(segments)
                .ToArray()));
    }

    private static string ThisFile(
        [System.Runtime.CompilerServices.CallerFilePath]
        string path = "") => path;
}
