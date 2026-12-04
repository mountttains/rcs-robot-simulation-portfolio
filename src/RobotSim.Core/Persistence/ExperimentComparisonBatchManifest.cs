using System.Text.Encodings.Web;
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;
using RobotSim.Core.Metrics;

namespace RobotSim.Core.Persistence;

/// <summary>实验比较批次清单格式。</summary>
public static class ExperimentComparisonBatchManifestFormat
{
    public const string CurrentVersion = "rcs-experiment-comparison-batch-v1";
}

/// <summary>清单中的一组基线/候选记录路径。</summary>
public sealed record ExperimentComparisonBatchPair
{
    public const int MaxPathLength = 4_096;

    public ExperimentComparisonBatchPair(
        string baselinePath,
        string variantPath,
        string? baselineSha256 = null,
        string? variantSha256 = null)
    {
        BaselinePath = NormalizePath(baselinePath, nameof(baselinePath));
        VariantPath = NormalizePath(variantPath, nameof(variantPath));
        BaselineSha256 = NormalizeChecksum(
            baselineSha256,
            nameof(baselineSha256));
        VariantSha256 = NormalizeChecksum(
            variantSha256,
            nameof(variantSha256));
    }

    public string BaselinePath { get; }

    public string VariantPath { get; }

    public string? BaselineSha256 { get; }

    public string? VariantSha256 { get; }

    private static string NormalizePath(string value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        string normalized = value.Trim();
        if (normalized.Length > MaxPathLength
            || normalized.Any(char.IsControl))
        {
            throw new ArgumentException(
                "批次路径不能超过 4096 字符或包含控制字符。",
                parameterName);
        }

        return normalized;
    }

    private static string? NormalizeChecksum(
        string? value,
        string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string normalized = value.Trim().ToLowerInvariant();
        if (normalized.Length != 64
            || !normalized.All(character =>
                character is >= '0' and <= '9'
                or >= 'a' and <= 'f'))
        {
            throw new ArgumentException(
                "文件校验和必须是 64 位 SHA-256 十六进制值。",
                parameterName);
        }

        return normalized;
    }
}

/// <summary>比较批次输入文件的 SHA-256 计算与校验。</summary>
public static class ExperimentComparisonBatchFileChecksum
{
    public static async Task<string> ComputeAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException("比较批次输入文件不存在。", path);
        }

        if (file.Length > ExperimentRecordReader.MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"比较批次输入文件超过 {ExperimentRecordReader.MaxDocumentBytes} 字节上限。");
        }

        await using FileStream stream = new(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 64 * 1024,
            useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(stream, cancellationToken);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static async Task<bool> MatchesAsync(
        string path,
        string? expectedSha256,
        CancellationToken cancellationToken = default)
    {
        if (expectedSha256 is null)
        {
            return true;
        }

        string actual = await ComputeAsync(path, cancellationToken);
        return string.Equals(
            actual,
            expectedSha256,
            StringComparison.OrdinalIgnoreCase);
    }

    public static async Task<string> ReadVerifiedTextAsync(
        string path,
        string? expectedSha256,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var file = new FileInfo(path);
        if (!file.Exists)
        {
            throw new FileNotFoundException("比较批次输入文件不存在。", path);
        }

        if (file.Length > ExperimentRecordReader.MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"比较批次输入文件超过 {ExperimentRecordReader.MaxDocumentBytes} 字节上限。");
        }

        byte[] bytes = await File.ReadAllBytesAsync(path, cancellationToken);
        if (bytes.Length > ExperimentRecordReader.MaxDocumentBytes)
        {
            throw new InvalidDataException(
                $"比较批次输入文件超过 {ExperimentRecordReader.MaxDocumentBytes} 字节上限。");
        }

        if (expectedSha256 is not null)
        {
            string actual = Convert.ToHexString(
                    SHA256.HashData(bytes))
                .ToLowerInvariant();
            if (!string.Equals(
                    actual,
                    expectedSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("文件 SHA-256 与清单不一致。");
            }
        }

        try
        {
            return new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false,
                    throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("比较批次输入文件不是有效 UTF-8。", ex);
        }
    }
}

/// <summary>
/// 显式实验比较批次。路径相对清单所在目录解析，避免从文件名猜测基线/候选关系。
/// </summary>
public sealed record ExperimentComparisonBatchManifest
{
    public const int MaxPairs = 10_000;
    public const int MaxNotesLength = 8_192;

