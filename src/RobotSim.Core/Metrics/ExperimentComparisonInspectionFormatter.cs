using System.Globalization;
using System.Text;
using RobotSim.Core.Dispatch;

namespace RobotSim.Core.Metrics;

/// <summary>把实验比较结果格式化为只读诊断文本。</summary>
public static class ExperimentComparisonInspectionFormatter
{
    public static string Format(
        ExperimentComparisonReport report,
        ExperimentComparisonSummary? summary = null,
        IReadOnlyList<ExperimentComparisonReport>? batchReports = null)
    {
        ArgumentNullException.ThrowIfNull(report);

        var text = new StringBuilder();
        text.AppendLine($"实验比较：{report.ExperimentId} · {FormatStatus(report.Status)}");
        text.AppendLine($"关联 ADR：{FormatIds(report.LinkedAdrIds)}");
        text.AppendLine(
            $"比较身份：基线 {FormatComparison(report.BaselineComparison)} · " +
            $"候选 {FormatComparison(report.VariantComparison)}");
        text.AppendLine(
            $"来源实验格式：基线 " +
            FormatExperimentFormatVersion(
                report.BaselineExperimentFormatVersion) +
            " · 候选 " +
            FormatExperimentFormatVersion(
                report.VariantExperimentFormatVersion));
        text.AppendLine(
            $"基线结论边界：{FormatAssessment(report.BaselineAssessment)}");
        text.AppendLine(
            $"候选结论边界：{FormatAssessment(report.VariantAssessment)}");
        text.AppendLine(
            $"场景：{report.ScenarioName} ({report.ScenarioId}) · " +
            $"seed {report.GenerationSeed?.ToString(CultureInfo.InvariantCulture) ?? "缺失"} · " +
            $"{report.RobotCount} 车 · {report.TaskCount} 个输入任务");
        text.AppendLine(
            $"地图族/版本：{FormatMapVariant(
                report.BaselineMapFamilyName,
                report.BaselineMapVariantLabel,
                report.ScenarioName)} → " +
            $"{FormatMapVariant(
                report.VariantMapFamilyName,
                report.VariantMapVariantLabel,
                report.VariantScenarioName ?? report.ScenarioName)}");
        text.AppendLine(
            $"地图：{report.Map.Rows}×{report.Map.Columns} · " +
            $"障碍 {report.Map.ObstacleCount} · " +
            $"可通行 {report.Map.WalkableCellCount} · " +
            $"站点 {report.Map.StationCount} · 区域 {report.Map.ZoneCount}");
        text.AppendLine(
            $"地图指纹：{report.MapFingerprintAlgorithm} " +
            $"{report.MapFingerprint}");
        text.AppendLine();
        text.AppendLine("TASK 策略");
        AppendTaskPolicies(text, "基线", report.BaselineTaskPolicies);
        AppendTaskPolicies(text, "候选", report.VariantTaskPolicies);
        text.AppendLine();

        if (report.CompletionDirection is { } direction)
        {
            text.AppendLine(
                $"完成任务数：{report.BaselineCompletedTasks} → " +
                $"{report.VariantCompletedTasks} · " +
                $"变化 {FormatDelta(report.DeltaCompletedTasks)} · " +
                $"{FormatDirection(direction)}");
        }
        else
        {
            text.AppendLine("完成任务数：不可比较");
        }

        if (report.BaselineMetrics is { } baselineMetrics
            && report.VariantMetrics is { } variantMetrics)
        {
            text.AppendLine();
            text.AppendLine("运行指标");
            AppendOutcomeMetrics(text, "基线", baselineMetrics);
            AppendOutcomeMetrics(text, "候选", variantMetrics);
        }

        AppendDifferences(text, "决策配置差异", report.ConfigurationDifferences);
        AppendDifferences(text, "阻断差异", report.BlockingDifferences);

        if (summary is not null)
        {
            text.AppendLine();
            text.AppendLine("批次观测");
            text.AppendLine($"批次状态：{FormatScope(summary.Scope)}");
            text.AppendLine(
                $"对照组：{summary.ComparisonCount} · " +
                $"不可比 {summary.IncomparableCount} · " +
                $"改善 {summary.ImprovedCount} · " +
                $"回退 {summary.RegressedCount} · " +
                $"持平 {summary.TiedCount}");
            text.AppendLine(
                $"P95 周期：改善 {summary.CycleP95ImprovedCount} · " +
                $"回退 {summary.CycleP95RegressedCount} · " +
                $"持平 {summary.CycleP95TiedCount} · " +
                $"有效样本 {summary.CycleP95SampleCount}");
            text.AppendLine(
                $"局部恶化反例：失败任务 {summary.FailedTaskRegressedCount} · " +
                $"等待 {summary.WaitingRegressedCount} · " +
                $"死锁恢复 {summary.DeadlockRecoveryRegressedCount} · " +
                $"执行失败 {summary.ExecutionFailureRegressedCount}");
            text.AppendLine(
                $"回退证据：完成 {FormatFlag(summary.HasCompletionRegressions)} · " +
                $"P95 {FormatFlag(summary.HasP95Regressions)} · " +
                $"局部 {FormatFlag(summary.HasLocalRegressions)} · " +
                $"综合 {FormatFlag(summary.HasRegressionEvidence)}");
            text.AppendLine(
                $"基线总量：完成 {summary.BaselineTotals.CompletedTasks} · " +
                $"失败 {summary.BaselineTotals.FailedTasks} · " +
                $"取消 {summary.BaselineTotals.CancelledTasks} · " +
                $"等待 {summary.BaselineTotals.WaitingRobotTicks} · " +
                $"恢复 {summary.BaselineTotals.DeadlockRecoveries} · " +
                $"规划 {summary.BaselineTotals.PathPlanningCount} · " +
                $"执行失败 {summary.BaselineTotals.ExecutionFailures}");
            text.AppendLine(
                $"候选总量：完成 {summary.VariantTotals.CompletedTasks} · " +
                $"失败 {summary.VariantTotals.FailedTasks} · " +
                $"取消 {summary.VariantTotals.CancelledTasks} · " +
                $"等待 {summary.VariantTotals.WaitingRobotTicks} · " +
                $"恢复 {summary.VariantTotals.DeadlockRecoveries} · " +
                $"规划 {summary.VariantTotals.PathPlanningCount} · " +
                $"执行失败 {summary.VariantTotals.ExecutionFailures}");
            text.AppendLine(
                $"覆盖场景：{summary.ScenarioIds.Count} · " +
                $"覆盖种子：{string.Join(
                    ", ",
                    summary.Seeds.Select(seed =>
                        seed.ToString(CultureInfo.InvariantCulture)))}");

            if (batchReports is not null && batchReports.Count > 0)
            {
                text.AppendLine();
                text.AppendLine($"逐对索引：{batchReports.Count}");
                for (int index = 0; index < batchReports.Count; index++)
                {
                    ExperimentComparisonReport item = batchReports[index];
                    text.AppendLine(
                        $"[{index + 1}] " +
                        $"{FormatMapVariant(
                            item.BaselineMapFamilyName,
                            item.BaselineMapVariantLabel,
                            item.ScenarioName)} → " +
                        $"{FormatMapVariant(
                            item.VariantMapFamilyName,
                            item.VariantMapVariantLabel,
                            item.VariantScenarioName ?? item.ScenarioName)} · " +
                        $"{item.VariantScenarioId ?? item.ScenarioId} · " +
                        $"seed {item.GenerationSeed?.ToString(CultureInfo.InvariantCulture) ?? "缺失"} · " +
                        $"{FormatShortComparison(item.BaselineComparison)} → " +
                        $"{FormatShortComparison(item.VariantComparison)} · " +
                        $"{FormatResult(item)}" +
                        FormatBlockingSuffix(item));
                }
            }
        }

        text.AppendLine();
        text.AppendLine("局限");
        foreach (string limitation in report.Limitations)
        {
            text.AppendLine($"- {limitation}");
        }

        if (summary is not null)
        {
            foreach (string limitation in summary.Limitations)
            {
                text.AppendLine($"- {limitation}");
            }
        }

        text.AppendLine();
        text.AppendLine("决策状态：不可据此自动支持 ADR 选型；需保留反例并完成多场景、多种子评审。");
        return text.ToString().TrimEnd();
    }

    private static void AppendTaskPolicies(
        StringBuilder text,
        string side,
        TaskPolicyProfile policies)
    {
        text.AppendLine(
            $"{side}：分配 {policies.AssignmentPolicy} · " +
            $"回流 {policies.ReturnPolicy}");
        text.AppendLine(
            $"{side}：优先级 {policies.PriorityPolicy} · " +
            $"抢占 {policies.PreemptionPolicy} · " +
            $"失败处置 {policies.ExecutionFailurePolicy}");
    }

    private static void AppendOutcomeMetrics(
        StringBuilder text,
        string side,
        ExperimentComparisonOutcomeMetrics metrics)
    {
        text.AppendLine(
            $"{side}：完成 {metrics.CompletedTasks} · " +
            $"失败 {metrics.FailedTasks} · 取消 {metrics.CancelledTasks} · " +
            $"抢占 {metrics.TaskPreemptions}");
        text.AppendLine(
            $"{side}：平均周期 {FormatSeconds(metrics.AverageCycleSeconds)} · " +
            $"P50 {FormatSeconds(metrics.CycleP50Seconds)} · " +
            $"P95 {FormatSeconds(metrics.CycleP95Seconds)}");
        text.AppendLine(
            $"{side}：等待 {metrics.WaitingRobotTicks} 车·tick · " +
            $"里程 {metrics.DistanceMeters:0.###} m · " +
            $"转向 {metrics.TurnDegrees:0.###}°");
        text.AppendLine(
            $"{side}：死锁恢复 {metrics.DeadlockRecoveries} · " +
            $"规划 {metrics.PathPlanningCount} · " +
            $"规划耗时 " +
            $"{FormatMilliseconds(metrics.TotalPathPlanningMilliseconds)} · " +
            $"执行失败 {metrics.ExecutionFailures} · " +
            $"tick {metrics.TickCount} · " +
            $"仿真 {metrics.SimulatedSeconds:0.###} s");
    }

    private static void AppendDifferences(
        StringBuilder text,
        string title,
        IReadOnlyList<ExperimentComparisonDifference> differences)
    {
        text.AppendLine();
        text.AppendLine($"{title}：{differences.Count}");
        foreach (ExperimentComparisonDifference difference in differences)
        {
            text.AppendLine(
                $"- {difference.Field}：{difference.Baseline} → {difference.Variant}");
        }
    }

    private static string FormatStatus(ExperimentComparisonStatus status) =>
        status switch
        {
            ExperimentComparisonStatus.Comparable => "固定上下文可比",
            ExperimentComparisonStatus.Incompatible => "固定上下文不可比",
            _ => status.ToString(),
        };

    private static string FormatDirection(ExperimentCompletionDirection direction) =>
        direction switch
        {
            ExperimentCompletionDirection.Improved => "改善",
            ExperimentCompletionDirection.Regressed => "回退",
            ExperimentCompletionDirection.Unchanged => "持平",
            _ => direction.ToString(),
        };

    private static string FormatScope(ExperimentComparisonScope scope) =>
        scope switch
        {
            ExperimentComparisonScope.SingleObservation => "单次观测",
            ExperimentComparisonScope.MultipleObservations => "多次观测",
            ExperimentComparisonScope.Incomparable => "不可比",
            _ => scope.ToString(),
        };

    private static string FormatExperimentFormatVersion(string? version) =>
        version ?? "未知（旧报告）";

    private static string FormatMapVariant(
        string? familyName,
        string? variantLabel,
        string fallback) =>
        string.IsNullOrWhiteSpace(familyName)
            || string.IsNullOrWhiteSpace(variantLabel)
                ? fallback
                : $"{familyName} / {variantLabel}";

    private static string FormatDelta(int? delta) =>
        delta switch
        {
            null => "—",
            > 0 => $"+{delta.Value.ToString(CultureInfo.InvariantCulture)}",
            _ => delta.Value.ToString(CultureInfo.InvariantCulture),
        };

    private static string FormatIds(IReadOnlyList<string> values) =>
        values.Count == 0 ? "无" : string.Join(", ", values);

    private static string FormatComparison(
        ExperimentComparisonMetadata? comparison) =>
        comparison is null
            ? "未提供"
            : $"{comparison.ComparisonGroupId}/{comparison.CandidateId}/" +
              $"{FormatRole(comparison.Role)}/#{comparison.RepetitionIndex}";

    private static string FormatAssessment(ExperimentAssessment? assessment)
    {
        if (assessment is null)
        {
            return "未提供";
        }

        string note = assessment.DecisionNote is { } decisionNote
            ? $" · 说明 {decisionNote}"
            : string.Empty;
        return $"{assessment.Scope} · {FormatEvidenceStatus(assessment.EvidenceStatus)} · " +
            $"局限 {string.Join("；", assessment.Limitations)}{note}";
    }

    private static string FormatRole(ExperimentRunRole role) =>
        role switch
        {
            ExperimentRunRole.Baseline => "基线",
            ExperimentRunRole.Variant => "候选",
            _ => role.ToString(),
        };

    private static string FormatEvidenceStatus(ExperimentEvidenceStatus status) =>
        status switch
        {
            ExperimentEvidenceStatus.Undetermined => "待判定",
            ExperimentEvidenceStatus.Insufficient => "证据不足",
            ExperimentEvidenceStatus.Conditional => "有条件支持",
            ExperimentEvidenceStatus.SupportsAdr => "人工判定可支持 ADR",
            _ => status.ToString(),
        };

    private static string FormatShortComparison(
        ExperimentComparisonMetadata? comparison) =>
        comparison is null
            ? "未提供身份"
            : comparison.CandidateId;

    private static string FormatResult(ExperimentComparisonReport report)
    {
        if (report.Status == ExperimentComparisonStatus.Incompatible)
        {
            return "不可比";
        }

        return report.CompletionDirection switch
        {
            ExperimentCompletionDirection.Improved => "改善",
            ExperimentCompletionDirection.Regressed => "回退",
            ExperimentCompletionDirection.Unchanged => "持平",
            _ => "未判定",
        };
    }

    private static string FormatSeconds(double? value) =>
        value is { } seconds
            ? $"{seconds.ToString("0.###", CultureInfo.InvariantCulture)} s"
            : "—";

    private static string FormatMilliseconds(double? value) =>
        value is { } milliseconds
            ? $"{milliseconds.ToString("0.###", CultureInfo.InvariantCulture)} ms"
            : "—";

    private static string FormatFlag(bool value) => value ? "存在" : "无";

    private static string FormatBlockingSuffix(
        ExperimentComparisonReport report)
    {
        if (report.BlockingDifferences.Count == 0)
        {
            return string.Empty;
        }

        return " [" +
            string.Join(
                ", ",
                report.BlockingDifferences.Select(difference => difference.Field)) +
            "]";
    }
}
