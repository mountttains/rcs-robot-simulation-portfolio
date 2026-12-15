using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Metrics;

/// <summary>成对实验结果是否可以按同一问题上下文比较。</summary>
public enum ExperimentComparisonStatus
{
    Comparable = 1,
    Incompatible = 2,
}

/// <summary>变体相对基线的完成任务数变化方向。</summary>
public enum ExperimentCompletionDirection
{
    Improved = 1,
    Regressed = 2,
    Unchanged = 3,
}

/// <summary>两个实验记录在上下文或决策配置上的一个有证据差异。</summary>
public sealed record ExperimentComparisonDifference(
    string Field,
    string Baseline,
    string Variant);

/// <summary>成对比较中双方同口径的仿真结果指标。</summary>
public sealed record ExperimentComparisonOutcomeMetrics(
    int CompletedTasks,
    int FailedTasks,
    int CancelledTasks,
    double? AverageCycleSeconds,
    double? CycleP50Seconds,
    double? CycleP95Seconds,
    long WaitingRobotTicks,
    double DistanceMeters,
    double TurnDegrees,
    int DeadlockRecoveries,
    int PathPlanningCount,
    int ExecutionFailures,
    int TaskPreemptions,
    long TickCount,
    double SimulatedSeconds,
    double? TotalPathPlanningMilliseconds = null);

/// <summary>批次内同一候选的指标总量；仅用于描述，不用于替代逐对反例。</summary>
public sealed record ExperimentComparisonAggregateMetrics(
    long CompletedTasks,
    long FailedTasks,
    long CancelledTasks,
    long TaskPreemptions,
    long WaitingRobotTicks,
    double DistanceMeters,
    double TurnDegrees,
    long DeadlockRecoveries,
    long PathPlanningCount,
    long ExecutionFailures,
    double SimulatedSeconds);

/// <summary>
/// 两个已导出实验记录的只读比较结果。
/// </summary>
/// <remarks>
/// 兼容性只检查决定可比性的固定上下文；规划、交通、Fleet 调参和 TASK 策略可以不同，
/// 但差异必须显式保留。单对结果本身始终不能支持算法或策略选型。
/// </remarks>
public sealed record ExperimentComparisonReport(
    string FormatVersion,
    ExperimentComparisonStatus Status,
    string ExperimentId,
    IReadOnlyList<string> LinkedAdrIds,
    ExperimentComparisonMetadata? BaselineComparison,
    ExperimentComparisonMetadata? VariantComparison,
    ExperimentAssessment? BaselineAssessment,
    ExperimentAssessment? VariantAssessment,
    string ScenarioId,
    string ScenarioName,
    int? GenerationSeed,
    ExperimentMapSummary Map,
    string MapFingerprintAlgorithm,
    string MapFingerprint,
    int RobotCount,
    int TaskCount,
    TaskPolicyProfile BaselineTaskPolicies,
    TaskPolicyProfile VariantTaskPolicies,
    int? BaselineCompletedTasks,
    int? VariantCompletedTasks,
    int? DeltaCompletedTasks,
    ExperimentCompletionDirection? CompletionDirection,
    ExperimentComparisonOutcomeMetrics? BaselineMetrics,
    ExperimentComparisonOutcomeMetrics? VariantMetrics,
    IReadOnlyList<ExperimentComparisonDifference> ConfigurationDifferences,
    IReadOnlyList<ExperimentComparisonDifference> BlockingDifferences,
    IReadOnlyList<string> Limitations,
    bool RequiresAdditionalRuns,
    bool CanSupportDecision,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? BaselineExperimentFormatVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? VariantExperimentFormatVersion = null,
    string? BaselineScenarioId = null,
    string? BaselineScenarioName = null,
    string? BaselineMapFamilyId = null,
    string? BaselineMapFamilyName = null,
    string? BaselineMapVariantLabel = null,
    int? BaselineMapVariantNumber = null,
    string? VariantScenarioId = null,
    string? VariantScenarioName = null,
    string? VariantMapFamilyId = null,
    string? VariantMapFamilyName = null,
    string? VariantMapVariantLabel = null,
    int? VariantMapVariantNumber = null,
    bool IsMapVariantComparison = false);

/// <summary>一批固定场景/种子成对比较的汇总口径。</summary>
public enum ExperimentComparisonScope
{
    SingleObservation = 1,
    MultipleObservations = 2,
    Incomparable = 3,
}

/// <summary>只汇总观测结果，不替代 ADR 的适用性评审。</summary>
public sealed record ExperimentComparisonSummary(
    string FormatVersion,
    ExperimentComparisonScope Scope,
    int ComparisonCount,
    int IncomparableCount,
    int ImprovedCount,
    int RegressedCount,
    int TiedCount,
    int CycleP95ImprovedCount,
    int CycleP95RegressedCount,
    int CycleP95TiedCount,
    int CycleP95SampleCount,
    int FailedTaskRegressedCount,
    int WaitingRegressedCount,
    int DeadlockRecoveryRegressedCount,
    int ExecutionFailureRegressedCount,
    ExperimentComparisonAggregateMetrics BaselineTotals,
    ExperimentComparisonAggregateMetrics VariantTotals,
    IReadOnlyList<string> ScenarioIds,
    IReadOnlyList<int> Seeds,
    bool HasMixedCompletionOutcomes,
    bool HasCompletionRegressions,
    bool HasP95Regressions,
    bool HasLocalRegressions,
    bool HasRegressionEvidence,
    bool CanSupportDecision,
    IReadOnlyList<string> Limitations);

/// <summary>可持久化的比较结果：当前对照 + 当前批次汇总。</summary>
public sealed record ExperimentComparisonExportDocument(
    string DocumentVersion,
    DateTimeOffset GeneratedAtUtc,
    string GeneratorVersion,
    IReadOnlyList<ExperimentComparisonReport> Reports,
    ExperimentComparisonSummary Summary);

internal static class ExperimentComparisonCollections
{
    public static IReadOnlyList<T> SnapshotList<T>(IEnumerable<T> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        return Array.AsReadOnly(values.ToArray());
    }

    public static IReadOnlyList<ExperimentComparisonReport> SnapshotReports(
        IEnumerable<ExperimentComparisonReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        return SnapshotList(reports.Select(Snapshot));
    }

    public static ExperimentComparisonReport Snapshot(
        ExperimentComparisonReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return report with
        {
            LinkedAdrIds = SnapshotList(report.LinkedAdrIds),
            ConfigurationDifferences =
                SnapshotList(report.ConfigurationDifferences),
            BlockingDifferences = SnapshotList(report.BlockingDifferences),
            Limitations = SnapshotList(report.Limitations),
        };
    }

    public static ExperimentComparisonSummary Snapshot(
        ExperimentComparisonSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return summary with
        {
            ScenarioIds = SnapshotList(summary.ScenarioIds),
            Seeds = SnapshotList(summary.Seeds),
            Limitations = SnapshotList(summary.Limitations),
        };
    }

    public static ExperimentComparisonExportDocument Snapshot(
        ExperimentComparisonExportDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        return document with
        {
            Reports = SnapshotList(document.Reports.Select(Snapshot)),
            Summary = Snapshot(document.Summary),
        };
    }
}