    public ExperimentComparisonBatchManifest(
        string formatVersion,
        IReadOnlyList<ExperimentComparisonBatchPair> pairs,
        string? notes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(formatVersion);
        ArgumentNullException.ThrowIfNull(pairs);

        if (pairs.Count == 0)
        {
            throw new ArgumentException("比较批次至少需要一组记录。", nameof(pairs));
        }

        if (pairs.Count > MaxPairs)
        {
            throw new ArgumentException(
                $"比较批次不能超过 {MaxPairs} 组记录。",
                nameof(pairs));
        }

        if (!string.Equals(
                formatVersion.Trim(),
                ExperimentComparisonBatchManifestFormat.CurrentVersion,
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "比较批次清单版本不受支持。",
                nameof(formatVersion));
        }

        ExperimentComparisonBatchPair[] materialized = pairs
            .Select(pair => pair
                ?? throw new ArgumentException(
                    "比较批次不能包含空记录组。",
                    nameof(pairs)))
            .ToArray();
        if (materialized.Any(pair => SourcePathIdentity.Comparer.Equals(
                pair.BaselinePath,
                pair.VariantPath)))
        {
            throw new ArgumentException(
                "比较批次的基线与候选不能是同一路径。",
                nameof(pairs));
        }

        ExperimentComparisonBatchPair[] unique = materialized
            .GroupBy(
                pair => $"{pair.BaselinePath}\0{pair.VariantPath}",
                SourcePathIdentity.Comparer)
            .Select(group => group.First())
            .ToArray();
        if (unique.Length != pairs.Count)
        {
            throw new ArgumentException(
                "比较批次不能包含重复的基线/候选路径对。",
                nameof(pairs));
        }

        FormatVersion = formatVersion.Trim();
        Pairs = Array.AsReadOnly(unique);
        string? normalizedNotes = string.IsNullOrWhiteSpace(notes)
            ? null
            : notes.Trim();
        if (normalizedNotes?.Length > MaxNotesLength
            || normalizedNotes?.Any(char.IsControl) == true)
        {
            throw new ArgumentException(
                $"比较批次备注不能超过 {MaxNotesLength} 个字符或包含控制字符。",
                nameof(notes));
        }

        Notes = normalizedNotes;
    }

    public string FormatVersion { get; }

    public IReadOnlyList<ExperimentComparisonBatchPair> Pairs { get; }

    public string? Notes { get; }

}

/// <summary>批次清单读取与序列化的 JSON 适配器。</summary>
public static class ExperimentComparisonBatchManifestJson
{
    public const int MaxManifestBytes = 1024 * 1024;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public static ExperimentComparisonBatchManifest Read(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);
        if (Encoding.UTF8.GetByteCount(json) > MaxManifestBytes)
        {
            throw new InvalidDataException(
                $"比较批次清单超过 {MaxManifestBytes} 字节上限。");
        }

        ExperimentComparisonBatchManifest? manifest;
        try
        {
            using JsonDocument shapeDocument = JsonDocument.Parse(json);
            ValidatePairCollectionBudget(shapeDocument.RootElement);
            manifest = JsonSerializer.Deserialize<ExperimentComparisonBatchManifest>(
                json,
                Options);
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException("比较批次清单不是有效的 JSON。", ex);
        }
        catch (ArgumentException ex)
        {
            throw new InvalidDataException("比较批次清单包含无效字段。", ex);
        }

        if (manifest is null)
        {
            throw new InvalidDataException("比较批次清单根对象为空。");
        }

        if (!string.Equals(
                manifest.FormatVersion,
                ExperimentComparisonBatchManifestFormat.CurrentVersion,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"不支持的比较批次清单格式 {manifest.FormatVersion}；" +
                $"期望 {ExperimentComparisonBatchManifestFormat.CurrentVersion}。");
        }

        return manifest;
    }

    private static void ValidatePairCollectionBudget(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            return;
        }

        long pairCount = 0;
        foreach (JsonProperty property in root.EnumerateObject())
        {
            if (!string.Equals(
                    property.Name,
                    "pairs",
                    StringComparison.OrdinalIgnoreCase)
                || property.Value.ValueKind != JsonValueKind.Array)
            {
                continue;
            }

            int currentCount = property.Value.GetArrayLength();
            pairCount = currentCount > long.MaxValue - pairCount
                ? long.MaxValue
                : pairCount + currentCount;
            if (pairCount > ExperimentComparisonBatchManifest.MaxPairs)
            {
                throw new InvalidDataException(
                    $"比较批次不能超过 " +
                    $"{ExperimentComparisonBatchManifest.MaxPairs} 组记录。");
            }
        }
    }

    public static async Task<ExperimentComparisonBatchManifest> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            path,
            MaxManifestBytes,
            "比较批次清单",
            cancellationToken);
        return Read(json);
    }

    public static string Serialize(ExperimentComparisonBatchManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        string json = JsonSerializer.Serialize(manifest, Options);
        _ = Read(json);
        return json;
    }
}

