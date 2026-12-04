namespace RobotSim.Core.Adapters.Wes;

public sealed record WesDispatchBatchResult
{
    public WesDispatchBatchResult(
        int Processed,
        int Failed,
        IReadOnlyList<string> FailureReasons)
    {
        this.FailureReasons = Array.Empty<string>();
        ArgumentNullException.ThrowIfNull(FailureReasons);
        string[] failures = FailureReasons.ToArray();
        if (Processed < 0
            || Failed < 0
            || failures.Length != Failed
            || failures.Any(reason =>
                !WesProtocolText.IsMessage(reason)))
        {
            throw new ArgumentException(
                "WES outbox 批次结果包含负计数、失败数不一致或非法失败原因。");
        }

        this.Processed = Processed;
        this.Failed = Failed;
        FailureReasons = Array.AsReadOnly(failures);
    }

    public int Processed { get; }

    public int Failed { get; }

    public IReadOnlyList<string> FailureReasons { get; }
}

/// <summary>
/// outbox 消费者：从持久队列读取命令、调用应用端口，并在同一持久存储中完成结果与出队。
/// </summary>
public sealed class WesOutboxDispatcher : IDisposable
{
    public const int MaxPendingBatchSize = 4_096;

    public static TimeSpan DefaultPendingLeaseDuration { get; } =
        TimeSpan.FromSeconds(30);

    private readonly IWesReliabilityStore _store;
    private readonly IWesApplicationPort _application;
    private readonly BoundedWesEventJournal? _events;
    private readonly SemaphoreSlim _dispatchGate = new(1, 1);
    private int _disposed;
    private readonly string _consumerId =
        $"wes-outbox-{Guid.NewGuid():N}";
    private readonly TimeSpan _pendingLeaseDuration;

