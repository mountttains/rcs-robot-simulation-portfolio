using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Collections.ObjectModel;
using System.Diagnostics;
using RobotSim.Core.Persistence;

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

    Task<WesEvent> CompleteWithEventAsync(
        string outboxId,
        WesCommandExecutionResult result,
        WesEvent eventTemplate,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<WesEventJournalSnapshot> GetEventJournalAsync(
        CancellationToken cancellationToken = default);

}

/// <summary>可选的 pending 消费租约，用于避免多个消费者同时处理同一 outbox 项。</summary>
public interface IWesOutboxLeaseStore
{
    Task<IReadOnlyList<WesOutboxEntry>> LeasePendingAsync(
        string consumerId,
        int maxCount,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default);

    Task CompleteLeasedAsync(
        string outboxId,
        string consumerId,
        string leaseToken,
        WesCommandExecutionResult result,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<WesEvent> CompleteLeasedWithEventAsync(
        string outboxId,
        string consumerId,
        string leaseToken,
        WesCommandExecutionResult result,
        WesEvent eventTemplate,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task AbandonLeasedAsync(
        string outboxId,
        string consumerId,
        string leaseToken,
        CancellationToken cancellationToken = default);
}

public sealed record WesEventJournalSnapshot(
    long HighWater,
    IReadOnlyList<WesEvent> Events);

/// <summary>幂等声明的原子申请与 outbox 写入实现基类。</summary>
public abstract class WesReliabilityStoreBase
    : IWesReliabilityStore,
      IWesOutboxLeaseStore,
      IDisposable
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private int _disposed;

    protected WesReliabilityStoreBase(
        int outboxCapacity,
        int eventCapacity = 1024)
    {
        if (outboxCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(outboxCapacity));
        }

        if (eventCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(eventCapacity));
        }

