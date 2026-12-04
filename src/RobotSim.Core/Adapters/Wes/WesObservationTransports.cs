using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace RobotSim.Core.Adapters.Wes;

public sealed record WesTcpEventRequest(
    [property: JsonRequired]
    string ProtocolVersion,
    [property: JsonRequired]
    int SchemaVersion,
    [property: JsonRequired]
    long Cursor,
    bool Follow = false);

public sealed record WesTcpEventResponse
{
    public WesTcpEventResponse(
        string status,
        string? errorCode,
        long latestSequence,
        IReadOnlyList<WesEvent> events)
    {
        Status = WesProtocolText.RequireIdentifier(
            status,
            nameof(status));
        ErrorCode = WesProtocolText.NormalizeOptionalIdentifier(
            errorCode,
            nameof(errorCode));
        LatestSequence = latestSequence >= 0
            ? latestSequence
            : throw new ArgumentOutOfRangeException(nameof(latestSequence));
        ArgumentNullException.ThrowIfNull(events);
        Events = ValidateEvents(events, latestSequence, nameof(events));

        bool ok = string.Equals(
            Status,
            WesSuccessCodes.Ok,
            StringComparison.Ordinal);
        bool cursorExpired = string.Equals(
            Status,
            "CursorExpired",
            StringComparison.Ordinal);
        bool rejected = string.Equals(
            Status,
            "Rejected",
            StringComparison.Ordinal);
        int statusKind = (ok ? 1 : 0)
            + (cursorExpired ? 1 : 0)
            + (rejected ? 1 : 0);
        if (statusKind != 1
            || ok != (ErrorCode is null)
            || cursorExpired
                && !string.Equals(
                    ErrorCode,
                    WesErrorCodes.EventCursorExpired,
                    StringComparison.Ordinal)
            || rejected && !WesErrorCatalog.IsKnownError(ErrorCode))
        {
            throw new ArgumentException(
                "TCP 事件响应状态与错误码不一致。",
                nameof(errorCode));
        }

        if (!ok && Events.Count != 0)
        {
            throw new ArgumentException(
                "TCP 错误响应不得携带事件。",
                nameof(events));
        }
    }

    public string Status { get; }

    public string? ErrorCode { get; }

    public long LatestSequence { get; }

    public IReadOnlyList<WesEvent> Events { get; }

    private static IReadOnlyList<WesEvent> ValidateEvents(
        IReadOnlyList<WesEvent> events,
        long latestSequence,
        string parameterName)
    {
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
                    "TCP 事件响应包含空事件、缺号、乱序序号或超前序号。",
                    parameterName);
            }

            BoundedWesEventJournal.ValidateCandidate(item);
            previous = item.Sequence;
            hasEvents = true;
            copy[index] = item;
        }

        return Array.AsReadOnly(copy);
    }
}

public sealed record WesTcpEventFrame
{
    public WesTcpEventFrame(
        string frameType,
        long latestSequence,
        string? errorCode,
        WesEvent? Event)
    {
        FrameType = WesProtocolText.RequireIdentifier(
            frameType,
            nameof(frameType));
        ErrorCode = WesProtocolText.NormalizeOptionalIdentifier(
            errorCode,
            nameof(errorCode));
        LatestSequence = latestSequence >= 0
            ? latestSequence
            : throw new ArgumentOutOfRangeException(nameof(latestSequence));
        bool isEvent = string.Equals(
            FrameType,
            "Event",
            StringComparison.Ordinal);
        bool isCursorExpired = string.Equals(
            FrameType,
            "CursorExpired",
            StringComparison.Ordinal);
        if (isEvent == isCursorExpired
            || isEvent != (Event is not null)
            || isEvent && ErrorCode is not null
            || isCursorExpired
                && !string.Equals(
                    ErrorCode,
                    WesErrorCodes.EventCursorExpired,
                    StringComparison.Ordinal)
            || Event is { Sequence: <= 0 }
            || Event is { } evt && evt.Sequence > latestSequence)
        {
            throw new ArgumentException(
                "TCP 事件帧类型、错误码、事件或序号不一致。",
                nameof(frameType));
        }

        if (Event is { } item)
        {
            BoundedWesEventJournal.ValidateCandidate(item);
        }

        this.Event = Event;
    }

    public string FrameType { get; }

    public long LatestSequence { get; }

    public string? ErrorCode { get; }