internal static class ExperimentComparisonIdentity
{
    public static string DescribeTextSequence(
        IEnumerable<string?> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var builder = new System.Text.StringBuilder();
        foreach (string? value in values)
        {
            if (value is null)
            {
                builder.Append("-1:");
                continue;
            }

            builder.Append(value.Length.ToString(CultureInfo.InvariantCulture));
            builder.Append(':');
            builder.Append(value);
        }

        return builder.ToString();
    }

    public static bool TryCreate(
        ExperimentComparisonReport report,
        out string identity)
    {
        ArgumentNullException.ThrowIfNull(report);
        if (report.BaselineComparison is not { } baseline ||
            report.VariantComparison is not { } variant ||
            report.LinkedAdrIds is null ||
            report.Map is null ||
            !IsIdentityText(baseline.ComparisonGroupId, 128) ||
            !IsIdentityText(baseline.CandidateId, 128) ||
            !IsIdentityText(variant.CandidateId, 128) ||
            !IsIdentityText(report.ExperimentId, 128) ||
            !IsIdentityText(report.FormatVersion, 128) ||
            !IsIdentityText(report.ScenarioId, 128) ||
            !IsIdentityText(report.ScenarioName, 4_096) ||
            !IsIdentityText(report.MapFingerprintAlgorithm, 128) ||
            !IsIdentityText(report.MapFingerprint, 128) ||
            report.LinkedAdrIds.Count
                > ExperimentComparisonDocumentReader.MaxLinkedAdrIds ||
            report.LinkedAdrIds.Any(adrId =>
                !IsIdentityText(adrId, 128)) ||
            report.RobotCount < 0 ||
            report.TaskCount < 0 ||
            !IsIdentityMap(report.Map) ||
            (report.BaselineExperimentFormatVersion is null)
                != (report.VariantExperimentFormatVersion is null) ||
            !IsOptionalIdentityText(
                report.BaselineExperimentFormatVersion,
                128) ||
            !IsOptionalIdentityText(
                report.VariantExperimentFormatVersion,
                128) ||
            !IsOptionalIdentityText(report.BaselineScenarioId, 128) ||
            !IsOptionalIdentityText(report.BaselineScenarioName, 4096) ||
            !IsOptionalIdentityText(report.BaselineMapFamilyId, 128) ||
            !IsOptionalIdentityText(report.BaselineMapFamilyName, 4096) ||
            !IsOptionalIdentityText(report.BaselineMapVariantLabel, 128) ||
            !IsOptionalIdentityText(report.VariantScenarioId, 128) ||
            !IsOptionalIdentityText(report.VariantScenarioName, 4096) ||
            !IsOptionalIdentityText(report.VariantMapFamilyId, 128) ||
            !IsOptionalIdentityText(report.VariantMapFamilyName, 4096) ||
            !IsOptionalIdentityText(report.VariantMapVariantLabel, 128))
        {
            identity = string.Empty;
            return false;
        }

        identity = DescribeTextSequence(new[]
        {
            baseline.ComparisonGroupId,
            baseline.RepetitionIndex.ToString(CultureInfo.InvariantCulture),
            baseline.CandidateId,
            variant.CandidateId,
            report.FormatVersion,
            report.ExperimentId,
            DescribeTextSequence(report.LinkedAdrIds),
            report.ScenarioId,
            report.ScenarioName,
            report.GenerationSeed?.ToString(CultureInfo.InvariantCulture)
                ?? "missing",
            report.Map.Rows.ToString(CultureInfo.InvariantCulture),
            report.Map.Columns.ToString(CultureInfo.InvariantCulture),
            report.Map.CellSizeMeters.ToString("R", CultureInfo.InvariantCulture),
            report.Map.ObstacleCount.ToString(CultureInfo.InvariantCulture),
            report.Map.WalkableCellCount.ToString(CultureInfo.InvariantCulture),
            report.Map.StationCount.ToString(CultureInfo.InvariantCulture),
            report.Map.ZoneCount.ToString(CultureInfo.InvariantCulture),
            report.MapFingerprintAlgorithm,
            report.MapFingerprint,
            report.RobotCount.ToString(CultureInfo.InvariantCulture),
            report.TaskCount.ToString(CultureInfo.InvariantCulture),
            report.BaselineExperimentFormatVersion,
            report.VariantExperimentFormatVersion,
            report.BaselineScenarioId,
            report.BaselineScenarioName,
            report.BaselineMapFamilyId,
            report.BaselineMapFamilyName,
            report.BaselineMapVariantLabel,
            report.BaselineMapVariantNumber?.ToString(
                CultureInfo.InvariantCulture),
            report.VariantScenarioId,
            report.VariantScenarioName,
            report.VariantMapFamilyId,
            report.VariantMapFamilyName,
            report.VariantMapVariantLabel,
            report.VariantMapVariantNumber?.ToString(
                CultureInfo.InvariantCulture),
            report.IsMapVariantComparison.ToString(),
        });
        return true;
    }

    private static bool IsOptionalIdentityText(
        string? value,
        int maxLength) =>
        value is null || IsIdentityText(value, maxLength);

    private static bool IsIdentityText(
        string? value,
        int maxLength) =>
        value is { Length: > 0 }
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsIdentityMap(ExperimentMapSummary map) =>
        map.Rows > 0
        && map.Columns > 0
        && double.IsFinite(map.CellSizeMeters)
        && map.CellSizeMeters > 0.0
        && map.ObstacleCount >= 0
        && map.WalkableCellCount >= 0
        && map.StationCount >= 0
        && map.ZoneCount >= 0
        && map.ObstacleCount + (long)map.WalkableCellCount
            == (long)map.Rows * map.Columns;
}

/// <summary>
/// STAT 的成对实验比较器。只读取实验清单、拍末快照和版本化指标，不修改运行状态。
/// </summary>
public static class ExperimentComparisonEvaluator
{
    public const string FormatVersion = "rcs-experiment-comparison-v1";

    /// <summary>
    /// 读取报告的显式比较身份；旧报告没有成对比较元数据时返回 false。
    /// </summary>
    public static bool TryGetComparisonIdentity(
        ExperimentComparisonReport report,
        out string identity) =>
        ExperimentComparisonIdentity.TryCreate(report, out identity);