    public WesOutboxDispatcher(
        IWesReliabilityStore store,
        IWesApplicationPort application,
        BoundedWesEventJournal? events = null,
        TimeSpan? pendingLeaseDuration = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(application);
        _store = store;
        _application = application;
        _events = events;
        _pendingLeaseDuration =
            pendingLeaseDuration ?? DefaultPendingLeaseDuration;
        if (_pendingLeaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(pendingLeaseDuration),
                "WES outbox 消费租约时长必须为正。");
        }
    }

    public async Task<WesDispatchBatchResult> ProcessPendingAsync(
        int maxCount = 32,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        if (maxCount is < 1 or > MaxPendingBatchSize)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxCount),
                maxCount,
                $"WES outbox 单批数量必须在 1..{MaxPendingBatchSize} 内。");
        }

        await _dispatchGate.WaitAsync(cancellationToken);
        try
        {
            ThrowIfDisposed();
            return await ProcessPendingCoreAsync(
                maxCount,
                cancellationToken);
        }
        finally
        {
            _dispatchGate.Release();
        }
    }

    /// <summary>释放单消费者门禁；重复调用无副作用。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        try
        {
            _dispatchGate.Dispose();
        }
        catch
        {
            Volatile.Write(ref _disposed, 0);
            throw;
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);

    private async Task<WesDispatchBatchResult> ProcessPendingCoreAsync(
        int maxCount,
        CancellationToken cancellationToken)
    {
        if (_store is IWesOutboxLeaseStore leaseStore)
        {
            DateTimeOffset leaseRequestedAt = DateTimeOffset.UtcNow;
            IReadOnlyList<WesOutboxEntry> leased =
                await leaseStore.LeasePendingAsync(
                    _consumerId,
                    maxCount,
                    leaseRequestedAt,
                    _pendingLeaseDuration,
                    cancellationToken);
            DateTimeOffset leaseObservedAt = DateTimeOffset.UtcNow;
            IReadOnlyList<WesOutboxEntry> leasedSnapshot =
                ValidatePendingBatch(
                    leased,
                    maxCount,
                    expectedConsumerId: _consumerId,
                    leaseRequestedAt: leaseRequestedAt,
                    leaseObservedAt: leaseObservedAt);
            return await ProcessEntriesAsync(
                leasedSnapshot,
                async (entry, result, token) =>
                {
                    if (_events is null)
                    {
                        await leaseStore.CompleteLeasedAsync(
                            entry.OutboxId,
                            _consumerId,
                            entry.LeaseToken!,
                            result,
                            DateTimeOffset.UtcNow,
                            token);
                        return null;
                    }

                    return await leaseStore.CompleteLeasedWithEventAsync(
                        entry.OutboxId,
                        _consumerId,
                        entry.LeaseToken!,
                        result,
                        CreateEvent(entry, result),
                        DateTimeOffset.UtcNow,
                        token);
                },
                cancellationToken);
        }

        IReadOnlyList<WesOutboxEntry> pending =
            await _store.ReadPendingAsync(maxCount, cancellationToken);
        IReadOnlyList<WesOutboxEntry> pendingSnapshot =
            ValidatePendingBatch(pending, maxCount);
        return await ProcessEntriesAsync(
            pendingSnapshot,
            async (entry, result, token) =>
            {
                if (_events is null)
                {
                    await _store.CompleteAsync(
                        entry.OutboxId,
                        result,
                        DateTimeOffset.UtcNow,
                        token);
                    return null;
                }

                return await _store.CompleteWithEventAsync(
                    entry.OutboxId,
                    result,
                    CreateEvent(entry, result),
                    DateTimeOffset.UtcNow,
                    token);
            },
            cancellationToken);
    }

    private async Task<WesDispatchBatchResult> ProcessEntriesAsync(
        IReadOnlyList<WesOutboxEntry> pending,
        Func<WesOutboxEntry, WesCommandExecutionResult, CancellationToken,
            Task<WesEvent?>> completeAsync,
        CancellationToken cancellationToken)
    {
        int processed = 0;
        var failures = new List<string>();

        for (int index = 0; index < pending.Count; index++)
        {
            WesOutboxEntry entry = pending[index];
            bool applicationStarted = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                applicationStarted = true;
                WesCommandExecutionResult result =
                    entry.Command.Operation switch
                    {
                        WesOperation.CreateTask =>
                            await _application.CreateTaskAsync(
                                entry.Command,
                                cancellationToken),
                        WesOperation.CancelTask =>
                            await _application.CancelTaskAsync(
                                entry.Command,
                                cancellationToken),
                        _ => throw new InvalidOperationException(
                            $"不支持的 WES 操作：{(int)entry.Command.Operation}。"),
                    };
                WesCommandResultValidation.Validate(result);
                if (result.Retryable)
                {
                    if (_store is IWesOutboxLeaseStore leaseStore &&
                        entry.LeaseToken is { } leaseToken &&
                        entry.LeaseOwner is { } leaseOwner)
                    {
                        await leaseStore.AbandonLeasedAsync(
                            entry.OutboxId,
                            leaseOwner,
                            leaseToken,
                            cancellationToken);
                    }

                    failures.Add(WesProtocolText.NormalizeDiagnostic(
                        $"{entry.OutboxId}: {result.Code}: {result.Message}",
                        $"{entry.OutboxId}: {result.Code}"));
                    continue;
                }

                WesEvent? expectedEvent =
                    _events is null
                        ? null
                        : CreateEvent(entry, result);
                WesEvent? storedEvent = await completeAsync(
                    entry,
                    result,
                    cancellationToken);
                if (expectedEvent is null)
                {
                    if (storedEvent is not null)
                    {
                        throw new InvalidOperationException(
                            "WES 未启用事件投影时，完成入口返回了意外事件。");
                    }
                }
                else
                {
                    if (storedEvent is not { } persistedEvent)
                    {
                        throw new InvalidOperationException(
                            "WES 已启用事件投影，但完成入口未返回已持久事件。");
                    }

                    ValidatePersistedEvent(expectedEvent, persistedEvent);

                    try
                    {
                        _events!.Append(
                            persistedEvent,
                            persistedEvent.Sequence);
                    }
                    catch (InvalidOperationException projectionFailure)
                    {
                        WesEventJournalSnapshot persistedJournal =
                            await _store.GetEventJournalAsync(
                                cancellationToken);
                        _events!.ReplaceFromPersisted(persistedJournal);
                        WesEventReadResult recovered =
                            _events.ReadAfter(
                                persistedEvent.Sequence - 1);
                        WesEvent? recoveredEvent = recovered.Events
                            .FirstOrDefault(item =>
                                item.Sequence == persistedEvent.Sequence);
                        if (recovered.Status !=
                                WesEventReadStatus.Success ||
                            recoveredEvent is null)
                        {
                            throw new InvalidOperationException(
                                "WES 持久事件已提交，但恢复后的 journal 不包含该事件。",
                                projectionFailure);
                        }

                        ValidatePersistedEvent(
                            expectedEvent,
                            recoveredEvent);
                    }
                }
                processed++;
            }
            catch (OperationCanceledException cancellation)
            {
                int firstUnstarted = applicationStarted
                    ? index + 1
                    : index;
                IReadOnlyList<Exception> cleanupFailures =
                    await AbandonUnstartedLeasesAsync(
                        pending,
                        firstUnstarted);
                if (cleanupFailures.Count > 0)
                {
                    var cancellationFailureList = new List<Exception>(
                        cleanupFailures.Count + 1)
                    {
                        cancellation,
                    };
                    cancellationFailureList.AddRange(cleanupFailures);
                    throw new AggregateException(
                        "WES outbox 派发取消后未能释放全部未开始租约。",
                        cancellationFailureList);
                }

                throw;
            }
            catch (Exception ex)
            {
                failures.Add(WesProtocolText.NormalizeDiagnostic(
                    $"{entry.OutboxId}: {ex.GetType().Name}: {ex.Message}",
                    $"{entry.OutboxId}: {ex.GetType().Name}"));
            }
        }

        return new WesDispatchBatchResult(
            processed,
            failures.Count,
            Array.AsReadOnly(failures.ToArray()));
    }

    private async Task<IReadOnlyList<Exception>> AbandonUnstartedLeasesAsync(
        IReadOnlyList<WesOutboxEntry> pending,
        int startIndex)
    {
        if (_store is not IWesOutboxLeaseStore leaseStore ||
            startIndex >= pending.Count)
        {
            return Array.Empty<Exception>();
        }

        var failures = new List<Exception>();
        for (int index = startIndex; index < pending.Count; index++)
        {
            WesOutboxEntry entry = pending[index];
            if (entry.LeaseOwner is not { } owner ||
                entry.LeaseToken is not { } token)
            {
                continue;
            }

            try
            {
                await leaseStore.AbandonLeasedAsync(
                    entry.OutboxId,
                    owner,
                    token,
                    CancellationToken.None);
            }
            catch (Exception exception)
            {
                failures.Add(new InvalidOperationException(
                    $"WES outbox {entry.OutboxId} 取消后释放租约失败。",
                    exception));
            }
        }

        return Array.AsReadOnly(failures.ToArray());
    }

    private static WesEvent CreateEvent(
        WesOutboxEntry entry,
        WesCommandExecutionResult result) =>
        new(
            Sequence: 0,
            EventType: result.Accepted
                ? "TASK_ACCEPTED"
                : "TASK_REJECTED",
            Severity: result.Accepted ? "Info" : "Warning",
            RcsTaskId: result.RcsTaskId,
            ExternalTaskId: entry.Command.ExternalTaskId,
            SimulatedSeconds: null,
            Payload: result.Message);

    private static void ValidatePersistedEvent(
        WesEvent expectedEvent,
        WesEvent persistedEvent)
    {
        if (persistedEvent.Sequence <= 0 ||
            (persistedEvent with { Sequence = 0 }) != expectedEvent)
        {
            throw new InvalidOperationException(
                "WES 已持久事件与当前命令结果生成的事件正文不一致。");
        }
    }

    private static IReadOnlyList<WesOutboxEntry> ValidatePendingBatch(
        IReadOnlyList<WesOutboxEntry>? pending,
        int maxCount,
        string? expectedConsumerId = null,
        DateTimeOffset? leaseRequestedAt = null,
        DateTimeOffset? leaseObservedAt = null)
    {
        if (pending is null)
        {
            throw new InvalidOperationException(
                "WES 可靠存储返回了 null pending 集合。");
        }

        if (pending.Count > maxCount)
        {
            throw new InvalidOperationException(
                $"WES 可靠存储返回 {pending.Count} 条，超过请求上限 {maxCount}。");
        }

        if ((expectedConsumerId is null) != (leaseRequestedAt is null) ||
            (expectedConsumerId is null) != (leaseObservedAt is null) ||
            leaseObservedAt is { } observedAt && observedAt == default)
        {
            throw new InvalidOperationException(
                "WES pending 租约校验参数不完整。");
        }

        DateTimeOffset? leaseExpiryBoundary = null;
        if (leaseRequestedAt is { } requiredLeaseTime)
        {
            leaseExpiryBoundary = leaseObservedAt is { } observedLeaseTime &&
                observedLeaseTime > requiredLeaseTime
                    ? observedLeaseTime
                    : requiredLeaseTime;
        }
        var outboxIds = new HashSet<string>(StringComparer.Ordinal);
        var idempotencyKeys = new HashSet<string>(StringComparer.Ordinal);
        var snapshot = new WesOutboxEntry[pending.Count];
        for (int index = 0; index < pending.Count; index++)
        {
            WesOutboxEntry? entry = pending[index];
            if (entry is null
                || !IsBoundedIdentifier(entry.OutboxId)
                || string.IsNullOrWhiteSpace(entry.IdempotencyKey)
                || entry.CreatedAt == default
                || entry.Command is null
                || string.IsNullOrWhiteSpace(entry.Command.PrincipalId)
                || string.IsNullOrWhiteSpace(entry.Command.RequestId)
                || string.IsNullOrWhiteSpace(entry.Command.ExternalTaskId)
                || entry.Command.Metadata is null
                || entry.Command.RequestedAt == default
                || !Enum.IsDefined(entry.Command.Operation)
                || !string.Equals(
                    entry.IdempotencyKey,
                    WesReliabilityStoreBase.CreateIdempotencyKey(
                        entry.Command.PrincipalId,
                        entry.Command.Operation,
                        entry.Command.RequestId),
                    StringComparison.Ordinal)
                || expectedConsumerId is null &&
                    (entry.LeaseOwner is not null ||
                     entry.LeaseToken is not null ||
                     entry.LeaseExpiresAt is not null)
                || expectedConsumerId is not null &&
                    (string.IsNullOrWhiteSpace(entry.LeaseOwner) ||
                     !string.Equals(
                         entry.LeaseOwner,
                         expectedConsumerId,
                         StringComparison.Ordinal) ||
                     !IsBoundedIdentifier(entry.LeaseOwner) ||
                     !IsBoundedIdentifier(entry.LeaseToken) ||
                     entry.LeaseExpiresAt is null ||
                     entry.LeaseExpiresAt == default ||
                     entry.LeaseExpiresAt <= entry.CreatedAt ||
                     leaseExpiryBoundary is { } boundary &&
                          entry.LeaseExpiresAt <= boundary)
                || !outboxIds.Add(entry.OutboxId)
                || !idempotencyKeys.Add(entry.IdempotencyKey))
            {
                throw new InvalidOperationException(
                    $"WES pending[{index}] 缺少有效标识、时间、命令，" +
                    "幂等键与命令不一致、租约已过期或租约状态与消费模式不符，" +
                    "或包含重复 outboxId/幂等键。");
            }

            try
            {
                WesOutboxCommand command =
                    WesReliabilityStoreBase.ValidateClaimArguments(
                        entry.Command.PrincipalId,
                        entry.Command.Operation,
                        entry.Command.RequestId,
                        // Pending validation checks the command contract; the
                        // request hash belongs to the idempotency record and is
                        // validated by the store/ingress claim path.
                        "pending-command",
                        entry.Command,
                        entry.CreatedAt);
                snapshot[index] = entry with { Command = command };
            }
            catch (ArgumentException exception)
            {
                throw new InvalidOperationException(
                    $"WES pending[{index}] 命令未通过完整结构校验。",
                    exception);
            }
        }

        return Array.AsReadOnly(snapshot);
    }

    private static bool IsBoundedIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= 128 &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