    public WesEvent? Event { get; }
}

public sealed record WesTcpAckRequest(
    [property: JsonRequired]
    long AckCursor);

/// <summary>
/// 回环 TCP 可靠事件读取服务。一连接一请求，按 sequence 返回事件或显式 cursor expired。
/// </summary>
public sealed class WesLoopbackTcpEventServer : IAsyncDisposable
{
    private const int MaxRequestLineCharacters = 8_192;
    private const int MaxAcknowledgementLineCharacters = 256;
    public const int MaxConcurrentClients = 256;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    private readonly BoundedWesEventJournal _journal;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleGate = new();
    private readonly ConcurrentDictionary<long, Task> _clientTasks = new();
    private readonly int _maxUnacknowledgedEvents;
    private long _clientTaskSequence;
    private Task? _acceptLoop;
    private string? _lastLoopError;
    private string? _lastClientError;
    private bool _started;
    private bool _stopped;
    private bool _listenerClosed;
    private bool _disposed;

    public WesLoopbackTcpEventServer(
        BoundedWesEventJournal journal,
        int port = 0,
        int maxUnacknowledgedEvents = 64)
    {
        ArgumentNullException.ThrowIfNull(journal);
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        if (maxUnacknowledgedEvents < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(maxUnacknowledgedEvents));
        }

