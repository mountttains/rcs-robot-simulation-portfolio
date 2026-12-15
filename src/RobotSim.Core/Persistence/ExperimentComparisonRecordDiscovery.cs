using System.Globalization;
using System.Text.Json;
using RobotSim.Core.Metrics;

namespace RobotSim.Core.Persistence;

/// <summary>目录中发现或配对实验记录时的一个错误。</summary>
public sealed record ExperimentComparisonRecordDiscoveryError(
    string Path,
    string Message);

/// <summary>按实验记录比较身份生成的显式批次。</summary>
public sealed record ExperimentComparisonRecordDiscoveryResult
{
    private IReadOnlyList<string> _recordPaths = Array.Empty<string>();
    private IReadOnlyList<ExperimentComparisonBatchPair> _pairs =
        Array.Empty<ExperimentComparisonBatchPair>();
    private IReadOnlyList<ExperimentComparisonReport> _reports =
        Array.Empty<ExperimentComparisonReport>();
    private ExperimentComparisonSummary? _summary;
    private IReadOnlyList<ExperimentComparisonRecordDiscoveryError> _errors =
        Array.Empty<ExperimentComparisonRecordDiscoveryError>();

    public ExperimentComparisonRecordDiscoveryResult(
        IReadOnlyList<string> recordPaths,
        IReadOnlyList<ExperimentComparisonBatchPair> pairs,
        ExperimentComparisonBatchManifest? manifest,
        IReadOnlyList<ExperimentComparisonReport> reports,
        ExperimentComparisonSummary? summary,
        IReadOnlyList<ExperimentComparisonRecordDiscoveryError> errors)
    {
        RecordPaths = recordPaths;
        Pairs = pairs;
        Manifest = manifest;
        Reports = reports;
        Summary = summary;
        Errors = errors;
    }

