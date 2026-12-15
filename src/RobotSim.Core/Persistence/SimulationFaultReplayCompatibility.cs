using RobotSim.Core.Simulation;

namespace RobotSim.Core.Persistence;

public enum SimulationFaultReplayDifferenceSeverity
{
    Critical,
    Warning,
}

public sealed record SimulationFaultReplayDifference
{
    public SimulationFaultReplayDifference(
        string Code,
        string Message,
        SimulationFaultReplayDifferenceSeverity Severity)
    {
        if (string.IsNullOrWhiteSpace(Code)
            || Code.Length > 128
            || Code.Any(char.IsControl)
            || !string.Equals(Code, Code.Trim(), StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(Message)
            || Message.Length > 4_096
            || Message.Any(char.IsControl)
            || !Enum.IsDefined(Severity))
        {
            throw new ArgumentException(
                "故障重放差异必须包含非空代码、消息和已定义严重级别。");
        }

        this.Code = Code;
        this.Message = Message;
        this.Severity = Severity;
    }

    public string Code { get; }

    public string Message { get; }

    public SimulationFaultReplayDifferenceSeverity Severity { get; }
}

public sealed record SimulationFaultReplayCompatibilityResult
{
    public SimulationFaultReplayCompatibilityResult(
        bool IsCompatible,
        IReadOnlyList<SimulationFaultReplayDifference> Differences)
    {
        ArgumentNullException.ThrowIfNull(Differences);
        bool expectedCompatible = Differences.All(difference =>
            difference is not null
            && difference.Severity !=
                SimulationFaultReplayDifferenceSeverity.Critical);
        if (Differences.Any(difference => difference is null)
            || IsCompatible != expectedCompatible)
        {
            throw new ArgumentException(
                "故障重放兼容结论与差异严重级别不一致。");
        }

        this.IsCompatible = IsCompatible;
        this.Differences = Array.AsReadOnly(Differences.ToArray());
    }

    public bool IsCompatible { get; }

    public IReadOnlyList<SimulationFaultReplayDifference> Differences { get; }

    public bool HasWarnings =>
        Differences.Any(difference =>
            difference.Severity ==
            SimulationFaultReplayDifferenceSeverity.Warning);
}

/// <summary>在启动重放前比较历史证据与当前场景配置。</summary>
public static class SimulationFaultReplayCompatibility
{
    public static SimulationFaultReplayCompatibilityResult Compare(
        SimulationFaultReplayContextDocument expected,
        SimulationFaultReplayContext current)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(current);

        var differences = new List<SimulationFaultReplayDifference>();
        CompareCritical(
            differences,
            "SCENARIO_ID",
            expected.ScenarioId,
            current.ScenarioId,
            "场地 ID");
        CompareWarning(
            differences,
            "SCENARIO_NAME",
            expected.ScenarioName,
            current.ScenarioName,
            "场地名称");
        if (expected.GenerationSeed != current.GenerationSeed)
        {
            differences.Add(new SimulationFaultReplayDifference(
                "GENERATION_SEED",
                $"生成种子不同：证据 {expected.GenerationSeed?.ToString() ?? "-"}，当前 {current.GenerationSeed?.ToString() ?? "-"}。",
                SimulationFaultReplayDifferenceSeverity.Warning));
        }

