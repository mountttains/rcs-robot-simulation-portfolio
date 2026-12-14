using System.Globalization;

namespace RobotSim.Core.Persistence;

public sealed record TaskFlowHistoryEntry(
    string Path,
    long SavedAtUtcTicks,
    long SnapshotVersion,
    string ScenarioId,
    long TickCount,
    double SimulatedSeconds,
    int TaskCount,
    int EventCount);

public sealed record TaskFlowHistoryPage
{
    public TaskFlowHistoryPage(
        IReadOnlyList<TaskFlowHistoryEntry> entries,
        int offset,
        int pageSize,
        bool hasMore)
    {
        ArgumentNullException.ThrowIfNull(entries);
        if (offset < 0
            || pageSize is < 1 or > JsonTaskFlowHistoryStore.MaxEntries
            || entries.Count > pageSize)
        {
            throw new ArgumentException(
                "任务流历史分页结果包含非法偏移、页大小或条目数量。");
        }

        Entries = Array.AsReadOnly(entries.ToArray());
        Offset = offset;
        PageSize = pageSize;
        HasMore = hasMore;
    }

    public IReadOnlyList<TaskFlowHistoryEntry> Entries { get; }

    public int Offset { get; }

    public int PageSize { get; }

    public bool HasMore { get; }
}

public interface ITaskFlowHistoryStore
{
    Task<TaskFlowHistoryEntry> SaveAsync(
        string directory,
        TaskFlowSnapshot snapshot,
        CancellationToken cancellationToken = default);

    Task<TaskFlowSnapshot> ReadLatestAsync(
        string directory,
        CancellationToken cancellationToken = default);

    Task<TaskFlowSnapshot> ReadVersionAsync(
        string directory,
        long snapshotVersion,
        string? scenarioId = null,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TaskFlowHistoryEntry>> ListAsync(
        string directory,
        int maxEntries,
        CancellationToken cancellationToken = default);

    Task<TaskFlowHistoryPage> ListPageAsync(
        string directory,
        int offset,
        int pageSize,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// 按保存时刻、任务流快照版本和随机标识命名的本地 JSON 历史目录候选实现。
/// </summary>
/// <remarks>
/// 本实现不自动删除旧记录，也不定义生产保留期；目录满、介质选择与保留策略仍需人工决策。
/// 快照版本在单个场景宿主内单调；多场景历史应按目录隔离，跨场景条目以场景号和保存时刻共同解释。
/// </remarks>
public sealed class JsonTaskFlowHistoryStore : ITaskFlowHistoryStore
{
    public const int MaxEntries = 10_000;
    public const int MaxDiscoveredFiles = 100_000;
    private const string FilePrefix = "task-flow-";
    private const string FileExtension = ".json";

    private readonly ITaskFlowStore _fileStore;

    public JsonTaskFlowHistoryStore(ITaskFlowStore? fileStore = null)
    {
        _fileStore = fileStore ?? new JsonTaskFlowStore();
    }

    public async Task<TaskFlowHistoryEntry> SaveAsync(
        string directory,
        TaskFlowSnapshot snapshot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        ArgumentNullException.ThrowIfNull(snapshot);

        string fullDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(fullDirectory);
        long savedAtUtcTicks = DateTime.UtcNow.Ticks;
        string path = Path.Combine(
            fullDirectory,
            BuildFileName(
                savedAtUtcTicks,
                snapshot.SnapshotVersion,
                Guid.NewGuid().ToString("N")));

        await _fileStore.SaveAsync(
            path,
            snapshot,
            cancellationToken);
        return ToEntry(
            path,
            savedAtUtcTicks,
            snapshot);
    }

    public async Task<TaskFlowSnapshot> ReadLatestAsync(
        string directory,
        CancellationToken cancellationToken = default)
    {
        HistoryFile[] candidates = FindExistingFiles(directory);
        if (candidates.Length == 0)
        {
            throw new FileNotFoundException(
                "任务流历史目录中没有快照。",
                directory);
        }

        HistoryFile latest = candidates[0];
        TaskFlowSnapshot snapshot =
            await _fileStore.ReadAsync(
                latest.Path,
                cancellationToken);
        if (snapshot.SnapshotVersion != latest.SnapshotVersion)
        {
            throw new InvalidDataException(
                "任务流历史文件名版本与快照正文版本不一致。");
        }

        return snapshot;
    }

    public async Task<IReadOnlyList<TaskFlowHistoryEntry>> ListAsync(
        string directory,
        int maxEntries,
        CancellationToken cancellationToken = default)
    {
        if (maxEntries is < 1 or > MaxEntries)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxEntries),
                maxEntries,
                $"历史读取数量必须在 1..{MaxEntries} 内。");
        }

        TaskFlowHistoryPage page = await ListPageAsync(
            directory,
            offset: 0,
            pageSize: maxEntries,
            cancellationToken: cancellationToken);
        return page.Entries;
    }

