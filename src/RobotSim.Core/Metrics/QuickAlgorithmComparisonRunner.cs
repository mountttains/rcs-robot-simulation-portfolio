using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Metrics;

/// <summary>应用内快速批跑可比较的候选族。</summary>
public enum QuickAlgorithmFamily
{
    PathPlanning = 1,
    TrafficControl = 2,
    EventReplanning = 3,
}

/// <summary>快速批跑的单一固定上下文。</summary>
public sealed record QuickAlgorithmComparisonOptions(
    ShowcaseVenue Venue,
    QuickAlgorithmFamily Family,
    int RobotCount,
    int TaskCount,
    int Seed,
    int TickLimit = 4000)
{
    public void Validate()
    {
        ArgumentNullException.ThrowIfNull(Venue);
        if (!Enum.IsDefined(Family))
        {
            throw new ArgumentOutOfRangeException(
                nameof(Family),
                Family,
                "未定义的快速算法候选族。");
        }

        if (RobotCount is < 1 or > 1_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(RobotCount),
                RobotCount,
                "快速批跑车辆数必须在 1..1,000 内。");
        }

        if (TaskCount is < 1 or > 500)
        {
            throw new ArgumentOutOfRangeException(
                nameof(TaskCount),
                TaskCount,
                "快速批跑任务数必须在 1..500 内。");
        }

        if (TickLimit is < 1 or > 1_000_000)
        {
            throw new ArgumentOutOfRangeException(
                nameof(TickLimit),
                TickLimit,
                "快速批跑 tick 上限必须在 1..1,000,000 内。");
        }
    }
}

/// <summary>快速批跑生成的内存记录与成对报告。</summary>
public sealed record QuickAlgorithmComparisonResult(
    IReadOnlyList<ExperimentRecord> Records,
    IReadOnlyList<ExperimentComparisonReport> Reports);

/// <summary>
/// 在相同场景、机器人位置、任务输入和种子下运行少数候选，供应用内快速查看。
/// </summary>
/// <remarks>
/// 本类型只生成交互预检数据，不写正式实验记录，也不能单独支持 ADR 选型。
/// 正式实验仍必须登记 EXP 编号、保留实验记录并完成 ADR 评审。
/// </remarks>
public static class QuickAlgorithmComparisonRunner
{
    public const string PreviewExperimentId = "EXP-0098";
    private const double StepSeconds = 0.05;

    public static QuickAlgorithmComparisonResult Run(
        QuickAlgorithmComparisonOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();
        CandidateDefinition[] candidates =
            CreateCandidates(options.Family);
        var records = new List<ExperimentRecord>(candidates.Length);
        foreach (CandidateDefinition candidate in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            records.Add(RunCandidate(options, candidate, cancellationToken));
        }

        ExperimentRecord baseline = records[0];
        ExperimentComparisonReport[] reports = records
            .Skip(1)
            .Select(record => ExperimentComparisonEvaluator.Compare(
                baseline,
                record))
            .ToArray();
        return new QuickAlgorithmComparisonResult(
            Array.AsReadOnly(records.ToArray()),
            Array.AsReadOnly(reports));
    }