    public IReadOnlyList<string> RecordPaths
    {
        get => _recordPaths;
        init => _recordPaths = ExperimentComparisonCollections.SnapshotList(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public IReadOnlyList<ExperimentComparisonBatchPair> Pairs
    {
        get => _pairs;
        init => _pairs = ExperimentComparisonCollections.SnapshotList(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public ExperimentComparisonBatchManifest? Manifest { get; init; }

    public IReadOnlyList<ExperimentComparisonReport> Reports
    {
        get => _reports;
        init => _reports = ExperimentComparisonCollections.SnapshotReports(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public ExperimentComparisonSummary? Summary
    {
        get => _summary;
        init => _summary = value is null
            ? null
            : ExperimentComparisonCollections.Snapshot(value);
    }

    public IReadOnlyList<ExperimentComparisonRecordDiscoveryError> Errors
    {
        get => _errors;
        init => _errors = ExperimentComparisonCollections.SnapshotList(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public void Deconstruct(
        out IReadOnlyList<string> RecordPaths,
        out IReadOnlyList<ExperimentComparisonBatchPair> Pairs,
        out ExperimentComparisonBatchManifest? Manifest,
        out IReadOnlyList<ExperimentComparisonReport> Reports,
        out ExperimentComparisonSummary? Summary,
        out IReadOnlyList<ExperimentComparisonRecordDiscoveryError> Errors)
    {
        RecordPaths = this.RecordPaths;
        Pairs = this.Pairs;
        Manifest = this.Manifest;
        Reports = this.Reports;
        Summary = this.Summary;
        Errors = this.Errors;
    }
}

/// <summary>
/// 只依据实验记录中的显式 comparison 元数据发现配对。
/// </summary>
public static class ExperimentComparisonRecordDiscovery
{
    public const int MaxFilesScanned = 10_000;

    public static async Task<ExperimentComparisonRecordDiscoveryResult> DiscoverAsync(
        string directory,
        bool recursive = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string requestedDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(requestedDirectory))
        {
            throw new DirectoryNotFoundException(
                $"实验记录目录不存在：{requestedDirectory}");
        }

        string fullDirectory =
            SourcePathIdentity.Resolve(requestedDirectory);
        var enumerationOptions = new EnumerationOptions
        {
            RecurseSubdirectories = recursive,
            IgnoreInaccessible = false,
            AttributesToSkip =
                FileAttributes.Hidden
                | FileAttributes.System
                | FileAttributes.ReparsePoint,
            MatchType = MatchType.Simple,
            MaxRecursionDepth = recursive ? int.MaxValue : 0,
            MatchCasing = MatchCasing.PlatformDefault,
        };
        string[] files;
        try
        {
            files = Directory
                .EnumerateFiles(fullDirectory, "*.json", enumerationOptions)
                .Take(MaxFilesScanned + 1)
                .ToArray();
        }
        catch (Exception ex) when (
            ex is IOException or UnauthorizedAccessException)
        {
            return new ExperimentComparisonRecordDiscoveryResult(
                Array.Empty<string>(),
                Array.Empty<ExperimentComparisonBatchPair>(),
                null,
                Array.Empty<ExperimentComparisonReport>(),
                null,
                new[]
                {
                    new ExperimentComparisonRecordDiscoveryError(
                        fullDirectory,
                        ExperimentComparisonDiagnosticText.Format(
                            $"无法扫描实验记录目录：{ex.Message}",
                            "无法扫描实验记录目录。")),
                });
        }

        if (files.Length > MaxFilesScanned)
        {
            return new ExperimentComparisonRecordDiscoveryResult(
                Array.Empty<string>(),
                Array.Empty<ExperimentComparisonBatchPair>(),
                null,
                Array.Empty<ExperimentComparisonReport>(),
                null,
                new[]
                {
                    new ExperimentComparisonRecordDiscoveryError(
                        fullDirectory,
                        $"目录 JSON 文件数超过 {MaxFilesScanned}。"),
                });
        }

        Array.Sort(files, StringComparer.Ordinal);

        var recordPaths = new List<string>();
        var errors = new List<ExperimentComparisonRecordDiscoveryError>();
        var records = new List<IdentifiedRecord>();
        var sourcePaths = new HashSet<string>(SourcePathIdentity.Comparer);

        foreach (string file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string sourcePath;
            try
            {
                sourcePath = SourcePathIdentity.Resolve(file);
            }
            catch (Exception ex) when (
                ex is IOException
                or UnauthorizedAccessException
                or NotSupportedException
                or PathTooLongException)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    file,
                    ExperimentComparisonDiagnosticText.Format(
                        ex.Message,
                        "无法解析实验记录文件的最终路径。")));
                continue;
            }

            if (!sourcePaths.Add(sourcePath))
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    sourcePath,
                    "同一实验记录通过多个路径别名被扫描。"));
                continue;
            }

            long length;
            try
            {
                length = new FileInfo(sourcePath).Length;
            }
            catch (Exception ex) when (
                ex is IOException or UnauthorizedAccessException)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    sourcePath,
                    ExperimentComparisonDiagnosticText.Format(
                        ex.Message,
                        "读取实验记录文件失败。")));
                continue;
            }

            if (length > ExperimentRecordReader.MaxDocumentBytes)
            {
                if (Path.GetFileName(sourcePath).Contains(
                        "experiment",
                        StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new ExperimentComparisonRecordDiscoveryError(
                        sourcePath,
                        "实验记录超过大小上限。"));
                }

                continue;
            }

