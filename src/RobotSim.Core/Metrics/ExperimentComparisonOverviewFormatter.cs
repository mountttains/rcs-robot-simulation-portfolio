using System.Globalization;
using System.Text;

namespace RobotSim.Core.Metrics;

/// <summary>
/// 将一批已校验的成对比较按实验、ADR 范围和候选对聚合为只读总览。
/// </summary>
/// <remarks>
/// 总览只展示逐对观测的汇总，不读取 ADR 状态，也不判断“当前默认”或算法优劣。
/// 任一候选组包含不可比报告时，该组不输出聚合指标。
/// </remarks>
public static class ExperimentComparisonOverviewFormatter
{
    public static string Format(
        IReadOnlyList<ExperimentComparisonReport> reports)
    {
        ArgumentNullException.ThrowIfNull(reports);
        if (reports.Count == 0)
        {
            throw new ArgumentException(
                "候选对比总览至少需要一条比较报告。",
                nameof(reports));
        }

        if (reports.Any(report => report is null))
        {
            throw new ArgumentException(
                "候选对比总览不能包含 null 报告。",
                nameof(reports));
        }

        CandidateGroup[] groups = reports
            .GroupBy(CreateGroupKey)
            .Select(group => Summarize(group.Key, group.ToArray()))
            .OrderBy(group => group.MapFamilyName, StringComparer.Ordinal)
            .ThenBy(group => group.BaselineMapVariantNumber)
            .ThenBy(group => group.VariantMapVariantNumber)
            .ThenBy(group => group.ExperimentId, StringComparer.Ordinal)
            .ThenBy(group => group.ComparisonGroupId, StringComparer.Ordinal)
            .ThenBy(group => group.BaselineCandidateId, StringComparer.Ordinal)
            .ThenBy(group => group.VariantCandidateId, StringComparer.Ordinal)
            .ToArray();

        var text = new StringBuilder();
        text.AppendLine("算法/策略候选对比总览");
        text.AppendLine(
            $"比较报告：{reports.Count} · 候选组：{groups.Length} · " +
            $"逐对索引在详细比较结果中查看");
        text.AppendLine(
            "指标口径：差值均为“候选 - 基线”；等待、里程和规划次数的负值表示下降。");
        text.AppendLine(
            "分组口径：实验编号、关联 ADR 和比较组至少一项不同即分开，不跨实验合并。");
        text.AppendLine();
        foreach (IGrouping<string, CandidateGroup> mapGroup in
                 groups.GroupBy(
                     group => group.MapFamilyName,
                     StringComparer.Ordinal))
        {
            text.AppendLine(
                $"地图族：{mapGroup.Key} · {mapGroup.Count()} 个候选组");
            text.AppendLine(
                "  基线版本 | 候选版本 | 实验 | 比较组 | 候选对 | ADR | " +
                "覆盖 | 改善/回退/持平 | Δ完成 | Δ等待 | Δ里程(m) | " +
                "Δ规划 | Δ规划耗时(ms) | 候选证据边界");
            foreach (CandidateGroup group in mapGroup)
            {
                text.AppendLine("  " + FormatGroup(group));
            }

            text.AppendLine();
        }

        text.AppendLine(
            "边界：版本差异用于地图设计比较时，地图几何与指纹仍须一致；" +
            "本总览不自动判定算法优越或当前默认；" +
            "需结合 ADR 状态、逐对反例、场景覆盖和人工评审。");
        return text.ToString().TrimEnd();
    }

    private static CandidateGroup Summarize(
        CandidateGroupKey key,
        IReadOnlyList<ExperimentComparisonReport> reports)
    {
        int incomparableCount = reports.Count(report =>
            report.Status != ExperimentComparisonStatus.Comparable);
        string[] evidenceStatuses = reports
            .Select(report => report.VariantAssessment?.EvidenceStatus)
            .Where(status => status is not null)
            .Select(status => FormatEvidenceStatus(status!.Value))
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] scenarios = reports
            .Select(report => report.ScenarioId)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        int[] seeds = reports
            .Where(report => report.GenerationSeed is not null)
            .Select(report => report.GenerationSeed!.Value)
            .Distinct()
            .Order()
            .ToArray();

