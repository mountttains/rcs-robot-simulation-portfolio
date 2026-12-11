using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Metrics;

namespace RobotSim.Core.Persistence;

/// <summary>回读并校验派生实验比较结果。</summary>
public static class ExperimentComparisonDocumentReader
{
    private const int MaxIdentifierCharacters = 128;
    private const int MaxMessageCharacters = 4_096;

    public const int MaxDocumentBytes = 16 * 1024 * 1024;
    public const int MaxReports = 10_000;
    public const int MaxDifferencesPerReport = 1_024;
    public const int MaxLimitationsPerReport = 1_000;
    public const int MaxLinkedAdrIds = 64;
    private const int MaxCollectionElements = 500_000;

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static ExperimentComparisonExportDocument Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"比较结果超过 {MaxDocumentBytes} 字节上限。");
        }

        ExperimentComparisonExportDocument? document;
        try
        {
            using JsonDocument shapeDocument = JsonDocument.Parse(json);
            ValidateJsonCollectionBudgets(shapeDocument.RootElement);
            document = JsonSerializer.Deserialize<ExperimentComparisonExportDocument>(
                json,
                Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("实验比较结果不是有效的 JSON。", ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("实验比较结果包含无效字段。", ex);
        }

        if (document is null
            || document.Summary is null
            || document.Reports is null
            || document.Reports.Count == 0
            || document.Summary.ScenarioIds is null
            || document.Summary.Seeds is null
            || document.Summary.Limitations is null
            || document.Summary.BaselineTotals is null
            || document.Summary.VariantTotals is null
            || document.Summary.ScenarioIds.Any(string.IsNullOrWhiteSpace)
            || document.Summary.Limitations.Any(string.IsNullOrWhiteSpace))
        {
            throw new InvalidDataException("实验比较结果缺少报告、汇总或集合字段。");
        }

        if (!string.Equals(
                document.DocumentVersion,
                ExperimentComparisonExporter.DocumentVersion,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"不支持的比较结果格式 {document.DocumentVersion}；" +
                $"期望 {ExperimentComparisonExporter.DocumentVersion}。");
        }

        if (document.GeneratedAtUtc == default
            || string.IsNullOrWhiteSpace(document.GeneratorVersion))
        {
            throw new InvalidDataException(
                "比较结果缺少生成时间或生成器版本。");
        }

        if (document.Reports.Count > MaxReports)
        {
            throw new InvalidDataException("比较结果报告数量超过上限。");
        }

        RequireIdentifier(
            document.GeneratorVersion,
            "generatorVersion");
        foreach (string scenarioId in document.Summary.ScenarioIds)
        {
            RequireIdentifier(
                scenarioId,
                "summary.scenarioIds[]");
        }

        foreach (string limitation in document.Summary.Limitations)
        {
            RequireMessage(
                limitation,
                "summary.limitations[]");
        }

        if (!string.Equals(
                document.Summary.FormatVersion,
                ExperimentComparisonEvaluator.FormatVersion,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException("批次汇总的格式版本不受支持。");
        }

        if (!Enum.IsDefined(document.Summary.Scope))
        {
            throw new InvalidDataException(
                "批次汇总包含未定义的比较范围。");
        }

        var reportSignatures = new HashSet<string>(StringComparer.Ordinal);
        var comparisonIdentities =
            new HashSet<string>(StringComparer.Ordinal);
        foreach (ExperimentComparisonReport report in document.Reports)
        {
            if (report is null
                || report.LinkedAdrIds is null
                || report.Map is null
                || report.BaselineTaskPolicies is null
                || report.VariantTaskPolicies is null
                || report.BaselineAssessment is not null
                    && report.BaselineAssessment.Limitations is null
                || report.VariantAssessment is not null
                    && report.VariantAssessment.Limitations is null
                || report.ConfigurationDifferences is null
                || report.BlockingDifferences is null
                || report.Limitations is null
                || report.LinkedAdrIds.Any(string.IsNullOrWhiteSpace)
                || report.ConfigurationDifferences.Any(
                    difference =>
                        difference is null
                        || string.IsNullOrWhiteSpace(difference.Field)
                        || difference.Baseline is null
                        || difference.Variant is null)
                || report.BlockingDifferences.Any(
                    difference =>
                        difference is null
                        || string.IsNullOrWhiteSpace(difference.Field)
                        || difference.Baseline is null
                        || difference.Variant is null)
                || report.Limitations.Any(string.IsNullOrWhiteSpace)
                || report.BaselineAssessment?.Limitations.Any(
                    string.IsNullOrWhiteSpace) == true
                || report.VariantAssessment?.Limitations.Any(
                    string.IsNullOrWhiteSpace) == true)
            {
                throw new InvalidDataException("比较结果包含不完整的报告。");
            }

            if (report.LinkedAdrIds.Count > MaxLinkedAdrIds
                || report.ConfigurationDifferences.Count
                    > MaxDifferencesPerReport
                || report.BlockingDifferences.Count > MaxDifferencesPerReport
                || report.Limitations.Count > MaxLimitationsPerReport
                || (report.BaselineAssessment?.Limitations.Count ?? 0)
                    > MaxLimitationsPerReport
                || (report.VariantAssessment?.Limitations.Count ?? 0)
                    > MaxLimitationsPerReport)
            {
                throw new InvalidDataException(
                    "比较报告中的 ID、差异或局限性数量超过上限。");
            }

            foreach (string adrId in report.LinkedAdrIds)
            {
                RequireIdentifier(
                    adrId,
                    $"reports[{report.ExperimentId}].linkedAdrIds[]");
            }

            ValidateDifferences(
                report.ConfigurationDifferences,
                $"reports[{report.ExperimentId}].configurationDifferences");
            ValidateDifferences(
                report.BlockingDifferences,
                $"reports[{report.ExperimentId}].blockingDifferences");
            foreach (string limitation in report.Limitations)
            {
                RequireMessage(
                    limitation,
                    $"reports[{report.ExperimentId}].limitations[]");
            }

            ValidateAssessment(
                report.BaselineAssessment,
                $"reports[{report.ExperimentId}].baselineAssessment");
            ValidateAssessment(
                report.VariantAssessment,
                $"reports[{report.ExperimentId}].variantAssessment");
            ValidateComparisonIdentity(report);

            if (!string.Equals(
                    report.FormatVersion,
                    ExperimentComparisonEvaluator.FormatVersion,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException("比较报告的格式版本不受支持。");
            }

            ValidateReportSemantics(report);

            if (report.CanSupportDecision)
            {
                throw new InvalidDataException(
                    "比较报告不得自动声明支持 ADR 决策。");
            }

            if (report.Status == ExperimentComparisonStatus.Comparable
                && (report.BaselineMetrics is null
                    || report.VariantMetrics is null))
            {
                throw new InvalidDataException(
                    "可比报告缺少双方运行指标。");
            }

            string signature =
                ExperimentComparisonExporter.Serialize(report);
            if (!reportSignatures.Add(signature))
            {
                throw new InvalidDataException(
                    "比较结果包含完全重复的逐对报告。");
            }

            if (ExperimentComparisonIdentity.TryCreate(
                    report,
                    out string identity) &&
                !comparisonIdentities.Add(identity))
            {
                throw new InvalidDataException(
                    "比较结果包含相同比较身份和固定上下文的重复逐对报告。");
            }
        }

        if (document.Summary.ComparisonCount < 1
            || document.Summary.IncomparableCount < 0
            || document.Summary.ImprovedCount < 0
            || document.Summary.RegressedCount < 0
            || document.Summary.TiedCount < 0
            || document.Summary.CycleP95ImprovedCount < 0
            || document.Summary.CycleP95RegressedCount < 0
            || document.Summary.CycleP95TiedCount < 0
            || document.Summary.CycleP95SampleCount < 0
            || document.Summary.FailedTaskRegressedCount < 0
            || document.Summary.WaitingRegressedCount < 0
            || document.Summary.DeadlockRecoveryRegressedCount < 0
            || document.Summary.ExecutionFailureRegressedCount < 0)
        {
            throw new InvalidDataException("批次对照数或结果计数不能为负。");
        }

        if (document.Summary.Scope == ExperimentComparisonScope.SingleObservation
            && (document.Summary.ComparisonCount != 1
                || document.Summary.IncomparableCount != 0))
        {
            throw new InvalidDataException("单次观测批次的对照数必须为 1。");
        }

        if (document.Summary.ComparisonCount != document.Reports.Count)
        {
            throw new InvalidDataException(
                "批次汇总的对照数与报告数组长度不一致。");
        }

        if (document.Summary.ScenarioIds.Count > document.Reports.Count
            || document.Summary.Seeds.Count > document.Reports.Count
            || document.Summary.Limitations.Count > MaxLimitationsPerReport
            || document.Summary.CycleP95SampleCount > document.Reports.Count)
        {
            throw new InvalidDataException("批次汇总集合数量超过上限或不一致。");
        }

        if (document.Summary.Scope == ExperimentComparisonScope.MultipleObservations
            && document.Summary.ComparisonCount < 2)
        {
            throw new InvalidDataException("多次观测批次的对照数必须至少为 2。");
        }

        if (document.Summary.Scope == ExperimentComparisonScope.Incomparable
            && (document.Summary.IncomparableCount < 0
                || document.Summary.IncomparableCount
                    > document.Summary.ComparisonCount))
        {
            throw new InvalidDataException(
                "不可比批次的不可比对照数不能超过总对照数。");
        }

        if (document.Summary.Scope != ExperimentComparisonScope.Incomparable
            && document.Summary.IncomparableCount != 0)
        {
            throw new InvalidDataException(
                "可比批次不能包含不可比对照计数。");
        }

        if (document.Summary.Scope != ExperimentComparisonScope.Incomparable)
        {
            long outcomeCount = document.Summary.ImprovedCount
                + document.Summary.RegressedCount
                + document.Summary.TiedCount;
            if (outcomeCount != document.Summary.ComparisonCount)
            {
                throw new InvalidDataException(
                    "批次改善、回退、持平计数之和与对照数不一致。");
            }
        }

        long p95OutcomeCount = document.Summary.CycleP95ImprovedCount
            + document.Summary.CycleP95RegressedCount
            + document.Summary.CycleP95TiedCount;
        if (p95OutcomeCount != document.Summary.CycleP95SampleCount)
        {
            throw new InvalidDataException(
                "P95 周期改善、回退、持平计数之和与有效样本数不一致。");
        }

        if (document.Summary.FailedTaskRegressedCount
                > document.Summary.ComparisonCount
            || document.Summary.WaitingRegressedCount
                > document.Summary.ComparisonCount
            || document.Summary.DeadlockRecoveryRegressedCount
                > document.Summary.ComparisonCount
            || document.Summary.ExecutionFailureRegressedCount
                > document.Summary.ComparisonCount)
        {
            throw new InvalidDataException(
                "局部恶化反例数不能超过总对照数。");
        }

        if (document.Summary.CanSupportDecision)
        {
            throw new InvalidDataException(
                "当前比较格式不允许自动声明支持 ADR 决策。");
        }

        bool expectedCompletionRegressions =
            document.Summary.RegressedCount > 0;
        bool expectedP95Regressions =
            document.Summary.CycleP95RegressedCount > 0;
        bool expectedLocalRegressions =
            document.Summary.FailedTaskRegressedCount > 0
            || document.Summary.WaitingRegressedCount > 0
            || document.Summary.DeadlockRecoveryRegressedCount > 0
            || document.Summary.ExecutionFailureRegressedCount > 0;
        bool expectedAnyRegression =
            expectedCompletionRegressions
            || expectedP95Regressions
            || expectedLocalRegressions;
        if (document.Summary.HasCompletionRegressions
                != expectedCompletionRegressions
            || document.Summary.HasP95Regressions != expectedP95Regressions
            || document.Summary.HasLocalRegressions != expectedLocalRegressions
            || document.Summary.HasRegressionEvidence != expectedAnyRegression)
        {
            throw new InvalidDataException(
                "批次回退标志与分项计数不一致。");
        }

        if (!IsValidAggregate(document.Summary.BaselineTotals)
            || !IsValidAggregate(document.Summary.VariantTotals))
        {
            throw new InvalidDataException("批次汇总包含无效的指标总量。");
        }

        ExperimentComparisonSummary recomputed =
            ExperimentComparisonBatchEvaluator.Summarize(document.Reports);
        if (!SummariesEquivalent(document.Summary, recomputed))
        {
            throw new InvalidDataException(
                "批次汇总与完整报告数组重新计算的结果不一致。");
        }

        return ExperimentComparisonCollections.Snapshot(document);
    }

    private static void ValidateJsonCollectionBudgets(JsonElement root)
    {
        var budget = new CollectionBudget();
        foreach (JsonElement reports in EnumeratePropertyValues(
                     root,
                     "reports"))
        {
            if (reports.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            budget.Add("reports", reports.GetArrayLength(), MaxReports);
            foreach (JsonElement report in reports.EnumerateArray())
            {
                AddJsonCollection(
                    report,
                    "linkedAdrIds",
                    "reports[].linkedAdrIds",
                    MaxLinkedAdrIds,
                    budget);
                AddJsonCollection(
                    report,
                    "configurationDifferences",
                    "reports[].configurationDifferences",
                    MaxDifferencesPerReport,
                    budget);
                AddJsonCollection(
                    report,
                    "blockingDifferences",
                    "reports[].blockingDifferences",
                    MaxDifferencesPerReport,
                    budget);
                AddJsonCollection(
                    report,
                    "limitations",
                    "reports[].limitations",
                    MaxLimitationsPerReport,
                    budget);
                AddAssessmentCollection(
                    report,
                    "baselineAssessment",
                    "reports[].baselineAssessment.limitations",
                    budget);
                AddAssessmentCollection(
                    report,
                    "variantAssessment",
                    "reports[].variantAssessment.limitations",
                    budget);
            }
        }

        foreach (JsonElement summary in EnumeratePropertyValues(
                     root,
                     "summary"))
        {
            AddJsonCollection(
                summary,
                "scenarioIds",
                "summary.scenarioIds",
                MaxReports,
                budget);
            AddJsonCollection(
                summary,
                "seeds",
                "summary.seeds",
                MaxReports,
                budget);
            AddJsonCollection(
                summary,
                "limitations",
                "summary.limitations",
                MaxLimitationsPerReport,
                budget);
        }

        List<string> errors = budget.ToErrors();
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                "比较结果集合数量超过上限：" +
                string.Join("；", errors));
        }
    }

    internal static void ValidateCollectionBudgets(
        ExperimentComparisonExportDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var budget = new CollectionBudget();
        budget.Add(
            "reports",
            document.Reports?.Count ?? 0,
            MaxReports);
        budget.Add(
            "summary.scenarioIds",
            document.Summary?.ScenarioIds?.Count ?? 0,
            MaxReports);
        budget.Add(
            "summary.seeds",
            document.Summary?.Seeds?.Count ?? 0,
            MaxReports);
        budget.Add(
            "summary.limitations",
            document.Summary?.Limitations?.Count ?? 0,
            MaxLimitationsPerReport);
        if (document.Reports is { } reports)
        {
            foreach (ExperimentComparisonReport? report in reports)
            {
                if (report is null)
                {
                    continue;
                }

                budget.Add(
                    "reports[].linkedAdrIds",
                    report.LinkedAdrIds?.Count ?? 0,
                    MaxLinkedAdrIds);
                budget.Add(
                    "reports[].configurationDifferences",
                    report.ConfigurationDifferences?.Count ?? 0,
                    MaxDifferencesPerReport);
                budget.Add(
                    "reports[].blockingDifferences",
                    report.BlockingDifferences?.Count ?? 0,
                    MaxDifferencesPerReport);
                budget.Add(
                    "reports[].limitations",
                    report.Limitations?.Count ?? 0,
                    MaxLimitationsPerReport);
                budget.Add(
                    "reports[].baselineAssessment.limitations",
                    report.BaselineAssessment?.Limitations?.Count ?? 0,
                    MaxLimitationsPerReport);
                budget.Add(
                    "reports[].variantAssessment.limitations",
                    report.VariantAssessment?.Limitations?.Count ?? 0,
                    MaxLimitationsPerReport);
            }
        }

        List<string> errors = budget.ToErrors();
        if (errors.Count > 0)
        {
            throw new InvalidDataException(
                "比较结果集合数量超过上限：" +
                string.Join("；", errors));
        }
    }

    private static void AddAssessmentCollection(
        JsonElement report,
        string propertyName,
        string field,
        CollectionBudget budget)
    {
        foreach (JsonElement assessment in EnumeratePropertyValues(
                     report,
                     propertyName))
        {
            AddJsonCollection(
                assessment,
                "limitations",
                field,
                MaxLimitationsPerReport,
                budget);
        }
    }

    private static void AddJsonCollection(
        JsonElement parent,
        string propertyName,
        string field,
        int maximum,
        CollectionBudget budget)
    {
        foreach (JsonElement value in EnumeratePropertyValues(
                     parent,
                     propertyName))
        {
            if (value.ValueKind == JsonValueKind.Array)
            {
                budget.Add(field, value.GetArrayLength(), maximum);
            }
        }
    }

    private static IEnumerable<JsonElement> EnumeratePropertyValues(
        JsonElement element,
        string propertyName)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        foreach (JsonProperty property in element.EnumerateObject())
        {
            if (string.Equals(
                    property.Name,
                    propertyName,
                    StringComparison.OrdinalIgnoreCase))
            {
                yield return property.Value;
            }
        }
    }

    private static void ValidateReportSemantics(
        ExperimentComparisonReport report)
    {
        RequireIdentifier(report.ExperimentId, "report.experimentId");
        RequireIdentifier(report.ScenarioId, "report.scenarioId");
        RequireMessage(report.ScenarioName, "report.scenarioName");
        ValidateOptionalMapVariantMetadata(report);
        if (!Enum.IsDefined(report.Status)
            || report.CompletionDirection is { } direction
                && !Enum.IsDefined(direction)
            || string.IsNullOrWhiteSpace(report.ExperimentId)
            || string.IsNullOrWhiteSpace(report.ScenarioId)
            || string.IsNullOrWhiteSpace(report.ScenarioName)
            || report.RobotCount < 0
            || report.TaskCount < 0
            || !IsValidMap(report.Map))
        {
            throw new InvalidDataException(
                "比较报告包含未知枚举、空标识或非法地图/数量字段。");
        }

        ValidateOutcomeMetrics(report.BaselineMetrics);
        ValidateOutcomeMetrics(report.VariantMetrics);
        if ((report.BaselineExperimentFormatVersion is null)
            != (report.VariantExperimentFormatVersion is null))
        {
            throw new InvalidDataException(
                "比较报告的双方实验格式版本必须同时存在或同时缺省。");
        }

        if (report.BaselineExperimentFormatVersion is { } baselineFormat
            && report.VariantExperimentFormatVersion is { } variantFormat)
        {
            if (!ExperimentRecordFormat.IsSupported(baselineFormat)
                || !ExperimentRecordFormat.IsSupported(variantFormat))
            {
                throw new InvalidDataException(
                    "比较报告包含不支持的来源实验格式版本。");
            }

            bool sourceFormatMismatch = !string.Equals(
                baselineFormat,
                variantFormat,
                StringComparison.Ordinal);
            ExperimentComparisonDifference[] formatBlockers =
                report.BlockingDifferences
                    .Where(difference => string.Equals(
                        difference.Field,
                        "experimentFormatVersion",
                        StringComparison.Ordinal))
                    .ToArray();
            if (!sourceFormatMismatch && formatBlockers.Length != 0)
            {
                throw new InvalidDataException(
                    "来源实验格式相同时，比较报告不得携带格式阻断差异。");
            }

            if (sourceFormatMismatch
                && (report.Status != ExperimentComparisonStatus.Incompatible
                    || formatBlockers.Length != 1
                    || !string.Equals(
                        formatBlockers[0].Baseline,
                        baselineFormat,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        formatBlockers[0].Variant,
                        variantFormat,
                        StringComparison.Ordinal)))
            {
                throw new InvalidDataException(
                    "来源实验格式不同时，报告必须不可比并保留双方值一致的格式阻断差异。");
            }
        }

        bool hasCompletionFields =
            report.BaselineCompletedTasks is not null
            || report.VariantCompletedTasks is not null
            || report.DeltaCompletedTasks is not null
            || report.CompletionDirection is not null;
        if (report.Status != ExperimentComparisonStatus.Comparable)
        {
            if (hasCompletionFields
                || report.BaselineMetrics is not null
                || report.VariantMetrics is not null
                || report.BlockingDifferences.Count == 0)
            {
                throw new InvalidDataException(
                    "不可比报告必须保留阻断差异且不得携带完成数、方向或运行指标结论。");
            }

            return;
        }

        if (report.BlockingDifferences.Count != 0)
        {
            throw new InvalidDataException(
                "可比报告不得携带阻断差异。");
        }

        if (report.BaselineCompletedTasks is not { } baselineCompleted
            || report.VariantCompletedTasks is not { } variantCompleted
            || report.DeltaCompletedTasks is not { } delta
            || report.CompletionDirection is not { } completionDirection
            || baselineCompleted < 0
            || variantCompleted < 0
            || baselineCompleted > report.TaskCount
            || variantCompleted > report.TaskCount
            || (long)variantCompleted - baselineCompleted != delta)
        {
            throw new InvalidDataException(
                "可比报告的完成数、差值与方向字段不一致。");
        }

        ExperimentCompletionDirection expectedDirection =
            delta > 0
                ? ExperimentCompletionDirection.Improved
                : delta < 0
                    ? ExperimentCompletionDirection.Regressed
                    : ExperimentCompletionDirection.Unchanged;
        if (completionDirection != expectedDirection)
        {
            throw new InvalidDataException(
                "可比报告的完成数方向与差值不一致。");
        }

        if (report.BaselineMetrics is not { } baselineMetrics ||
            report.VariantMetrics is not { } variantMetrics ||
            baselineMetrics.CompletedTasks != baselineCompleted ||
            variantMetrics.CompletedTasks != variantCompleted ||
            (long)baselineMetrics.CompletedTasks
                + baselineMetrics.FailedTasks
                + baselineMetrics.CancelledTasks > report.TaskCount ||
            (long)variantMetrics.CompletedTasks
                + variantMetrics.FailedTasks
                + variantMetrics.CancelledTasks > report.TaskCount)
        {
            throw new InvalidDataException(
                "可比报告的完成数与运行指标或输入任务数不一致。");
        }

        if ((baselineMetrics.CycleP50Seconds is { } baselineP50 &&
             baselineMetrics.CycleP95Seconds is { } baselineP95 &&
             baselineP50 > baselineP95 + 1e-9)
            || (variantMetrics.CycleP50Seconds is { } variantP50 &&
                variantMetrics.CycleP95Seconds is { } variantP95 &&
                variantP50 > variantP95 + 1e-9))
        {
            throw new InvalidDataException(
                "可比报告的周期 P50 不得大于 P95。");
        }
    }

    private static void ValidateOptionalMapVariantMetadata(
        ExperimentComparisonReport report)
    {
        ValidateOptionalScenarioIdentity(
            report.BaselineScenarioId,
            report.BaselineScenarioName,
            "report.baselineScenario");
        ValidateOptionalScenarioIdentity(
            report.VariantScenarioId,
            report.VariantScenarioName,
            "report.variantScenario");
        ValidateOptionalMapFamily(
            report.BaselineMapFamilyId,
            report.BaselineMapFamilyName,
            report.BaselineMapVariantLabel,
            report.BaselineMapVariantNumber,
            "report.baselineMapVariant");
        ValidateOptionalMapFamily(
            report.VariantMapFamilyId,
            report.VariantMapFamilyName,
            report.VariantMapVariantLabel,
            report.VariantMapVariantNumber,
            "report.variantMapVariant");
        if (report.IsMapVariantComparison
            && (report.BaselineMapFamilyId is null
                || report.VariantMapFamilyId is null
                || !string.Equals(
                    report.BaselineMapFamilyId,
                    report.VariantMapFamilyId,
                    StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                "地图版本比较报告必须携带相同的双方地图族标识。");
        }
    }

    private static void ValidateOptionalScenarioIdentity(
        string? scenarioId,
        string? scenarioName,
        string field)
    {
        if ((scenarioId is null) != (scenarioName is null))
        {
            throw new InvalidDataException(
                $"{field} 标识与名称必须同时存在或同时缺省。");
        }

        if (scenarioId is null)
        {
            return;
        }

        RequireIdentifier(scenarioId, $"{field}Id");
        RequireMessage(scenarioName, $"{field}Name");
    }

    private static void ValidateOptionalMapFamily(
        string? familyId,
        string? familyName,
        string? variantLabel,
        int? variantNumber,
        string field)
    {
        int present = (familyId is null ? 0 : 1)
            + (familyName is null ? 0 : 1)
            + (variantLabel is null ? 0 : 1)
            + (variantNumber is null ? 0 : 1);
        if (present is not (0 or 4))
        {
            throw new InvalidDataException(
                $"{field} 元数据必须同时存在或同时缺省。");
        }

        if (present == 0)
        {
            return;
        }

        RequireIdentifier(familyId, $"{field}FamilyId");
        RequireMessage(familyName, $"{field}FamilyName");
        RequireIdentifier(variantLabel, $"{field}VariantLabel");
        if (variantNumber is not >= 0)
        {
            throw new InvalidDataException(
                $"{field}VariantNumber 必须是非负整数。");
        }
    }

    private static bool IsValidMap(ExperimentMapSummary map) =>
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

    private static void ValidateOutcomeMetrics(
        ExperimentComparisonOutcomeMetrics? metrics)
    {
        if (metrics is null)
        {
            return;
        }

        if (metrics.CompletedTasks < 0
            || metrics.FailedTasks < 0
            || metrics.CancelledTasks < 0
            || metrics.WaitingRobotTicks < 0
            || metrics.DeadlockRecoveries < 0
            || metrics.PathPlanningCount < 0
            || metrics.ExecutionFailures < 0
            || metrics.TaskPreemptions < 0
            || metrics.TickCount < 0
            || !IsNonNegativeFinite(metrics.DistanceMeters)
            || !IsNonNegativeFinite(metrics.TurnDegrees)
            || !IsNonNegativeFinite(metrics.SimulatedSeconds)
            || !IsOptionalNonNegativeFinite(
                metrics.TotalPathPlanningMilliseconds)
            || !IsOptionalNonNegativeFinite(metrics.AverageCycleSeconds)
            || !IsOptionalNonNegativeFinite(metrics.CycleP50Seconds)
            || !IsOptionalNonNegativeFinite(metrics.CycleP95Seconds))
        {
            throw new InvalidDataException(
                "比较报告包含负数、非有限值或未来运行指标。");
        }

        bool hasP50 = metrics.CycleP50Seconds is not null;
        bool hasP95 = metrics.CycleP95Seconds is not null;
        if ((metrics.CompletedTasks == 0 &&
             (metrics.AverageCycleSeconds is not null ||
              hasP50 ||
              hasP95))
            || (metrics.CompletedTasks > 0 && (!hasP50 || !hasP95)))
        {
            throw new InvalidDataException(
                "比较报告的完成数与周期分位存在性不一致。");
        }
    }

    private static bool IsNonNegativeFinite(double value) =>
        double.IsFinite(value) && value >= 0.0;

    private static bool IsOptionalNonNegativeFinite(double? value) =>
        value is not { } number || IsNonNegativeFinite(number);

    private static void ValidateDifferences(
        IReadOnlyList<ExperimentComparisonDifference> differences,
        string field)
    {
        for (int index = 0; index < differences.Count; index++)
        {
            ExperimentComparisonDifference difference = differences[index];
            RequireIdentifier(
                difference.Field,
                $"{field}[{index}].field");
            RequireMessage(
                difference.Baseline,
                $"{field}[{index}].baseline");
            RequireMessage(
                difference.Variant,
                $"{field}[{index}].variant");
        }
    }

    private static void ValidateAssessment(
        ExperimentAssessment? assessment,
        string field)
    {
        if (assessment is null)
        {
            return;
        }

        RequireMessage(
            assessment.Scope,
            $"{field}.scope");
        foreach (string limitation in assessment.Limitations)
        {
            RequireMessage(
                limitation,
                $"{field}.limitations[]");
        }

        if (assessment.DecisionNote is { } decisionNote)
        {
            RequireMessage(
                decisionNote,
                $"{field}.decisionNote");
        }
    }

    private static void ValidateComparisonIdentity(
        ExperimentComparisonReport report)
    {
        if (report.BaselineComparison is null &&
            report.VariantComparison is null)
        {
            return;
        }

        if (report.BaselineComparison is not { } baseline ||
            report.VariantComparison is not { } variant)
        {
            throw new InvalidDataException(
                "比较身份必须同时包含基线和候选元数据。");
        }

        RequireIdentifier(
            baseline.ComparisonGroupId,
            "report.baselineComparison.comparisonGroupId");
        RequireIdentifier(
            baseline.CandidateId,
            "report.baselineComparison.candidateId");
        RequireIdentifier(
            variant.ComparisonGroupId,
            "report.variantComparison.comparisonGroupId");
        RequireIdentifier(
            variant.CandidateId,
            "report.variantComparison.candidateId");
        if (baseline.Role != ExperimentRunRole.Baseline ||
            variant.Role != ExperimentRunRole.Variant ||
            baseline.RepetitionIndex < 0 ||
            variant.RepetitionIndex < 0 ||
            !string.Equals(
                baseline.ComparisonGroupId,
                variant.ComparisonGroupId,
                StringComparison.Ordinal) ||
            baseline.RepetitionIndex != variant.RepetitionIndex ||
            string.Equals(
                baseline.CandidateId,
                variant.CandidateId,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "比较身份的组号、重复序号、角色或候选标识不一致。");
        }
    }

    private static void RequireIdentifier(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxIdentifierCharacters ||
            value.Any(char.IsControl) ||
            !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{field} 不得为空、超过 {MaxIdentifierCharacters} 字符、包含控制字符或有首尾空白。");
        }
    }

    private static void RequireMessage(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value) ||
            value.Length > MaxMessageCharacters ||
            value.Any(char.IsControl))
        {
            throw new InvalidDataException(
                $"{field} 不得为空、超过 {MaxMessageCharacters} 字符或包含控制字符。");
        }
    }

    public static async Task<ExperimentComparisonExportDocument> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            path,
            MaxDocumentBytes,
            "比较结果",
            cancellationToken);
        return Read(json);
    }

    private static bool IsValidAggregate(
        ExperimentComparisonAggregateMetrics aggregate) =>
        aggregate.CompletedTasks >= 0
        && aggregate.FailedTasks >= 0
        && aggregate.CancelledTasks >= 0
        && aggregate.TaskPreemptions >= 0
        && aggregate.WaitingRobotTicks >= 0
        && aggregate.DeadlockRecoveries >= 0
        && aggregate.PathPlanningCount >= 0
        && aggregate.ExecutionFailures >= 0
        && double.IsFinite(aggregate.DistanceMeters)
        && aggregate.DistanceMeters >= 0.0
        && double.IsFinite(aggregate.TurnDegrees)
        && aggregate.TurnDegrees >= 0.0
        && double.IsFinite(aggregate.SimulatedSeconds)
        && aggregate.SimulatedSeconds >= 0.0;

    private static bool SummariesEquivalent(
        ExperimentComparisonSummary actual,
        ExperimentComparisonSummary expected) =>
        string.Equals(
            actual.FormatVersion,
            expected.FormatVersion,
            StringComparison.Ordinal)
        && actual.Scope == expected.Scope
        && actual.ComparisonCount == expected.ComparisonCount
        && IncomparableCountsEquivalent(actual, expected)
        && actual.ImprovedCount == expected.ImprovedCount
        && actual.RegressedCount == expected.RegressedCount
        && actual.TiedCount == expected.TiedCount
        && actual.CycleP95ImprovedCount == expected.CycleP95ImprovedCount
        && actual.CycleP95RegressedCount == expected.CycleP95RegressedCount
        && actual.CycleP95TiedCount == expected.CycleP95TiedCount
        && actual.CycleP95SampleCount == expected.CycleP95SampleCount
        && actual.FailedTaskRegressedCount == expected.FailedTaskRegressedCount
        && actual.WaitingRegressedCount == expected.WaitingRegressedCount
        && actual.DeadlockRecoveryRegressedCount
            == expected.DeadlockRecoveryRegressedCount
        && actual.ExecutionFailureRegressedCount
            == expected.ExecutionFailureRegressedCount
        && actual.BaselineTotals == expected.BaselineTotals
        && actual.VariantTotals == expected.VariantTotals
        && actual.ScenarioIds.SequenceEqual(
            expected.ScenarioIds,
            StringComparer.Ordinal)
        && actual.Seeds.SequenceEqual(expected.Seeds)
        && actual.HasMixedCompletionOutcomes
            == expected.HasMixedCompletionOutcomes
        && actual.HasCompletionRegressions
            == expected.HasCompletionRegressions
        && actual.HasP95Regressions == expected.HasP95Regressions
        && actual.HasLocalRegressions == expected.HasLocalRegressions
        && actual.HasRegressionEvidence == expected.HasRegressionEvidence
        && actual.CanSupportDecision == expected.CanSupportDecision
        && actual.Limitations.SequenceEqual(
            expected.Limitations,
            StringComparer.Ordinal);

    private static bool IncomparableCountsEquivalent(
        ExperimentComparisonSummary actual,
        ExperimentComparisonSummary expected) =>
        actual.IncomparableCount == expected.IncomparableCount
        || (actual.Scope == ExperimentComparisonScope.Incomparable
            && actual.IncomparableCount == actual.ComparisonCount
            && expected.Scope == ExperimentComparisonScope.Incomparable
            && expected.IncomparableCount >= 0
            && expected.IncomparableCount < expected.ComparisonCount);

    private sealed class CollectionBudget
    {
        private readonly List<string> _errors = new();
        private long _totalElements;
        private bool _totalReported;

        public void Add(string field, int count, int maximum)
        {
            if (count > maximum)
            {
                _errors.Add($"{field} 不能超过 {maximum} 项。");
            }

            _totalElements = SaturatingAdd(_totalElements, count);
            if (_totalElements > MaxCollectionElements && !_totalReported)
            {
                _errors.Add(
                    "比较结果已知嵌套集合元素合计不能超过 " +
                    $"{MaxCollectionElements} 项。");
                _totalReported = true;
            }
        }

        public List<string> ToErrors() => _errors;

        private static long SaturatingAdd(long left, long right) =>
            right > long.MaxValue - left
                ? long.MaxValue
                : left + right;
    }
}