            ExperimentRecordProbe probe =
                await ProbeExperimentRecordAsync(
                    sourcePath,
                    cancellationToken);
            if (probe.Error is { } probeError)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    sourcePath,
                    probeError));
            }

            if (!probe.IsExperimentRecord)
            {
                continue;
            }

            recordPaths.Add(sourcePath);
            try
            {
                ExperimentRecord record =
                    ExperimentRecordReader.Read(probe.Json!);
                if (record.Manifest.Comparison is { } comparison)
                {
                    records.Add(new IdentifiedRecord(
                        sourcePath,
                        record,
                        comparison));
                }
            }
            catch (Exception ex) when (
                ex is IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    sourcePath,
                    ExperimentComparisonDiagnosticText.Format(
                        ex.Message,
                        "解析实验记录文件失败。")));
            }
        }

        var pairs = new List<ExperimentComparisonBatchPair>();
        var reports = new List<ExperimentComparisonReport>();
        var comparisonIdentities = new HashSet<string>(StringComparer.Ordinal);
        var reportSignatures = new HashSet<string>(StringComparer.Ordinal);
        foreach (IGrouping<string, IdentifiedRecord> group in records
                     .GroupBy(CreateGroupKey, StringComparer.Ordinal)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            IdentifiedRecord[] baselines = group
                .Where(item => item.Comparison.Role == ExperimentRunRole.Baseline)
                .OrderBy(item => item.Path, StringComparer.Ordinal)
                .ToArray();
            IdentifiedRecord[] variants = group
                .Where(item => item.Comparison.Role == ExperimentRunRole.Variant)
                .OrderBy(
                    item => item.Comparison.CandidateId,
                    StringComparer.Ordinal)
                .ThenBy(item => item.Path, StringComparer.Ordinal)
                .ToArray();

            if (baselines.Length != 1)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    group.Key,
                    $"比较组必须恰有一个基线，实际 {baselines.Length}。"));
                continue;
            }

            if (variants.Length == 0)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    group.Key,
                    "比较组没有候选记录。"));
                continue;
            }

            IdentifiedRecord baseline = baselines[0];
            string[] duplicateCandidates = variants
                .GroupBy(
                    item => item.Comparison.CandidateId,
                    StringComparer.Ordinal)
                .Where(candidateGroup => candidateGroup.Count() > 1)
                .Select(candidateGroup => candidateGroup.Key)
                .ToArray();
            if (duplicateCandidates.Length > 0)
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    group.Key,
                    "候选标识重复：" + string.Join(", ", duplicateCandidates)));
                continue;
            }

            if (variants.Any(item => string.Equals(
                    item.Comparison.CandidateId,
                    baseline.Comparison.CandidateId,
                    StringComparison.Ordinal)))
            {
                errors.Add(new ExperimentComparisonRecordDiscoveryError(
                    group.Key,
                    "基线候选标识不能同时用作候选。"));
                continue;
            }

            var groupPairs = new List<ExperimentComparisonBatchPair>();
            var groupReports = new List<ExperimentComparisonReport>();
            var groupIdentities = new HashSet<string>(StringComparer.Ordinal);
            var groupSignatures = new HashSet<string>(StringComparer.Ordinal);
            bool duplicateConflict = false;
            foreach (IdentifiedRecord variant in variants)
            {
                ExperimentComparisonReport report =
                    ExperimentComparisonEvaluator.Compare(
                        baseline.Record,
                        variant.Record);
                string signature =
                    ExperimentComparisonExporter.Serialize(report);
                bool identityConflict =
                    ExperimentComparisonIdentity.TryCreate(
                        report,
                        out string identity) &&
                    (comparisonIdentities.Contains(identity) ||
                     !groupIdentities.Add(identity));
                bool signatureConflict =
                    reportSignatures.Contains(signature) ||
                    !groupSignatures.Add(signature);
                if (identityConflict || signatureConflict)
                {
                    errors.Add(new ExperimentComparisonRecordDiscoveryError(
                        group.Key,
                        "发现相同比较身份/固定上下文或完全相同的重复逐对报告。"));
                    duplicateConflict = true;
                    break;
                }

                groupPairs.Add(new ExperimentComparisonBatchPair(
                    baseline.Path,
                    variant.Path));
                groupReports.Add(report);
            }

            if (duplicateConflict)
            {
                continue;
            }

            pairs.AddRange(groupPairs);
            reports.AddRange(groupReports);
            comparisonIdentities.UnionWith(groupIdentities);
            reportSignatures.UnionWith(groupSignatures);
        }

        ExperimentComparisonBatchManifest? manifest = pairs.Count == 0
            ? null
            : new ExperimentComparisonBatchManifest(
                ExperimentComparisonBatchManifestFormat.CurrentVersion,
                pairs,
                "由实验记录中的显式比较身份生成。");
        ExperimentComparisonSummary? summary = reports.Count == 0
            ? null
            : ExperimentComparisonBatchEvaluator.Summarize(reports);

        return new ExperimentComparisonRecordDiscoveryResult(
            recordPaths.AsReadOnly(),
            pairs.AsReadOnly(),
            manifest,
            reports.AsReadOnly(),
            summary,
            errors.AsReadOnly());
    }

    private static async Task<ExperimentRecordProbe> ProbeExperimentRecordAsync(
        string path,
        CancellationToken cancellationToken)
    {
        bool likelyExperiment = Path.GetFileName(path).Contains(
            "experiment",
            StringComparison.OrdinalIgnoreCase);
        try
        {
            string json = await BoundedTextFileReader.ReadAllTextAsync(
                path,
                ExperimentRecordReader.MaxDocumentBytes,
                "实验记录",
                cancellationToken);
            using JsonDocument document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || !JsonPropertyLookup.TryGetProperty(
                    document.RootElement,
                    "manifest",
                    out JsonElement manifest)
                || manifest.ValueKind != JsonValueKind.Object)
            {
                return new ExperimentRecordProbe(
                    false,
                    null,
                    likelyExperiment
                        ? "实验记录缺少 manifest 对象。"
                        : null);
            }

            bool supportedVersion = JsonPropertyLookup.TryGetProperty(
                    manifest,
                    "formatVersion",
                    out JsonElement version)
                && version.ValueKind == JsonValueKind.String
                && ExperimentRecordFormat.IsSupported(
                    version.GetString());
            return supportedVersion
                ? new ExperimentRecordProbe(true, json, null)
                : new ExperimentRecordProbe(
                    false,
                    null,
                    likelyExperiment
                        ? "实验记录清单版本缺失或不受支持。"
                        : null);
        }
        catch (Exception ex) when (
            ex is JsonException
            or IOException
            or UnauthorizedAccessException
            or InvalidDataException)
        {
            return new ExperimentRecordProbe(
                false,
                null,
                likelyExperiment
                    ? ExperimentComparisonDiagnosticText.Format(
                        ex.Message,
                        "读取实验记录文件失败。")
                    : null);
        }
    }

    private static string CreateGroupKey(IdentifiedRecord item) =>
        ExperimentComparisonIdentity.DescribeTextSequence(new[]
        {
            item.Record.Manifest.ExperimentId,
            ExperimentComparisonIdentity.DescribeTextSequence(
                item.Record.Manifest.LinkedAdrIds),
            item.Comparison.ComparisonGroupId,
            item.Comparison.RepetitionIndex.ToString(CultureInfo.InvariantCulture),
            item.Record.Manifest.Execution.ScenarioId,
            item.Record.Manifest.Execution.GenerationSeed?.ToString(
                CultureInfo.InvariantCulture) ?? "missing",
            item.Record.Manifest.Execution.MapFingerprint,
            item.Record.Manifest.Execution.TrafficLayoutFingerprint
                ?? "no-traffic-layout",
            item.Record.Manifest.Execution.RobotCount.ToString(
                CultureInfo.InvariantCulture),
            item.Record.Snapshot.Tasks.Count.ToString(
                CultureInfo.InvariantCulture),
            item.Record.Manifest.Execution.MaxSpeedMps.ToString(
                "R",
                CultureInfo.InvariantCulture),
            item.Record.Manifest.Execution.AccelerationMps2.ToString(
                "R",
                CultureInfo.InvariantCulture),
            item.Record.Manifest.Execution.AngularSpeedDegPerSec.ToString(
                "R",
                CultureInfo.InvariantCulture),
        });

    private sealed record IdentifiedRecord(
        string Path,
        ExperimentRecord Record,
        ExperimentComparisonMetadata Comparison);

    private readonly record struct ExperimentRecordProbe(
        bool IsExperimentRecord,
        string? Json,
        string? Error);
}