        _journal = journal;
        _listener = new TcpListener(IPAddress.Loopback, port);
        _maxUnacknowledgedEvents = maxUnacknowledgedEvents;
    }

    public int Port =>
        _listener.LocalEndpoint is IPEndPoint endpoint ? endpoint.Port : 0;

    public bool IsListening
    {
        get
        {
            lock (_lifecycleGate)
            {
                return _started
                    && !_stopped
                    && !_disposed
                    && _acceptLoop is { IsCompleted: false };
            }
        }
    }

    public string? LastLoopError => Volatile.Read(ref _lastLoopError);

    public string? LastClientError => Volatile.Read(ref _lastClientError);

    public string? LastError =>
        LastLoopError ?? LastClientError;

    public Task StartAsync()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopped)
            {
                throw new InvalidOperationException(
                    "WES TCP 事件服务已停止，不能重新启动。");
            }

            if (_started)
            {
                WesTransportLifecycleValidation.EnsureRunning(
                    _acceptLoop,
                    "WES TCP 事件服务");
                return Task.CompletedTask;
            }

            _listener.Start();
            _started = true;
            _acceptLoop = Task.Run(() => RunAcceptLoopAsync(_stop.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        Exception? shutdownFailure = null;
        Task? acceptLoop;
        lock (_lifecycleGate)
        {
            if (!_stopped)
            {
                _stopped = true;
                if (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        _stop.Cancel();
                    }
                    catch (Exception exception)
                    {
                        shutdownFailure = CombineStopFailure(
                            shutdownFailure,
                            exception);
                    }
                }
            }

            shutdownFailure = TryStopTcpListener(shutdownFailure);
            acceptLoop = _acceptLoop;
        }

        if (acceptLoop is not null)
        {
            try
            {
                await acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException) when (_stop.IsCancellationRequested)
            {
            }
            catch (Exception ex)
            {
                shutdownFailure = CombineStopFailure(
                    shutdownFailure,
                    ex);
            }
        }

        Task[] clientTasks = _clientTasks.Values.ToArray();
        try
        {
            if (clientTasks.Length > 0)
            {
                await Task.WhenAll(clientTasks);
            }
        }
        catch (Exception ex)
        {
            shutdownFailure = CombineStopFailure(
                shutdownFailure,
                ex);
        }
        finally
        {
            _clientTasks.Clear();
        }

        if (shutdownFailure is not null)
        {
            System.Runtime.ExceptionServices
                .ExceptionDispatchInfo
                .Capture(shutdownFailure)
                .Throw();
        }
    }

    private static Exception CombineStopFailure(
        Exception? existing,
        Exception next) =>
        existing is null
            ? next
            : new AggregateException(existing, next);

    private Exception? TryStopTcpListener(Exception? shutdownFailure)
    {
        if (!_started || _listenerClosed)
        {
            return shutdownFailure;
        }

        try
        {
            _listener.Stop();
            _listenerClosed = true;
            return shutdownFailure;
        }
        catch (Exception exception)
        {
            shutdownFailure = CombineStopFailure(
                shutdownFailure,
                exception);
            try
            {
                _listener.Server.Dispose();
                _listenerClosed = true;
            }
            catch (Exception disposeFailure)
            {
                shutdownFailure = CombineStopFailure(
                    shutdownFailure,
                    disposeFailure);
            }

            return shutdownFailure;
        }
    }

    public async ValueTask DisposeAsync()
    {
        bool disposeStop;
        lock (_lifecycleGate)
        {
            disposeStop = !_disposed;
        }

        if (!disposeStop)
        {
            return;
        }

        await StopAsync();
        lock (_lifecycleGate)
        {
            if (!_disposed)
            {
                _stop.Dispose();
                _disposed = true;
            }
        }
    }

    private async Task AcceptLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (_clientTasks.Count >= MaxConcurrentClients)
            {
                CloseClientBestEffort(
                    client,
                    "WES TCP 并发客户端数量超过上限。");
                continue;
            }

            TrackClient(
                client,
                cancellationToken);
        }
    }

    private void TrackClient(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        long sequence;
        try
        {
            sequence = NextClientTaskSequence();
        }
        catch
        {
            CloseClientBestEffort(
                client,
                "WES TCP 客户端任务序号耗尽。");
            throw;
        }

        Task task = Task.Run(
            () => RunClientSafelyAsync(client, cancellationToken),
            CancellationToken.None);
        _clientTasks[sequence] = task;
        _ = task.ContinueWith(
            completedTask => _clientTasks.TryRemove(sequence, out _),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default);
    }

    private void CloseClientBestEffort(
        TcpClient client,
        string diagnostic)
    {
        try
        {
            client.Dispose();
            Volatile.Write(ref _lastClientError, diagnostic);
        }
        catch (Exception exception)
        {
            Volatile.Write(
                ref _lastClientError,
                WesTransportLifecycleValidation.FormatDiagnostic(
                    $"{diagnostic} 关闭失败：" +
                    $"{exception.GetType().Name}: {exception.Message}",
                    diagnostic));
        }
    }

    private long NextClientTaskSequence()
    {
        while (true)
        {
            long current = Volatile.Read(ref _clientTaskSequence);
            if (current == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "WES TCP 客户端任务序号已达到可表示上限。");
            }

            long next = current + 1;
            if (Interlocked.CompareExchange(
                    ref _clientTaskSequence,
                    next,
                    current) == current)
            {
                return next;
            }
        }
    }

    private async Task RunClientSafelyAsync(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            await HandleClientAsync(client, cancellationToken);
        }
        catch (Exception ex)
        {
            if (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            Volatile.Write(
                ref _lastClientError,
                WesTransportLifecycleValidation.FormatLoopError(ex));
        }
    }

    private async Task RunAcceptLoopAsync(CancellationToken cancellationToken)
    {
        try
        {
            await AcceptLoopAsync(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            Volatile.Write(
                ref _lastLoopError,
                WesTransportLifecycleValidation.FormatLoopError(ex));
            throw;
        }
    }

    private async Task HandleClientAsync(
        TcpClient client,
        CancellationToken cancellationToken)
    {
        try
        {
            using (client)
            {
                NetworkStream stream = client.GetStream();
                using var reader = new StreamReader(
                    stream,
                    Encoding.UTF8,
                    detectEncodingFromByteOrderMarks: false,
                    leaveOpen: true);
                var lineReader = new LimitedLineReader(reader);
                using var writer = new StreamWriter(
                    stream,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    leaveOpen: true)
                {
                    AutoFlush = true,
                };

                string? requestLine = await lineReader.ReadLineAsync(
                    MaxRequestLineCharacters,
                    cancellationToken);
                WesTcpEventResponse response;
                bool follow = false;
                long requestedCursor = 0;
                try
                {
                    WesTcpEventRequest? request =
                        JsonSerializer.Deserialize<WesTcpEventRequest>(
                            requestLine ?? string.Empty,
                            JsonOptions);
                    if (request is null
                        || !string.Equals(
                            request.ProtocolVersion,
                            "1.0",
                            StringComparison.Ordinal)
                        || request.SchemaVersion != WesTaskAdmissionValidator.SupportedSchemaVersion
                        || request.Cursor < 0)
                    {
                        response = new WesTcpEventResponse(
                            "Rejected",
                            request?.ProtocolVersion == "2.0"
                                ? WesErrorCodes.ProtocolVersionUnsupported
                                : WesErrorCodes.InvalidRequest,
                            _journal.LatestSequence,
                            Array.Empty<WesEvent>());
                    }
                    else
                    {
                        WesEventReadResult read = _journal.ReadAfter(request.Cursor);
                        follow = request.Follow;
                        requestedCursor = request.Cursor;
                        WesEvent[] initialEvents = read.Events
                            .Take(_maxUnacknowledgedEvents)
                            .ToArray();
                        response = read.Status == WesEventReadStatus.Success
                            ? new WesTcpEventResponse(
                                WesSuccessCodes.Ok,
                                null,
                                read.LatestSequence,
                                Array.AsReadOnly(initialEvents))
                            : new WesTcpEventResponse(
                                "CursorExpired",
                                WesErrorCodes.EventCursorExpired,
                                read.LatestSequence,
                                Array.Empty<WesEvent>());
                    }
                }
                catch (JsonException)
                {
                    response = new WesTcpEventResponse(
                        "Rejected",
                        WesErrorCodes.InvalidRequest,
                        _journal.LatestSequence,
                        Array.Empty<WesEvent>());
                }

                await writer.WriteLineAsync(
                    JsonSerializer.Serialize(response, JsonOptions)
                        .AsMemory(),
                    cancellationToken);

                if (!follow
                    || !string.Equals(
                        response.Status,
                        WesSuccessCodes.Ok,
                        StringComparison.Ordinal))
                {
                    return;
                }

                using var connectionStop =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                long readCursor = response.Events.Count > 0
                    ? response.Events[^1].Sequence
                    : requestedCursor;
                var acknowledgements = new AcknowledgementState(requestedCursor);
                foreach (WesEvent initial in response.Events)
                {
                    acknowledgements.MarkSent(initial.Sequence);
                }

                Task ackTask = ReadAcknowledgementsAsync(
                    lineReader,
                    acknowledgements,
                    connectionStop);
                try
                {
                    while (!connectionStop.IsCancellationRequested)
                    {
                        WesEventReadResult next =
                            await _journal.WaitForEventsAfterAsync(
                                readCursor,
                                connectionStop.Token);
                        if (next.Status == WesEventReadStatus.CursorExpired)
                        {
                            await WriteFrameAsync(
                                writer,
                                new WesTcpEventFrame(
                                    "CursorExpired",
                                    next.LatestSequence,
                                    WesErrorCodes.EventCursorExpired,
                                    Event: null),
                                connectionStop.Token);
                            return;
                        }

                        foreach (WesEvent item in next.Events)
                        {
                            await acknowledgements.WaitForCapacityAsync(
                                item.Sequence,
                                _maxUnacknowledgedEvents,
                                connectionStop.Token);
                            acknowledgements.MarkSent(item.Sequence);
                            await WriteFrameAsync(
                                writer,
                                new WesTcpEventFrame(
                                    "Event",
                                    next.LatestSequence,
                                    errorCode: null,
                                    item),
                                connectionStop.Token);
                            readCursor = item.Sequence;
                        }
                    }
                }
                finally
                {
                    connectionStop.Cancel();
                    try
                    {
                        await ackTask;
                    }
                    catch (OperationCanceledException)
                    {
                    }
                }
            }
        }
        catch (IOException)
        {
            // A slow or disconnected subscriber only ends its own connection.
        }
        catch (InvalidDataException)
        {
            // An oversized or malformed line only ends its own connection.
        }
        catch (SocketException)
        {
            // One subscriber's transport failure must not stop the listener.
        }
        catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
        {
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static async Task ReadAcknowledgementsAsync(
        LimitedLineReader lineReader,
        AcknowledgementState acknowledgements,
        CancellationTokenSource connectionStop)
    {
        while (!connectionStop.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await lineReader.ReadLineAsync(
                    MaxAcknowledgementLineCharacters,
                    connectionStop.Token);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (InvalidDataException)
            {
                connectionStop.Cancel();
                return;
            }

            if (line is null)
            {
                connectionStop.Cancel();
                return;
            }

            try
            {
                WesTcpAckRequest? ack =
                    JsonSerializer.Deserialize<WesTcpAckRequest>(line, JsonOptions);
                if (ack is null || ack.AckCursor < 0)
                {
                    connectionStop.Cancel();
                    return;
                }

                if (!acknowledgements.TryAcknowledge(ack.AckCursor))
                {
                    connectionStop.Cancel();
                    return;
                }
            }
            catch (JsonException)
            {
                connectionStop.Cancel();
                return;
            }
        }
    }

    private static Task WriteFrameAsync(
        StreamWriter writer,
        WesTcpEventFrame frame,
        CancellationToken cancellationToken) =>
        writer.WriteLineAsync(
            JsonSerializer.Serialize(frame, JsonOptions)
                .AsMemory(),
            cancellationToken);

    private sealed class LimitedLineReader(StreamReader reader)
    {
        private const int BufferCharacters = 1_024;
        private readonly StringBuilder _pending = new();
        private readonly char[] _buffer = new char[BufferCharacters];

        public async Task<string?> ReadLineAsync(
            int maxCharacters,
            CancellationToken cancellationToken)
        {
            if (maxCharacters < 1)
            {
                throw new ArgumentOutOfRangeException(nameof(maxCharacters));
            }

            while (true)
            {
                int newlineIndex = FindNewline();
                if (newlineIndex >= 0)
                {
                    return TakeLine(newlineIndex, maxCharacters);
                }

                if (_pending.Length > maxCharacters + 1)
                {
                    _pending.Clear();
                    throw new InvalidDataException("TCP 文本行超过长度上限。");
                }

                int read = await reader.ReadAsync(
                    _buffer.AsMemory(0, _buffer.Length),
                    cancellationToken);
                if (read == 0)
                {
                    return _pending.Length == 0
                        ? null
                        : TakeLine(_pending.Length, maxCharacters);
                }

                _pending.Append(_buffer, 0, read);
            }
        }

        private int FindNewline()
        {
            for (int index = 0; index < _pending.Length; index++)
            {
                if (_pending[index] == '\n')
                {
                    return index;
                }
            }

            return -1;
        }

        private string TakeLine(int terminatorIndex, int maxCharacters)
        {
            int length = terminatorIndex;
            if (length > 0 && _pending[length - 1] == '\r')
            {
                length--;
            }

            if (length > maxCharacters)
            {
                _pending.Clear();
                throw new InvalidDataException("TCP 文本行超过长度上限。");
            }

            string line = _pending.ToString(0, length);
            if (terminatorIndex < _pending.Length)
            {
                _pending.Remove(0, terminatorIndex + 1);
            }
            else
            {
                _pending.Clear();
            }

            return line;
        }
    }

    private sealed class AcknowledgementState
    {
        private readonly object _gate = new();
        private TaskCompletionSource _changed = CreateSignal();
        private long _acknowledgedCursor;
        private long _highestSentCursor;

        public AcknowledgementState(long initialAcknowledgedCursor)
        {
            if (initialAcknowledgedCursor < 0)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(initialAcknowledgedCursor));
            }

            _acknowledgedCursor = initialAcknowledgedCursor;
            _highestSentCursor = initialAcknowledgedCursor;
        }

        public void MarkSent(long cursor)
        {
            if (cursor <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(cursor));
            }

            lock (_gate)
            {
                if (cursor > _highestSentCursor)
                {
                    _highestSentCursor = cursor;
                }
            }
        }

        public bool TryAcknowledge(long cursor)
        {
            if (cursor < 0)
            {
                return false;
            }

            lock (_gate)
            {
                if (cursor > _highestSentCursor)
                {
                    return false;
                }

                if (cursor <= _acknowledgedCursor)
                {
                    return true;
                }

                _acknowledgedCursor = cursor;
                TaskCompletionSource changed = _changed;
                _changed = CreateSignal();
                changed.TrySetResult();
                return true;
            }
        }

        public async Task WaitForCapacityAsync(
            long sequence,
            int maxUnacknowledged,
            CancellationToken cancellationToken)
        {
            if (sequence <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(sequence));
            }

            if (maxUnacknowledged < 1)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(maxUnacknowledged));
            }

            while (true)
            {
                Task waiter;
                lock (_gate)
                {
                    if (sequence - _acknowledgedCursor <= maxUnacknowledged)
                    {
                        return;
                    }

                    waiter = _changed.Task;
                }

                await waiter.WaitAsync(cancellationToken);
            }
        }

        private static TaskCompletionSource CreateSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