    public async Task<TaskFlowHistoryPage> ListPageAsync(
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
                $"历史分页大小必须在 1..{MaxEntries} 内。");
        }

        HistoryFile[] pageFiles = FindExistingFiles(directory)
            .Skip(offset)
            .Take(pageSize + 1)
            .ToArray();
        bool hasMore = pageFiles.Length > pageSize;
        var entries = new List<TaskFlowHistoryEntry>(pageSize);
        foreach (HistoryFile file in pageFiles.Take(pageSize))
        {
            cancellationToken.ThrowIfCancellationRequested();
            TaskFlowSnapshot snapshot =
                await _fileStore.ReadAsync(
                    file.Path,
                    cancellationToken);
            if (snapshot.SnapshotVersion != file.SnapshotVersion)
            {
                throw new InvalidDataException(
                    "任务流历史文件名版本与快照正文版本不一致。");
            }

            entries.Add(ToEntry(
                file.Path,
                file.SavedAtUtcTicks,
                snapshot));
        }

        return new TaskFlowHistoryPage(
            entries,
            offset,
            pageSize,
            hasMore);
    }

    public async Task<TaskFlowSnapshot> ReadVersionAsync(
        string directory,
        long snapshotVersion,
        string? scenarioId = null,
        CancellationToken cancellationToken = default)
    {
        if (snapshotVersion < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(snapshotVersion));
        }

        HistoryFile[] matches = FindExistingFiles(directory)
            .Where(file => file.SnapshotVersion == snapshotVersion)
            .ToArray();
        if (matches.Length == 0)
        {
            throw new FileNotFoundException(
                $"任务流历史目录中没有版本 {snapshotVersion} 的快照。",
                directory);
        }

        foreach (HistoryFile fileToRead in matches)
        {
            TaskFlowSnapshot snapshot =
                await _fileStore.ReadAsync(
                    fileToRead.Path,
                    cancellationToken);
            if (snapshot.SnapshotVersion != snapshotVersion)
            {
                throw new InvalidDataException(
                    "任务流历史文件名版本与快照正文版本不一致。");
            }

            if (scenarioId is null
                || string.Equals(
                    snapshot.ScenarioId,
                    scenarioId,
                    StringComparison.Ordinal))
            {
                return snapshot;
            }
        }

        throw new FileNotFoundException(
            $"任务流历史目录中没有场景 {scenarioId}、版本 {snapshotVersion} 的快照。",
            directory);
    }

    private static HistoryFile[] FindExistingFiles(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        if (!Directory.Exists(directory))
        {
            return Array.Empty<HistoryFile>();
        }

        HistoryFile[] files = Directory
            .EnumerateFiles(directory)
            .Where(path =>
            {
                string fileName = Path.GetFileName(path);
                if (!fileName.StartsWith(
                        FilePrefix,
                        StringComparison.Ordinal)
                    || !fileName.EndsWith(
                        FileExtension,
                        StringComparison.Ordinal))
                {
                    return false;
                }

                string versionText = fileName[
                    FilePrefix.Length..
                    ^FileExtension.Length];
                if (!TryParseVersionText(
                        versionText,
                        out long savedAtUtcTicks,
                        out long snapshotVersion)
                    || savedAtUtcTicks < DateTime.MinValue.Ticks
                    || savedAtUtcTicks > DateTime.MaxValue.Ticks
                    || snapshotVersion < 0)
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
                    out long snapshotVersion);
                return new HistoryFile(
                    path,
                    savedAtUtcTicks,
                    snapshotVersion);
            })
            .Take(MaxDiscoveredFiles + 1)
            .ToArray();
        if (files.Length > MaxDiscoveredFiles)
        {
            throw new InvalidDataException(
                $"任务流历史目录匹配文件超过 {MaxDiscoveredFiles} 个。");
        }

        return files
            .OrderByDescending(file => file.SnapshotVersion)
            .ThenByDescending(file => file.SavedAtUtcTicks)
            .ThenByDescending(
                file => Path.GetFileName(file.Path),
                StringComparer.Ordinal)
            .ToArray();
    }

    private static TaskFlowHistoryEntry ToEntry(
        string path,
        long savedAtUtcTicks,
        TaskFlowSnapshot snapshot) =>
        new(
            path,
            savedAtUtcTicks,
            snapshot.SnapshotVersion,
            snapshot.ScenarioId,
            snapshot.TickCount,
            snapshot.SimulatedSeconds,
            snapshot.Tasks.Count,
            snapshot.TaskEvents.Count);

    private static string BuildFileName(
        long savedAtUtcTicks,
        long snapshotVersion,
        string fileId) =>
        string.Create(
            CultureInfo.InvariantCulture,
            $"{FilePrefix}{savedAtUtcTicks:D19}-{snapshotVersion:D20}-{fileId}{FileExtension}");

    private static bool TryParseFileName(
        string fileName,
        out long savedAtUtcTicks,
        out long snapshotVersion)
    {
        savedAtUtcTicks = 0;
        snapshotVersion = 0;
        if (!fileName.StartsWith(FilePrefix, StringComparison.Ordinal)
            || !fileName.EndsWith(FileExtension, StringComparison.Ordinal))
        {
            return false;
        }

        return TryParseVersionText(
            fileName[
                FilePrefix.Length..
                ^FileExtension.Length],
            out savedAtUtcTicks,
            out snapshotVersion);
    }

    private static bool TryParseVersionText(
        string versionText,
        out long savedAtUtcTicks,
        out long snapshotVersion)
    {
        savedAtUtcTicks = 0;
        snapshotVersion = 0;
        if (versionText.Length != 73
            || versionText[19] != '-'
            || versionText[40] != '-')
        {
            return false;
        }

        ReadOnlySpan<char> savedAtText = versionText.AsSpan(0, 19);
        ReadOnlySpan<char> snapshotText = versionText.AsSpan(20, 20);
        ReadOnlySpan<char> fileId = versionText.AsSpan(41, 32);
        return IsAsciiDigits(savedAtText)
            && IsAsciiDigits(snapshotText)
            && IsAsciiHex(fileId)
            && long.TryParse(savedAtText, out savedAtUtcTicks)
            && long.TryParse(snapshotText, out snapshotVersion);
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

    private readonly record struct HistoryFile(
        string Path,
        long SavedAtUtcTicks,
        long SnapshotVersion);
}