public sealed record WesEvent(
    long Sequence,
    string EventType,
    string Severity,
    string? RcsTaskId,
    string? ExternalTaskId,
    double? SimulatedSeconds,
    string Payload);

public enum WesEventReadStatus
{
    Success = 1,
    CursorExpired = 2,
}

public sealed record WesEventReadResult
{
    public WesEventReadResult(
        WesEventReadStatus status,
        IReadOnlyList<WesEvent> events,
        long latestSequence)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(nameof(status));
        }

        ArgumentNullException.ThrowIfNull(events);
        if (latestSequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(latestSequence));
        }

        var copy = new WesEvent[events.Count];
        long previous = 0;
        bool hasEvents = false;
        for (int index = 0; index < events.Count; index++)
        {
            WesEvent? item = events[index];
            if (item is null
                || item.Sequence <= 0
                || item.Sequence > latestSequence
                || hasEvents &&
                (previous == long.MaxValue ||
                 item.Sequence != previous + 1))
            {
                throw new ArgumentException(
                    "WES 事件读取结果包含空事件、缺号、乱序或超前序号。",
                    nameof(events));
            }

            BoundedWesEventJournal.ValidateCandidate(item);
            previous = item.Sequence;
            hasEvents = true;
            copy[index] = item;
        }

        if (status == WesEventReadStatus.CursorExpired
            && copy.Length != 0)
        {
            throw new ArgumentException(
                "游标过期结果不得携带事件。",
                nameof(events));
        }

        Status = status;
        LatestSequence = latestSequence;
        Events = Array.AsReadOnly(copy);
    }

    public WesEventReadStatus Status { get; }

    public IReadOnlyList<WesEvent> Events { get; }

    public long LatestSequence { get; }
}