    private static ExperimentRecord RunCandidate(
        QuickAlgorithmComparisonOptions options,
        CandidateDefinition candidate,
        CancellationToken cancellationToken)
    {
        AlgorithmProfile algorithmProfile =
            CreateAlgorithmProfile(candidate);
        var intersections = new IntersectionMap(options.Venue.Map);
        var fleet = new FleetSimulation(
            options.Venue.Map,
            intersections,
            StepSeconds,
            candidate.Tuning,
            candidate.PathPlanner,
            TrafficAlgorithmFactory.Default.Create(
                algorithmProfile.Traffic,
                intersections),
            ExecutionAlgorithmFactory.Default.Create(
                algorithmProfile.Execution),
            deadlockVictimPolicy:
                DeadlockAlgorithmFactory.Default.Create(
                    algorithmProfile.Deadlock),
            executionPreparationFrontierPolicy:
                ExecutionPreparationFrontierAlgorithmFactory.Default.Create(
                    algorithmProfile.Execution));
        AddRobots(
            fleet,
            options.Venue,
            options.RobotCount);

        var dispatcher = new SortingDispatcher(
            fleet,
            options.Venue.Map,
            options.Venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: options.Venue.StandbyCells,
                RelayAfterDrop: false));
        IReadOnlyList<Station> pickups =
            options.Venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            options.Venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(options.Seed);
        var tasks = new List<SortingTask>(options.TaskCount);
        for (int index = 0; index < options.TaskCount; index++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        for (int tick = 0; tick < options.TickLimit; tick++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            fleet.Step();
            FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
            dispatcher.Step(
                fleetSnapshot.Robots,
                StepSeconds,
                fleetSnapshot.SimulatedSeconds);
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(fleetSnapshot);
            if (violations.Count > 0)
            {
                throw new InvalidOperationException(
                    $"快速批跑 {candidate.CandidateId} 在 tick " +
                    $"{fleetSnapshot.TickCount} 违反系统不变量：" +
                    string.Join(
                        "；",
                        violations.Select(item => item.Code)));
            }

            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        ExperimentExecutionProfile profile =
            CreateExecutionProfile(options, candidate, fleet, dispatcher);
        SortingRuntimeSnapshot snapshot =
            SortingRuntimeSnapshot.Capture(
                version: 1,
                fleet,
                dispatcher,
                autoIssueEnabled: false,
                profile);
        ExperimentComparisonMetadata comparison = new(
            $"quick-{options.Family}",
            candidate.CandidateId,
            candidate.IsBaseline
                ? ExperimentRunRole.Baseline
                : ExperimentRunRole.Variant);
        ExperimentAssessment assessment = new(
            $"应用内快速预检：{options.Venue.Name}，" +
            $"{options.RobotCount} 车，{options.TaskCount} 任务，" +
            $"seed {options.Seed}，上限 {options.TickLimit} tick",
            new[]
            {
                "单一固定上下文，不是正式实验记录。",
                "不能单独支持 ADR 选型或算法优越结论。",
                "任务流按固定种子随机生成，未覆盖其他种子。",
            },
            ExperimentEvidenceStatus.Insufficient,
            "仅用于检查候选是否值得进入正式实验");
        ExperimentManifest manifest =
            ExperimentRecordExporter.CreateManifest(
                snapshot,
                PreviewExperimentId,
                new[] { CandidateAdr(options.Family) },
                $"应用内快速批跑 · {candidate.CandidateId}",
                comparison: comparison,
                assessment: assessment);
        return new ExperimentRecord(manifest, snapshot);
    }

    private static void AddRobots(
        FleetSimulation fleet,
        ShowcaseVenue venue,
        int robotCount)
    {
        var occupied = new HashSet<GridPosition>();
        for (int index = 0; index < robotCount; index++)
        {
            GridPosition cell = index < venue.StandbyCells.Count
                ? venue.StandbyCells[index]
                : FindNextFree(venue.Map, occupied);
            occupied.Add(cell);
            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{index + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                2.0,
                SortingScenario.DefaultAngularSpeedDegPerSec));
        }
    }

