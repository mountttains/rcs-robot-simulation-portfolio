using System.Text.Json;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>事务性幂等声明与 outbox 的持久端口。</summary>
public interface IWesReliabilityStore
{
    Task<WesClaimResult> ClaimAndEnqueueAsync(
        string principalId,
        WesOperation operation,
        string requestId,
        string requestHash,
        WesOutboxCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<WesIdempotencyRecord?> GetRecordAsync(
        string principalId,
        WesOperation operation,
        string requestId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<WesOutboxEntry>> ReadPendingAsync(
        int maxCount,
        CancellationToken cancellationToken = default);

    Task CompleteAsync(
        string outboxId,
        WesCommandExecutionResult result,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

/// <summary>幂等声明的原子申请与 outbox 写入实现基类。</summary>
public abstract class WesReliabilityStoreBase : IWesReliabilityStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    protected WesReliabilityStoreBase(int outboxCapacity)
    {
        if (outboxCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(outboxCapacity));
        }

        OutboxCapacity = outboxCapacity;
    }

    public int OutboxCapacity { get; }

    public async Task<WesClaimResult> ClaimAndEnqueueAsync(
        string principalId,
        WesOperation operation,
        string requestId,
        string requestHash,
        WesOutboxCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ValidateClaimArguments(principalId, requestId, requestHash, command);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            WesPersistentState state = await LoadAsync(cancellationToken);
            string key = CreateKey(principalId, operation, requestId);

            if (state.Records.TryGetValue(key, out WesIdempotencyRecord? existing))
            {
                if (!string.Equals(
                        existing.RequestHash,
                        requestHash,
                        StringComparison.Ordinal))
                {
                    return new WesClaimResult(WesClaimStatus.Conflict, existing, null);
                }

                return existing.State == WesIdempotencyState.InProgress
                    ? new WesClaimResult(WesClaimStatus.InProgress, existing, null)
                    : new WesClaimResult(WesClaimStatus.Replay, existing, null);
            }

            if (state.Outbox.Count >= OutboxCapacity)
            {
                return new WesClaimResult(WesClaimStatus.CapacityExceeded, null, null);
            }

            var record = new WesIdempotencyRecord(
                key,
                requestHash,
                WesIdempotencyState.InProgress,
                Code: "REQUEST_IN_PROGRESS",
                Message: "请求已持久受理，等待应用层执行。",
                Retryable: true,
                RcsTaskId: null,
                UpdatedAt: now);
            var entry = new WesOutboxEntry(
                Guid.NewGuid().ToString("N"),
                key,
                command,
                now);

            state.Records[key] = record;
            state.Outbox.Add(entry);
            await SaveAsync(state, cancellationToken);
            return new WesClaimResult(WesClaimStatus.New, record, entry);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WesIdempotencyRecord?> GetRecordAsync(
        string principalId,
        WesOperation operation,
        string requestId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            WesPersistentState state = await LoadAsync(cancellationToken);
            return state.Records.GetValueOrDefault(
                CreateKey(principalId, operation, requestId));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<WesOutboxEntry>> ReadPendingAsync(
        int maxCount,
        CancellationToken cancellationToken = default)
    {
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            WesPersistentState state = await LoadAsync(cancellationToken);
            return Array.AsReadOnly(
                state.Outbox
                    .OrderBy(entry => entry.CreatedAt)
                    .ThenBy(entry => entry.OutboxId, StringComparer.Ordinal)
                    .Take(maxCount)
                    .ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CompleteAsync(
        string outboxId,
        WesCommandExecutionResult result,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(outboxId);
        ArgumentNullException.ThrowIfNull(result);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            WesPersistentState state = await LoadAsync(cancellationToken);
            WesOutboxEntry entry = state.Outbox.FirstOrDefault(
                candidate => string.Equals(
                    candidate.OutboxId,
                    outboxId,
                    StringComparison.Ordinal))
                ?? throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 不存在。");

            state.Records[entry.IdempotencyKey] = new WesIdempotencyRecord(
                entry.IdempotencyKey,
                state.Records[entry.IdempotencyKey].RequestHash,
                result.Accepted
                    ? WesIdempotencyState.Accepted
                    : WesIdempotencyState.Rejected,
                result.Code,
                result.Message,
                result.Retryable,
                result.RcsTaskId,
                now);
            state.Outbox.Remove(entry);
            await SaveAsync(state, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    protected abstract Task<WesPersistentState> LoadAsync(
        CancellationToken cancellationToken);

    protected abstract Task SaveAsync(
        WesPersistentState state,
        CancellationToken cancellationToken);

    protected static string CreateKey(
        string principalId,
        WesOperation operation,
        string requestId) =>
        $"{principalId}\u001f{operation}\u001f{requestId}";

    private static void ValidateClaimArguments(
        string principalId,
        string requestId,
        string requestHash,
        WesOutboxCommand command)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principalId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        ArgumentNullException.ThrowIfNull(command);
    }
}

/// <summary>用于单元测试和进程内开发的 non-durable 实现。</summary>
public sealed class InMemoryWesReliabilityStore : WesReliabilityStoreBase
{
    private WesPersistentState _state = new();

    public InMemoryWesReliabilityStore(int outboxCapacity = 256)
        : base(outboxCapacity)
    {
    }

    protected override Task<WesPersistentState> LoadAsync(
        CancellationToken cancellationToken) =>
        Task.FromResult(_state);

    protected override Task SaveAsync(
        WesPersistentState state,
        CancellationToken cancellationToken)
    {
        _state = state;
        return Task.CompletedTask;
    }
}

/// <summary>使用原子文件替换保存幂等记录和 outbox，可跨进程重启恢复。</summary>
public sealed class FileWesReliabilityStore : WesReliabilityStoreBase
{
    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly string _path;

    public FileWesReliabilityStore(string path, int outboxCapacity = 256)
        : base(outboxCapacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
    }

    protected override async Task<WesPersistentState> LoadAsync(
        CancellationToken cancellationToken)
    {
        if (!File.Exists(_path))
        {
            return new WesPersistentState();
        }

        await using FileStream stream = new(
            _path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 4096,
            useAsync: true);
        return await JsonSerializer.DeserializeAsync<WesPersistentState>(
                stream,
                Options,
                cancellationToken)
            ?? new WesPersistentState();
    }

    protected override async Task SaveAsync(
        WesPersistentState state,
        CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidOperationException("持久化路径缺少目录。");
        Directory.CreateDirectory(directory);
        string temporaryPath = _path + ".tmp";

        try
        {
            await using (FileStream stream = new(
                temporaryPath,
                FileMode.Create,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer.SerializeAsync(
                    stream,
                    state,
                    Options,
                    cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }

            File.Move(temporaryPath, _path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                File.Delete(temporaryPath);
            }
        }
    }
}

/// <summary>文件/内存可靠存储的序列化状态。</summary>
public sealed class WesPersistentState
{
    public Dictionary<string, WesIdempotencyRecord> Records { get; set; } =
        new(StringComparer.Ordinal);

    public List<WesOutboxEntry> Outbox { get; set; } = new();
}