/// <summary>有界可靠事件历史；游标过期时显式返回，不静默跳号。</summary>
public sealed class BoundedWesEventJournal
{
    public const int MaxEventTypeLength = 64;
    public const int MaxSeverityLength = 32;
    public const int MaxIdentifierLength = 128;
    public const int MaxPayloadCharacters = 4_096;

    private readonly object _gate = new();
    private readonly Queue<WesEvent> _events = new();
    private TaskCompletionSource _changed = CreateSignal();
    private long _nextSequence;

    public BoundedWesEventJournal(
        int capacity = 1024,
        long initialSequence = 0,
        IEnumerable<WesEvent>? initialEvents = null)
    {
        if (capacity < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        if (initialSequence < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(initialSequence));
        }

        Capacity = capacity;
        _nextSequence = initialSequence;
        if (initialEvents is not null)
        {
            long previousSequence = 0;
            bool hasEvents = false;
            foreach (WesEvent item in initialEvents)
            {
                ArgumentNullException.ThrowIfNull(item);
                ValidateCandidate(item);
                if (item.Sequence <= 0 ||
                    item.Sequence > initialSequence ||
                    hasEvents &&
                    (previousSequence == long.MaxValue ||
                     item.Sequence != previousSequence + 1))
                {
                    throw new ArgumentException(
                        "WES 初始事件必须连续递增、按序排列且不超过高水位。",
                        nameof(initialEvents));
                }

                _events.Enqueue(item);
                previousSequence = item.Sequence;
                hasEvents = true;
            }

            if (hasEvents && previousSequence != initialSequence)
            {
                throw new ArgumentException(
                    "WES 非空初始事件窗口的最后序号必须等于高水位。",
                    nameof(initialEvents));
            }

            while (_events.Count > Capacity)
            {
                _events.Dequeue();
            }
        }

        if (_events.Count != ExpectedEventWindowCount(initialSequence))
        {
            throw new ArgumentException(
                "WES 初始事件窗口长度与高水位或容量不一致。",
                nameof(initialEvents));
        }
    }

