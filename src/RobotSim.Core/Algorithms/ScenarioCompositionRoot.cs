using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Algorithms;

/// <summary>算法切换时由装配根返回的结果；失败不会产生新场景。</summary>
public sealed record ScenarioCompositionResult(
    SortingScenario? Scenario,
    string? RejectionReason)
{
    public bool Success => Scenario is not null;
}

/// <summary>
/// 仿真场景的统一装配入口。MainForm 与快速预检通过同一路径由 Profile
/// 创建路径规划器，避免在调用点硬编码具体实现。
/// </summary>
public static class ScenarioCompositionRoot
{
    public static IPathPlanner CreatePathPlanner(
        AlgorithmProfile? profile,
        AlgorithmCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(catalog);
        return catalog.CreatePathPlanner(profile);
    }

    public static IPathPlanner CreatePathPlanner(
        AlgorithmProfile? profile) =>
        CreatePathPlanner(profile, AlgorithmCatalog.Default);

    public static SortingScenario CreateSortingScenario(
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        AlgorithmProfile? profile,
        AlgorithmCatalog? catalog,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        ITrafficScheduler? trafficScheduler = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(catalog);
        ShowcaseVenue resolvedVenue = venue ?? ShowcaseVenue.Default;
        var intersections = new IntersectionMap(resolvedVenue.Map);
        IPathPlanner pathPlanner = CreatePathPlanner(profile, catalog);
        ITrafficPolicy trafficPolicy = catalog.CreateTrafficPolicy(
            profile.Traffic,
            intersections);
        ITrafficScheduler resolvedTrafficScheduler =
            trafficScheduler
            ?? catalog.CreateTrafficScheduler(profile.Traffic);
        IDeadlockVictimPolicy deadlockVictimPolicy =
            catalog.CreateDeadlockVictimPolicy(profile.Deadlock);
        IPathExecutionPlanner executionPlanner =
            catalog.CreateExecutionPlanner(profile.Execution);
        IExecutionPreparationFrontierPolicy preparationFrontierPolicy =
            catalog.CreateExecutionPreparationFrontierPolicy(
                profile.Execution);
        ScenarioTuningOptions resolvedScenarioTuning =
            scenarioTuning ?? ScenarioTuningOptions.Default;
        var fairnessAssignmentOptions =
            new FairnessBoundedTrafficAwareAssignmentOptions(
                resolvedScenarioTuning
                    .AssignmentFairnessMaxAssignmentCountLead,
                resolvedScenarioTuning
                    .AssignmentMinimumEtaSavingSeconds);
        ITaskAssignmentPolicy resolvedAssignmentPolicy =
            assignmentPolicy
            ?? TaskAssignmentPolicyFactory.CreateById(
                profile.Task.AssignmentPolicyId,
                fairnessAssignmentOptions);
        ITaskReturnPolicy resolvedReturnPolicy =
            returnPolicy
            ?? TaskReturnPolicyFactory.CreateById(
                profile.Task.ReturnPolicyId);
        ITaskExecutionFailurePolicy resolvedExecutionFailurePolicy =
            executionFailurePolicy
            ?? TaskExecutionFailurePolicyFactory.CreateById(
                profile.Task.ExecutionFailurePolicyId);
        return new SortingScenario(
            resolvedVenue,
            robotCount,
            accelerationMps2,
            angularSpeedDegPerSec,
            pathPlanner: pathPlanner,
            trafficPolicy: trafficPolicy,
            trafficScheduler: resolvedTrafficScheduler,
            executionPlanner: executionPlanner,
            deadlockVictimPolicy: deadlockVictimPolicy,
            executionPreparationFrontierPolicy: preparationFrontierPolicy,
            algorithmProfileId: profile.ProfileId,
            devicePortFactory: devicePortFactory,
            robotPlacements: robotPlacements,
            initialPlacementOptions:
                initialPlacementOptions
                ?? InitialRobotPlacementOptions.NearStandby,
            assignmentPolicy: resolvedAssignmentPolicy,
            returnPolicy: resolvedReturnPolicy,
            executionFailurePolicy: resolvedExecutionFailurePolicy,
            fleetTuning: fleetTuning,
            maxOpenTasks: maxOpenTasks,
            scenarioTuning: scenarioTuning);
    }

    public static SortingScenario CreateSortingScenario(
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        AlgorithmProfile? profile,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        ITrafficScheduler? trafficScheduler = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null) =>
        CreateSortingScenario(
            venue,
            robotCount,
            accelerationMps2,
            angularSpeedDegPerSec,
            profile,
            AlgorithmCatalog.Default,
            devicePortFactory,
            robotPlacements,
            initialPlacementOptions,
            assignmentPolicy,
            returnPolicy,
            executionFailurePolicy,
            fleetTuning,
            trafficScheduler,
            maxOpenTasks,
            scenarioTuning);

    /// <summary>
    /// 只允许在 Stopped 状态按 Profile 重建场景。运行、暂停、单步、停止中或故障
    /// 状态均显式拒绝，不执行热切换。
    /// </summary>
    public static ScenarioCompositionResult CreateForAlgorithmSelection(
        SimulationRunState runState,
        ShowcaseVenue? venue,
        int robotCount,
        double accelerationMps2,
        double angularSpeedDegPerSec,
        AlgorithmProfile? profile,
        AlgorithmCatalog? catalog = null,
        Func<AgvRobot, IRobotDevicePort>? devicePortFactory = null,
        IReadOnlyList<RobotPlacement>? robotPlacements = null,
        InitialRobotPlacementOptions? initialPlacementOptions = null,
        ITaskAssignmentPolicy? assignmentPolicy = null,
        ITaskReturnPolicy? returnPolicy = null,
        ITaskExecutionFailurePolicy? executionFailurePolicy = null,
        FleetTuningOptions? fleetTuning = null,
        ITrafficScheduler? trafficScheduler = null,
        int? maxOpenTasks = null,
        ScenarioTuningOptions? scenarioTuning = null)
    {
        if (ValidateAlgorithmSelectionState(runState) is { } rejection)
        {
            return new ScenarioCompositionResult(
                null,
                rejection);
        }

        ArgumentNullException.ThrowIfNull(profile);
        catalog ??= AlgorithmCatalog.Default;
        return new ScenarioCompositionResult(
            CreateSortingScenario(
                venue,
                robotCount,
                accelerationMps2,
                angularSpeedDegPerSec,
                profile,
                catalog,
                devicePortFactory,
                robotPlacements,
                initialPlacementOptions,
                assignmentPolicy,
                returnPolicy,
                executionFailurePolicy,
                fleetTuning,
                trafficScheduler,
                maxOpenTasks,
                scenarioTuning),
            RejectionReason: null);
    }

    public static string? ValidateAlgorithmSelectionState(
        SimulationRunState runState) =>
        runState == SimulationRunState.Stopped
            ? null
            : $"路径算法只能在 Stopped 状态切换，当前状态为 {runState}。";
}