        CompareCritical(
            differences,
            "MAP_FINGERPRINT_ALGORITHM",
            expected.MapFingerprintAlgorithm,
            current.MapFingerprintAlgorithm,
            "地图指纹算法");
        CompareCritical(
            differences,
            "MAP_FINGERPRINT",
            expected.MapFingerprint,
            current.MapFingerprint,
            "地图指纹");
        CompareCritical(
            differences,
            "MAP_ROWS",
            expected.MapRows,
            current.MapRows,
            "地图行数");
        CompareCritical(
            differences,
            "MAP_COLUMNS",
            expected.MapColumns,
            current.MapColumns,
            "地图列数");
        CompareCritical(
            differences,
            "CELL_SIZE",
            expected.CellSizeMeters,
            current.CellSizeMeters,
            "格尺寸");
        CompareCritical(
            differences,
            "OBSTACLE_COUNT",
            expected.ObstacleCount,
            current.ObstacleCount,
            "障碍数");
        CompareCritical(
            differences,
            "WALKABLE_CELL_COUNT",
            expected.WalkableCellCount,
            current.WalkableCellCount,
            "可通行格数");
        CompareCritical(
            differences,
            "ROBOT_COUNT",
            expected.RobotCount,
            current.RobotCount,
            "车辆数");
        string[] expectedRobotIds = expected.Robots
            .Select(robot => robot.RobotId)
            .ToArray();
        string[] currentRobotIds = current.Robots
            .Select(robot => robot.RobotId)
            .ToArray();
        if (!expectedRobotIds.SequenceEqual(
                currentRobotIds,
                StringComparer.Ordinal))
        {
            differences.Add(new SimulationFaultReplayDifference(
                "ROBOT_ROSTER",
                "机器人编号集合不同：" +
                $"证据 [{string.Join(", ", expectedRobotIds.Select(id => $"{id.Length}:{id}"))}]，" +
                $"当前 [{string.Join(", ", currentRobotIds.Select(id => $"{id.Length}:{id}"))}]。",
                SimulationFaultReplayDifferenceSeverity.Critical));
        }
        Dictionary<string, SimulationFaultRobotConfiguration> currentRobots =
            current.Robots.ToDictionary(
                robot => robot.RobotId,
                StringComparer.Ordinal);
        foreach (SimulationFaultRobotConfigurationDocument expectedRobot in
                 expected.Robots)
        {
            if (!currentRobots.TryGetValue(
                    expectedRobot.RobotId,
                    out SimulationFaultRobotConfiguration currentRobot))
            {
                continue;
            }

            CompareCritical(
                differences,
                $"ROBOT_MOTION:{expectedRobot.RobotId}",
                (
                    expectedRobot.MaxSpeedMps,
                    expectedRobot.AccelerationMps2,
                    expectedRobot.AngularSpeedDegPerSec),
                (
                    currentRobot.MaxSpeedMps,
                    currentRobot.AccelerationMps2,
                    currentRobot.AngularSpeedDegPerSec),
                $"机器人 {expectedRobot.RobotId} 运动参数");
        }