    public int Capacity { get; }

    public long LatestSequence
    {
        get
        {
            lock (_gate)
            {
                return _nextSequence;
            }
        }
    }

    public WesEvent Append(WesEvent candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ValidateCandidate(candidate);

        lock (_gate)
        {
            return AppendCore(candidate);
        }
    }

    /// <summary>以已持久化预留的完整序号追加事件。</summary>
    public WesEvent Append(WesEvent candidate, long sequence)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        ValidateCandidate(candidate);
        if (sequence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence));
        }

        lock (_gate)
        {
            if (_nextSequence == long.MaxValue ||
                sequence != _nextSequence + 1)
            {
                throw new InvalidOperationException(
                    "WES 事件序号与已持久化高水位不连续。");
            }

            return AppendCore(candidate, sequence);
        }
    }

    /// <summary>用权威持久快照替换内存事件投影。</summary>
    public void ReplaceFromPersisted(WesEventJournalSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        if (snapshot.HighWater < 0 || snapshot.Events is null)
        {
            throw new ArgumentException(
                "WES 持久 journal 快照包含非法高水位或空集合。",
                nameof(snapshot));
        }

        WesEvent[] events = snapshot.Events.ToArray();
        long previousSequence = 0;
        bool hasEvents = false;
        foreach (WesEvent? item in events)
        {
            if (item is null ||
                item.Sequence <= 0 ||
                item.Sequence > snapshot.HighWater ||
                hasEvents &&
                (previousSequence == long.MaxValue ||
                 item.Sequence != previousSequence + 1))
            {
                throw new ArgumentException(
                    "WES 持久 journal 快照包含空、缺号、乱序或超前事件。",
                    nameof(snapshot));
            }

            ValidateCandidate(item);
            previousSequence = item.Sequence;
            hasEvents = true;
        }

        if (hasEvents && previousSequence != snapshot.HighWater)
        {
            throw new ArgumentException(
                "WES 非空持久 journal 快照的最后序号必须等于高水位。",
                nameof(snapshot));
        }

        if (events.LongLength != ExpectedEventWindowCount(snapshot.HighWater))
        {
            throw new ArgumentException(
                "WES 持久 journal 快照窗口长度与高水位或容量不一致。",
                nameof(snapshot));
        }

        lock (_gate)
        {
            // 只有内存高水位严格领先时才保留并发新增；等于高水位也可能
            // “序号已推进但事件投影缺失”，必须按持久权威快照重建。
            if (_nextSequence > snapshot.HighWater)
            {
                return;
            }

            _events.Clear();
            foreach (WesEvent item in events
                         .Skip(Math.Max(
                             0,
                             events.Length - Capacity)))
            {
                _events.Enqueue(item);
            }

            _nextSequence = snapshot.HighWater;
            TaskCompletionSource changed = Interlocked.Exchange(
                ref _changed,
                CreateSignal());
            changed.TrySetResult();
        }
    }

    private WesEvent AppendCore(
        WesEvent candidate,
        long? reservedSequence = null)
    {
        if (_nextSequence == long.MaxValue)
        {
            throw new InvalidOperationException(
                "WES 事件序号已达到可表示上限。");
        }

        long sequence = reservedSequence ?? _nextSequence + 1;
        var stored = candidate with { Sequence = sequence };
        _nextSequence = sequence;
        _events.Enqueue(stored);
        while (_events.Count > Capacity)
        {
            _events.Dequeue();
        }

        TaskCompletionSource changed = Interlocked.Exchange(
            ref _changed,
            CreateSignal());
        changed.TrySetResult();

        return stored;
    }

    internal static void ValidateCandidate(WesEvent candidate)
    {
        if (!IsIdentifier(candidate.EventType, MaxEventTypeLength)
            || !IsIdentifier(candidate.Severity, MaxSeverityLength)
            || candidate.RcsTaskId is not null
                && !IsIdentifier(candidate.RcsTaskId, MaxIdentifierLength)
            || candidate.ExternalTaskId is not null
                && !IsIdentifier(candidate.ExternalTaskId, MaxIdentifierLength)
            || string.IsNullOrWhiteSpace(candidate.Payload)
            || candidate.Payload.Length > MaxPayloadCharacters
            || candidate.Payload.Any(char.IsControl)
            || candidate.SimulatedSeconds is { } seconds
                && (!double.IsFinite(seconds) || seconds < 0.0))
        {
            throw new ArgumentException(
                "WES 事件缺少有效载荷或包含非法仿真时间。",
                nameof(candidate));
        }
    }

    public WesEventReadResult ReadAfter(long sequence)
    {
        lock (_gate)
        {
            long latest = _nextSequence;
            long earliest = _events.Count == 0 ? 0 : _events.Peek().Sequence;
            if (sequence < 0
                || sequence > latest
                || (_events.Count == 0
                    ? sequence < latest
                    : earliest > 0 && sequence < earliest - 1))
            {
                return new WesEventReadResult(
                    WesEventReadStatus.CursorExpired,
                    Array.Empty<WesEvent>(),
                    latest);
            }

            WesEvent[] events = _events
                .Where(item => item.Sequence > sequence)
                .ToArray();
            return new WesEventReadResult(
                WesEventReadStatus.Success,
                Array.AsReadOnly(events),
                latest);
        }
    }

    /// <summary>等待 cursor 之后出现事件；游标过期时立即返回过期结果。</summary>
    public async Task<WesEventReadResult> WaitForEventsAfterAsync(
        long sequence,
        CancellationToken cancellationToken = default)
    {
        while (true)
        {
            TaskCompletionSource changed = _changed;
            WesEventReadResult result = ReadAfter(sequence);
            if (result.Status == WesEventReadStatus.CursorExpired
                || result.Events.Count > 0)
            {
                return result;
            }

            await changed.Task.WaitAsync(cancellationToken);
        }
    }

    private static TaskCompletionSource CreateSignal() =>
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private long ExpectedEventWindowCount(long highWater) =>
        Math.Min(highWater, Capacity);

    private static bool IsIdentifier(
        string? value,
        int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}
