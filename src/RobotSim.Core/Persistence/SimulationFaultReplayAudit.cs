using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Persistence;

public static class SimulationFaultReplayAuditFormat
{
    public const string CurrentVersion = "rcs-fault-replay-audit-v1";
}

/// <summary>
/// 一次受限故障重放及其原始证据、候选现场的不可变审计记录。
/// </summary>
public sealed record SimulationFaultReplayAudit(
    [property: JsonRequired] string SchemaVersion,
    [property: JsonRequired] string AuditId,
    [property: JsonRequired] string ScenarioId,
    [property: JsonRequired] string TargetSource,
    [property: JsonRequired] string TargetCode,
    [property: JsonRequired] long SourceTickCount,
    [property: JsonRequired] double SourceSimulatedSeconds,
    [property: JsonRequired] long SourceFaultTransitionSequence,
    [property: JsonRequired] long? SourceResetTransitionSequence,
    [property: JsonRequired] long CandidateTickCount,
    [property: JsonRequired] double CandidateSimulatedSeconds,
    [property: JsonRequired] long StartTick,
    [property: JsonRequired] long MaximumAdditionalTicks,
    [property: JsonRequired] long DeadlineTick,
    [property: JsonRequired] string Status,
    [property: JsonRequired] string? ObservedSource,
    [property: JsonRequired] string? ObservedCode,
    [property: JsonRequired] long? ObservedTick,
    [property: JsonRequired] long? ObservedFaultTransitionSequence)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FailureReason { get; init; }
}

public static class SimulationFaultReplayAuditFactory
{
    public static SimulationFaultReplayAudit Create(
        SimulationFaultEvidenceDocument sourceEvidence,
        TaskRepositoryDocument candidate,
        SimulationFaultReplayExecution execution,
        string auditId,
        SimulationFaultEvidence? observedEvidence = null)
    {
        ArgumentNullException.ThrowIfNull(sourceEvidence);
        ArgumentNullException.ThrowIfNull(candidate);
        ArgumentNullException.ThrowIfNull(execution);
        if (!Guid.TryParseExact(auditId, "N", out Guid parsedAuditId))
        {
            throw new ArgumentException(
                "审计 ID 必须是 32 位十六进制 GUID。",
                nameof(auditId));
        }

        if (!execution.IsTerminal)
        {
            throw new ArgumentException(
                "只有已终止的重放才能生成审计记录。",
                nameof(execution));
        }

        SimulationFaultReplayContextDocument replayContext =
            sourceEvidence.ReplayContext ??
            throw new InvalidDataException(
                "原始故障证据缺少重放上下文。");
        if (!string.Equals(
                replayContext.ScenarioId,
                candidate.ScenarioId,
                StringComparison.Ordinal)
            || candidate.TickCount != execution.StartTick)
        {
            throw new InvalidDataException(
                "重放候选场景或起始 tick 与原始证据不一致。");
        }

        string? observedSource = execution.ObservedSource;
        string? observedCode = execution.ObservedCode;
        long? observedTick = execution.ObservedTick;
        if (observedSource is not null)
        {
            if (observedEvidence is null
                || !string.Equals(
                    observedSource,
                    observedEvidence.Source.ToString(),
                    StringComparison.Ordinal)
                || !string.Equals(
                    observedCode,
                    observedEvidence.Code,
                    StringComparison.Ordinal)
                || observedTick != observedEvidence.TickCount)
            {
                throw new InvalidDataException(
                    "重放观察结果与实际故障证据不一致。");
            }
        }
        else if (observedEvidence is not null)
        {
            throw new InvalidDataException(
                "重放记录没有观察故障码，但提供了故障证据。");
        }

        var audit = new SimulationFaultReplayAudit(
            SimulationFaultReplayAuditFormat.CurrentVersion,
            parsedAuditId.ToString("N"),
            replayContext.ScenarioId,
            execution.Source,
            execution.ExpectedCode,
            sourceEvidence.TickCount,
            sourceEvidence.SimulatedSeconds,
            sourceEvidence.FaultTransitionSequence,
            sourceEvidence.ResetTransitionSequence,
            candidate.TickCount,
            candidate.SimulatedSeconds,
            execution.StartTick,
            execution.MaximumAdditionalTicks,
            execution.DeadlineTick,
            execution.Status.ToString(),
            observedSource,
            observedCode,
            observedTick,
            observedEvidence?.FaultTransitionSequence)
        {
            FailureReason = execution.FailureReason,
        };
        SimulationFaultReplayAuditReader.Validate(audit);
        return audit;
    }
}