/// <summary>比较批次清单的持久化端口。</summary>
public interface IExperimentComparisonBatchManifestStore
{
    Task SaveAsync(
        string destination,
        ExperimentComparisonBatchManifest manifest,
        CancellationToken cancellationToken = default);
}

/// <summary>比较批次清单的原子 JSON 文件适配器。</summary>
public sealed class JsonExperimentComparisonBatchManifestStore
    : IExperimentComparisonBatchManifestStore
{
    public async Task SaveAsync(
        string destination,
        ExperimentComparisonBatchManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(destination);
        ArgumentNullException.ThrowIfNull(manifest);
        await AtomicTextFileWriter.WriteAllTextAsync(
            destination,
            ExperimentComparisonBatchManifestJson.Serialize(manifest),
            ExperimentComparisonBatchManifestJson.MaxManifestBytes,
            "比较批次清单",
            cancellationToken);
    }
}

/// <summary>一批已加载并比较的固定对照。</summary>
public sealed record ExperimentComparisonBatchResult
{
    private IReadOnlyList<ExperimentComparisonReport> _reports =
        Array.Empty<ExperimentComparisonReport>();
    private ExperimentComparisonSummary _summary = null!;

    public ExperimentComparisonBatchResult(
        string manifestPath,
        ExperimentComparisonBatchManifest manifest,
        IReadOnlyList<ExperimentComparisonReport> reports,
        ExperimentComparisonSummary summary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentNullException.ThrowIfNull(manifest);
        ManifestPath = manifestPath;
        Manifest = manifest;
        Reports = reports;
        Summary = summary;
    }

    public string ManifestPath { get; init; }

    public ExperimentComparisonBatchManifest Manifest { get; init; }