    private static ExperimentExecutionProfile CreateExecutionProfile(
        QuickAlgorithmComparisonOptions options,
        CandidateDefinition candidate,
        FleetSimulation fleet,
        SortingDispatcher dispatcher)
    {
        GridMap map = options.Venue.Map;
        var mapSummary = new ExperimentMapSummary(
            map.Rows,
            map.Columns,
            map.CellSizeMeters,
            map.ObstacleCount,
            map.Rows * map.Columns - map.ObstacleCount,
            options.Venue.Stations.Count,
            options.Venue.Zones.Count);
        int[] pickupCapacities = options.Venue.Stations
            .GetByKind(StationKind.Pickup)
            .Select(station => station.ServiceCapacity)
            .ToArray();
        int[] pickupQueueCounts = options.Venue.Stations
            .GetByKind(StationKind.Pickup)
            .Select(station =>
                options.Venue.Stations.GetQueueCells(station.Id).Count)
            .ToArray();
        var taskProfile = new ExperimentTaskProfile(
            MaxTasksPerRobot: 1,
            NoProgressTimeoutSeconds: 120.0,
            StandbyCellCount: options.Venue.StandbyCells.Count,
            RelayAfterDrop: false,
            AutoIssueEnabled: false,
            pickupCapacities.Length == 0 ? null : pickupCapacities.Min(),
            pickupCapacities.Length == 0 ? null : pickupCapacities.Max(),
            pickupQueueCounts.Length == 0 ? null : pickupQueueCounts.Min(),
            pickupQueueCounts.Length == 0 ? null : pickupQueueCounts.Max());
        return new ExperimentExecutionProfile(
            options.Venue.Id,
            options.Venue.Name,
            options.Seed,
            mapSummary,
            "SHA-256",
            GridMapFingerprint.Compute(map),
            options.RobotCount,
            candidate.PathPlanner.AlgorithmId,
            fleet.TrafficPolicyId,
            CreateAlgorithmProfile(candidate).ProfileId,
            candidate.Tuning,
            taskProfile,
            dispatcher.TaskPolicies,
            RobotDefaults.MaxSpeedMps,
            2.0,
            SortingScenario.DefaultAngularSpeedDegPerSec,
            fleet.ExecutionPlannerPolicyId,
            fleet.DeadlockVictimPolicyId,
            fleet.ExecutionPreparationFrontierPolicyId,
            MapFamilyId: options.Venue.MapFamilyId,
            MapFamilyName: options.Venue.MapFamilyName,
            MapVariantLabel: options.Venue.MapVariantLabel,
            MapVariantNumber: options.Venue.MapVariantNumber,
            SourceMapVariantId: options.Venue.SourceVariantId,
            TrafficLayoutFingerprint:
                fleet.TrafficLayoutFingerprint);
    }

