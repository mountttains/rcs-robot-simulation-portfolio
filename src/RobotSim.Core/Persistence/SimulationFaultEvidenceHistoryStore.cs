using System.Globalization;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Persistence;

public sealed record SimulationFaultEvidenceHistoryEntry(
    string Path,
    long SavedAtUtcTicks,
    string Source,
    string Code,
    long TickCount,
    double SimulatedSeconds,
    int RobotCount,
    long FaultTransitionSequence,
    long? ResetTransitionSequence,
    bool IsManuallyReset);

public sealed record SimulationFaultEvidenceHistoryPage
{
    public SimulationFaultEvidenceHistoryPage(
        IReadOnlyList<SimulationFaultEvidenceHistoryEntry> entries,
        int offset,
        int pageSize,
        bool hasMore)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (offset < 0
            || pageSize is < 1 or > JsonSimulationFaultEvidenceHistoryStore.MaxEntries
            || entries.Count > pageSize)
        {
            throw new ArgumentException(
                "故障证据历史分页结果包含非法偏移、页大小或条目数量。");
        }

        Entries = Array.AsReadOnly(entries.ToArray());
        Offset = offset;
        PageSize = pageSize;
        HasMore = hasMore;
    }

    public IReadOnlyList<SimulationFaultEvidenceHistoryEntry> Entries { get; }

    public int Offset { get; }

    public int PageSize { get; }

    public bool HasMore { get; }
}

public interface ISimulationFaultEvidenceHistoryStore
{
    Task<SimulationFaultEvidenceHistoryEntry> SaveAsync(
        string directory,
        SimulationFaultEvidence evidence,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultEvidenceDocument> ReadLatestAsync(
        string directory,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultEvidenceHistoryPage> ListPageAsync(
        string directory,
        int offset,
        int pageSize,
        CancellationToken cancellationToken = default);

    Task<SimulationFaultEvidenceDocument> ReadEntryAsync(
        SimulationFaultEvidenceHistoryEntry entry,
        CancellationToken cancellationToken = default);
}

/// <summary>本地故障证据历史目录候选实现，不定义生产保留期。</summary>
public sealed class JsonSimulationFaultEvidenceHistoryStore :
    ISimulationFaultEvidenceHistoryStore
{
    public const int MaxEntries = 10_000;
    public const int MaxDiscoveredFiles = 100_000;
    private const string FilePrefix = "fault-evidence-";
    private const string FileExtension = ".json";

    private readonly ISimulationFaultEvidenceStore _fileStore;

    public JsonSimulationFaultEvidenceHistoryStore(
        ISimulationFaultEvidenceStore? fileStore = null)
    {
        _fileStore = fileStore ?? new JsonSimulationFaultEvidenceStore();
    }

    public async Task<SimulationFaultEvidenceHistoryEntry> SaveAsync(
        string directory,
        SimulationFaultEvidence evidence,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(evidence);

        string fullDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullDirectory);
        long savedAtUtcTicks = DateTime.UtcNow.Ticks;
        string path = Path.Combine(
            fullDirectory,
            BuildFileName(
                savedAtUtcTicks,
                evidence.TickCount,
                Guid.NewGuid().ToString("N")));
        await _fileStore.SaveAsync(
            path,
            evidence,
            cancellationToken);
        return ToEntry(path, savedAtUtcTicks, evidence);
    }

    public async Task<SimulationFaultEvidenceDocument> ReadLatestAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        FaultEvidenceFile[] files = FindExistingFiles(directory);
        if (files.Length == 0)
        {
            throw new FileNotFoundException(
                "故障证据历史目录中没有记录。",
                directory);
        }

        return await ReadDocumentAsync(
            files[0],
            cancellationToken);
    }