    public static ExperimentComparisonReport Compare(
        ExperimentRecord baseline,
        ExperimentRecord variant)
    {
        ArgumentNullException.ThrowIfNull(baseline);
        ArgumentNullException.ThrowIfNull(variant);

        ExperimentExecutionProfile baselineExecution = baseline.Manifest.Execution;
        ExperimentExecutionProfile variantExecution = variant.Manifest.Execution;
        var blocking = new List<ExperimentComparisonDifference>();
        var configuration = new List<ExperimentComparisonDifference>();
        bool isMapVariantComparison = IsMapVariantComparison(
            baselineExecution,
            variantExecution);

        AddUnsupportedExperimentFormatVersion(
            blocking,
            "baselineFormatVersion",
            baseline.Manifest.FormatVersion);
        AddUnsupportedExperimentFormatVersion(
            blocking,
            "variantFormatVersion",
            variant.Manifest.FormatVersion);
        if (ExperimentRecordFormat.IsSupported(
                baseline.Manifest.FormatVersion) &&
            ExperimentRecordFormat.IsSupported(
                variant.Manifest.FormatVersion))
        {
            AddIfDifferent(
                blocking,
                "experimentFormatVersion",
                baseline.Manifest.FormatVersion,
                variant.Manifest.FormatVersion);
        }
        AddUnsupportedValue(
            blocking,
            "baselineMetricsSchemaVersion",
            baseline.Snapshot.Metrics.SchemaVersion,
            MetricRegistry.SchemaVersion);
        AddUnsupportedValue(
            blocking,
            "variantMetricsSchemaVersion",
            variant.Snapshot.Metrics.SchemaVersion,
            MetricRegistry.SchemaVersion);
        if (baselineExecution != baseline.Snapshot.ExecutionProfile)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "baselineManifestExecution",
                "differsFromSnapshot",
                "requiredMatch"));
        }

        if (variantExecution != variant.Snapshot.ExecutionProfile)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "variantManifestExecution",
                "differsFromSnapshot",
                "requiredMatch"));
        }
        AddIfDifferent(
            blocking,
            "experimentId",
            baseline.Manifest.ExperimentId,
            variant.Manifest.ExperimentId);
        AddAdrIdsIfDifferent(
            blocking,
            "linkedAdrIds",
            baseline.Manifest.LinkedAdrIds,
            variant.Manifest.LinkedAdrIds);
        if (!isMapVariantComparison)
        {
            AddIfDifferent(
                blocking,
                "scenarioId",
                baselineExecution.ScenarioId,
                variantExecution.ScenarioId);
            AddIfDifferent(
                blocking,
                "scenarioName",
                baselineExecution.ScenarioName,
                variantExecution.ScenarioName);
        }
        AddIfDifferent(
            blocking,
            "mapGeometry",
            DescribeMapGeometry(baselineExecution.Map),
            DescribeMapGeometry(variantExecution.Map));
        if (!isMapVariantComparison)
        {
            AddIfDifferent(
                blocking,
                "map",
                baselineExecution.Map.ToString(),
                variantExecution.Map.ToString());
        }
        if (isMapVariantComparison)
        {
            AddIfDifferent(
                configuration,
                "mapVariant",
                DescribeMapVariant(baselineExecution),
                DescribeMapVariant(variantExecution));
            AddIfDifferent(
                configuration,
                "stationCount",
                baselineExecution.Map.StationCount.ToString(),
                variantExecution.Map.StationCount.ToString());
        }
        AddIfDifferent(
            blocking,
            "mapFingerprintAlgorithm",
            baselineExecution.MapFingerprintAlgorithm,
            variantExecution.MapFingerprintAlgorithm);
        AddIfDifferent(
            blocking,
            "mapFingerprint",
            baselineExecution.MapFingerprint,
            variantExecution.MapFingerprint);
        AddInvalidMapFingerprint(
            blocking,
            "baselineMapFingerprint",
            baselineExecution.MapFingerprintAlgorithm,
            baselineExecution.MapFingerprint);
        AddInvalidMapFingerprint(
            blocking,
            "variantMapFingerprint",
            variantExecution.MapFingerprintAlgorithm,
            variantExecution.MapFingerprint);
        AddIfDifferent(
            blocking,
            "generationSeed",
            baselineExecution.GenerationSeed?.ToString() ?? "missing",
            variantExecution.GenerationSeed?.ToString() ?? "missing");
        AddIfDifferent(
            blocking,
            "robotCount",
            baselineExecution.RobotCount.ToString(),
            variantExecution.RobotCount.ToString());
        AddIfDifferent(
            blocking,
            "taskProfile",
            DescribeFixedTaskProfile(baselineExecution.Task),
            DescribeFixedTaskProfile(variantExecution.Task));
        if (isMapVariantComparison)
        {
            AddTaskInputsIfDifferent(
                configuration,
                baseline.Snapshot.Tasks,
                variant.Snapshot.Tasks);
        }
        else
        {
            AddTaskInputsIfDifferent(
                blocking,
                baseline.Snapshot.Tasks,
                variant.Snapshot.Tasks);
        }
        AddIfDifferent(
            blocking,
            "maxSpeedMps",
            baselineExecution.MaxSpeedMps.ToString("R"),
            variantExecution.MaxSpeedMps.ToString("R"));
        AddIfDifferent(
            blocking,
            "accelerationMps2",
            baselineExecution.AccelerationMps2.ToString("R"),
            variantExecution.AccelerationMps2.ToString("R"));
        AddIfDifferent(
            blocking,
            "angularSpeedDegPerSec",
            baselineExecution.AngularSpeedDegPerSec.ToString("R"),
            variantExecution.AngularSpeedDegPerSec.ToString("R"));

        if (baselineExecution.GenerationSeed is null
            && variantExecution.GenerationSeed is null
            && !isMapVariantComparison)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "generationSeed",
                "missing",
                "missing"));
        }

        bool baselineCompleted = TryReadCompletedTasks(
            baseline.Snapshot,
            out int baselineCompletedTasks);
        bool variantCompleted = TryReadCompletedTasks(
            variant.Snapshot,
            out int variantCompletedTasks);
        bool baselineMetricsValid = TryCreateOutcomeMetrics(
                baseline.Snapshot,
                baselineCompletedTasks,
                baselineCompleted,
                out ExperimentComparisonOutcomeMetrics? baselineMetrics);
        bool variantMetricsValid = TryCreateOutcomeMetrics(
                variant.Snapshot,
                variantCompletedTasks,
                variantCompleted,
                out ExperimentComparisonOutcomeMetrics? variantMetrics);
        if (!baselineCompleted)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "baselineCompletedTasks",
                "missingOrInconsistent",
                "notEvaluated"));
        }

        if (baselineCompleted && !baselineMetricsValid)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "baselineOutcomeMetrics",
                "missingOrInconsistent",
                "notEvaluated"));
        }

        if (variantCompleted && !variantMetricsValid)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "variantOutcomeMetrics",
                "notEvaluated",
                "missingOrInconsistent"));
        }

        if (!variantCompleted)
        {
            blocking.Add(new ExperimentComparisonDifference(
                "variantCompletedTasks",
                "notEvaluated",
                "missingOrInconsistent"));
        }

        AddIfDifferent(
            configuration,
            "pathPlanner",
            baselineExecution.PathPlanner,
            variantExecution.PathPlanner);
        AddIfDifferent(
            configuration,
            "trafficPolicy",
            baselineExecution.TrafficPolicy,
            variantExecution.TrafficPolicy);
        AddIfDifferent(
            configuration,
            "executionPlanner",
            baselineExecution.ExecutionPlanner ?? "unknown",
            variantExecution.ExecutionPlanner ?? "unknown");
        AddIfDifferent(
            configuration,
            "deadlockVictimPolicy",
            baselineExecution.DeadlockVictimPolicy ?? "unknown",
            variantExecution.DeadlockVictimPolicy ?? "unknown");
        AddIfDifferent(
            configuration,
            "executionPreparationFrontierPolicy",
            baselineExecution.ExecutionPreparationFrontierPolicy ?? "unknown",
            variantExecution.ExecutionPreparationFrontierPolicy ?? "unknown");
        AddIfDifferent(
            configuration,
            "fleetTuning",
            baselineExecution.FleetTuning.ToString(),
            variantExecution.FleetTuning.ToString());
        AddIfDifferent(
            configuration,
            "pickupServiceCapacity",
            DescribePickupCapacity(
                baselineExecution.Task),
            DescribePickupCapacity(
                variantExecution.Task));
        AddIfDifferent(
            configuration,
            "pickupQueueCellCount",
            DescribePickupQueueCells(
                baselineExecution.Task),
            DescribePickupQueueCells(
                variantExecution.Task));
        AddIfDifferent(
            configuration,
            "dropServiceCapacity",
            DescribeDropCapacity(
                baselineExecution.Task),
            DescribeDropCapacity(
                variantExecution.Task));
        AddIfDifferent(
            configuration,
            "dropQueueCellCount",
            DescribeDropQueueCells(
                baselineExecution.Task),
            DescribeDropQueueCells(
                variantExecution.Task));
        AddIfDifferent(
            configuration,
            "taskQueueDepthPerRobot",
            baselineExecution.Task.TaskQueueDepthPerRobot?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ??
                "unspecified",
            variantExecution.Task.TaskQueueDepthPerRobot?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ??
                "unspecified");
        AddIfDifferent(
            configuration,
            "idleEvacuation",
            $"{baselineExecution.Task.IdleEvacuationEnabled?.ToString() ?? "unspecified"}:" +
            $"{baselineExecution.Task.IdleEvacuationDelayTicks?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? "unspecified"}:" +
            $"{baselineExecution.Task.IdleEvacuationBufferRadiusCells?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? "unspecified"}",
            $"{variantExecution.Task.IdleEvacuationEnabled?.ToString() ?? "unspecified"}:" +
            $"{variantExecution.Task.IdleEvacuationDelayTicks?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? "unspecified"}:" +
            $"{variantExecution.Task.IdleEvacuationBufferRadiusCells?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? "unspecified"}");
        AddIfDifferent(
            configuration,
            "realtimeEtaShadow",
            baselineExecution.Task.RealtimeEtaShadow?.ToString() ??
                "unspecified",
            variantExecution.Task.RealtimeEtaShadow?.ToString() ??
                "unspecified");
        AddIfDifferent(
            configuration,
            "timeWindowLease",
            $"{baselineExecution.Task.TimeWindowLeaseEnabled?.ToString() ?? "unspecified"}:" +
            $"{baselineExecution.Task.TimeWindowLease?.ToString() ?? "unspecified"}",
            $"{variantExecution.Task.TimeWindowLeaseEnabled?.ToString() ?? "unspecified"}:" +
            $"{variantExecution.Task.TimeWindowLease?.ToString() ?? "unspecified"}");
        AddIfDifferent(
            configuration,
            "fleetScaleStrategyPreset",
            baselineExecution.FleetScaleStrategyPresetId ?? "unspecified",
            variantExecution.FleetScaleStrategyPresetId ?? "unspecified");
        AddIfDifferent(
            configuration,
            "initialRobotPlacement",
            DescribeInitialRobotPlacement(
                baselineExecution.Task),
            DescribeInitialRobotPlacement(
                variantExecution.Task));
        string[] changedTaskPolicyDimensions =
            GetChangedTaskPolicyDimensions(
                baselineExecution.TaskPolicies,
                variantExecution.TaskPolicies);
        if (changedTaskPolicyDimensions.Length > 0)
        {
            configuration.Add(new ExperimentComparisonDifference(
                "taskPolicies",
                DescribeTaskPolicies(baselineExecution.TaskPolicies),
                DescribeTaskPolicies(variantExecution.TaskPolicies)));
        }

        bool comparable = blocking.Count == 0;
        ExperimentCompletionDirection? direction = comparable
            ? variantCompletedTasks.CompareTo(baselineCompletedTasks) switch
            {
                > 0 => ExperimentCompletionDirection.Improved,
                < 0 => ExperimentCompletionDirection.Regressed,
                _ => ExperimentCompletionDirection.Unchanged,
            }
            : null;
        var limitations = new List<string>();
        if (!comparable)
        {
            limitations.Add("固定上下文不一致，禁止比较完成数或归因策略差异。");
        }
        else
        {
            limitations.Add("单个固定场景与种子的成对观测不能区分策略效果、场景差异和随机波动。");
            limitations.Add("需按同一实验登记汇总多个固定场景、种子与重复运行，并保留全部回退反例。");

            if (configuration.Count == 0)
            {
                limitations.Add("两次运行的决策配置相同，只能支持重复性或确定性检查，不能支持候选选型。");
            }
            else if (configuration.Count > 1)
            {
                limitations.Add("多个决策配置维度同时变化，不能把完成数差异归因于单一策略。");
            }

            if (baselineExecution.TaskPolicies == variantExecution.TaskPolicies)
            {
                limitations.Add("两次运行的 TASK 策略相同，该成对结果不能支持 TASK 策略选型。");
            }
            else if (changedTaskPolicyDimensions.Length > 1)
            {
                limitations.Add(
                    $"TASK 策略组合同时改变 {changedTaskPolicyDimensions.Length} 个维度" +
                    $"（{string.Join("、", changedTaskPolicyDimensions)}），" +
                    "不能把完成数差异归因于其中单一策略。");
            }
        }

        if (baseline.Manifest.Assessment?.EvidenceStatus
                == ExperimentEvidenceStatus.SupportsAdr
            || variant.Manifest.Assessment?.EvidenceStatus
                == ExperimentEvidenceStatus.SupportsAdr)
        {
            limitations.Add(
                "实验记录包含人工“足以支持 ADR”判断；比较器不会自动采纳该判断，仍需 ADR 评审。");
        }

        if (string.Equals(
                baseline.Manifest.FormatVersion,
                ExperimentRecordFormat.LegacyV2Version,
                StringComparison.Ordinal)
            || string.Equals(
                variant.Manifest.FormatVersion,
                ExperimentRecordFormat.LegacyV2Version,
                StringComparison.Ordinal))
        {
            limitations.Add(
                "至少一份记录使用 legacy rcs-experiment-v2；旧 (0,0) 无效格占位已由兼容转换器规范化，比较结果应保留该格式来源。");
        }

        return ExperimentComparisonCollections.Snapshot(
            new ExperimentComparisonReport(
                FormatVersion,
                comparable
                    ? ExperimentComparisonStatus.Comparable
                    : ExperimentComparisonStatus.Incompatible,
                baseline.Manifest.ExperimentId,
                baseline.Manifest.LinkedAdrIds,
                baseline.Manifest.Comparison,
                variant.Manifest.Comparison,
                baseline.Manifest.Assessment,
                variant.Manifest.Assessment,
                baselineExecution.ScenarioId,
                baselineExecution.ScenarioName,
                baselineExecution.GenerationSeed,
                baselineExecution.Map,
                baselineExecution.MapFingerprintAlgorithm,
                baselineExecution.MapFingerprint,
                baselineExecution.RobotCount,
                baseline.Snapshot.Tasks.Count,
                baselineExecution.TaskPolicies,
                variantExecution.TaskPolicies,
                comparable ? baselineCompletedTasks : null,
                comparable ? variantCompletedTasks : null,
                comparable ? variantCompletedTasks - baselineCompletedTasks : null,
                direction,
                comparable ? baselineMetrics : null,
                comparable ? variantMetrics : null,
                configuration.ToArray(),
                blocking.ToArray(),
                limitations.ToArray(),
                RequiresAdditionalRuns: true,
                CanSupportDecision: false,
                BaselineExperimentFormatVersion:
                    baseline.Manifest.FormatVersion,
                VariantExperimentFormatVersion:
                    variant.Manifest.FormatVersion,
                BaselineScenarioId: baselineExecution.ScenarioId,
                BaselineScenarioName: baselineExecution.ScenarioName,
                BaselineMapFamilyId: baselineExecution.MapFamilyId,
                BaselineMapFamilyName: baselineExecution.MapFamilyName,
                BaselineMapVariantLabel: baselineExecution.MapVariantLabel,
                BaselineMapVariantNumber: baselineExecution.MapVariantNumber,
                VariantScenarioId: variantExecution.ScenarioId,
                VariantScenarioName: variantExecution.ScenarioName,
                VariantMapFamilyId: variantExecution.MapFamilyId,
                VariantMapFamilyName: variantExecution.MapFamilyName,
                VariantMapVariantLabel: variantExecution.MapVariantLabel,
                VariantMapVariantNumber: variantExecution.MapVariantNumber,
                IsMapVariantComparison: isMapVariantComparison));
    }

    private static bool TryReadCompletedTasks(
        SortingRuntimeSnapshot snapshot,
        out int completedTasks)
    {
        completedTasks = 0;
        MetricSample[] matches = snapshot.Metrics.Metrics
            .Where(sample => string.Equals(
                sample.Definition.MetricId,
                MetricRegistry.CompletedTasksId,
                StringComparison.Ordinal))
            .ToArray();
        if (matches.Length != 1
            || matches[0].Value is not double value
            || !double.IsFinite(value)
            || value < 0.0
            || value > int.MaxValue
            || Math.Truncate(value) != value
            || matches[0].SampleCount != (long)value
            || snapshot.Throughput.CompletedTasks != (int)value
            || snapshot.Tasks.Count(task => task.State == TaskState.Completed)
                != (int)value)
        {
            return false;
        }

        completedTasks = (int)value;
        return true;
    }

    private static bool TryCreateOutcomeMetrics(
        SortingRuntimeSnapshot snapshot,
        int completedTasks,
        bool completedIsValid,
        out ExperimentComparisonOutcomeMetrics? metrics)
    {
        metrics = null;
        if (!completedIsValid
            || snapshot.Throughput.FailedTasks < 0
            || snapshot.Throughput.CancelledTasks < 0
            || (long)completedTasks
                + snapshot.Throughput.FailedTasks
                + snapshot.Throughput.CancelledTasks
                > snapshot.Tasks.Count
            || !IsOptionalNonNegativeFinite(
                snapshot.Throughput.AverageCycleSeconds)
            || snapshot.RuntimeMetrics.WaitingRobotTicks < 0
            || !IsNonNegativeFinite(
                snapshot.RuntimeMetrics.TotalDrivingDistanceMeters)
            || !IsNonNegativeFinite(
                snapshot.RuntimeMetrics.TotalTurnDegrees)
            || snapshot.RuntimeMetrics.DeadlockRecoveryCount < 0
            || snapshot.RuntimeMetrics.PathPlanningCount < 0
            || snapshot.RuntimeMetrics.ExecutionFailureCount < 0
            || snapshot.TaskPreemptionCount < 0
            || snapshot.Fleet.TickCount < 0
            || !IsNonNegativeFinite(snapshot.Fleet.SimulatedSeconds)
            || snapshot.RuntimeMetrics.TickCount != snapshot.Fleet.TickCount
            || Math.Abs(
                snapshot.RuntimeMetrics.SimulatedSeconds
                - snapshot.Fleet.SimulatedSeconds) > 1e-9)
        {
            return false;
        }

        var cycles = new List<double>(completedTasks);
        foreach (SortingTaskSnapshot task in snapshot.Tasks)
        {
            if (task.State != TaskState.Completed)
            {
                continue;
            }

            if (task.CycleSeconds is not { } cycle
                || !IsNonNegativeFinite(cycle)
                || !IsNonNegativeFinite(task.CreatedSeconds)
                || task.FinishedSeconds is not { } finished
                || !IsNonNegativeFinite(finished)
                || finished < task.CreatedSeconds
                || Math.Abs(
                    cycle -
                    (finished - task.CreatedSeconds)) > 1e-9)
            {
                return false;
            }

            cycles.Add(cycle);
        }

        if (cycles.Count != completedTasks)
        {
            return false;
        }

        double[] orderedCycles = cycles.Order().ToArray();
        metrics = new ExperimentComparisonOutcomeMetrics(
            completedTasks,
            snapshot.Throughput.FailedTasks,
            snapshot.Throughput.CancelledTasks,
            snapshot.Throughput.AverageCycleSeconds,
            Percentile(orderedCycles, 0.50),
            Percentile(orderedCycles, 0.95),
            snapshot.RuntimeMetrics.WaitingRobotTicks,
            snapshot.RuntimeMetrics.TotalDrivingDistanceMeters,
            snapshot.RuntimeMetrics.TotalTurnDegrees,
            snapshot.RuntimeMetrics.DeadlockRecoveryCount,
            snapshot.RuntimeMetrics.PathPlanningCount,
            snapshot.RuntimeMetrics.ExecutionFailureCount,
            snapshot.TaskPreemptionCount,
            snapshot.Fleet.TickCount,
            snapshot.Fleet.SimulatedSeconds,
            snapshot.RuntimeMetrics.TotalPathPlanningMilliseconds);
        return true;
    }

    private static double? Percentile(double[] orderedValues, double percentile)
    {
        if (orderedValues.Length == 0)
        {
            return null;
        }

        int rank = (int)Math.Ceiling(percentile * orderedValues.Length) - 1;
        return orderedValues[Math.Clamp(rank, 0, orderedValues.Length - 1)];
    }

    private static bool IsNonNegativeFinite(double value) =>
        double.IsFinite(value) && value >= 0.0;

    private static bool IsOptionalNonNegativeFinite(double? value) =>
        value is not { } number || IsNonNegativeFinite(number);

    private static void AddIfDifferent(
        ICollection<ExperimentComparisonDifference> differences,
        string field,
        string baseline,
        string variant)
    {
        if (!string.Equals(baseline, variant, StringComparison.Ordinal))
        {
            differences.Add(new ExperimentComparisonDifference(field, baseline, variant));
        }
    }

    private static void AddUnsupportedValue(
        ICollection<ExperimentComparisonDifference> differences,
        string field,
        string actual,
        string expected)
    {
        if (!string.Equals(actual, expected, StringComparison.Ordinal))
        {
            differences.Add(new ExperimentComparisonDifference(
                field,
                actual,
                expected));
        }
    }

    private static void AddUnsupportedExperimentFormatVersion(
        ICollection<ExperimentComparisonDifference> differences,
        string field,
        string actual)
    {
        if (!ExperimentRecordFormat.IsSupported(actual))
        {
            differences.Add(new ExperimentComparisonDifference(
                field,
                actual,
                $"{ExperimentRecordFormat.CurrentVersion}|" +
                ExperimentRecordFormat.LegacyV2Version));
        }
    }

    private static void AddInvalidMapFingerprint(
        ICollection<ExperimentComparisonDifference> differences,
        string field,
        string algorithm,
        string fingerprint)
    {
        if (!string.Equals(
                algorithm,
                GridMapFingerprint.Algorithm,
                StringComparison.Ordinal)
            || fingerprint.Length != 64
            || !fingerprint.All(character =>
                character is >= '0' and <= '9'
                or >= 'a' and <= 'f'))
        {
            differences.Add(new ExperimentComparisonDifference(
                field,
                string.IsNullOrWhiteSpace(fingerprint) ? "missing" : fingerprint,
                "64-character SHA-256 fingerprint"));
        }
    }

    private static string DescribeTaskPolicies(TaskPolicyProfile profile) =>
        string.Join(
            "|",
            profile.AssignmentPolicy,
            profile.ReturnPolicy,
            profile.PriorityPolicy,
            profile.PreemptionPolicy,
            profile.ExecutionFailurePolicy);

    private static string[] GetChangedTaskPolicyDimensions(
        TaskPolicyProfile baseline,
        TaskPolicyProfile variant)
    {
        var changed = new List<string>(5);
        if (!string.Equals(
                baseline.AssignmentPolicy,
                variant.AssignmentPolicy,
                StringComparison.Ordinal))
        {
            changed.Add("分配");
        }

        if (!string.Equals(
                baseline.ReturnPolicy,
                variant.ReturnPolicy,
                StringComparison.Ordinal))
        {
            changed.Add("回流");
        }

        if (!string.Equals(
                baseline.PriorityPolicy,
                variant.PriorityPolicy,
                StringComparison.Ordinal))
        {
            changed.Add("优先级");
        }

        if (!string.Equals(
                baseline.PreemptionPolicy,
                variant.PreemptionPolicy,
                StringComparison.Ordinal))
        {
            changed.Add("抢占");
        }

        if (!string.Equals(
                baseline.ExecutionFailurePolicy,
                variant.ExecutionFailurePolicy,
                StringComparison.Ordinal))
        {
            changed.Add("执行失败处置");
        }

        return changed.ToArray();
    }

    private static string DescribeFixedTaskProfile(
        ExperimentTaskProfile profile) =>
        string.Join(
            "|",
            profile.MaxTasksPerRobot,
            profile.NoProgressTimeoutSeconds?.ToString("R") ?? "none",
            profile.StandbyCellCount,
            profile.RelayAfterDrop,
            profile.AutoIssueEnabled);

    private static bool IsMapVariantComparison(
        ExperimentExecutionProfile baseline,
        ExperimentExecutionProfile variant) =>
        baseline.MapFamilyId is { Length: > 0 } baselineFamilyId
        && variant.MapFamilyId is { Length: > 0 } variantFamilyId
        && string.Equals(
            baselineFamilyId,
            variantFamilyId,
            StringComparison.Ordinal)
        && !string.Equals(
            baseline.ScenarioId,
            variant.ScenarioId,
            StringComparison.Ordinal);

    private static string DescribeMapGeometry(
        ExperimentMapSummary map) =>
        string.Join(
            "|",
            map.Rows,
            map.Columns,
            map.CellSizeMeters.ToString("R", CultureInfo.InvariantCulture),
            map.ObstacleCount,
            map.WalkableCellCount,
            map.ZoneCount);

    private static string DescribeMapVariant(
        ExperimentExecutionProfile profile) =>
        $"{profile.MapFamilyName ?? profile.ScenarioName} / " +
        $"{profile.MapVariantLabel ?? profile.ScenarioName}";

    private static string DescribePickupCapacity(
        ExperimentTaskProfile profile) =>
        profile.MinimumPickupServiceCapacity is { } minimum &&
        profile.MaximumPickupServiceCapacity is { } maximum
            ? $"{minimum}..{maximum}"
            : "unspecified";

    private static string DescribePickupQueueCells(
        ExperimentTaskProfile profile) =>
        profile.MinimumPickupQueueCellCount is { } minimum &&
        profile.MaximumPickupQueueCellCount is { } maximum
            ? $"{minimum}..{maximum}"
            : "unspecified";

    private static string DescribeDropCapacity(
        ExperimentTaskProfile profile) =>
        profile.MinimumDropServiceCapacity is { } minimum &&
        profile.MaximumDropServiceCapacity is { } maximum
            ? $"{minimum}..{maximum}"
            : "unspecified";

    private static string DescribeDropQueueCells(
        ExperimentTaskProfile profile) =>
        profile.MinimumDropQueueCellCount is { } minimum &&
        profile.MaximumDropQueueCellCount is { } maximum
            ? $"{minimum}..{maximum}"
            : "unspecified";

    private static string DescribeInitialRobotPlacement(
        ExperimentTaskProfile profile) =>
        profile.InitialRobotPlacementPolicy is { } policy
            ? $"{policy}@{profile.InitialRobotPlacementSeed?.ToString(
                System.Globalization.CultureInfo.InvariantCulture) ?? "none"}"
            : "unspecified";

    private static string DescribeTaskInputs(IEnumerable<SortingTaskSnapshot> tasks) =>
        string.Join(
            "\n",
            tasks.Select(task => string.Join(
                " | ",
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.CreatedSeconds.ToString("R", CultureInfo.InvariantCulture),
                task.Priority.ToString(CultureInfo.InvariantCulture))));

    private static void AddAdrIdsIfDifferent(
        ICollection<ExperimentComparisonDifference> differences,
        string field,
        IReadOnlyList<string> baseline,
        IReadOnlyList<string> variant)
    {
        if (baseline.SequenceEqual(variant, StringComparer.Ordinal))
        {
            return;
        }

        differences.Add(new ExperimentComparisonDifference(
            field,
            string.Join(", ", baseline),
            string.Join(", ", variant)));
    }

    private static void AddTaskInputsIfDifferent(
        ICollection<ExperimentComparisonDifference> differences,
        IReadOnlyList<SortingTaskSnapshot> baseline,
        IReadOnlyList<SortingTaskSnapshot> variant)
    {
        if (baseline.Count == variant.Count &&
            baseline.Zip(variant).All(pair =>
                string.Equals(
                    pair.First.TaskId,
                    pair.Second.TaskId,
                    StringComparison.Ordinal) &&
                string.Equals(
                    pair.First.PickupStationId,
                    pair.Second.PickupStationId,
                    StringComparison.Ordinal) &&
                string.Equals(
                    pair.First.DropStationId,
                    pair.Second.DropStationId,
                    StringComparison.Ordinal) &&
                pair.First.CreatedSeconds.Equals(pair.Second.CreatedSeconds) &&
                pair.First.Priority == pair.Second.Priority))
        {
            return;
        }

        differences.Add(new ExperimentComparisonDifference(
            "taskInputs",
            DescribeTaskInputs(baseline),
            DescribeTaskInputs(variant)));
    }
}