public sealed record SimulationFaultReplayAuditSaveResult(
    string Path,
    long SavedAtUtcTicks);

public sealed record SimulationFaultReplayAuditHistoryEntry(
    string Path,
    long SavedAtUtcTicks,
    string AuditId,
    string ScenarioId,
    string TargetSource,
    string TargetCode,
    long SourceTickCount,
    long CandidateTickCount,
    string Status,
    string? ObservedSource,
    string? ObservedCode,
    long? ObservedTick,
    long? ObservedFaultTransitionSequence);

public sealed record SimulationFaultReplayAuditHistoryPage
{
    public SimulationFaultReplayAuditHistoryPage(
        IReadOnlyList<SimulationFaultReplayAuditHistoryEntry> entries,
        int offset,
        int pageSize,
        bool hasMore)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (offset < 0
            || pageSize is < 1 or > JsonSimulationFaultReplayAuditStore.MaxEntries
            || entries.Count > pageSize
            || entries.Any(entry => entry is null))
        {
            throw new ArgumentException(
                "故障重放审计分页包含非法偏移、页大小或条目数量。");
        }

        Entries = Array.AsReadOnly(entries.ToArray());
        Offset = offset;
        PageSize = pageSize;
        HasMore = hasMore;
    }

    public IReadOnlyList<SimulationFaultReplayAuditHistoryEntry> Entries { get; }

    public int Offset { get; }

    public int PageSize { get; }

    public bool HasMore { get; }
}