    public async Task<SimulationFaultEvidenceHistoryPage> ListPageAsync(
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
                $"故障证据历史分页大小必须在 1..{MaxEntries} 内。");
        }

        FaultEvidenceFile[] pageFiles = FindExistingFiles(directory)
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        bool hasMore = pageFiles.Length > pageSize;
        var entries =
            new List<SimulationFaultEvidenceHistoryEntry>(pageSize);
        foreach (FaultEvidenceFile file in pageFiles.Take(pageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            SimulationFaultEvidenceDocument document =
                await ReadDocumentAsync(file, cancellationToken);
            entries.Add(ToEntry(file, document));
        }

        return new SimulationFaultEvidenceHistoryPage(
            entries,
            offset,
            pageSize,
            hasMore);
    }

    public async Task<SimulationFaultEvidenceDocument> ReadEntryAsync(
        SimulationFaultEvidenceHistoryEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!TryParseFileName(
                Path.GetFileName(entry.Path),
                out long savedAtUtcTicks,
                out long tickCount))
        {
            throw new ArgumentException(
                "故障证据历史条目路径不符合目录命名规则。",
                nameof(entry));
        }

        SimulationFaultEvidenceDocument document =
            await ReadDocumentAsync(
                new FaultEvidenceFile(
                    entry.Path,
                    savedAtUtcTicks,
                    tickCount),
                cancellationToken);
        if (!string.Equals(
                document.Code,
                entry.Code,
                StringComparison.Ordinal)
            || !string.Equals(
                document.Source,
                entry.Source,
                StringComparison.Ordinal)
            || document.TickCount != entry.TickCount
            || document.SimulatedSeconds != entry.SimulatedSeconds
            || document.RobotIds.Count != entry.RobotCount
            || document.FaultTransitionSequence
                != entry.FaultTransitionSequence
            || document.ResetTransitionSequence
                != entry.ResetTransitionSequence
            || document.IsManuallyReset != entry.IsManuallyReset)
        {
            throw new InvalidDataException(
                "故障证据历史条目元数据与文件正文不一致。");
        }

        return document;
    }

    private static async Task<SimulationFaultEvidenceDocument>
        ReadDocumentAsync(
            FaultEvidenceFile file,
            CancellationToken cancellationToken)
    {
        SimulationFaultEvidenceReadResult result =
            await SimulationFaultEvidenceReader.ReadAsync(
                file.Path,
                cancellationToken);
        if (!result.Success || result.Document is null)
        {
            throw new InvalidDataException(
                "故障证据历史文件验证失败：" +
                string.Join("；", result.Errors));
        }

        if (result.Document.TickCount != file.TickCount)
        {
            throw new InvalidDataException(
                "故障证据历史文件名 tick 与文件正文不一致。");
        }

        return result.Document;
    }

    private static FaultEvidenceFile[] FindExistingFiles(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return Array.Empty<FaultEvidenceFile>();
        }

        FaultEvidenceFile[] files = Directory
            .EnumerateFiles(directory)
            .Where(path =>
            {
                if (!TryParseFileName(
                        Path.GetFileName(path),
                        out long savedAtUtcTicks,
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
                    out long tickCount);
                return new FaultEvidenceFile(
                    path,
                    savedAtUtcTicks,
                    tickCount);
            })
            .Take(MaxDiscoveredFiles + 1)
            .ToArray();
        if (files.Length > MaxDiscoveredFiles)
        {
            throw new InvalidDataException(
                $"故障证据历史目录匹配文件超过 {MaxDiscoveredFiles} 个。");
        }

        return files
            .OrderByDescending(file => file.SavedAtUtcTicks)
            .ThenByDescending(file => file.TickCount)
            .ThenByDescending(
                file => Path.GetFileName(file.Path),
                StringComparer.Ordinal)
            .ToArray();
    }

    private static SimulationFaultEvidenceHistoryEntry ToEntry(
        string path,
        long savedAtUtcTicks,
        SimulationFaultEvidence evidence) =>
        new(
            path,
            savedAtUtcTicks,
            evidence.Source.ToString(),
            evidence.Code,
            evidence.TickCount,
            evidence.SimulatedSeconds,
            evidence.RobotIds.Count,
            evidence.FaultTransitionSequence,
            evidence.ResetTransitionSequence,
            evidence.IsManuallyReset);

    private static SimulationFaultEvidenceHistoryEntry ToEntry(
        FaultEvidenceFile file,
        SimulationFaultEvidenceDocument document) =>
        new(
            file.Path,
            file.SavedAtUtcTicks,
            document.Source,
            document.Code,
            document.TickCount,
            document.SimulatedSeconds,
            document.RobotIds.Count,
            document.FaultTransitionSequence,
            document.ResetTransitionSequence,
            document.IsManuallyReset);

    private static string BuildFileName(
        long savedAtUtcTicks,
        long tickCount,
        string fileId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{FilePrefix}{savedAtUtcTicks:D19}-{tickCount:D20}-{fileId}{FileExtension}");

    private static bool TryParseFileName(
        string fileName,
        out long savedAtUtcTicks,
        out long tickCount)
    {
        savedAtUtcTicks = 0;
        tickCount = 0;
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
        return IsAsciiDigits(savedAtText)
            && IsAsciiDigits(tickText)
            && IsAsciiHex(fileId)
            && long.TryParse(savedAtText, out savedAtUtcTicks)
            && long.TryParse(tickText, out tickCount);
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

    private readonly record struct FaultEvidenceFile(
        string Path,
        long SavedAtUtcTicks,
        long TickCount);
}