/// <summary>把多组成对观测汇总为改善、回退和持平计数。</summary>
public static class ExperimentComparisonBatchEvaluator
{
    public static ExperimentComparisonSummary Summarize(
        IEnumerable<ExperimentComparisonReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ExperimentComparisonReport[] values = reports.ToArray();
        if (values.Length == 0)
        {
            throw new ArgumentException("比较汇总至少需要一条成对结果。", nameof(reports));
        }

        if (values.Any(value => value is null))
        {
            throw new ArgumentException(
                "比较汇总不能包含 null 报告。",
                nameof(reports));
        }

        var signatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (ExperimentComparisonReport value in values)
        {
            string signature =
                ExperimentComparisonExporter.Serialize(value);
            if (!signatures.Add(signature))
            {
                throw new ArgumentException(
                    "比较汇总不能包含完全重复的报告。",
                    nameof(reports));
            }
        }

        if (values.Any(value =>
                !Enum.IsDefined(value.Status)
                || string.IsNullOrWhiteSpace(value.FormatVersion)
                || string.IsNullOrWhiteSpace(value.ExperimentId)
                || string.IsNullOrWhiteSpace(value.ScenarioId)
                || value.LinkedAdrIds is null
                || value.LinkedAdrIds.Any(string.IsNullOrWhiteSpace)))
        {
            throw new ArgumentException(
                "比较汇总报告缺少有效格式、实验、场景或 ADR 标识。",
                nameof(reports));
        }

        bool comparable = values.All(
            value => value.Status == ExperimentComparisonStatus.Comparable);
        if (comparable && values.Any(value =>
                value.BaselineCompletedTasks is not { } baselineCompleted
                || value.VariantCompletedTasks is not { } variantCompleted
                || value.DeltaCompletedTasks is not { } delta
                || value.CompletionDirection is not { } direction
                || !Enum.IsDefined(direction)
                || value.BaselineMetrics is not { } baselineMetrics
                || value.VariantMetrics is not { } variantMetrics
                || value.TaskCount < 0
                || baselineCompleted < 0
                || variantCompleted < 0
                || baselineCompleted > value.TaskCount
                || variantCompleted > value.TaskCount
                || (long)variantCompleted - baselineCompleted != delta
                || baselineMetrics.CompletedTasks != baselineCompleted
                || variantMetrics.CompletedTasks != variantCompleted
                || direction != (delta > 0
                    ? ExperimentCompletionDirection.Improved
                    : delta < 0
                        ? ExperimentCompletionDirection.Regressed
                        : ExperimentCompletionDirection.Unchanged)))
        {
            throw new ArgumentException(
                "可比批次包含不完整或矛盾的完成数、方向或运行指标。",
                nameof(reports));
        }

        int incomparableCount = values.Count(
            value => value.Status != ExperimentComparisonStatus.Comparable);
        bool sameExperiment = values
            .Select(value => value.ExperimentId)
            .Distinct(StringComparer.Ordinal)
            .Count() == 1;
        bool sameComparisonFormat = values
            .Select(value => value.FormatVersion)
            .Distinct(StringComparer.Ordinal)
            .Count() == 1;
        IReadOnlyList<string> firstAdrScope = values[0].LinkedAdrIds;
        bool sameAdrScope = values
            .Skip(1)
            .All(value => value.LinkedAdrIds.SequenceEqual(
                firstAdrScope,
                StringComparer.Ordinal));
        if (!comparable
            || !sameComparisonFormat
            || !sameExperiment
            || !sameAdrScope)
        {
            return ExperimentComparisonCollections.Snapshot(
                new ExperimentComparisonSummary(
                    ExperimentComparisonEvaluator.FormatVersion,
                    ExperimentComparisonScope.Incomparable,
                    ComparisonCount: values.Length,
                    IncomparableCount: incomparableCount,
                    ImprovedCount: 0,
                    RegressedCount: 0,
                    TiedCount: 0,
                    CycleP95ImprovedCount: 0,
                    CycleP95RegressedCount: 0,
                    CycleP95TiedCount: 0,
                    CycleP95SampleCount: 0,
                    FailedTaskRegressedCount: 0,
                    WaitingRegressedCount: 0,
                    DeadlockRecoveryRegressedCount: 0,
                    ExecutionFailureRegressedCount: 0,
                    BaselineTotals: EmptyAggregateMetrics(),
                    VariantTotals: EmptyAggregateMetrics(),
                    ScenarioIds: Array.Empty<string>(),
                    Seeds: Array.Empty<int>(),
                    HasMixedCompletionOutcomes: false,
                    HasCompletionRegressions: false,
                    HasP95Regressions: false,
                    HasLocalRegressions: false,
                    HasRegressionEvidence: false,
                    CanSupportDecision: false,
                    Limitations: new[]
                    {
                        "批次包含不可比记录，或比较格式、实验编号、ADR 范围不一致。",
                    }));
        }

        int improved = values.Count(
            value => value.CompletionDirection == ExperimentCompletionDirection.Improved);
        int regressed = values.Count(
            value => value.CompletionDirection == ExperimentCompletionDirection.Regressed);
        int tied = values.Count(
            value => value.CompletionDirection == ExperimentCompletionDirection.Unchanged);
        int cycleP95Improved = 0;
        int cycleP95Regressed = 0;
        int cycleP95Tied = 0;
        foreach (ExperimentComparisonReport value in values)
        {
            double? baselineP95 = value.BaselineMetrics?.CycleP95Seconds;
            double? variantP95 = value.VariantMetrics?.CycleP95Seconds;
            if (baselineP95 is null || variantP95 is null)
            {
                continue;
            }

            const double toleranceSeconds = 1e-9;
            double delta = variantP95.Value - baselineP95.Value;
            if (delta < -toleranceSeconds)
            {
                cycleP95Improved++;
            }
            else if (delta > toleranceSeconds)
            {
                cycleP95Regressed++;
            }
            else
            {
                cycleP95Tied++;
            }
        }

        int cycleP95Samples =
            cycleP95Improved + cycleP95Regressed + cycleP95Tied;
        ExperimentComparisonAggregateMetrics baselineTotals =
            AggregateMetrics(values, baseline: true);
        ExperimentComparisonAggregateMetrics variantTotals =
            AggregateMetrics(values, baseline: false);
        int failedTaskRegressed = values.Count(value =>
            value is
            {
                BaselineMetrics: { } baseline,
                VariantMetrics: { } variant,
            }
            && variant.FailedTasks > baseline.FailedTasks);
        int waitingRegressed = values.Count(value =>
            value is
            {
                BaselineMetrics: { } baseline,
                VariantMetrics: { } variant,
            }
            && variant.WaitingRobotTicks > baseline.WaitingRobotTicks);
        int deadlockRecoveryRegressed = values.Count(value =>
            value is
            {
                BaselineMetrics: { } baseline,
                VariantMetrics: { } variant,
            }
            && variant.DeadlockRecoveries > baseline.DeadlockRecoveries);
        int executionFailureRegressed = values.Count(value =>
            value is
            {
                BaselineMetrics: { } baseline,
                VariantMetrics: { } variant,
            }
            && variant.ExecutionFailures > baseline.ExecutionFailures);
        string[] scenarios = values
            .Select(value => value.ScenarioId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        int[] seeds = values
            .Where(value => value.GenerationSeed is not null)
            .Select(value => value.GenerationSeed!.Value)
            .Distinct()
            .Order()
            .ToArray();
        var limitations = new List<string>
        {
            "汇总只描述本批固定场景、种子和重复运行；不能证明普通适用性或算法优越。",
        };
        if (values.Length == 1)
        {
            limitations.Add("仅有一次成对观测，禁止据此作出策略选择。");
        }

        if (scenarios.Length == 1)
        {
            limitations.Add("仅覆盖一个场景，结论不得外推到其他地图结构。");
        }

        if (seeds.Length == 1)
        {
            limitations.Add("仅覆盖一个种子，无法区分随机波动与策略差异。");
        }

        if (improved > 0 && regressed > 0)
        {
            limitations.Add("结果同时包含完成数改善与回退，不得只报告平均值。");
        }

        if (cycleP95Improved > 0 && cycleP95Regressed > 0)
        {
            limitations.Add("P95 周期同时包含改善与回退，尾部延迟结论存在反例。");
        }

        if (failedTaskRegressed > 0
            || waitingRegressed > 0
            || deadlockRecoveryRegressed > 0
            || executionFailureRegressed > 0)
        {
            limitations.Add("批次包含失败、等待、死锁恢复或执行失败的局部恶化，不得以总量改善替代反例。");
        }

        return ExperimentComparisonCollections.Snapshot(
            new ExperimentComparisonSummary(
                ExperimentComparisonEvaluator.FormatVersion,
                values.Length == 1
                    ? ExperimentComparisonScope.SingleObservation
                    : ExperimentComparisonScope.MultipleObservations,
                ComparisonCount: values.Length,
                IncomparableCount: 0,
                ImprovedCount: improved,
                RegressedCount: regressed,
                TiedCount: tied,
                CycleP95ImprovedCount: cycleP95Improved,
                CycleP95RegressedCount: cycleP95Regressed,
                CycleP95TiedCount: cycleP95Tied,
                CycleP95SampleCount: cycleP95Samples,
                FailedTaskRegressedCount: failedTaskRegressed,
                WaitingRegressedCount: waitingRegressed,
                DeadlockRecoveryRegressedCount: deadlockRecoveryRegressed,
                ExecutionFailureRegressedCount: executionFailureRegressed,
                BaselineTotals: baselineTotals,
                VariantTotals: variantTotals,
                ScenarioIds: scenarios,
                Seeds: seeds,
                HasMixedCompletionOutcomes: improved > 0 && regressed > 0,
                HasCompletionRegressions: regressed > 0,
                HasP95Regressions: cycleP95Regressed > 0,
                HasLocalRegressions:
                    failedTaskRegressed > 0
                    || waitingRegressed > 0
                    || deadlockRecoveryRegressed > 0
                    || executionFailureRegressed > 0,
                HasRegressionEvidence:
                    regressed > 0
                    || cycleP95Regressed > 0
                    || failedTaskRegressed > 0
                    || waitingRegressed > 0
                    || deadlockRecoveryRegressed > 0
                    || executionFailureRegressed > 0,
                CanSupportDecision: false,
                Limitations: limitations.ToArray()));
    }

    private static ExperimentComparisonAggregateMetrics AggregateMetrics(
        IEnumerable<ExperimentComparisonReport> reports,
        bool baseline)
    {
        ExperimentComparisonOutcomeMetrics[] values = reports
            .Select(report => baseline
                ? report.BaselineMetrics
                : report.VariantMetrics)
            .Select(metrics => metrics
                ?? throw new InvalidOperationException(
                    "可比批次包含缺少运行指标的报告。"))
            .ToArray();
        long completedTasks = 0;
        long failedTasks = 0;
        long cancelledTasks = 0;
        long taskPreemptions = 0;
        long waitingRobotTicks = 0;
        double distanceMeters = 0.0;
        double turnDegrees = 0.0;
        long deadlockRecoveries = 0;
        long pathPlanningCount = 0;
        long executionFailures = 0;
        double simulatedSeconds = 0.0;
        foreach (ExperimentComparisonOutcomeMetrics value in values)
        {
            completedTasks = SaturatingAdd(
                completedTasks,
                value.CompletedTasks);
            failedTasks = SaturatingAdd(
                failedTasks,
                value.FailedTasks);
            cancelledTasks = SaturatingAdd(
                cancelledTasks,
                value.CancelledTasks);
            taskPreemptions = SaturatingAdd(
                taskPreemptions,
                value.TaskPreemptions);
            waitingRobotTicks = SaturatingAdd(
                waitingRobotTicks,
                value.WaitingRobotTicks);
            distanceMeters = SaturatingAdd(
                distanceMeters,
                value.DistanceMeters);
            turnDegrees = SaturatingAdd(
                turnDegrees,
                value.TurnDegrees);
            deadlockRecoveries = SaturatingAdd(
                deadlockRecoveries,
                value.DeadlockRecoveries);
            pathPlanningCount = SaturatingAdd(
                pathPlanningCount,
                value.PathPlanningCount);
            executionFailures = SaturatingAdd(
                executionFailures,
                value.ExecutionFailures);
            simulatedSeconds = SaturatingAdd(
                simulatedSeconds,
                value.SimulatedSeconds);
        }

        return new ExperimentComparisonAggregateMetrics(
            completedTasks,
            failedTasks,
            cancelledTasks,
            taskPreemptions,
            waitingRobotTicks,
            distanceMeters,
            turnDegrees,
            deadlockRecoveries,
            pathPlanningCount,
            executionFailures,
            simulatedSeconds);
    }

    private static long SaturatingAdd(long left, long right)
    {
        if (left < 0 || right < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(right),
                "批次聚合计数不能为负。");
        }

        return left > long.MaxValue - right
            ? long.MaxValue
            : left + right;
    }

