using System.Globalization;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Persistence;

public enum SimulationFaultReplayPrecheckStatus
{
    Ready = 1,
    InvalidEvidence = 2,
    MissingReplayContext = 3,
    ConfigurationMismatch = 4,
}

public sealed record SimulationFaultReplayPlanStep(
    int Order,
    string Code,
    string Description);

public sealed record SimulationFaultReplayPlanResult
{
    public SimulationFaultReplayPlanResult(
        SimulationFaultReplayPrecheckStatus status,
        bool IsReady,
        IReadOnlyList<string> errors,
        IReadOnlyList<SimulationFaultReplayDifference> differences,
        IReadOnlyList<SimulationFaultReplayPlanStep> steps)
    {
        ArgumentNullException.ThrowIfNull(errors);
        ArgumentNullException.ThrowIfNull(differences);
        ArgumentNullException.ThrowIfNull(steps);
        if (!Enum.IsDefined(status)
            || IsReady !=
                (status == SimulationFaultReplayPrecheckStatus.Ready)
            || IsReady && errors.Count != 0
            || IsReady && steps.Count == 0
            || !IsReady && steps.Count != 0
            || (status == SimulationFaultReplayPrecheckStatus.Ready
                && differences.Any(difference =>
                    difference is not null
                    && difference.Severity ==
                        SimulationFaultReplayDifferenceSeverity.Critical))
            || ((status is
                     SimulationFaultReplayPrecheckStatus.InvalidEvidence
                     or SimulationFaultReplayPrecheckStatus.MissingReplayContext)
                && differences.Count != 0)
            || errors.Any(error =>
                !IsPlanText(error, 4_096))
            || differences.Any(difference => difference is null)
            || steps.Any(step =>
                step is null
                || step.Order < 1
                || !IsPlanText(step.Code, 128)
                || !IsPlanText(step.Description, 4_096))
            || status == SimulationFaultReplayPrecheckStatus.ConfigurationMismatch
                && (differences.Count == 0
                    || !differences.Any(difference =>
                        difference is not null
                        && difference.Severity ==
                            SimulationFaultReplayDifferenceSeverity.Critical)))
        {
            throw new ArgumentException(
                "故障重放计划结果的状态、就绪标志、集合或步骤不一致。");
        }

        for (int index = 1; index < steps.Count; index++)
        {
            if (steps[index].Order <= steps[index - 1].Order)
            {
                throw new ArgumentException(
                    "故障重放计划步骤必须按严格递增序号排列。",
                    nameof(steps));
            }
        }

        if (steps
                .Select(step => step.Code)
                .Distinct(StringComparer.Ordinal)
                .Count() != steps.Count)
        {
            throw new ArgumentException(
                "故障重放计划步骤码不得重复。",
                nameof(steps));
        }

        Status = status;
        this.IsReady = IsReady;
        Errors = Array.AsReadOnly(errors.ToArray());
        Differences = Array.AsReadOnly(differences.ToArray());
        Steps = Array.AsReadOnly(steps.ToArray());
    }

    public SimulationFaultReplayPrecheckStatus Status { get; }

    public bool IsReady { get; }

    public IReadOnlyList<string> Errors { get; }

    public IReadOnlyList<SimulationFaultReplayDifference> Differences { get; }

    public IReadOnlyList<SimulationFaultReplayPlanStep> Steps { get; }