/// <summary>
/// 回环 UDP 观测端点。它没有应用端口引用，按机器人编号各保留最新合法观测。
/// </summary>
public sealed class WesLoopbackUdpObservationServer : IAsyncDisposable
{
    private readonly UdpClient _client;
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleGate = new();
    private readonly ConcurrentDictionary<string, WesUdpRobotObservation>
        _latestByRobot = new(StringComparer.Ordinal);
    private Task? _receiveLoop;
    private WesUdpRobotObservation? _latest;
    private long _rejectedDatagrams;
    private string? _lastReceiveError;
    private bool _started;
    private bool _stopped;
    private bool _clientDisposed;
    private bool _disposed;

    public WesLoopbackUdpObservationServer(int port = 0)
    {
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _client = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
    }

    public int Port => ((IPEndPoint)_client.Client.LocalEndPoint!).Port;

    /// <summary>最近一次被接受更新的观测；用于单机器人兼容读取。</summary>
    public WesUdpRobotObservation? Latest => Volatile.Read(ref _latest);

    /// <summary>全部机器人各自最新的观测快照，按机器人编号稳定排序。</summary>
    public IReadOnlyList<WesUdpRobotObservation> LatestObservations =>
        Array.AsReadOnly(_latestByRobot.Values
            .OrderBy(observation => observation.RobotId, StringComparer.Ordinal)
            .ToArray());

