using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace RobotSim.Core.Adapters.Wes;

public sealed record WesTcpEventRequest(
    string ProtocolVersion,
    int SchemaVersion,
    long Cursor,
    bool Follow = false);

public sealed record WesTcpEventResponse(
    string Status,
    string? ErrorCode,
    long LatestSequence,
    IReadOnlyList<WesEvent> Events);

public sealed record WesTcpEventFrame(
    string FrameType,
    long LatestSequence,
    string? ErrorCode,
    WesEvent? Event);

public sealed record WesTcpAckRequest(long AckCursor);

/// <summary>
/// 回环 TCP 可靠事件读取服务。一连接一请求，按 sequence 返回事件或显式 cursor expired。
/// </summary>
public sealed class WesLoopbackTcpEventServer : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly BoundedWesEventJournal _journal;
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _stop = new();
    private readonly int _maxUnacknowledgedEvents;
    private Task? _acceptLoop;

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

    public bool IsListening => _acceptLoop is { IsCompleted: false };

    public Task StartAsync()
    {
        if (IsListening)
        {
            return Task.CompletedTask;
        }

        _listener.Start();
        _acceptLoop = Task.Run(() => AcceptLoopAsync(_stop.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _stop.Cancel();
        _listener.Stop();
        if (_acceptLoop is not null)
        {
            try
            {
                await _acceptLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (SocketException) when (_stop.IsCancellationRequested)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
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

            _ = Task.Run(
                () => HandleClientAsync(client, cancellationToken),
                CancellationToken.None);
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
                using var writer = new StreamWriter(
                    stream,
                    new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
                    leaveOpen: true)
                {
                    AutoFlush = true,
                };

                string? requestLine =
                    await reader.ReadLineAsync(cancellationToken);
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
                                ? "PROTOCOL_VERSION_UNSUPPORTED"
                                : "INVALID_REQUEST",
                            _journal.ReadAfter(long.MaxValue).LatestSequence,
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
                                "OK",
                                null,
                                read.LatestSequence,
                                Array.AsReadOnly(initialEvents))
                            : new WesTcpEventResponse(
                                "CursorExpired",
                                "EVENT_CURSOR_EXPIRED",
                                read.LatestSequence,
                                Array.Empty<WesEvent>());
                    }
                }
                catch (JsonException)
                {
                    response = new WesTcpEventResponse(
                        "Rejected",
                        "INVALID_REQUEST",
                        _journal.ReadAfter(long.MaxValue).LatestSequence,
                        Array.Empty<WesEvent>());
                }

                await writer.WriteLineAsync(
                    JsonSerializer.Serialize(response, JsonOptions)
                        .AsMemory(),
                    cancellationToken);

                if (!follow || response.Status != "OK")
                {
                    return;
                }

                using var connectionStop =
                    CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var acknowledgements = new AcknowledgementState(requestedCursor);
                Task ackTask = ReadAcknowledgementsAsync(
                    reader,
                    acknowledgements,
                    connectionStop);
                try
                {
                long confirmedCursor = response.Events.Count > 0
                    ? response.Events[^1].Sequence
                    : requestedCursor;
                while (!connectionStop.IsCancellationRequested)
                {
                    WesEventReadResult next =
                        await _journal.WaitForEventsAfterAsync(
                            confirmedCursor,
                            connectionStop.Token);
                    if (next.Status == WesEventReadStatus.CursorExpired)
                    {
                        await WriteFrameAsync(
                            writer,
                            new WesTcpEventFrame(
                                "CursorExpired",
                                next.LatestSequence,
                                "EVENT_CURSOR_EXPIRED",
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
                        await WriteFrameAsync(
                            writer,
                            new WesTcpEventFrame(
                                "Event",
                                next.LatestSequence,
                                ErrorCode: null,
                                item),
                            connectionStop.Token);
                        confirmedCursor = item.Sequence;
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
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static async Task ReadAcknowledgementsAsync(
        StreamReader reader,
        AcknowledgementState acknowledgements,
        CancellationTokenSource connectionStop)
    {
        while (!connectionStop.IsCancellationRequested)
        {
            string? line;
            try
            {
                line = await reader.ReadLineAsync(connectionStop.Token);
            }
            catch (OperationCanceledException)
            {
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

                acknowledgements.Acknowledge(ack.AckCursor);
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

    private sealed class AcknowledgementState(long initialCursor)
    {
        private readonly object _gate = new();
        private TaskCompletionSource _changed = CreateSignal();
        private long _cursor = initialCursor;

        public void Acknowledge(long cursor)
        {
            lock (_gate)
            {
                if (cursor <= _cursor)
                {
                    return;
                }

                _cursor = cursor;
                TaskCompletionSource changed = _changed;
                _changed = CreateSignal();
                changed.TrySetResult();
            }
        }

        public async Task WaitForCapacityAsync(
            long sequence,
            int maxUnacknowledged,
            CancellationToken cancellationToken)
        {
            while (true)
            {
                Task waiter;
                lock (_gate)
                {
                    if (sequence - _cursor <= maxUnacknowledged)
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
/// 回环 UDP 观测端点。它没有应用端口引用，只保留最新合法机器人观测。
/// </summary>
public sealed class WesLoopbackUdpObservationServer : IAsyncDisposable
{
    private readonly UdpClient _client;
    private readonly CancellationTokenSource _stop = new();
    private Task? _receiveLoop;
    private WesUdpRobotObservation? _latest;
    private long _rejectedDatagrams;

    public WesLoopbackUdpObservationServer(int port = 0)
    {
        if (port is < 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port));
        }

        _client = new UdpClient(new IPEndPoint(IPAddress.Loopback, port));
    }

    public int Port => ((IPEndPoint)_client.Client.LocalEndPoint!).Port;

    public WesUdpRobotObservation? Latest => Volatile.Read(ref _latest);

    public long RejectedDatagrams => Interlocked.Read(ref _rejectedDatagrams);

    public Task StartAsync()
    {
        if (_receiveLoop is not null)
        {
            return Task.CompletedTask;
        }

        _receiveLoop = Task.Run(() => ReceiveLoopAsync(_stop.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _stop.Cancel();
        _client.Dispose();
        if (_receiveLoop is not null)
        {
            try
            {
                await _receiveLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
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

            if (WesUdpObservationDecoder.TryDecode(
                    result.Buffer,
                    out WesUdpRobotObservation? observation,
                    out _))
            {
                Volatile.Write(ref _latest, observation);
            }
            else
            {
                Interlocked.Increment(ref _rejectedDatagrams);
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
    };

    private readonly Func<WesApplicationSnapshot> _snapshotProvider;
    private readonly UdpClient _client = new(AddressFamily.InterNetwork);
    private readonly CancellationTokenSource _stop = new();
    private readonly TimeSpan _interval;
    private Task? _publishLoop;
    private long _publishedPackets;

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

    public Task StartAsync()
    {
        if (_publishLoop is not null)
        {
            return Task.CompletedTask;
        }

        _publishLoop = Task.Run(() => PublishLoopAsync(_stop.Token));
        return Task.CompletedTask;
    }

    public async Task StopAsync()
    {
        _stop.Cancel();
        _client.Dispose();
        if (_publishLoop is not null)
        {
            try
            {
                await _publishLoop;
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException) when (_stop.IsCancellationRequested)
            {
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _stop.Dispose();
    }

    private async Task PublishLoopAsync(CancellationToken cancellationToken)
    {
        var destination = new IPEndPoint(IPAddress.Loopback, DestinationPort);
        while (!cancellationToken.IsCancellationRequested)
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
                    sampleSimTime = snapshot.SampleSimTime,
                    sequence = snapshot.Sequence,
                };
                byte[] payload = JsonSerializer.SerializeToUtf8Bytes(
                    packet,
                    JsonOptions);
                try
                {
                    await _client.SendAsync(
                        payload,
                        destination,
                        cancellationToken);
                    Interlocked.Increment(ref _publishedPackets);
                }
                catch (SocketException)
                {
                    // An absent observer must not stop the simulation publisher.
                }
            }

            await Task.Delay(_interval, cancellationToken);
        }
    }
}