    private static double SaturatingAdd(double left, double right)
    {
        if (!double.IsFinite(left) ||
            left < 0.0 ||
            !double.IsFinite(right) ||
            right < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(right),
                "批次聚合数值必须非负有限。");
        }

        return left > double.MaxValue - right
            ? double.MaxValue
            : left + right;
    }

    private static ExperimentComparisonAggregateMetrics EmptyAggregateMetrics() =>
        new(
            CompletedTasks: 0,
            FailedTasks: 0,
            CancelledTasks: 0,
            TaskPreemptions: 0,
            WaitingRobotTicks: 0,
            DistanceMeters: 0.0,
            TurnDegrees: 0.0,
            DeadlockRecoveries: 0,
            PathPlanningCount: 0,
            ExecutionFailures: 0,
            SimulatedSeconds: 0.0);
}

/// <summary>比较结果的 JSON 表示，供人工复核或外部实验分析读取。</summary>
public static class ExperimentComparisonExporter
{
    public const string DocumentVersion = "rcs-experiment-comparison-document-v1";

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static string Serialize(ExperimentComparisonReport report)
    {
        ArgumentNullException.ThrowIfNull(report);
        return JsonSerializer.Serialize(report, Options);
    }

    public static string Serialize(ExperimentComparisonSummary summary)
    {
        ArgumentNullException.ThrowIfNull(summary);
        return JsonSerializer.Serialize(summary, Options);
    }

    public static string Serialize(
        ExperimentComparisonReport report,
        ExperimentComparisonSummary summary)
    {
        ArgumentNullException.ThrowIfNull(report);
        return Serialize(new[] { report }, summary);
    }

    public static string Serialize(
        IReadOnlyList<ExperimentComparisonReport> reports,
        ExperimentComparisonSummary summary)
    {
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(summary);
        if (reports.Count == 0)
        {
            throw new ArgumentException("比较结果文档至少需要一个报告。", nameof(reports));
        }

        ExperimentComparisonExportDocument document =
            ExperimentComparisonCollections.Snapshot(
                new ExperimentComparisonExportDocument(
                    DocumentVersion,
                    DateTimeOffset.UtcNow,
                    typeof(ExperimentComparisonExporter)
                        .Assembly
                        .GetName()
                        .Version?
                        .ToString()
                        ?? "unknown",
                    reports.ToArray(),
                    summary));
        ExperimentComparisonDocumentReader.ValidateCollectionBudgets(document);
        string json = JsonSerializer.Serialize(document, Options);
        _ = ExperimentComparisonDocumentReader.Read(json);
        return json;
    }
}