public interface ISimulationFaultReplayAuditStore
{
    Task<SimulationFaultReplayAuditSaveResult> SaveAsync(
        string directory,
        SimulationFaultReplayAudit audit,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultReplayAudit> ReadAsync(
        string path,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultReplayAuditHistoryPage> ListPageAsync(
        string directory,
        int offset,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultReplayAudit> ReadEntryAsync(
        SimulationFaultReplayAuditHistoryEntry entry,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultReplayAudit> ReadByAuditIdAsync(
        string directory,
        string auditId,
        CancellationToken cancellationToken = default);
}

public sealed class JsonSimulationFaultReplayAuditStore :
    ISimulationFaultReplayAuditStore
{
    public const int MaxDocumentBytes = 256 * 1024;
    public const int MaxEntries = 10_000;
    public const int MaxDiscoveredFiles = 100_000;
    private const string FilePrefix = "fault-replay-audit-";
    private const string FileExtension = ".json";
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = false,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    public async Task<SimulationFaultReplayAuditSaveResult> SaveAsync(
        string directory,
        SimulationFaultReplayAudit audit,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(audit);
        SimulationFaultReplayAuditReader.Validate(audit);

        string fullDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullDirectory);
        long savedAtUtcTicks = DateTime.UtcNow.Ticks;
        long sortableTick = audit.ObservedTick ?? audit.StartTick;
        string path = Path.Combine(
            fullDirectory,
            string.Create(
                System.Globalization.CultureInfo.InvariantCulture,
                $"{FilePrefix}{savedAtUtcTicks:D19}-{sortableTick:D20}-{audit.AuditId}{FileExtension}"));
        string json = JsonSerializer.Serialize(audit, Options);
        await AtomicTextFileWriter.WriteAllTextAsync(
            path,
            json,
            MaxDocumentBytes,
            "故障重放审计",
            cancellationToken);
        return new SimulationFaultReplayAuditSaveResult(
            path,
            savedAtUtcTicks);
    }

    public async Task<SimulationFaultReplayAudit> ReadAsync(
        string path,
        CancellationToken cancellationToken = default)
    {
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            path,
            MaxDocumentBytes,
            "故障重放审计",
            cancellationToken);
        SimulationFaultReplayAudit? audit;
        try
        {
            audit = JsonSerializer.Deserialize<SimulationFaultReplayAudit>(
                json,
                Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "故障重放审计不是有效 JSON 或字段结构。",
                exception);
        }

        if (audit is null)
        {
            throw new InvalidDataException(
                "故障重放审计根对象为空。");
        }

        SimulationFaultReplayAuditReader.Validate(audit);
        return audit;
    }

    public async Task<SimulationFaultReplayAuditHistoryPage> ListPageAsync(
        string directory,
        int offset,
        int pageSize,
        CancellationToken cancellationToken = default)
    {
        if (offset < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(offset));
        }

        if (pageSize is < 1 or > MaxEntries)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pageSize),
                pageSize,
                $"故障重放审计分页大小必须在 1..{MaxEntries} 内。");
        }

        AuditFile[] pageFiles = FindExistingFiles(directory)
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        bool hasMore = pageFiles.Length > pageSize;
        var entries =
            new List<SimulationFaultReplayAuditHistoryEntry>(pageSize);
        foreach (AuditFile file in pageFiles.Take(pageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SimulationFaultReplayAudit audit =
                await ReadDocumentAsync(file, cancellationToken);
            entries.Add(ToEntry(file, audit));
        }

        return new SimulationFaultReplayAuditHistoryPage(
            entries,
            offset,
            pageSize,
            hasMore);
    }

    public async Task<SimulationFaultReplayAudit> ReadEntryAsync(
        SimulationFaultReplayAuditHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!TryParseFileName(
                Path.GetFileName(entry.Path),
                out long savedAtUtcTicks,
                out long observedTick,
                out string auditId))
        {
            throw new ArgumentException(
                "故障重放审计历史条目路径不符合目录命名规则。",
                nameof(entry));
        }

        if (entry.SavedAtUtcTicks != savedAtUtcTicks
            || !string.Equals(
                entry.AuditId,
                auditId,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "故障重放审计历史条目保存时刻或审计 ID 与文件名不一致。");
        }

        SimulationFaultReplayAudit audit =
            await ReadDocumentAsync(
                new AuditFile(
                    entry.Path,
                    savedAtUtcTicks,
                    observedTick,
                    auditId),
                cancellationToken);
        if (!MatchesEntry(audit, entry))
        {
            throw new InvalidDataException(
                "故障重放审计历史条目元数据与文件正文不一致。");
        }

        return audit;
    }

    public async Task<SimulationFaultReplayAudit> ReadByAuditIdAsync(
        string directory,
        string auditId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Guid.TryParseExact(auditId, "N", out Guid parsed)
            || !string.Equals(
                auditId,
                parsed.ToString("N"),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "审计 ID 必须是规范 32 位小写十六进制 GUID。",
                nameof(auditId));
        }

        AuditFile[] matches = FindExistingFiles(directory)
            .Where(file => string.Equals(
                file.AuditId,
                auditId,
                StringComparison.Ordinal))
            .ToArray();
        if (matches.Length == 0)
        {
            throw new FileNotFoundException(
                $"未找到审计 {auditId}。",
                directory);
        }

        if (matches.Length > 1)
        {
            throw new InvalidDataException(
                $"审计 ID {auditId} 在目录中出现多次。");
        }

        return await ReadDocumentAsync(
            matches[0],
            cancellationToken);
    }

    private static async Task<SimulationFaultReplayAudit> ReadDocumentAsync(
        AuditFile file,
        CancellationToken cancellationToken)
    {
        string json = await BoundedTextFileReader.ReadAllTextAsync(
            file.Path,
            MaxDocumentBytes,
            "故障重放审计",
            cancellationToken);
        SimulationFaultReplayAudit? audit;
        try
        {
            audit = JsonSerializer.Deserialize<SimulationFaultReplayAudit>(
                json,
                Options);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "故障重放审计不是有效 JSON 或字段结构。",
                exception);
        }

        if (audit is null)
        {
            throw new InvalidDataException(
                "故障重放审计根对象为空。");
        }

        SimulationFaultReplayAuditReader.Validate(audit);
        if ((audit.ObservedTick ?? audit.StartTick) != file.ObservedTick
            || !string.Equals(
                audit.AuditId,
                file.AuditId,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "故障重放审计文件名 tick 或审计 ID 与文件正文不一致。");
        }

        return audit;
    }

    private static AuditFile[] FindExistingFiles(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return Array.Empty<AuditFile>();
        }

        AuditFile[] files = Directory
            .EnumerateFiles(directory)
            .Where(path =>
            {
                if (!TryParseFileName(
                        Path.GetFileName(path),
                        out long savedAtUtcTicks,
                        out _,
                        out _)
                    || savedAtUtcTicks < DateTime.MinValue.Ticks
                    || savedAtUtcTicks > DateTime.MaxValue.Ticks)
                {
                    return false;
                }

                FileAttributes attributes = File.GetAttributes(path);
                return (attributes &
                    (FileAttributes.Directory
                        | FileAttributes.System
                        | FileAttributes.ReparsePoint))
                    == 0;
            })
            .Select(path =>
            {
                TryParseFileName(
                    Path.GetFileName(path),
                    out long savedAtUtcTicks,
                    out long observedTick,
                    out string auditId);
                return new AuditFile(
                    path,
                    savedAtUtcTicks,
                    observedTick,
                    auditId);
            })
            .Take(MaxDiscoveredFiles + 1)
            .ToArray();
        if (files.Length > MaxDiscoveredFiles)
        {
            throw new InvalidDataException(
                $"故障重放审计目录匹配文件超过 {MaxDiscoveredFiles} 个。");
        }

        return files
            .OrderByDescending(file => file.SavedAtUtcTicks)
            .ThenByDescending(file => file.ObservedTick)
            .ThenByDescending(
                file => Path.GetFileName(file.Path),
                StringComparer.Ordinal)
            .ToArray();
    }

    private static SimulationFaultReplayAuditHistoryEntry ToEntry(
        AuditFile file,
        SimulationFaultReplayAudit audit) =>
        new(
            file.Path,
            file.SavedAtUtcTicks,
            audit.AuditId,
            audit.ScenarioId,
            audit.TargetSource,
            audit.TargetCode,
            audit.SourceTickCount,
            audit.CandidateTickCount,
            audit.Status,
            audit.ObservedSource,
            audit.ObservedCode,
            audit.ObservedTick,
            audit.ObservedFaultTransitionSequence);

    private static bool MatchesEntry(
        SimulationFaultReplayAudit audit,
        SimulationFaultReplayAuditHistoryEntry entry) =>
        string.Equals(
            audit.AuditId,
            entry.AuditId,
            StringComparison.Ordinal)
        && string.Equals(
            audit.ScenarioId,
            entry.ScenarioId,
            StringComparison.Ordinal)
        && string.Equals(
            audit.TargetSource,
            entry.TargetSource,
            StringComparison.Ordinal)
        && string.Equals(
            audit.TargetCode,
            entry.TargetCode,
            StringComparison.Ordinal)
        && audit.SourceTickCount == entry.SourceTickCount
        && audit.CandidateTickCount == entry.CandidateTickCount
        && string.Equals(
            audit.Status,
            entry.Status,
            StringComparison.Ordinal)
        && string.Equals(
            audit.ObservedSource,
            entry.ObservedSource,
            StringComparison.Ordinal)
        && string.Equals(
            audit.ObservedCode,
            entry.ObservedCode,
            StringComparison.Ordinal)
        && audit.ObservedTick == entry.ObservedTick
        && audit.ObservedFaultTransitionSequence
            == entry.ObservedFaultTransitionSequence;

    private static bool TryParseFileName(
        string fileName,
        out long savedAtUtcTicks,
        out long observedTick,
        out string auditId)
    {
        savedAtUtcTicks = 0;
        observedTick = 0;
        auditId = string.Empty;
        if (!fileName.StartsWith(FilePrefix, StringComparison.Ordinal)
            || !fileName.EndsWith(FileExtension, StringComparison.Ordinal))
        {
            return false;
        }

        string identityText = fileName[
            FilePrefix.Length..
            ^FileExtension.Length];
        if (identityText.Length != 73
            || identityText[19] != '-'
            || identityText[40] != '-')
        {
            return false;
        }

        ReadOnlySpan<char> savedAtText =
            identityText.AsSpan(0, 19);
        ReadOnlySpan<char> tickText =
            identityText.AsSpan(20, 20);
        ReadOnlySpan<char> fileId = identityText.AsSpan(41, 32);
        bool valid = IsAsciiDigits(savedAtText)
            && IsAsciiDigits(tickText)
            && IsAsciiHex(fileId)
            && long.TryParse(savedAtText, out savedAtUtcTicks)
            && long.TryParse(tickText, out observedTick);
        if (valid)
        {
            auditId = fileId.ToString();
        }

        return valid;
    }

    private static bool IsAsciiDigits(ReadOnlySpan<char> value)
    {
        foreach (char character in value)
        {
            if (character is < '0' or > '9')
            {
                return false;
            }
        }

        return value.Length > 0;
    }

    private static bool IsAsciiHex(ReadOnlySpan<char> value)
    {
        foreach (char character in value)
        {
            if (character is not (>= '0' and <= '9')
                && character is not (>= 'a' and <= 'f')
                && character is not (>= 'A' and <= 'F'))
            {
                return false;
            }
        }

        return value.Length == 32;
    }

    private readonly record struct AuditFile(
        string Path,
        long SavedAtUtcTicks,
        long ObservedTick,
        string AuditId);
}