        if (incomparableCount > 0)
        {
            return new CandidateGroup(
                key,
                reports.Count,
                incomparableCount,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                scenarios.Length,
                seeds.Length,
                FormatEvidenceBoundary(evidenceStatuses));
        }

        int improved = reports.Count(report =>
            report.CompletionDirection ==
            ExperimentCompletionDirection.Improved);
        int regressed = reports.Count(report =>
            report.CompletionDirection ==
            ExperimentCompletionDirection.Regressed);
        int tied = reports.Count(report =>
            report.CompletionDirection ==
            ExperimentCompletionDirection.Unchanged);

        return new CandidateGroup(
            key,
            reports.Count,
            0,
            improved,
            regressed,
            tied,
            reports.Average(report =>
                (double)report.VariantCompletedTasks!.Value -
                report.BaselineCompletedTasks!.Value),
            reports.Average(report =>
                (double)report.VariantMetrics!.WaitingRobotTicks -
                report.BaselineMetrics!.WaitingRobotTicks),
            reports.Average(report =>
                report.VariantMetrics!.DistanceMeters -
                report.BaselineMetrics!.DistanceMeters),
            reports.Average(report =>
                (double)report.VariantMetrics!.PathPlanningCount -
                report.BaselineMetrics!.PathPlanningCount),
            AveragePlanningMillisecondsDelta(reports),
            scenarios.Length,
            seeds.Length,
            FormatEvidenceBoundary(evidenceStatuses));
    }

    private static string FormatGroup(CandidateGroup group)
    {
        string outcome = group.IncomparableCount > 0
            ? $"不可比 {group.IncomparableCount}/{group.ReportCount}"
            : $"{group.Improved}/{group.Regressed}/{group.Tied}";
        string coverage =
            $"{group.ScenarioCount} 场景/{group.SeedCount} 种子";
        return string.Join(
            " | ",
            group.BaselineMapVariantLabel,
            group.VariantMapVariantLabel,
            group.ExperimentId,
            group.ComparisonGroupId,
            $"{group.BaselineCandidateId} → {group.VariantCandidateId}",
            group.LinkedAdrIds,
            coverage,
            outcome,
            FormatSigned(group.AverageCompletedDelta),
            FormatSigned(group.AverageWaitingTicksDelta),
            FormatSigned(group.AverageDistanceMetersDelta, decimals: 3),
            FormatSigned(group.AveragePlanningCountDelta),
            FormatSigned(group.AveragePlanningMillisecondsDelta),
            group.EvidenceBoundary);
    }

    private static double? AveragePlanningMillisecondsDelta(
        IReadOnlyList<ExperimentComparisonReport> reports)
    {
        if (reports.Any(report =>
                report.BaselineMetrics?.TotalPathPlanningMilliseconds is null
                || report.VariantMetrics?.TotalPathPlanningMilliseconds
                    is null))
        {
            return null;
        }

        return reports.Average(report =>
            report.VariantMetrics!.TotalPathPlanningMilliseconds!.Value -
            report.BaselineMetrics!.TotalPathPlanningMilliseconds!.Value);
    }

    private static CandidateGroupKey CreateGroupKey(
        ExperimentComparisonReport report)
    {
        string comparisonGroupId =
            report.BaselineComparison?.ComparisonGroupId
            ?? report.VariantComparison?.ComparisonGroupId
            ?? "未提供比较组";
        string baselineCandidateId =
            report.BaselineComparison?.CandidateId
            ?? DescribeUnlabelledCandidate(report, baseline: true);
        string variantCandidateId =
            report.VariantComparison?.CandidateId
            ?? DescribeUnlabelledCandidate(report, baseline: false);
        string mapFamilyName =
            report.BaselineMapFamilyName
            ?? report.VariantMapFamilyName
            ?? report.ScenarioName;
        string baselineMapVariantLabel =
            report.BaselineMapVariantLabel
            ?? report.ScenarioName;
        string variantMapVariantLabel =
            report.VariantMapVariantLabel
            ?? report.VariantScenarioName
            ?? "未标注";
        return new CandidateGroupKey(
            mapFamilyName,
            baselineMapVariantLabel,
            report.BaselineMapVariantNumber ?? 0,
            variantMapVariantLabel,
            report.VariantMapVariantNumber ?? int.MaxValue,
            report.ExperimentId,
            string.Join(", ", report.LinkedAdrIds),
            comparisonGroupId,
            baselineCandidateId,
            variantCandidateId);
    }

    private static string DescribeUnlabelledCandidate(
        ExperimentComparisonReport report,
        bool baseline)
    {
        string[] differences = report.ConfigurationDifferences
            .Select(difference =>
                $"{difference.Field}=" +
                (baseline ? difference.Baseline : difference.Variant))
            .ToArray();
        return differences.Length == 0
            ? baseline
                ? "未标注基线"
                : "未标注候选"
            : string.Join(";", differences);
    }

    private static string FormatEvidenceBoundary(
        IReadOnlyList<string> evidenceStatuses) =>
        evidenceStatuses.Count == 0
            ? "未提供"
            : string.Join("/", evidenceStatuses);

    private static string FormatEvidenceStatus(
        ExperimentEvidenceStatus status) =>
        status switch
        {
            ExperimentEvidenceStatus.Undetermined => "待判定",
            ExperimentEvidenceStatus.Insufficient => "证据不足",
            ExperimentEvidenceStatus.Conditional => "有条件支持",
            ExperimentEvidenceStatus.SupportsAdr => "人工判定可支持 ADR",
            _ => status.ToString(),
        };

    private static string FormatSigned(
        double? value,
        int decimals = 3)
    {
        if (value is null)
        {
            return "—";
        }

        string formatted = value.Value.ToString(
            $"F{decimals}",
            CultureInfo.InvariantCulture);
        return value.Value > 0.0 ? $"+{formatted}" : formatted;
    }

    private readonly record struct CandidateGroupKey(
        string MapFamilyName,
        string BaselineMapVariantLabel,
        int BaselineMapVariantNumber,
        string VariantMapVariantLabel,
        int VariantMapVariantNumber,
        string ExperimentId,
        string LinkedAdrIds,
        string ComparisonGroupId,
        string BaselineCandidateId,
        string VariantCandidateId);

    private sealed record CandidateGroup(
        CandidateGroupKey Key,
        int ReportCount,
        int IncomparableCount,
        int? Improved,
        int? Regressed,
        int? Tied,
        double? AverageCompletedDelta,
        double? AverageWaitingTicksDelta,
        double? AverageDistanceMetersDelta,
        double? AveragePlanningCountDelta,
        double? AveragePlanningMillisecondsDelta,
        int ScenarioCount,
        int SeedCount,
        string EvidenceBoundary)
    {
        public string MapFamilyName => Key.MapFamilyName;

        public string BaselineMapVariantLabel => Key.BaselineMapVariantLabel;

        public int BaselineMapVariantNumber => Key.BaselineMapVariantNumber;

        public string VariantMapVariantLabel => Key.VariantMapVariantLabel;

        public int VariantMapVariantNumber => Key.VariantMapVariantNumber;

        public string ExperimentId => Key.ExperimentId;

        public string LinkedAdrIds => Key.LinkedAdrIds;

        public string ComparisonGroupId => Key.ComparisonGroupId;

        public string BaselineCandidateId => Key.BaselineCandidateId;

        public string VariantCandidateId => Key.VariantCandidateId;
    }
}