        OutboxCapacity = outboxCapacity;
        EventCapacity = eventCapacity;
    }

    public int OutboxCapacity { get; }

    public int EventCapacity { get; }

    /// <summary>释放事务互斥量；重复调用无副作用。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                _gate.Dispose();
            }
            catch
            {
                Volatile.Write(ref _disposed, 0);
                throw;
            }
        }
    }

    public async Task<WesClaimResult> ClaimAndEnqueueAsync(
        string principalId,
        WesOperation operation,
        string requestId,
        string requestHash,
        WesOutboxCommand command,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        WesOutboxCommand commandSnapshot = ValidateClaimArguments(
            principalId,
            operation,
            requestId,
            requestHash,
            command,
            now);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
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
                Code: WesErrorCodes.RequestInProgress,
                Message: "请求已持久受理，等待应用层执行。",
                Retryable: true,
                RcsTaskId: null,
                UpdatedAt: now);
            var entry = new WesOutboxEntry(
                Guid.NewGuid().ToString("N"),
                key,
                commandSnapshot,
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
        ThrowIfDisposed();
        ValidateLookupArguments(principalId, operation, requestId);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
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
        ThrowIfDisposed();
        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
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
        ThrowIfDisposed();
        if (!IsStoreIdentifier(outboxId))
        {
            throw new ArgumentException(
                "WES outbox 标识必须非空、最多 128 字符且不含控制字符。",
                nameof(outboxId));
        }
        ArgumentNullException.ThrowIfNull(result);
        if (now == default)
        {
            throw new ArgumentException(
                "WES outbox 完成时刻不能是默认值。",
                nameof(now));
        }

        ValidateExecutionResult(result);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            WesOutboxEntry entry = state.Outbox.FirstOrDefault(
                candidate => string.Equals(
                    candidate.OutboxId,
                    outboxId,
                    StringComparison.Ordinal))
                ?? throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 不存在。");
            ValidateCompletionTime(entry, now);
            if (entry.LeaseToken is not null)
            {
                throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 已租用，必须使用租约完成入口。");
            }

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

    public async Task<WesEvent> CompleteWithEventAsync(
        string outboxId,
        WesCommandExecutionResult result,
        WesEvent eventTemplate,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsStoreIdentifier(outboxId))
        {
            throw new ArgumentException(
                "WES outbox 标识必须非空、最多 128 字符且不含控制字符。",
                nameof(outboxId));
        }
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(eventTemplate);
        if (now == default)
        {
            throw new ArgumentException(
                "WES outbox 完成时刻不能是默认值。",
                nameof(now));
        }

        ValidateExecutionResult(result);
        BoundedWesEventJournal.ValidateCandidate(eventTemplate);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            WesOutboxEntry entry = state.Outbox.FirstOrDefault(
                candidate => string.Equals(
                    candidate.OutboxId,
                    outboxId,
                    StringComparison.Ordinal))
                ?? throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 不存在。");
            ValidateCompletionTime(entry, now);
            if (entry.LeaseToken is not null)
            {
                throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 已租用，必须使用租约完成入口。");
            }

            if (state.EventSequenceHighWater == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "WES 事件高水位已达到可表示上限。");
            }

            long sequence = state.EventSequenceHighWater + 1;
            var storedEvent = eventTemplate with { Sequence = sequence };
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
            state.EventSequenceHighWater = sequence;
            state.Events.Add(storedEvent);
            while (state.Events.Count > EventCapacity)
            {
                state.Events.RemoveAt(0);
            }

            await SaveAsync(state, cancellationToken);
            return storedEvent;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<WesOutboxEntry>> LeasePendingAsync(
        string consumerId,
        int maxCount,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (!IsStoreIdentifier(consumerId))
        {
            throw new ArgumentException(
                "WES outbox 消费者标识必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。",
                nameof(consumerId));
        }

        if (maxCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCount));
        }

        if (now == default ||
            leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseDuration),
                "租约时刻不能为默认值，租约时长必须为正。");
        }

        DateTimeOffset leaseExpiresAt;
        try
        {
            leaseExpiresAt = now.Add(leaseDuration);
        }
        catch (ArgumentOutOfRangeException)
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseDuration),
                leaseDuration,
                "租约时长与当前时刻相加后超出可表示范围。");
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            WesOutboxEntry[] leased = state.Outbox
                .Where(entry =>
                    entry.CreatedAt <= now &&
                    (entry.LeaseExpiresAt is null ||
                     entry.LeaseExpiresAt <= now))
                .OrderBy(entry => entry.CreatedAt)
                .ThenBy(entry => entry.OutboxId, StringComparer.Ordinal)
                .Take(maxCount)
                .ToArray();
            if (leased.Length == 0)
            {
                return Array.Empty<WesOutboxEntry>();
            }

            string leaseToken = Guid.NewGuid().ToString("N");
            var leasedIds = new HashSet<string>(
                leased.Select(entry => entry.OutboxId),
                StringComparer.Ordinal);
            for (int index = 0; index < state.Outbox.Count; index++)
            {
                WesOutboxEntry entry = state.Outbox[index];
                if (!leasedIds.Contains(entry.OutboxId))
                {
                    continue;
                }

                state.Outbox[index] = entry with
                {
                    LeaseOwner = consumerId,
                    LeaseToken = leaseToken,
                    LeaseExpiresAt = leaseExpiresAt,
                };
            }

            await SaveAsync(state, cancellationToken);
            return Array.AsReadOnly(state.Outbox
                .Where(entry => leasedIds.Contains(entry.OutboxId))
                .OrderBy(entry => entry.CreatedAt)
                .ThenBy(entry => entry.OutboxId, StringComparer.Ordinal)
                .ToArray());
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task CompleteLeasedAsync(
        string outboxId,
        string consumerId,
        string leaseToken,
        WesCommandExecutionResult result,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateLeaseCompletionArguments(
            outboxId,
            consumerId,
            leaseToken,
            result,
            now);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            WesOutboxEntry entry = RequireLeasedEntry(
                state,
                outboxId,
                consumerId,
                leaseToken,
                now);
            state.Records[entry.IdempotencyKey] = CreateCompletedRecord(
                state.Records[entry.IdempotencyKey],
                result,
                now);
            state.Outbox.Remove(entry);
            await SaveAsync(state, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WesEvent> CompleteLeasedWithEventAsync(
        string outboxId,
        string consumerId,
        string leaseToken,
        WesCommandExecutionResult result,
        WesEvent eventTemplate,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateLeaseCompletionArguments(
            outboxId,
            consumerId,
            leaseToken,
            result,
            now);
        ArgumentNullException.ThrowIfNull(eventTemplate);
        BoundedWesEventJournal.ValidateCandidate(eventTemplate);

        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            WesOutboxEntry entry = RequireLeasedEntry(
                state,
                outboxId,
                consumerId,
                leaseToken,
                now);
            if (state.EventSequenceHighWater == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "WES 事件高水位已达到可表示上限。");
            }

            long sequence = state.EventSequenceHighWater + 1;
            var storedEvent = eventTemplate with { Sequence = sequence };
            state.Records[entry.IdempotencyKey] = CreateCompletedRecord(
                state.Records[entry.IdempotencyKey],
                result,
                now);
            state.Outbox.Remove(entry);
            state.EventSequenceHighWater = sequence;
            state.Events.Add(storedEvent);
            while (state.Events.Count > EventCapacity)
            {
                state.Events.RemoveAt(0);
            }

            await SaveAsync(state, cancellationToken);
            return storedEvent;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task AbandonLeasedAsync(
        string outboxId,
        string consumerId,
        string leaseToken,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateLeaseIdentityArguments(
            outboxId,
            consumerId,
            leaseToken);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            int index = state.Outbox.FindIndex(candidate =>
                string.Equals(
                    candidate.OutboxId,
                    outboxId,
                    StringComparison.Ordinal));
            if (index < 0)
            {
                throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 不存在，无法放弃租约。");
            }

            WesOutboxEntry entry = state.Outbox[index];
            if (!string.Equals(
                    entry.LeaseOwner,
                    consumerId,
                    StringComparison.Ordinal) ||
                !string.Equals(
                    entry.LeaseToken,
                    leaseToken,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"outbox 记录 {outboxId} 的租约不属于当前消费者。");
            }

            state.Outbox[index] = entry with
            {
                LeaseOwner = null,
                LeaseToken = null,
                LeaseExpiresAt = null,
            };
            await SaveAsync(state, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<WesEventJournalSnapshot> GetEventJournalAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await using IAsyncDisposable transactionLock =
                await AcquireExternalTransactionLockAsync(cancellationToken);
            WesPersistentState state = await LoadAsync(cancellationToken);
            return new WesEventJournalSnapshot(
                state.EventSequenceHighWater,
                Array.AsReadOnly(state.Events.ToArray()));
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

    /// <summary>
    /// 对准备写入的持久状态执行完整一致性校验。
    /// </summary>
    /// <remarks>
    /// 内存与文件实现必须使用同一校验路径，否则测试通过的内存存储可能
    /// 接受文件实现会拒绝的状态。
    /// </remarks>
    protected WesPersistentState ValidateState(WesPersistentState state) =>
        FileWesReliabilityStore.ValidateStateForCapacity(
            state,
            EventCapacity,
            OutboxCapacity);

    protected virtual Task<IAsyncDisposable>
        AcquireExternalTransactionLockAsync(
            CancellationToken cancellationToken) =>
        Task.FromResult<IAsyncDisposable>(
            NoopAsyncDisposable.Instance);

    protected static string CreateKey(
        string principalId,
        WesOperation operation,
        string requestId) =>
        $"{principalId}\u001f{operation}\u001f{requestId}";

    internal static string CreateIdempotencyKey(
        string principalId,
        WesOperation operation,
        string requestId) =>
        CreateKey(principalId, operation, requestId);

    private static void ValidateLeaseCompletionArguments(
        string outboxId,
        string consumerId,
        string leaseToken,
        WesCommandExecutionResult result,
        DateTimeOffset now)
    {
        if (!IsStoreIdentifier(outboxId))
        {
            throw new ArgumentException(
                "WES outbox 标识必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。",
                nameof(outboxId));
        }
        if (!IsStoreIdentifier(consumerId) ||
            !IsStoreIdentifier(leaseToken))
        {
            throw new ArgumentException(
                "WES outbox 消费者或租约标识必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。");
        }

        ArgumentNullException.ThrowIfNull(result);
        ValidateExecutionResult(result);
        if (now == default)
        {
            throw new ArgumentException(
                "WES outbox 租约完成时刻不能是默认值。",
                nameof(now));
        }
    }

    private static void ValidateLeaseIdentityArguments(
        string outboxId,
        string consumerId,
        string leaseToken)
    {
        if (!IsStoreIdentifier(outboxId))
        {
            throw new ArgumentException(
                "WES outbox 标识必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。",
                nameof(outboxId));
        }

        if (!IsStoreIdentifier(consumerId) ||
            !IsStoreIdentifier(leaseToken))
        {
            throw new ArgumentException(
                "WES outbox 消费者或租约标识必须非空、最多 128 字符、" +
                "不含控制字符且没有首尾空白。");
        }
    }

    private static WesOutboxEntry RequireLeasedEntry(
        WesPersistentState state,
        string outboxId,
        string consumerId,
        string leaseToken,
        DateTimeOffset now)
    {
        WesOutboxEntry entry = state.Outbox.FirstOrDefault(
            candidate => string.Equals(
                candidate.OutboxId,
                outboxId,
                StringComparison.Ordinal))
            ?? throw new InvalidOperationException(
                $"outbox 记录 {outboxId} 不存在。");
        ValidateCompletionTime(entry, now);
        if (!string.Equals(
                entry.LeaseOwner,
                consumerId,
                StringComparison.Ordinal) ||
            !string.Equals(
                entry.LeaseToken,
                leaseToken,
                StringComparison.Ordinal) ||
            entry.LeaseExpiresAt is not { } leaseExpiresAt ||
            leaseExpiresAt <= now)
        {
            throw new InvalidOperationException(
                $"outbox 记录 {outboxId} 的租约已过期、失效或不属于当前消费者。");
        }

        return entry;
    }

    private static void ValidateCompletionTime(
        WesOutboxEntry entry,
        DateTimeOffset now)
    {
        if (now < entry.CreatedAt)
        {
            throw new InvalidOperationException(
                $"outbox 记录 {entry.OutboxId} 的完成时刻早于创建时刻。");
        }
    }

    private static WesIdempotencyRecord CreateCompletedRecord(
        WesIdempotencyRecord current,
        WesCommandExecutionResult result,
        DateTimeOffset now) =>
        new(
            current.Key,
            current.RequestHash,
            result.Accepted
                ? WesIdempotencyState.Accepted
                : WesIdempotencyState.Rejected,
            result.Code,
            result.Message,
            result.Retryable,
            result.RcsTaskId,
            now);

    internal static WesOutboxCommand ValidateClaimArguments(
        string principalId,
        WesOperation operation,
        string requestId,
        string requestHash,
        WesOutboxCommand command,
        DateTimeOffset now)
    {
        ValidateLookupArguments(principalId, operation, requestId);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestHash);
        if (requestHash.Length > 1_024 ||
            requestHash.Any(char.IsControl))
        {
            throw new ArgumentException(
                "WES 请求哈希必须最多 1024 字符且不含控制字符。",
                nameof(requestHash));
        }

        ArgumentNullException.ThrowIfNull(command);
        if (now == default)
        {
            throw new ArgumentException(
                "WES outbox 入队时刻不能是默认值。",
                nameof(now));
        }

        if (!string.Equals(
                command.PrincipalId,
                principalId,
                StringComparison.Ordinal)
            || command.Operation != operation
            || !string.Equals(
                command.RequestId,
                requestId,
                StringComparison.Ordinal)
            || !IsStoreIdentifier(command.ExternalTaskId)
            || command.RequestedAt == default
            || command.RequestedAt > now
            || command.Metadata is null
            || command.Metadata.Count > WesTaskAdmissionValidator.MaxMetadataEntries
            || command.Deadline is { } deadline &&
                (deadline == default || deadline <= now))
        {
            throw new ArgumentException(
                "outbox 命令与幂等键参数不一致或缺少有效时间/标识。",
                nameof(command));
        }

        if (operation == WesOperation.CreateTask)
        {
            if (!IsStoreIdentifier(command.PickupStationId)
                || !IsStoreIdentifier(command.DropStationId))
            {
                throw new ArgumentException(
                    "创建任务 outbox 缺少有效上料站或卸货站。",
                    nameof(command));
            }
        }
        else if (command.PickupStationId is not null
                 || command.DropStationId is not null
                 || command.Priority != 0
                 || command.Deadline is not null
                 || command.Metadata.Count != 0)
        {
            throw new ArgumentException(
                "取消任务 outbox 不得携带创建任务字段。",
                nameof(command));
        }

        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in command.Metadata)
        {
            if (!IsStoreIdentifier(key)
                || key.Length > WesTaskAdmissionValidator.MaxMetadataKeyLength
                || value is null
                || value.Length > WesTaskAdmissionValidator.MaxMetadataValueLength
                || !metadata.TryAdd(key, value))
            {
                throw new ArgumentException(
                    "创建任务 outbox metadata 包含无效或重复项。",
                    nameof(command));
            }
        }

        return command with
        {
            Metadata = new ReadOnlyDictionary<string, string>(metadata),
        };
    }

    private static void ValidateLookupArguments(
        string principalId,
        WesOperation operation,
        string requestId)
    {
        if (!IsStoreIdentifier(principalId)
            || !IsStoreIdentifier(requestId)
            || !Enum.IsDefined(operation))
        {
            throw new ArgumentException(
                "WES 幂等查询参数包含无效标识或未定义操作。");
        }
    }

    protected static bool IsStoreIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);

    protected static bool IsValidIdempotencyKey(string? value)
    {
        if (value is null)
        {
            return false;
        }

        string[] parts = value.Split(
            '\u001f',
            StringSplitOptions.None);
        return parts.Length == 3
            && WesProtocolText.IsIdentifier(parts[0])
            && Enum.TryParse<WesOperation>(
                parts[1],
                ignoreCase: false,
                out WesOperation operation)
            && Enum.IsDefined(operation)
            && string.Equals(
                parts[1],
                operation.ToString(),
                StringComparison.Ordinal)
            && WesProtocolText.IsIdentifier(parts[2]);
    }

    private static void ValidateExecutionResult(
        WesCommandExecutionResult result)
    {
        WesCommandResultValidation.Validate(result);
        if (!result.Accepted && result.Retryable)
        {
            throw new ArgumentException(
                "可重试的应用失败不得完成 outbox 或写入最终拒绝终态。",
                nameof(result));
        }
    }

    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        public static NoopAsyncDisposable Instance { get; } = new();

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

/// <summary>用于单元测试和进程内开发的 non-durable 实现。</summary>
public sealed class InMemoryWesReliabilityStore : WesReliabilityStoreBase
{
    private WesPersistentState _state = new();

    public InMemoryWesReliabilityStore(
        int outboxCapacity = 256,
        int eventCapacity = 1024)
        : base(outboxCapacity, eventCapacity)
    {
    }

    protected override Task<WesPersistentState> LoadAsync(
        CancellationToken cancellationToken) =>
        Task.FromResult(_state);

    protected override Task SaveAsync(
        WesPersistentState state,
        CancellationToken cancellationToken)
    {
        _state = ValidateState(state);
        return Task.CompletedTask;
    }
}

/// <summary>
/// 使用同一路径独占事务锁和原子文件替换保存幂等记录/outbox，
/// 支持跨进程重启恢复。
/// </summary>
public sealed class FileWesReliabilityStore : WesReliabilityStoreBase
{
    private const long MaxStateBytes = 16L * 1024L * 1024L;
    private static readonly TimeSpan TransactionLockTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly string _path;
    private readonly string _transactionLockPath;

    public FileWesReliabilityStore(
        string path,
        int outboxCapacity = 256,
        int eventCapacity = 1024)
        : base(outboxCapacity, eventCapacity)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        _path = Path.GetFullPath(path);
        _transactionLockPath = _path + ".transaction.lock";
    }

    protected override async Task<IAsyncDisposable>
        AcquireExternalTransactionLockAsync(
            CancellationToken cancellationToken)
    {
        string directory = Path.GetDirectoryName(_transactionLockPath)
            ?? throw new InvalidOperationException(
                "WES 可靠性事务锁缺少目录。");
        Directory.CreateDirectory(directory);
        long started = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    _transactionLockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous |
                    FileOptions.DeleteOnClose);
            }
            catch (IOException) when (
                Stopwatch.GetElapsedTime(started) <
                TransactionLockTimeout)
            {
                await Task.Delay(
                    TimeSpan.FromMilliseconds(25),
                    cancellationToken).ConfigureAwait(false);
            }
            catch (IOException exception)
            {
                throw new IOException(
                    "等待 WES 可靠性文件事务锁超时。",
                    exception);
            }
        }
    }

    protected override async Task<WesPersistentState> LoadAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            string json = await BoundedTextFileReader.ReadAllTextAsync(
                _path,
                MaxStateBytes,
                "WES 可靠性状态文件",
                cancellationToken);
            WesPersistentState state;
            try
            {
                JsonObject root = JsonNode.Parse(
                        json,
                        nodeOptions: null,
                        documentOptions: new JsonDocumentOptions
                        {
                            AllowDuplicateProperties = false,
                        }) as JsonObject
                    ?? throw new InvalidDataException(
                        "WES 可靠性状态根对象不是 JSON 对象。");
                bool isLegacyState = !root.Any(pair =>
                    string.Equals(
                        pair.Key,
                        "schemaVersion",
                        StringComparison.OrdinalIgnoreCase));
                if (isLegacyState)
                {
                    // 早期文件只有 records/outbox。v1 增加的有界事件窗口
                    // 在旧文件中等价于空窗口，迁移时补齐后再执行严格反序列化。
                    root["schemaVersion"] =
                        WesPersistentState.CurrentSchemaVersion;
                    root["events"] ??= new JsonArray();
                    root["eventSequenceHighWater"] ??= 0L;
                    json = root.ToJsonString();
                }

                state =
                    JsonSerializer.Deserialize<WesPersistentState>(json, Options)
                    ?? throw new InvalidDataException(
                        "WES 可靠性状态根对象为空。");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "WES 可靠性状态文件不是有效 JSON、字段类型不匹配或缺少必需持久字段。",
                    exception);
            }

            return ValidateState(state);
        }
        catch (FileNotFoundException)
        {
            return new WesPersistentState();
        }
    }

    protected override async Task SaveAsync(
        WesPersistentState state,
        CancellationToken cancellationToken)
    {
        ValidateState(state);
        string directory = Path.GetDirectoryName(_path)
            ?? throw new InvalidOperationException("持久化路径缺少目录。");
        Directory.CreateDirectory(directory);
        string temporaryPath = Path.Combine(
            directory,
            $".{Path.GetFileName(_path)}.{Guid.NewGuid():N}.tmp");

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
                var bounded = new BoundedWriteStream(
                    stream,
                    MaxStateBytes);
                await JsonSerializer.SerializeAsync(
                    bounded,
                    state,
                    Options,
                    cancellationToken);
                await bounded.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();
            AtomicFilePublisher.Publish(temporaryPath, _path);
        }
        finally
        {
            if (File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (IOException)
                {
                    // 保留原始写入或替换异常。
                }
                catch (UnauthorizedAccessException)
                {
                    // 保留原始写入或替换异常。
                }
            }
        }
    }

    internal static WesPersistentState ValidateStateForCapacity(
        WesPersistentState state,
        int eventCapacity,
        int outboxCapacity)
    {
        if (state.Records is null
            || state.Outbox is null
            || state.Events is null
            || state.EventSequenceHighWater < 0
            || state.Events.Count > eventCapacity
            || state.Outbox.Count > outboxCapacity)
        {
            throw new InvalidDataException(
                "WES 可靠性状态缺少集合、事件高水位非法或事件/outbox 超过容量。");
        }

        if (state.SchemaVersion is null)
        {
            state.SchemaVersion = WesPersistentState.CurrentSchemaVersion;
        }
        else if (state.SchemaVersion !=
                 WesPersistentState.CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"不支持的 WES 可靠性状态版本 {state.SchemaVersion}；" +
                $"当前版本为 {WesPersistentState.CurrentSchemaVersion}。");
        }

        foreach (KeyValuePair<string, WesIdempotencyRecord> pair in state.Records)
        {
            WesIdempotencyRecord? record = pair.Value;
            if (!IsValidIdempotencyKey(pair.Key)
                || record is null
                || !string.Equals(record.Key, pair.Key, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(record.RequestHash)
                || record.RequestHash.Length > 1_024
                || record.RequestHash.Any(char.IsControl)
                || !Enum.IsDefined(typeof(WesIdempotencyState), record.State)
                || !WesProtocolText.IsIdentifier(record.Code)
                || !WesProtocolText.IsMessage(record.Message)
                || record.RcsTaskId is not null
                    && !WesProtocolText.IsIdentifier(record.RcsTaskId)
                || record.UpdatedAt == default
                || record.State == WesIdempotencyState.InProgress
                    && (!string.Equals(
                            record.Code,
                            WesErrorCodes.RequestInProgress,
                            StringComparison.Ordinal) ||
                        !record.Retryable ||
                        record.RcsTaskId is not null)
                || record.State == WesIdempotencyState.Accepted
                    && (!string.Equals(
                            record.Code,
                            WesSuccessCodes.Accepted,
                            StringComparison.Ordinal) ||
                        record.Retryable ||
                        string.IsNullOrWhiteSpace(record.RcsTaskId))
                || record.State == WesIdempotencyState.Rejected
                    && (!WesErrorCatalog.IsKnownError(record.Code) ||
                        string.Equals(
                            record.Code,
                            WesSuccessCodes.Accepted,
                            StringComparison.Ordinal) ||
                        record.RcsTaskId is not null ||
                        record.Retryable))
            {
                throw new InvalidDataException(
                    "WES 可靠性状态包含无效幂等记录。");
            }
        }

        var outboxIds = new HashSet<string>(StringComparer.Ordinal);
        var pendingKeys = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < state.Outbox.Count; index++)
        {
            WesOutboxEntry? entry = state.Outbox[index];
            if (entry is null
                || !IsStoreIdentifier(entry.OutboxId)
                || string.IsNullOrWhiteSpace(entry.IdempotencyKey)
                || entry.Command is null
                || entry.CreatedAt == default
                || !outboxIds.Add(entry.OutboxId)
                || !pendingKeys.Add(entry.IdempotencyKey)
                || !state.Records.TryGetValue(
                    entry.IdempotencyKey,
                    out WesIdempotencyRecord? record)
                || record is null
                || record.State != WesIdempotencyState.InProgress
                || record.UpdatedAt != entry.CreatedAt)
            {
                throw new InvalidDataException(
                    "WES 可靠性状态包含无效 outbox 记录。");
            }

            bool hasLeaseOwner =
                !string.IsNullOrWhiteSpace(entry.LeaseOwner);
            bool hasLeaseToken =
                !string.IsNullOrWhiteSpace(entry.LeaseToken);
            bool hasLeaseExpiry = entry.LeaseExpiresAt is not null;
            if (hasLeaseOwner != hasLeaseToken ||
                hasLeaseOwner != hasLeaseExpiry ||
                entry.LeaseOwner is { } leaseOwner &&
                    !IsStoreIdentifier(leaseOwner) ||
                entry.LeaseToken is { } leaseToken &&
                    !IsStoreIdentifier(leaseToken) ||
                entry.LeaseExpiresAt is { } leaseExpiresAt &&
                    (leaseExpiresAt == default ||
                     leaseExpiresAt <= entry.CreatedAt))
            {
                throw new InvalidDataException(
                    "WES 可靠性状态包含无效 outbox 租约。");
            }

            string expectedKey = CreateKey(
                entry.Command.PrincipalId,
                entry.Command.Operation,
                entry.Command.RequestId);
            if (!string.Equals(
                    entry.IdempotencyKey,
                    expectedKey,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "WES 可靠性状态的 outbox 与幂等键不一致。");
            }

            try
            {
                state.Outbox[index] = entry with
                {
                    Command = ValidateClaimArguments(
                        entry.Command.PrincipalId,
                        entry.Command.Operation,
                        entry.Command.RequestId,
                        record.RequestHash,
                        entry.Command,
                        entry.CreatedAt),
                };
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException(
                    "WES 可靠性状态的 outbox 命令无效。",
                    exception);
            }
        }

        if (state.Records.Any(pair =>
                pair.Value.State == WesIdempotencyState.InProgress
                && !pendingKeys.Contains(pair.Key)))
        {
            throw new InvalidDataException(
                "WES 可靠性状态存在没有 pending outbox 的在途记录。");
        }

        long previousEventSequence = 0;
        bool hasEvents = false;
        foreach (WesEvent? item in state.Events)
        {
            if (item is null ||
                item.Sequence <= 0 ||
                item.Sequence > state.EventSequenceHighWater ||
                hasEvents &&
                (previousEventSequence == long.MaxValue ||
                 item.Sequence != previousEventSequence + 1))
            {
                throw new InvalidDataException(
                    "WES 可靠性状态包含无效、缺号或乱序事件。");
            }

            try
            {
                BoundedWesEventJournal.ValidateCandidate(item);
            }
            catch (ArgumentException exception)
            {
                throw new InvalidDataException(
                    "WES 可靠性状态包含无效事件正文。",
                    exception);
            }

            previousEventSequence = item.Sequence;
            hasEvents = true;
        }

        long expectedEventCount = Math.Min(
            state.EventSequenceHighWater,
            eventCapacity);
        if (state.Events.Count != expectedEventCount ||
            hasEvents &&
            previousEventSequence != state.EventSequenceHighWater)
        {
            throw new InvalidDataException(
                "WES 可靠性事件窗口长度或最后序号与持久高水位不一致。");
        }

        return state;
    }
}

/// <summary>文件/内存可靠存储的序列化状态。</summary>
public sealed class WesPersistentState
{
    public const int CurrentSchemaVersion = 1;

    /// <summary>
    /// 当前版本写为 1；旧文件缺字段时由加载校验按 v1 归一化。
    /// </summary>
    public int? SchemaVersion { get; set; }

    [JsonRequired]
    public Dictionary<string, WesIdempotencyRecord> Records { get; set; } =
        new(StringComparer.Ordinal);

    [JsonRequired]
    public List<WesOutboxEntry> Outbox { get; set; } = new();

    [JsonRequired]
    public List<WesEvent> Events { get; set; } = new();

    [JsonRequired]
    public long EventSequenceHighWater { get; set; }
}