public static class SimulationFaultReplayAuditReader
{
    public static void Validate(SimulationFaultReplayAudit audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        if (!string.Equals(
                audit.SchemaVersion,
                SimulationFaultReplayAuditFormat.CurrentVersion,
                StringComparison.Ordinal)
            || !IsCanonicalAuditId(audit.AuditId)
            || !IsIdentifier(audit.ScenarioId)
            || !IsIdentifier(audit.TargetSource)
            || !SimulationFaultReplayExecution.IsReplayableSource(
                audit.TargetSource)
            || !IsIdentifier(audit.TargetCode)
            || audit.SourceTickCount < 0
            || !IsNonNegativeFinite(audit.SourceSimulatedSeconds)
            || audit.SourceFaultTransitionSequence < 0
            || audit.SourceResetTransitionSequence is < 0
            || audit.CandidateTickCount < 0
            || !IsNonNegativeFinite(audit.CandidateSimulatedSeconds)
            || audit.StartTick != audit.CandidateTickCount
            || audit.MaximumAdditionalTicks < 1
            || audit.StartTick > long.MaxValue - audit.MaximumAdditionalTicks
            || audit.DeadlineTick != audit.StartTick + audit.MaximumAdditionalTicks
            || !TryParseTerminalStatus(audit.Status, out var status)
            || (audit.ObservedSource is null) != (audit.ObservedCode is null)
            || audit.ObservedSource is not null && !IsIdentifier(audit.ObservedSource)
            || audit.ObservedCode is not null && !IsIdentifier(audit.ObservedCode)
            || audit.ObservedTick is < 0
            || audit.ObservedTick is { } observedTick
                && observedTick < audit.StartTick
            || audit.ObservedFaultTransitionSequence is < 0
            || audit.FailureReason is not null
                && !IsMessage(audit.FailureReason)
            || (status == SimulationFaultReplayExecutionStatus.ObservationFailed)
                != (audit.FailureReason is not null))
        {
            throw new InvalidDataException(
                "故障重放审计包含非法版本、身份、时间或终态字段。");
        }

        if (status == SimulationFaultReplayExecutionStatus.Succeeded
            && (!string.Equals(
                    audit.ObservedSource,
                    audit.TargetSource,
                    StringComparison.Ordinal)
                || !string.Equals(
                    audit.ObservedCode,
                    audit.TargetCode,
                    StringComparison.Ordinal)
                || audit.ObservedTick is null
                || audit.ObservedFaultTransitionSequence is null))
        {
            throw new InvalidDataException(
                "成功重放审计未记录匹配来源、故障码、tick 和迁移序号。");
        }

        if (status == SimulationFaultReplayExecutionStatus.DifferentFault
            && (audit.ObservedSource is null
                || audit.ObservedCode is null
                || audit.ObservedTick is null
                || audit.ObservedFaultTransitionSequence is null
                || string.Equals(
                    audit.ObservedSource,
                    audit.TargetSource,
                    StringComparison.Ordinal)
                && string.Equals(
                    audit.ObservedCode,
                    audit.TargetCode,
                    StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                "不同故障审计没有记录可区分的实际故障。");
        }

        if (status == SimulationFaultReplayExecutionStatus.HostFaultWithoutEvidence
            && audit.ObservedCode is not null)
        {
            throw new InvalidDataException(
                "无证据宿主故障审计不得携带观察故障码。");
        }

        if (audit.ObservedFaultTransitionSequence is not null
            && audit.ObservedCode is null)
        {
            throw new InvalidDataException(
                "重放审计迁移序号要求同时记录实际故障码。");
        }
    }

    private static bool TryParseTerminalStatus(
        string? value,
        out SimulationFaultReplayExecutionStatus status) =>
        Enum.TryParse(value, ignoreCase: false, out status)
        && Enum.IsDefined(status)
        && status != SimulationFaultReplayExecutionStatus.Running
        && string.Equals(
            value,
            status.ToString(),
            StringComparison.Ordinal);

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsNonNegativeFinite(double value) =>
        double.IsFinite(value) && value >= 0.0;

    private static bool IsMessage(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 4_096
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsCanonicalAuditId(string? value) =>
        Guid.TryParseExact(value, "N", out Guid auditId)
        && string.Equals(
            value,
            auditId.ToString("N"),
            StringComparison.Ordinal);
}

/// <summary>格式化已校验的重放审计记录，供只读检查界面展示。</summary>
public static class SimulationFaultReplayAuditInspectionFormatter
{
    public static string Format(SimulationFaultReplayAudit audit)
    {
        ArgumentNullException.ThrowIfNull(audit);
        SimulationFaultReplayAuditReader.Validate(audit);
        string conclusion = audit.Status switch
        {
            nameof(SimulationFaultReplayExecutionStatus.Succeeded) =>
                $"成功 · 实际故障 {audit.ObservedSource}/{audit.ObservedCode}",
            nameof(SimulationFaultReplayExecutionStatus.DifferentFault) =>
                $"命中不同故障 · {audit.ObservedSource}/{audit.ObservedCode}",
            nameof(SimulationFaultReplayExecutionStatus.TimedOut) =>
                "超时 · 未命中目标故障",
            nameof(SimulationFaultReplayExecutionStatus.Stopped) =>
                "已停止 · 未确认目标故障",
            nameof(SimulationFaultReplayExecutionStatus.ObservationFailed) =>
                $"观察失败 · {audit.FailureReason}",
            nameof(SimulationFaultReplayExecutionStatus.HostFaultWithoutEvidence) =>
                "宿主故障 · 无故障证据",
            _ => "未知终态",
        };
        return string.Join(
            Environment.NewLine,
            $"审计版本：{audit.SchemaVersion}",
            $"审计 ID：{audit.AuditId}",
            $"结论：{conclusion}",
            $"场景：{audit.ScenarioId}",
            $"目标：{audit.TargetSource}/{audit.TargetCode}",
            $"原始证据：tick {audit.SourceTickCount} · " +
            $"仿真 {audit.SourceSimulatedSeconds:0.###} s · " +
            $"故障迁移 #{audit.SourceFaultTransitionSequence} · " +
            $"复位迁移 #{audit.SourceResetTransitionSequence?.ToString() ?? "-"}",
            $"候选现场：tick {audit.CandidateTickCount} · " +
            $"仿真 {audit.CandidateSimulatedSeconds:0.###} s",
            $"执行窗口：{audit.StartTick}..{audit.DeadlineTick} · " +
            $"附加上限 {audit.MaximumAdditionalTicks} tick",
            $"终态：{audit.Status}",
            $"实际观察：{audit.ObservedSource ?? "-"}/{audit.ObservedCode ?? "-"} · " +
            $"tick {audit.ObservedTick?.ToString() ?? "-"} · " +
            $"故障迁移 #{audit.ObservedFaultTransitionSequence?.ToString() ?? "-"}" +
            (audit.FailureReason is null
                ? string.Empty
                : Environment.NewLine + $"失败原因：{audit.FailureReason}"));
    }
}