    public long RejectedDatagrams => Interlocked.Read(ref _rejectedDatagrams);

    public string? LastReceiveError =>
        Volatile.Read(ref _lastReceiveError);

    public bool IsReceiving
    {
        get
        {
            lock (_lifecycleGate)
            {
                return _receiveLoop is { IsCompleted: false }
                    && !_stopped
                    && !_disposed;
            }
        }
    }

    /// <summary>读取指定机器人最新的观测快照。</summary>
    public WesUdpRobotObservation? GetLatest(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _latestByRobot.TryGetValue(
            robotId,
            out WesUdpRobotObservation? observation)
            ? observation
            : null;
    }

    public Task StartAsync()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopped)
            {
                throw new InvalidOperationException(
                    "WES UDP 观测服务已停止，不能重新启动。");
            }

            if (_started)
            {
                WesTransportLifecycleValidation.EnsureRunning(
                    _receiveLoop,
                    "WES UDP 观测服务");
                return Task.CompletedTask;
            }

            _started = true;
            _receiveLoop = Task.Run(
                () => RunReceiveLoopAsync(_stop.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        Task? receiveLoop;
        Exception? shutdownFailure = null;
        lock (_lifecycleGate)
        {
            if (!_stopped)
            {
                _stopped = true;
                if (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        _stop.Cancel();
                    }
                    catch (Exception exception)
                    {
                        shutdownFailure = exception;
                    }
                }
            }

            if (!_clientDisposed)
            {
                try
                {
                    _client.Dispose();
                    _clientDisposed = true;
                }
                catch (Exception exception)
                {
                    shutdownFailure = shutdownFailure is null
                        ? exception
                        : new AggregateException(
                            shutdownFailure,
                            exception);
                }
            }

            receiveLoop = _receiveLoop;
        }

        if (receiveLoop is not null)
        {
            try
            {
                await receiveLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                RecordReceiveError(
                    $"停止时发布循环异常：{exception.GetType().Name}: " +
                    exception.Message);
            }
        }

        if (shutdownFailure is not null)
        {
            throw new InvalidOperationException(
                "WES UDP 观测服务停止未完全成功。",
                shutdownFailure);
        }
    }

    private async Task RunReceiveLoopAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            await ReceiveLoopAsync(cancellationToken);
        }
        catch (Exception exception)
            when (!cancellationToken.IsCancellationRequested)
        {
            RecordReceiveError(
                $"{exception.GetType().Name}: {exception.Message}");
            throw;
        }
    }

    private void RecordReceiveError(string message)
    {
        Volatile.Write(
            ref _lastReceiveError,
            WesTransportLifecycleValidation.FormatDiagnostic(
                message,
                "WES UDP 观测接收失败。"));
    }

    public async ValueTask DisposeAsync()
    {
        bool disposeStop;
        lock (_lifecycleGate)
        {
            disposeStop = !_disposed;
        }

        if (!disposeStop)
        {
            return;
        }

        await StopAsync();
        lock (_lifecycleGate)
        {
            if (!_disposed)
            {
                _stop.Dispose();
                _disposed = true;
            }
        }
    }

    private async Task ReceiveLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            UdpReceiveResult result;
            try
            {
                result = await _client.ReceiveAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (ObjectDisposedException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (SocketException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }

            if (WesUdpObservationDecoder.TryDecode(
                    result.Buffer,
                    out WesUdpRobotObservation? observation,
                    out _))
            {
                WesUdpRobotObservation incoming = observation!;
                while (true)
                {
                    if (!_latestByRobot.TryGetValue(
                            incoming.RobotId,
                            out WesUdpRobotObservation? current))
                    {
                        if (_latestByRobot.Count >=
                            WesApplicationSnapshot.MaxRobots)
                        {
                            WesTransportCounter.IncrementSaturating(
                                ref _rejectedDatagrams);
                            break;
                        }

                        if (_latestByRobot.TryAdd(incoming.RobotId, incoming))
                        {
                            Volatile.Write(ref _latest, incoming);
                            break;
                        }

                        continue;
                    }

                    if (incoming.Sequence > current.Sequence)
                    {
                        if (_latestByRobot.TryUpdate(
                                incoming.RobotId,
                                incoming,
                                current))
                        {
                            Volatile.Write(ref _latest, incoming);
                            break;
                        }

                        continue;
                    }

                    if (incoming.Sequence < current.Sequence
                        || !incoming.Equals(current))
                    {
                        WesTransportCounter.IncrementSaturating(
                            ref _rejectedDatagrams);
                    }

                    break;
                }
            }
            else
            {
                WesTransportCounter.IncrementSaturating(
                    ref _rejectedDatagrams);
            }
        }
    }
}