    public IReadOnlyList<ExperimentComparisonReport> Reports
    {
        get => _reports;
        init => _reports = ExperimentComparisonCollections.SnapshotReports(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public ExperimentComparisonSummary Summary
    {
        get => _summary;
        init => _summary = ExperimentComparisonCollections.Snapshot(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public void Deconstruct(
        out string ManifestPath,
        out ExperimentComparisonBatchManifest Manifest,
        out IReadOnlyList<ExperimentComparisonReport> Reports,
        out ExperimentComparisonSummary Summary)
    {
        ManifestPath = this.ManifestPath;
        Manifest = this.Manifest;
        Reports = this.Reports;
        Summary = this.Summary;
    }
}

/// <summary>目录扫描中的一个清单加载错误。</summary>
public sealed record ExperimentComparisonBatchScanError(
    string ManifestPath,
    string Message);

/// <summary>目录中全部显式批次清单的去重汇总。</summary>
public sealed record ExperimentComparisonBatchScanResult
{
    private IReadOnlyList<string> _manifestPaths = Array.Empty<string>();
    private IReadOnlyList<ExperimentComparisonBatchResult> _batches =
        Array.Empty<ExperimentComparisonBatchResult>();
    private IReadOnlyList<ExperimentComparisonBatchScanError> _errors =
        Array.Empty<ExperimentComparisonBatchScanError>();
    private IReadOnlyList<ExperimentComparisonReport> _reports =
        Array.Empty<ExperimentComparisonReport>();
    private ExperimentComparisonSummary? _summary;

    public ExperimentComparisonBatchScanResult(
        IReadOnlyList<string> manifestPaths,
        IReadOnlyList<ExperimentComparisonBatchResult> batches,
        IReadOnlyList<ExperimentComparisonBatchScanError> errors,
        IReadOnlyList<ExperimentComparisonReport> reports,
        ExperimentComparisonSummary? summary)
    {
        ManifestPaths = manifestPaths;
        Batches = batches;
        Errors = errors;
        Reports = reports;
        Summary = summary;
    }

    public IReadOnlyList<string> ManifestPaths
    {
        get => _manifestPaths;
        init => _manifestPaths = ExperimentComparisonCollections.SnapshotList(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public IReadOnlyList<ExperimentComparisonBatchResult> Batches
    {
        get => _batches;
        init => _batches = ExperimentComparisonCollections.SnapshotList(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

    public IReadOnlyList<ExperimentComparisonBatchScanError> Errors
    {
        get => _errors;
        init => _errors = ExperimentComparisonCollections.SnapshotList(
            value ?? throw new ArgumentNullException(nameof(value)));
    }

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

    public void Deconstruct(
        out IReadOnlyList<string> ManifestPaths,
        out IReadOnlyList<ExperimentComparisonBatchResult> Batches,
        out IReadOnlyList<ExperimentComparisonBatchScanError> Errors,
        out IReadOnlyList<ExperimentComparisonReport> Reports,
        out ExperimentComparisonSummary? Summary)
    {
        ManifestPaths = this.ManifestPaths;
        Batches = this.Batches;
        Errors = this.Errors;
        Reports = this.Reports;
        Summary = this.Summary;
    }
}

/// <summary>从显式清单加载记录并执行逐对比较。</summary>
public static class ExperimentComparisonBatchLoader
{
    public static async Task<ExperimentComparisonBatchResult> LoadAsync(
        string manifestPath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);

        string requestedManifestPath = Path.GetFullPath(manifestPath);
        string fullManifestPath = File.Exists(requestedManifestPath)
            ? SourcePathIdentity.Resolve(requestedManifestPath)
            : requestedManifestPath;
        var manifestFile = new FileInfo(fullManifestPath);
        if (manifestFile.Exists
            && manifestFile.Length > ExperimentComparisonBatchManifestJson.MaxManifestBytes)
        {
            throw new InvalidDataException(
                $"比较批次清单超过 {ExperimentComparisonBatchManifestJson.MaxManifestBytes} 字节上限。");
        }

        string manifestDirectory =
            Path.GetDirectoryName(fullManifestPath)
            ?? throw new InvalidDataException("无法确定比较批次清单目录。");
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            fullManifestPath,
            ExperimentComparisonBatchManifestJson.MaxManifestBytes,
            "比较批次清单",
            cancellationToken);
        ExperimentComparisonBatchManifest manifest =
            ExperimentComparisonBatchManifestJson.Read(json);

        var reports = new List<ExperimentComparisonReport>(manifest.Pairs.Count);
        var resolvedPairs =
            new HashSet<string>(SourcePathIdentity.Comparer);
        var reportSignatures = new HashSet<string>(StringComparer.Ordinal);
        var comparisonIdentities = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < manifest.Pairs.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ExperimentComparisonBatchPair pair = manifest.Pairs[index];
            string baselinePath = ResolvePairPath(
                manifestDirectory,
                pair.BaselinePath,
                index,
                "基线");
            string variantPath = ResolvePairPath(
                manifestDirectory,
                pair.VariantPath,
                index,
                "候选");
            string baselineIdentityPath = ResolveSourceIdentityPath(
                baselinePath,
                index,
                "基线");
            string variantIdentityPath = ResolveSourceIdentityPath(
                variantPath,
                index,
                "候选");
            if (!Path.IsPathRooted(pair.BaselinePath))
            {
                RequireWithinManifestDirectory(
                    manifestDirectory,
                    baselineIdentityPath,
                    index,
                    "基线");
            }

            if (!Path.IsPathRooted(pair.VariantPath))
            {
                RequireWithinManifestDirectory(
                    manifestDirectory,
                    variantIdentityPath,
                    index,
                    "候选");
            }

            if (SourcePathIdentity.Comparer.Equals(
                    baselineIdentityPath,
                    variantIdentityPath))
            {
                throw new InvalidDataException(
                    $"比较批次第 {index + 1} 对的基线与候选是同一文件。");
            }

            string resolvedKey =
                $"{baselineIdentityPath}\0{variantIdentityPath}";
            if (!resolvedPairs.Add(resolvedKey))
            {
                throw new InvalidDataException(
                    $"比较批次第 {index + 1} 对解析后与其他记录对重复。");
            }

            try
            {
                string baselineJson =
                    await ExperimentComparisonBatchFileChecksum.ReadVerifiedTextAsync(
                        baselineIdentityPath,
                        pair.BaselineSha256,
                        cancellationToken);
                string variantJson =
                    await ExperimentComparisonBatchFileChecksum.ReadVerifiedTextAsync(
                        variantIdentityPath,
                        pair.VariantSha256,
                        cancellationToken);
                ExperimentRecord baseline = ExperimentRecordReader.Read(baselineJson);
                ExperimentRecord variant = ExperimentRecordReader.Read(variantJson);
                ExperimentComparisonReport report =
                    ExperimentComparisonEvaluator.Compare(baseline, variant);
                if (ExperimentComparisonIdentity.TryCreate(
                        report,
                        out string identity) &&
                    !comparisonIdentities.Add(identity))
                {
                    throw new InvalidDataException(
                        $"比较批次第 {index + 1} 对与其他记录对具有" +
                        "相同比较身份和固定上下文。");
                }

                string signature =
                    ExperimentComparisonExporter.Serialize(report);
                if (!reportSignatures.Add(signature))
                {
                    throw new InvalidDataException(
                        $"比较批次第 {index + 1} 对生成了与其他记录对完全相同的比较报告。");
                }

                reports.Add(report);
            }
            catch (Exception ex) when (
                ex is IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                throw new InvalidDataException(
                    $"比较批次第 {index + 1} 对读取或校验失败：" +
                    $"{pair.BaselinePath} / {pair.VariantPath}",
                    ex);
            }
        }

        return new ExperimentComparisonBatchResult(
            fullManifestPath,
            manifest,
            reports.AsReadOnly(),
            ExperimentComparisonBatchEvaluator.Summarize(reports));
    }

    private static string ResolvePairPath(
        string manifestDirectory,
        string path,
        int pairIndex,
        string role)
    {
        try
        {
            if (Path.IsPathRooted(path))
            {
                return Path.GetFullPath(path);
            }

            string fullPath = Path.GetFullPath(
                Path.Combine(manifestDirectory, path));
            RequireWithinManifestDirectory(
                manifestDirectory,
                fullPath,
                pairIndex,
                role);
            return fullPath;
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or NotSupportedException
            or PathTooLongException)
        {
            throw new InvalidDataException(
                $"比较批次第 {pairIndex + 1} 对的{role}路径无法解析。",
                exception);
        }
    }

    private static void RequireWithinManifestDirectory(
        string manifestDirectory,
        string path,
        int pairIndex,
        string role)
    {
        string relative = Path.GetRelativePath(manifestDirectory, path);
        if (string.Equals(relative, "..", StringComparison.Ordinal) ||
            relative.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal) ||
            relative.StartsWith(
                $"..{Path.AltDirectorySeparatorChar}",
                StringComparison.Ordinal) ||
            Path.IsPathRooted(relative))
        {
            throw new InvalidDataException(
                $"比较批次第 {pairIndex + 1} 对的{role}相对路径超出清单目录。");
        }
    }

    private static string ResolveSourceIdentityPath(
        string fullPath,
        int pairIndex,
        string role)
    {
        try
        {
            return SourcePathIdentity.Resolve(fullPath);
        }
        catch (Exception exception) when (
            exception is ArgumentException
            or IOException
            or NotSupportedException
            or PathTooLongException
            or UnauthorizedAccessException)
        {
            throw new InvalidDataException(
                $"比较批次第 {pairIndex + 1} 对的{role}路径无法解析最终文件身份。",
                exception);
        }
    }
}

/// <summary>
/// 扫描目录中的显式批次清单并合并结果。不会把普通实验导出文件推断为比较对。
/// </summary>
public static class ExperimentComparisonBatchDirectoryScanner
{
    public const int MaxFilesScanned = 10_000;

    public static async Task<ExperimentComparisonBatchScanResult> ScanAsync(
        string directory,
        bool recursive = true,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        string requestedDirectory = Path.GetFullPath(directory);
        if (!Directory.Exists(requestedDirectory))
        {
            throw new DirectoryNotFoundException(
                $"比较批次目录不存在：{requestedDirectory}");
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
            return new ExperimentComparisonBatchScanResult(
                Array.Empty<string>(),
                Array.Empty<ExperimentComparisonBatchResult>(),
                new[]
                {
                    new ExperimentComparisonBatchScanError(
                        fullDirectory,
                        ExperimentComparisonDiagnosticText.Format(
                            $"无法扫描比较批次目录：{ex.Message}",
                            "无法扫描比较批次目录。")),
                },
                Array.Empty<ExperimentComparisonReport>(),
                null);
        }

        if (files.Length > MaxFilesScanned)
        {
            return new ExperimentComparisonBatchScanResult(
                Array.Empty<string>(),
                Array.Empty<ExperimentComparisonBatchResult>(),
                new[]
                {
                    new ExperimentComparisonBatchScanError(
                        fullDirectory,
                        $"目录 JSON 文件数超过 {MaxFilesScanned}。"),
                },
                Array.Empty<ExperimentComparisonReport>(),
                null);
        }

        Array.Sort(files, StringComparer.Ordinal);

        var manifestPaths = new List<string>();
        var batches = new List<ExperimentComparisonBatchResult>();
        var errors = new List<ExperimentComparisonBatchScanError>();
        var reports = new List<ExperimentComparisonReport>();
        var reportSignatures = new HashSet<string>(StringComparer.Ordinal);
        var comparisonIdentities = new HashSet<string>(StringComparer.Ordinal);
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
                if (Path.GetFileName(file).Contains(
                        "comparison-batch",
                        StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new ExperimentComparisonBatchScanError(
                        file,
                        ExperimentComparisonDiagnosticText.Format(
                            ex.Message,
                            "无法解析比较批次清单的最终路径。")));
                }

                continue;
            }

            if (!sourcePaths.Add(sourcePath))
            {
                errors.Add(new ExperimentComparisonBatchScanError(
                    sourcePath,
                    "同一比较批次清单通过多个路径别名被扫描。"));
                continue;
            }

            bool recognized;
            try
            {
                string json = await BoundedTextFileReader.ReadAllTextAsync(
                    sourcePath,
                    ExperimentComparisonBatchManifestJson.MaxManifestBytes,
                    "目录扫描 JSON",
                    cancellationToken);
                using JsonDocument document = JsonDocument.Parse(json);
                recognized = document.RootElement.ValueKind
                        == JsonValueKind.Object
                    && JsonPropertyLookup.TryGetProperty(
                        document.RootElement,
                        "formatVersion",
                        out JsonElement version)
                    && version.ValueKind == JsonValueKind.String
                    && string.Equals(
                        version.GetString(),
                        ExperimentComparisonBatchManifestFormat.CurrentVersion,
                        StringComparison.Ordinal);
            }
            catch (Exception ex) when (
                ex is JsonException
                or IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                if (Path.GetFileName(sourcePath).Contains(
                        "comparison-batch",
                        StringComparison.OrdinalIgnoreCase))
                {
                    errors.Add(new ExperimentComparisonBatchScanError(
                        sourcePath,
                        ExperimentComparisonDiagnosticText.Format(
                            ex.Message,
                            "读取比较批次清单失败。")));
                }

                continue;
            }

            if (!recognized)
            {
                continue;
            }

            manifestPaths.Add(sourcePath);
            try
            {
                ExperimentComparisonBatchResult batch =
                    await ExperimentComparisonBatchLoader.LoadAsync(
                        sourcePath,
                        cancellationToken);
                string[] signatures = batch.Reports
                    .Select(report =>
                        ExperimentComparisonExporter.Serialize(report))
                    .ToArray();
                var identities =
                    new List<string>(batch.Reports.Count);
                foreach (ExperimentComparisonReport report in batch.Reports)
                {
                    if (ExperimentComparisonIdentity.TryCreate(
                            report,
                            out string identity))
                    {
                        identities.Add(identity);
                    }
                }

                if (signatures.Any(reportSignatures.Contains)
                    || identities.Any(comparisonIdentities.Contains))
                {
                    throw new InvalidDataException(
                        "批次包含与其他已加载批次重复的比较报告或比较身份。");
                }

                batches.Add(batch);
                reports.AddRange(batch.Reports);
                reportSignatures.UnionWith(signatures);
                comparisonIdentities.UnionWith(identities);
            }
            catch (Exception ex) when (
                ex is IOException
                or UnauthorizedAccessException
                or InvalidDataException)
            {
                errors.Add(new ExperimentComparisonBatchScanError(
                    sourcePath,
                    ExperimentComparisonDiagnosticText.Format(
                        ex.Message,
                        "加载比较批次清单失败。")));
            }
        }

        return new ExperimentComparisonBatchScanResult(
            manifestPaths.AsReadOnly(),
            batches.AsReadOnly(),
            errors.AsReadOnly(),
            reports.AsReadOnly(),
            reports.Count == 0
                ? null
                : ExperimentComparisonBatchEvaluator.Summarize(reports));
    }
}