        CompareCritical(
            differences,
            "STEP_SECONDS",
            expected.StepSeconds,
            current.StepSeconds,
            "仿真步长");
        CompareCritical(
            differences,
            "PATH_PLANNER",
            expected.PathPlanner,
            current.PathPlanner,
            "路径规划器");
        CompareCritical(
            differences,
            "TRAFFIC_POLICY",
            expected.TrafficPolicy,
            current.TrafficPolicy,
            "交通策略");
        CompareCritical(
            differences,
            "ALGORITHM_PROFILE",
            expected.AlgorithmProfileId,
            current.AlgorithmProfileId,
            "算法 Profile");
        CompareOptionalCritical(
            differences,
            "EXECUTION_PLANNER",
            expected.ExecutionPlanner,
            current.ExecutionPlanner,
            "路径执行规划器");
        CompareOptionalCritical(
            differences,
            "DEADLOCK_VICTIM_POLICY",
            expected.DeadlockVictimPolicy,
            current.DeadlockVictimPolicy,
            "死锁受害者策略");
        CompareOptionalCritical(
            differences,
            "EXECUTION_PREPARATION_FRONTIER_POLICY",
            expected.ExecutionPreparationFrontierPolicy,
            current.ExecutionPreparationFrontierPolicy,
            "路径准备前沿策略");
        if (expected.FleetTuning is null)
        {
            if (current.FleetTuning is not null)
            {
                differences.Add(new SimulationFaultReplayDifference(
                    "FLEET_TUNING_UNKNOWN",
                    "历史证据未记录车队恢复阈值，当前配置不能与其做完整比较。",
                    SimulationFaultReplayDifferenceSeverity.Warning));
            }
        }
        else
        {
            CompareCritical(
                differences,
                "FLEET_TUNING",
                expected.FleetTuning,
                current.FleetTuning,
                "车队恢复阈值");
        }
        CompareCritical(
            differences,
            "TASK_ASSIGNMENT_POLICY",
            expected.TaskPolicies.AssignmentPolicy,
            current.TaskPolicies.AssignmentPolicy,
            "任务分配策略");
        CompareCritical(
            differences,
            "TASK_RETURN_POLICY",
            expected.TaskPolicies.ReturnPolicy,
            current.TaskPolicies.ReturnPolicy,
            "回流选址策略");
        CompareCritical(
            differences,
            "TASK_PRIORITY_POLICY",
            expected.TaskPolicies.PriorityPolicy,
            current.TaskPolicies.PriorityPolicy,
            "任务优先级策略");
        CompareCritical(
            differences,
            "TASK_PREEMPTION_POLICY",
            expected.TaskPolicies.PreemptionPolicy,
            current.TaskPolicies.PreemptionPolicy,
            "任务抢占策略");
        CompareCritical(
            differences,
            "TASK_EXECUTION_FAILURE_POLICY",
            expected.TaskPolicies.ExecutionFailurePolicy,
            current.TaskPolicies.ExecutionFailurePolicy,
            "执行失败处置策略");
        CompareWarning(
            differences,
            "NO_PROGRESS_TIMEOUT",
            expected.NoProgressTimeoutSeconds?.ToString("R") ?? "-",
            current.NoProgressTimeoutSeconds?.ToString("R") ?? "-",
            "无进展超时");
        CompareWarning(
            differences,
            "RELAY_AFTER_DROP",
            expected.RelayAfterDrop.ToString(),
            current.RelayAfterDrop.ToString(),
            "卸货后接力");
        CompareWarning(
            differences,
            "IDLE_EVACUATION",
            $"{expected.EnableIdleEvacuation}:" +
            $"{expected.IdleEvacuationDelayTicks}:" +
            $"{expected.IdleEvacuationBufferRadiusCells}",
            $"{current.EnableIdleEvacuation}:" +
            $"{current.IdleEvacuationDelayTicks}:" +
            $"{current.IdleEvacuationBufferRadiusCells}",
            "任务后空闲离场");
        CompareWarning(
            differences,
            "TIME_WINDOW_LEASE",
            $"{expected.TimeWindowLeaseEnabled}:" +
            $"{expected.TimeWindowLease?.ToString() ?? "-"}",
            $"{current.TimeWindowLeaseEnabled}:" +
            $"{current.TimeWindowLease?.ToString() ?? "-"}",
            "跨拍时间窗租约");

        return new SimulationFaultReplayCompatibilityResult(
            differences.All(difference =>
                difference.Severity !=
                SimulationFaultReplayDifferenceSeverity.Critical),
            Array.AsReadOnly(differences.ToArray()));
    }

    private static void CompareOptionalCritical(
        List<SimulationFaultReplayDifference> differences,
        string code,
        string? expected,
        string? current,
        string label)
    {
        if (expected is null)
        {
            if (current is not null)
            {
                differences.Add(new SimulationFaultReplayDifference(
                    $"{code}_UNKNOWN",
                    $"{label}：历史证据未记录该身份，当前为 {current}。",
                    SimulationFaultReplayDifferenceSeverity.Warning));
            }

            return;
        }

        CompareCritical(
            differences,
            code,
            expected,
            current ?? "unknown",
            label);
    }

    private static void CompareCritical<T>(
        List<SimulationFaultReplayDifference> differences,
        string code,
        T expected,
        T current,
        string label)
    {
        if (EqualityComparer<T>.Default.Equals(expected, current))
        {
            return;
        }

        differences.Add(new SimulationFaultReplayDifference(
            code,
            $"{label}不同：证据 {expected}，当前 {current}。",
            SimulationFaultReplayDifferenceSeverity.Critical));
    }

    private static void CompareWarning<T>(
        List<SimulationFaultReplayDifference> differences,
        string code,
        T expected,
        T current,
        string label)
    {
        if (EqualityComparer<T>.Default.Equals(expected, current))
        {
            return;
        }

        differences.Add(new SimulationFaultReplayDifference(
            code,
            $"{label}不同：证据 {expected}，当前 {current}。",
            SimulationFaultReplayDifferenceSeverity.Warning));
    }
}