/// <summary>
/// 将最新只读机器人快照发布到本机 UDP 观测端口。
/// </summary>
/// <remarks>
/// 该方向是 RCS→WES 状态观测；发布器不持有任务应用端口，不能修改任务或交通状态。
/// </remarks>
public sealed class WesLoopbackUdpObservationPublisher : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowDuplicateProperties = false,
    };

    private readonly Func<WesApplicationSnapshot> _snapshotProvider;
    private readonly UdpClient _client = new(AddressFamily.InterNetwork);
    private readonly CancellationTokenSource _stop = new();
    private readonly object _lifecycleGate = new();
    private readonly TimeSpan _interval;
    private Task? _publishLoop;
    private long _publishedPackets;
    private long _publishFailures;
    private string? _lastPublishError;
    private bool _started;
    private bool _stopped;
    private bool _clientDisposed;
    private bool _disposed;

    public WesLoopbackUdpObservationPublisher(
        Func<WesApplicationSnapshot> snapshotProvider,
        int destinationPort,
        int frequencyHz = 10)
    {
        ArgumentNullException.ThrowIfNull(snapshotProvider);
        if (destinationPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(destinationPort));
        }

        if (frequencyHz is < 1 or > 50)
        {
            throw new ArgumentOutOfRangeException(nameof(frequencyHz));
        }

        _snapshotProvider = snapshotProvider;
        DestinationPort = destinationPort;
        _interval = TimeSpan.FromSeconds(1.0 / frequencyHz);
    }

    public int DestinationPort { get; }

    public long PublishedPackets => Interlocked.Read(ref _publishedPackets);

    public long PublishFailures => Interlocked.Read(ref _publishFailures);

    public string? LastPublishError => Volatile.Read(ref _lastPublishError);

    public bool IsPublishing
    {
        get
        {
            lock (_lifecycleGate)
            {
                return _publishLoop is { IsCompleted: false }
                    && !_stopped
                    && !_disposed;
            }
        }
    }

    public Task StartAsync()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_stopped)
            {
                throw new InvalidOperationException(
                    "WES UDP 观测发布器已停止，不能重新启动。");
            }

            if (_started)
            {
                WesTransportLifecycleValidation.EnsureRunning(
                    _publishLoop,
                    "WES UDP 观测发布器");
                return Task.CompletedTask;
            }

            _started = true;
            _publishLoop = Task.Run(() => PublishLoopAsync(_stop.Token));
        }

        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        Task? publishLoop;
        Exception? shutdownFailure = null;
        lock (_lifecycleGate)
        {
            if (!_stopped)
            {
                _stopped = true;
                if (!_stop.IsCancellationRequested)
                {
                    try
                    {
                        _stop.Cancel();
                    }
                    catch (Exception exception)
                    {
                        shutdownFailure = new InvalidOperationException(
                            "WES UDP 观测发布器停止 token 取消失败。",
                            exception);
                    }
                }
            }

            if (!_clientDisposed)
            {
                try
                {
                    _client.Dispose();
                    _clientDisposed = true;
                }
                catch (Exception exception)
                {
                    shutdownFailure = shutdownFailure is null
                        ? exception
                        : new AggregateException(
                            shutdownFailure,
                            exception);
                }
            }

            publishLoop = _publishLoop;
        }

        if (publishLoop is not null)
        {
            try
            {
                await publishLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
            }
            catch (Exception exception)
            {
                shutdownFailure = shutdownFailure is null
                    ? exception
                    : new AggregateException(
                        shutdownFailure,
                        exception);
            }
        }

        if (shutdownFailure is not null)
        {
            throw new InvalidOperationException(
                "WES UDP 观测发布器停止未完全成功。",
                shutdownFailure);
        }
    }

    public async ValueTask DisposeAsync()
    {
        bool disposeStop;
        lock (_lifecycleGate)
        {
            disposeStop = !_disposed;
        }

        if (!disposeStop)
        {
            return;
        }

        await StopAsync();
        lock (_lifecycleGate)
        {
            if (!_disposed)
            {
                _stop.Dispose();
                _disposed = true;
            }
        }
    }

    private async Task PublishLoopAsync(CancellationToken cancellationToken)
    {
        var destination = new IPEndPoint(IPAddress.Loopback, DestinationPort);
        while (!cancellationToken.IsCancellationRequested)
        {
            bool passFailed = false;
            try
            {
                WesApplicationSnapshot snapshot = _snapshotProvider();
                foreach (WesRobotView robot in snapshot.Robots)
                {
                    var packet = new
                    {
                        messageType = "robotObservation",
                        protocolMajor = WesTaskAdmissionValidator.SupportedProtocolMajor,
                        schemaVersion = WesTaskAdmissionValidator.SupportedSchemaVersion,
                        RobotId = robot.RobotId,
                        XMeters = robot.Pose.XMeters,
                        YMeters = robot.Pose.YMeters,
                        ThetaRadians = robot.Pose.ThetaRadians,
                        SpeedMps = robot.SpeedMps,
                        State = robot.State,
                        HasValidCell = robot.HasValidCell,
                        BlockingRobotId = robot.BlockingRobotId,
                        WaitingSinceTick = robot.WaitingSinceTick,
                        BlockedCell = robot.BlockedCell is { } blockedCell
                            ? new
                            {
                                Row = blockedCell.Row,
                                Column = blockedCell.Column,
                            }
                            : null,
                        BlockedSinceTick = robot.BlockedSinceTick,
                        SampleTick = robot.SampleTick,
                        sampleSimTime = snapshot.SampleSimTime,
                        sequence = snapshot.Sequence,
                    };
                    byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
                        packet,
                        JsonOptions);
                    if (payload.Length >
                        WesUdpObservationDecoder.MaxPayloadBytes)
                    {
                        WesTransportCounter.IncrementSaturating(
                            ref _publishFailures);
                        passFailed = true;
                        RecordPublishError(
                            $"机器人 {robot.RobotId} 的观测载荷超过 " +
                            $"{WesUdpObservationDecoder.MaxPayloadBytes} 字节上限。");
                        continue;
                    }

                    try
                    {
                        await _client.SendAsync(
                            payload,
                            destination,
                            cancellationToken);
                        WesTransportCounter.IncrementSaturating(
                            ref _publishedPackets);
                    }
                    catch (SocketException ex)
                    {
                        // An absent observer must not stop the simulation publisher.
                        WesTransportCounter.IncrementSaturating(
                            ref _publishFailures);
                        passFailed = true;
                        RecordPublishError(
                            $"SocketException: {ex.Message}");
                    }
                }
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (ObjectDisposedException)
                when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                WesTransportCounter.IncrementSaturating(
                    ref _publishFailures);
                passFailed = true;
                RecordPublishError(
                    $"{ex.GetType().Name}: {ex.Message}");
            }

            if (!passFailed)
            {
                Volatile.Write(ref _lastPublishError, null);
            }

            await Task.Delay(_interval, cancellationToken);
        }
    }

    private void RecordPublishError(string message)
    {
        Volatile.Write(
            ref _lastPublishError,
            WesTransportLifecycleValidation.FormatDiagnostic(
                message,
                "WES UDP 观测发布失败。"));
    }
}