    private static bool IsPlanText(
        string? value,
        int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

/// <summary>
/// 在不执行仿真的前提下校验故障证据并生成确定性重放步骤。
/// </summary>
public static class SimulationFaultReplayPlanner
{
    public static SimulationFaultReplayPlanResult Create(
        SimulationFaultEvidenceDocument evidence,
        SimulationFaultReplayContext current)
    {
        ArgumentNullException.ThrowIfNull(evidence);
        ArgumentNullException.ThrowIfNull(current);

        SimulationFaultEvidenceReadResult validation =
            SimulationFaultEvidenceReader.Validate(evidence);
        if (!validation.Success || validation.Document?.ReplayContext is null)
        {
            return new SimulationFaultReplayPlanResult(
                validation.Success
                    ? SimulationFaultReplayPrecheckStatus.MissingReplayContext
                    : SimulationFaultReplayPrecheckStatus.InvalidEvidence,
                IsReady: false,
                validation.Errors,
                Array.Empty<SimulationFaultReplayDifference>(),
                Array.Empty<SimulationFaultReplayPlanStep>());
        }

        SimulationFaultReplayCompatibilityResult compatibility =
            SimulationFaultReplayCompatibility.Compare(
                validation.Document.ReplayContext,
                current);
        if (!compatibility.IsCompatible)
        {
            return new SimulationFaultReplayPlanResult(
                SimulationFaultReplayPrecheckStatus.ConfigurationMismatch,
                IsReady: false,
                Array.Empty<string>(),
                compatibility.Differences,
                Array.Empty<SimulationFaultReplayPlanStep>());
        }

        SimulationFaultReplayContextDocument replay =
            validation.Document.ReplayContext;
        int deliveredActiveTasks = replay.ActiveTasks.Count(
            task => task.DropCompletedSeconds is not null);
        int legacyReturningTasksMissingDrop = replay.ActiveTasks.Count(
            task => string.Equals(
                    task.State,
                    nameof(TaskState.Returning),
                    StringComparison.Ordinal)
                && task.DropCompletedSeconds is null);
        int eventsWithDeliveryFact = replay.TaskEvents.Count(
            taskEvent => taskEvent.DropCompletedSeconds is not null);
        string legacyDropHint = legacyReturningTasksMissingDrop > 0
            ? $"，其中 {legacyReturningTasksMissingDrop} 个回流任务缺少交付时刻（旧证据兼容）"
            : string.Empty;
        string executionCheckpointHint =
            replay.ExecutionCheckpoint is { } executionCheckpoint
                ? $"，并恢复交通版本 {executionCheckpoint.Traffic.Revision}、" +
                  $"持有格 {executionCheckpoint.Traffic.Holds.Sum(hold => hold.Cells.Count)} 个、" +
                  $"活动路径 {executionCheckpoint.Robots.Count(robot => robot.ActivePath.Count > 0)} 条、" +
                  $"机器人物理现场 {executionCheckpoint.Robots.Count(robot => robot.PhysicalCheckpoint is not null)} 台"
                : replay.ExecutionCheckpointError is not null
                    ? "，执行现场已明确排除，将按任务重新规划"
                    : "，旧证据未包含执行检查点，活动现场将重新规划";
        string taskRepositoryHint =
            replay.TaskRepositoryState is not null
                ? "，并恢复完整 TASK 仓库、事件窗口、产能与抢占记账"
                : replay.TaskRepositoryStateError is not null
                    ? "，完整 TASK 仓库已明确排除，将按活动任务投影重建"
                    : "，旧证据仅含活动任务投影";
        string droppedEventHint = replay.DroppedTaskEventCount switch
        {
            > 0 => $"，另有 {replay.DroppedTaskEventCount} 条因容量淘汰",
            0 => string.Empty,
            _ => "，淘汰计数未提供（旧证据）",
        };
        string executionHint =
            SimulationFaultReplayExecution.IsReplayableSource(
                evidence.Source)
                ? $"默认在附加 {SimulationFaultReplayExecution.DefaultMaxAdditionalTicks.ToString(CultureInfo.InvariantCulture)} tick 内推进并核对目标码；执行前可调整上限。"
                : "当前宿主异常证据没有可重放命令序列，只能恢复候选场景供人工检查。";
        SimulationFaultReplayPlanStep[] steps =
        {
            new(
                1,
                "RECREATE_SCENARIO",
                $"按 {replay.ScenarioId}、种子 {replay.GenerationSeed?.ToString() ?? "<none>"} 和地图指纹重建场景。"),
            new(
                2,
                "RESTORE_ROBOTS",
                $"恢复 {replay.Robots.Count} 台机器人的编号、位姿和运动参数" +
                $"{executionCheckpointHint}。"),
            new(
                3,
                "RESTORE_ACTIVE_TASKS",
                $"恢复 {replay.ActiveTasks.Count} 个活动任务及绑定关系，" +
                $"其中 {deliveredActiveTasks} 个已卸货" +
                $"{legacyDropHint}{taskRepositoryHint}。"),
            new(
                4,
                "RESTORE_TASK_EVENTS",
                $"载入 {replay.TaskEvents.Count} 条 TASK 有界事件轨迹，" +
                $"其中 {eventsWithDeliveryFact} 条保留卸货完成事实" +
                $"{droppedEventHint}。"),
            new(
                5,
                "SET_SIMULATION_CLOCK",
                string.Create(
                    CultureInfo.InvariantCulture,
                    $"将 tick 设为 {validation.Document.TickCount}，仿真时间设为 {validation.Document.SimulatedSeconds:R} 秒。")),
            new(
                6,
                "REPLAY_EXECUTION_TO_FAULT",
                $"按已校验配置处理目标故障码 {validation.Document.Code}；" +
                executionHint),
        };

        return new SimulationFaultReplayPlanResult(
            SimulationFaultReplayPrecheckStatus.Ready,
            IsReady: true,
            Array.Empty<string>(),
            compatibility.Differences,
            Array.AsReadOnly(steps));
    }
}