    private static CandidateDefinition[] CreateCandidates(
        QuickAlgorithmFamily family)
    {
        FleetTuningOptions neutral =
            FleetTuningOptions.EfficiencyFirst with
            {
                TrafficAwarePlanning = false,
                PostRetreatBarrierTicks = 0,
                EventDrivenReplanning = false,
            };
        return family switch
        {
            QuickAlgorithmFamily.PathPlanning => new[]
            {
                new CandidateDefinition(
                    "current-a-star",
                    CreateAStarPathPlanner(),
                    neutral,
                    IsBaseline: true),
                new CandidateDefinition(
                    "step-a-star",
                    new WeightedAStarPathPlanner(
                        "AStar-step",
                        new PathCostModel.PathCostWeights(0, 0)),
                    neutral,
                    IsBaseline: false),
                new CandidateDefinition(
                    "turn-a-star",
                    new WeightedAStarPathPlanner(
                        "AStar-turn",
                        new PathCostModel.PathCostWeights(100, 0)),
                    neutral,
                    IsBaseline: false),
                new CandidateDefinition(
                    "dijkstra-default",
                    CreateDijkstraPathPlanner(),
                    neutral,
                    IsBaseline: false),
            },
            QuickAlgorithmFamily.TrafficControl => new[]
            {
                new CandidateDefinition(
                    "hard-soft-current",
                    CreateAStarPathPlanner(),
                    neutral with { TrafficAwarePlanning = true },
                    IsBaseline: true),
                new CandidateDefinition(
                    "traffic-off",
                    CreateAStarPathPlanner(),
                    neutral,
                    IsBaseline: false),
                new CandidateDefinition(
                    "soft-only",
                    CreateAStarPathPlanner(),
                    neutral with
                    {
                        TrafficAwarePlanning = true,
                        UseHardTrafficBlockers = false,
                    },
                    IsBaseline: false),
                new CandidateDefinition(
                    "hard-soft-max8",
                    CreateAStarPathPlanner(),
                    neutral with
                    {
                        TrafficAwarePlanning = true,
                        UseHardTrafficBlockers = true,
                        MaxHardTrafficBlockerCells = 8,
                    },
                    IsBaseline: false),
            },
            QuickAlgorithmFamily.EventReplanning => new[]
            {
                new CandidateDefinition(
                    "first-only",
                    CreateAStarPathPlanner(),
                    neutral with { TrafficAwarePlanning = true },
                    IsBaseline: true),
                new CandidateDefinition(
                    "event-unlimited",
                    CreateAStarPathPlanner(),
                    neutral with
                    {
                        TrafficAwarePlanning = true,
                        EventDrivenReplanning = true,
                        EventReplanCooldownTicks = 60,
                        MaxEventReplansPerGoal = int.MaxValue,
                    },
                    IsBaseline: false),
                new CandidateDefinition(
                    "target-goal-cell-cleared",
                    new AStarPathPlanner(),
                    neutral with
                    {
                        TrafficAwarePlanning = true,
                        EventDrivenReplanning = true,
                        EventReplanCooldownTicks = 60,
                        MaxEventReplansPerGoal = int.MaxValue,
                        EventReplanTrigger =
                            EventReplanTrigger.TargetGoalCellCleared,
                    },
                    IsBaseline: false),
                new CandidateDefinition(
                    "event-budget-2",
                    CreateAStarPathPlanner(),
                    neutral with
                    {
                        TrafficAwarePlanning = true,
                        EventDrivenReplanning = true,
                        EventReplanCooldownTicks = 60,
                        MaxEventReplansPerGoal = 2,
                    },
                    IsBaseline: false),
                new CandidateDefinition(
                    "event-budget-4",
                    CreateAStarPathPlanner(),
                    neutral with
                    {
                        TrafficAwarePlanning = true,
                        EventDrivenReplanning = true,
                        EventReplanCooldownTicks = 60,
                        MaxEventReplansPerGoal = 4,
                    },
                    IsBaseline: false),
            },
            _ => throw new ArgumentOutOfRangeException(nameof(family)),
        };
    }

    internal static IPathPlanner CreateAStarPathPlanner() =>
        ScenarioCompositionRoot.CreatePathPlanner(
            AlgorithmProfile.Default);

    internal static IPathPlanner CreateDijkstraPathPlanner() =>
        ScenarioCompositionRoot.CreatePathPlanner(
            new AlgorithmProfile(
                AlgorithmCatalog.DijkstraPathPlannerId));

    private static AlgorithmProfile CreateAlgorithmProfile(
        CandidateDefinition candidate) =>
        AlgorithmProfile.Default.WithPathPlannerId(
            candidate.PathPlanner.AlgorithmId);

    private static string CandidateAdr(QuickAlgorithmFamily family) =>
        family switch
        {
            QuickAlgorithmFamily.PathPlanning => "ADR-0002",
            QuickAlgorithmFamily.TrafficControl => "ADR-0008",
            QuickAlgorithmFamily.EventReplanning => "ADR-0020",
            _ => throw new ArgumentOutOfRangeException(nameof(family)),
        };

    private static GridPosition FindNextFree(
        GridMap map,
        HashSet<GridPosition> occupied)
    {
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell) && !occupied.Contains(cell))
                {
                    return cell;
                }
            }
        }

        throw new InvalidOperationException("地图没有足够空闲格。");
    }

    private sealed record CandidateDefinition(
        string CandidateId,
        IPathPlanner PathPlanner,
        FleetTuningOptions Tuning,
        bool IsBaseline);

    private sealed class WeightedAStarPathPlanner(
        string algorithmId,
        PathCostModel.PathCostWeights weights) : IPathPlanner
    {
        private readonly IPathPlanner _basePlanner =
            QuickAlgorithmComparisonRunner.CreateAStarPathPlanner();

        public string AlgorithmId { get; } = algorithmId;

        public PathResult Plan(PathPlanningRequest request) =>
            _basePlanner.Plan(
                request with { CostWeights = weights });
    }
}
