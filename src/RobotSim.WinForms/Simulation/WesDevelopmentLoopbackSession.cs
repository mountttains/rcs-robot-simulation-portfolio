using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Persistence;
using RobotSim.Core.Sites;

namespace RobotSim.WinForms.Simulation;

public sealed record WesLoopbackEndpointOptions(
    int? HttpPort,
    int? TcpEventPort,
    int? UdpObservationPort);

public sealed record WesLoopbackSessionStatus(
    bool IsRunning,
    int? HttpPort,
    int? TcpEventPort,
    int? UdpObservationPort,
    long UdpPublishedPackets,
    string? LastError);

public sealed record WesSelfTestCheck(
    string Name,
    bool Passed,
    string Detail);

public sealed record WesTaskStateRead(
    string ExternalTaskId,
    string RcsTaskId,
    string State);

/// <summary>
/// WinForms 开发联调页面使用的 WES 回环会话。只管理本机开发端点与协议自检，
/// 不改变 ADR-0010 的 Proposed 状态，也不代表生产网络或认证已启用。
/// </summary>
public sealed class WesDevelopmentLoopbackSession : IAsyncDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
    };

    private readonly Func<SortingScenarioHost> _hostProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private WesLoopbackHttpServer? _httpServer;
    private WesLoopbackTcpEventServer? _tcpServer;
    private WesLoopbackUdpObservationPublisher? _udpPublisher;
    private SortingScenarioWesApplication? _application;
    private int? _httpPort;
    private int? _tcpPort;
    private int? _udpPort;
    private string? _lastError;

    public WesDevelopmentLoopbackSession(Func<SortingScenarioHost> hostProvider)
    {
        ArgumentNullException.ThrowIfNull(hostProvider);
        _hostProvider = hostProvider;
    }

    public event EventHandler? StatusChanged;

    public IReadOnlyList<string> PickupStationIds =>
        _hostProvider().Stations
            .GetByKind(StationKind.Pickup)
            .Select(station => station.Id)
            .ToArray();

    public IReadOnlyList<string> DropStationIds =>
        _hostProvider().Stations
            .GetByKind(StationKind.Drop)
            .Select(station => station.Id)
            .ToArray();

    public WesLoopbackSessionStatus CaptureStatus() =>
        new(
            _httpServer is not null || _tcpServer is not null || _udpPublisher is not null,
            _httpPort,
            _tcpPort,
            _udpPort,
            _udpPublisher?.PublishedPackets ?? 0,
            _lastError);

    public async Task StartAsync(
        WesLoopbackEndpointOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (options.HttpPort is null
            && options.TcpEventPort is null
            && options.UdpObservationPort is null)
        {
            throw new ArgumentException("至少选择一个 WES 回环端点。", nameof(options));
        }

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (CaptureStatus().IsRunning)
            {
                return;
            }

            string statePath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RcsRobotSimulation",
                "wes-state.json");
            var store = new FileWesReliabilityStore(statePath);
            var application = new SortingScenarioWesApplication(_hostProvider);
            var events = new BoundedWesEventJournal();
            var dispatcher = new WesOutboxDispatcher(store, application, events);
            WesLoopbackHttpServer? httpServer = null;
            WesLoopbackTcpEventServer? tcpServer = null;
            WesLoopbackUdpObservationPublisher? udpPublisher = null;

            try
            {
                if (options.HttpPort is { } httpPort)
                {
                    httpServer = new WesLoopbackHttpServer(
                        new WesLoopbackServerOptions
                        {
                            Prefix = $"http://127.0.0.1:{httpPort}/",
                            Profile = "DevelopmentLoopback",
                        },
                        store,
                        application,
                        id => _hostProvider().Stations.FindById(id)?.Kind,
                        dispatcher);
                    await httpServer.StartAsync();
                }

                if (options.TcpEventPort is { } tcpPort)
                {
                    tcpServer = new WesLoopbackTcpEventServer(events, tcpPort);
                    await tcpServer.StartAsync();
                }

                if (options.UdpObservationPort is { } udpPort)
                {
                    udpPublisher = new WesLoopbackUdpObservationPublisher(
                        application.CaptureSnapshot,
                        udpPort);
                    await udpPublisher.StartAsync();
                }
            }
            catch
            {
                if (httpServer is not null)
                {
                    await httpServer.DisposeAsync();
                }

                if (tcpServer is not null)
                {
                    await tcpServer.DisposeAsync();
                }

                if (udpPublisher is not null)
                {
                    await udpPublisher.DisposeAsync();
                }

                throw;
            }

            _application = application;
            _httpServer = httpServer;
            _tcpServer = tcpServer;
            _udpPublisher = udpPublisher;
            _httpPort = options.HttpPort;
            _tcpPort = options.TcpEventPort;
            _udpPort = options.UdpObservationPort;
            _lastError = null;
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            throw;
        }
        finally
        {
            _gate.Release();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            WesLoopbackHttpServer? httpServer = _httpServer;
            WesLoopbackTcpEventServer? tcpServer = _tcpServer;
            WesLoopbackUdpObservationPublisher? udpPublisher = _udpPublisher;
            _httpServer = null;
            _tcpServer = null;
            _udpPublisher = null;
            _application = null;
            _httpPort = null;
            _tcpPort = null;
            _udpPort = null;

            if (httpServer is not null)
            {
                await httpServer.DisposeAsync();
            }

            if (tcpServer is not null)
            {
                await tcpServer.DisposeAsync();
            }

            if (udpPublisher is not null)
            {
                await udpPublisher.DisposeAsync();
            }
        }
        catch (Exception ex)
        {
            _lastError = ex.Message;
            throw;
        }
        finally
        {
            _gate.Release();
            StatusChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task<IReadOnlyList<WesSelfTestCheck>> RunSelfTestAsync(
        CancellationToken cancellationToken = default)
    {
        WesLoopbackSessionStatus status = CaptureStatus();
        if (!status.IsRunning)
        {
            throw new InvalidOperationException("请先启动 WES 回环端点。");
        }

        var checks = new List<WesSelfTestCheck>();
        try
        {
            if (status.HttpPort is { } httpPort)
            {
                await RunHttpChecksAsync(httpPort, checks, cancellationToken);
                await RunNegativeChecksAsync(httpPort, checks, cancellationToken);
            }
            else
            {
                checks.Add(new WesSelfTestCheck(
                    "HTTP 回环",
                    false,
                    "未配置 HTTP 端点。"));
            }

            if (status.TcpEventPort is { } tcpPort)
            {
                await RunTcpCheckAsync(tcpPort, checks, cancellationToken);
            }
            else
            {
                checks.Add(new WesSelfTestCheck(
                    "TCP 可靠事件",
                    false,
                    "未配置 TCP 事件端点。"));
            }

            WesUdpRobotObservation? observation =
                await ProbeUdpObservationAsync(cancellationToken);
            checks.Add(new WesSelfTestCheck(
                "UDP robotObservation",
                observation is not null,
                observation is null
                    ? "临时回环监听未收到合法观测。"
                    : $"{observation.RobotId} · 格 {observation.XMeters:0.00},{observation.YMeters:0.00} · seq {observation.Sequence}"));
        }
        catch (Exception ex)
        {
            checks.Add(new WesSelfTestCheck(
                "自检执行",
                false,
                $"{ex.GetType().Name}: {ex.Message}"));
        }

        return Array.AsReadOnly(checks.ToArray());
    }

    public async Task<WesCommandResponse> CreateTaskAsync(
        string externalTaskId,
        string pickupStationId,
        string dropStationId,
        int priority,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalTaskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pickupStationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(dropStationId);
        int port = RequireHttpPort();
        string requestId = $"ui-task-{Guid.NewGuid():N}";
        string correlationId = Guid.NewGuid().ToString("N");
        using var client = CreateHttpClient(port);
        var payload = new
        {
            requestId,
            externalTaskId,
            pickupStationId,
            dropStationId,
            priority,
            deadline = (string?)null,
            requestedAt = DateTimeOffset.UtcNow,
            metadata = new Dictionary<string, string>
            {
                ["source"] = "winforms-wes-console-manual",
            },
        };
        return await PostTaskAsync(
            client,
            payload,
            requestId,
            correlationId,
            cancellationToken)
            ?? throw new InvalidOperationException("WES HTTP 未返回创建结果。");
    }

    public async Task<WesTaskStateRead> QueryTaskAsync(
        string externalTaskId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalTaskId);
        int port = RequireHttpPort();
        using var client = CreateHttpClient(port);
        return await GetTaskStateAsync(
            client,
            externalTaskId,
            Guid.NewGuid().ToString("N"),
            cancellationToken)
            ?? throw new InvalidOperationException("任务查询未返回结果。");
    }

    public async Task<WesCommandResponse> CancelTaskAsync(
        string externalTaskId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalTaskId);
        int port = RequireHttpPort();
        using var client = CreateHttpClient(port);
        return await DeleteTaskAsync(
            client,
            externalTaskId,
            $"ui-cancel-{Guid.NewGuid():N}",
            Guid.NewGuid().ToString("N"),
            cancellationToken)
            ?? throw new InvalidOperationException("WES HTTP 未返回取消结果。");
    }

    public Task<WesTcpEventResponse> ReadTcpEventsAsync(
        long cursor,
        CancellationToken cancellationToken = default)
    {
        int port = _tcpPort
            ?? throw new InvalidOperationException("WES TCP 事件回环尚未启动。");
        return ReadTcpEventsCoreAsync(port, cursor, cancellationToken);
    }

    public async Task<WesUdpRobotObservation?> ProbeUdpObservationAsync(
        CancellationToken cancellationToken = default)
    {
        SortingScenarioWesApplication application = _application
            ?? throw new InvalidOperationException("WES 回环尚未启动。");
        using var receiver = new UdpClient(
            new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        await using var publisher = new WesLoopbackUdpObservationPublisher(
            application.CaptureSnapshot,
            port,
            frequencyHz: 20);
        await publisher.StartAsync();
        UdpReceiveResult received = await receiver.ReceiveAsync(cancellationToken)
            .AsTask()
            .WaitAsync(TimeSpan.FromSeconds(2), cancellationToken);
        return WesUdpObservationDecoder.TryDecode(
            received.Buffer,
            out WesUdpRobotObservation? observation,
            out _)
            ? observation
            : null;
    }

    public async ValueTask DisposeAsync()
    {
        await StopAsync();
        _gate.Dispose();
    }

    private static async Task RunHttpChecksAsync(
        int port,
        ICollection<WesSelfTestCheck> checks,
        CancellationToken cancellationToken)
    {
        using HttpClient client = CreateHttpClient(port);
        string correlationId = Guid.NewGuid().ToString("N");
        WesCapabilitiesResponse? capabilities = await GetJsonAsync<WesCapabilitiesResponse>(
            client,
            "/api/v1/system/capabilities",
            correlationId,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "能力声明",
            capabilities?.Profile == "DevelopmentLoopback",
            capabilities is null
                ? "未取得能力响应。"
                : $"{capabilities.Profile} · protocol {capabilities.MinProtocolVersion}–{capabilities.MaxProtocolVersion}"));

        string requestId = $"ui-{Guid.NewGuid():N}";
        string externalTaskId = $"UI-{Guid.NewGuid():N}";
        var payload = new
        {
            requestId,
            externalTaskId,
            pickupStationId = "P1",
            dropStationId = "D1",
            priority = 1,
            deadline = (string?)null,
            requestedAt = DateTimeOffset.UtcNow,
            metadata = new Dictionary<string, string>
            {
                ["source"] = "winforms-wes-console",
            },
        };

        WesCommandResponse? created = await PostTaskAsync(
            client,
            payload,
            requestId,
            correlationId,
            cancellationToken);
        WesCommandResponse? replayed = await PostTaskAsync(
            client,
            payload,
            requestId,
            correlationId,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "创建任务",
            created?.Accepted == true && created.RcsTaskId is not null,
            created?.RcsTaskId ?? created?.Message ?? "无响应"));
        checks.Add(new WesSelfTestCheck(
            "幂等重放",
            created?.RcsTaskId is not null && created.RcsTaskId == replayed?.RcsTaskId,
            $"{created?.RcsTaskId ?? "-"} / {replayed?.RcsTaskId ?? "-"}"));

        WesTaskStateRead? task = await GetTaskStateAsync(
            client,
            externalTaskId,
            correlationId,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "任务查询",
            task?.RcsTaskId == created?.RcsTaskId,
            task is null
                ? "未取得任务。"
                : $"{task.RcsTaskId} · {task.State}"));

        string robotsJson = await GetStringAsync(
            client,
            "/api/v1/robots",
            correlationId,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "机器人快照",
            robotsJson.StartsWith("[", StringComparison.Ordinal)
                && robotsJson.Length > 2,
            $"{robotsJson.Length} bytes"));

        string metricsJson = await GetStringAsync(
            client,
            "/api/v1/metrics/summary",
            correlationId,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "指标快照",
            metricsJson.Contains("\"schemaVersion\":\"rcs-metrics-v1\"", StringComparison.Ordinal),
            metricsJson.Contains("rcs-metrics-v1", StringComparison.Ordinal)
                ? "rcs-metrics-v1"
                : "未发现 rcs-metrics-v1"));

        string cancelRequestId = $"ui-cancel-{Guid.NewGuid():N}";
        WesCommandResponse? cancelled = await DeleteTaskAsync(
            client,
            externalTaskId,
            cancelRequestId,
            correlationId,
            cancellationToken);
        WesTaskStateRead? cancelledTask = await GetTaskStateAsync(
            client,
            externalTaskId,
            correlationId,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "取消任务",
            cancelled?.Accepted == true && cancelledTask?.State == "Cancelled",
            cancelledTask?.State ?? cancelled?.Message ?? "无响应"));
    }

    private static async Task RunTcpCheckAsync(
        int port,
        ICollection<WesSelfTestCheck> checks,
        CancellationToken cancellationToken)
    {
        WesTcpEventResponse response = await ReadTcpEventsCoreAsync(
            port,
            cursor: 0,
            cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "TCP 可靠事件",
            response.Status == "OK" && response.Events.Count > 0,
            $"status={response.Status}, events={response.Events.Count}, latest={response.LatestSequence}"));
    }

    private static async Task<WesTcpEventResponse> ReadTcpEventsCoreAsync(
        int port,
        long cursor,
        CancellationToken cancellationToken)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(IPAddress.Loopback, port, cancellationToken);
        await using NetworkStream stream = client.GetStream();
        using var writer = new StreamWriter(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            leaveOpen: true)
        {
            AutoFlush = true,
        };
        using var reader = new StreamReader(stream);
        await writer.WriteLineAsync(
            JsonSerializer.Serialize(
                new WesTcpEventRequest("1.0", 1, cursor),
                JsonOptions).AsMemory(),
            cancellationToken);
        string? line = await reader.ReadLineAsync(cancellationToken);
        return line is null
            ? throw new InvalidOperationException("WES TCP 事件服务未返回响应。")
            : JsonSerializer.Deserialize<WesTcpEventResponse>(line, JsonOptions)
                ?? throw new InvalidOperationException("WES TCP 事件响应格式错误。");
    }

    private static async Task RunNegativeChecksAsync(
        int port,
        ICollection<WesSelfTestCheck> checks,
        CancellationToken cancellationToken)
    {
        using HttpClient client = CreateHttpClient(port);
        string correlationId = Guid.NewGuid().ToString("N");
        string requestId = $"ui-negative-{Guid.NewGuid():N}";
        string externalTaskId = $"UI-NEG-{Guid.NewGuid():N}";
        object basePayload = new
        {
            requestId,
            externalTaskId,
            pickupStationId = "P1",
            dropStationId = "D1",
            priority = 1,
            deadline = (string?)null,
            requestedAt = DateTimeOffset.UtcNow,
            metadata = new Dictionary<string, string>
            {
                ["source"] = "winforms-wes-console-negative",
            },
        };

        HttpAttempt badProtocol = await SendTaskAttemptAsync(
            client,
            basePayload,
            requestId: null,
            correlationId: correlationId,
            protocolVersion: "2.0",
            schemaVersion: "1",
            cancellationToken: cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "拒绝坏协议版本",
            (int)badProtocol.StatusCode == 426
                && badProtocol.Body.Contains(
                    "PROTOCOL_VERSION_UNSUPPORTED",
                    StringComparison.Ordinal),
            $"HTTP {(int)badProtocol.StatusCode} · {ExtractErrorCode(badProtocol.Body)}"));

        HttpAttempt badSchema = await SendTaskAttemptAsync(
            client,
            basePayload,
            requestId: null,
            correlationId: correlationId,
            protocolVersion: "1.0",
            schemaVersion: "2",
            cancellationToken: cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "拒绝坏 schema 版本",
            (int)badSchema.StatusCode == 415
                && badSchema.Body.Contains(
                    "SCHEMA_VERSION_UNSUPPORTED",
                    StringComparison.Ordinal),
            $"HTTP {(int)badSchema.StatusCode} · {ExtractErrorCode(badSchema.Body)}"));

        HttpAttempt created = await SendTaskAttemptAsync(
            client,
            basePayload,
            requestId: requestId,
            correlationId: correlationId,
            protocolVersion: "1.0",
            schemaVersion: "1",
            cancellationToken: cancellationToken);
        object conflictingPayload = new
        {
            requestId,
            externalTaskId,
            pickupStationId = "P1",
            dropStationId = "D2",
            priority = 1,
            deadline = (string?)null,
            requestedAt = DateTimeOffset.UtcNow,
            metadata = new Dictionary<string, string>
            {
                ["source"] = "winforms-wes-console-negative",
            },
        };
        HttpAttempt conflict = await SendTaskAttemptAsync(
            client,
            conflictingPayload,
            requestId: requestId,
            correlationId: correlationId,
            protocolVersion: "1.0",
            schemaVersion: "1",
            cancellationToken: cancellationToken);
        checks.Add(new WesSelfTestCheck(
            "相同幂等键不同载荷冲突",
            created.StatusCode == HttpStatusCode.Created
                && (int)conflict.StatusCode == 409
                && conflict.Body.Contains(
                    "DUPLICATE_REQUEST_CONFLICT",
                    StringComparison.Ordinal),
            $"HTTP {(int)conflict.StatusCode} · {ExtractErrorCode(conflict.Body)}"));

        await DeleteTaskAsync(
            client,
            externalTaskId,
            $"ui-negative-cancel-{Guid.NewGuid():N}",
            correlationId,
            cancellationToken);
    }

    private static async Task<HttpAttempt> SendTaskAttemptAsync(
        HttpClient client,
        object payload,
        string? requestId,
        string correlationId,
        string protocolVersion,
        string schemaVersion,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Post,
            "/api/v1/tasks",
            correlationId,
            protocolVersion,
            schemaVersion);
        if (requestId is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", requestId);
        }

        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
            Encoding.UTF8,
            "application/json");
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        return new HttpAttempt(
            response.StatusCode,
            await response.Content.ReadAsStringAsync(cancellationToken));
    }

    private static string ExtractErrorCode(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(json);
            return document.RootElement.TryGetProperty("errorCode", out JsonElement value)
                ? value.GetString() ?? "-"
                : "-";
        }
        catch (JsonException)
        {
            return "-";
        }
    }

    private static async Task<T?> GetJsonAsync<T>(
        HttpClient client,
        string path,
        string correlationId,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, path, correlationId);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        return JsonSerializer.Deserialize<T>(json, JsonOptions);
    }

    private static async Task<string> GetStringAsync(
        HttpClient client,
        string path,
        string correlationId,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Get, path, correlationId);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        response.EnsureSuccessStatusCode();
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    private static async Task<WesCommandResponse?> PostTaskAsync(
        HttpClient client,
        object payload,
        string requestId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(HttpMethod.Post, "/api/v1/tasks", correlationId);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", requestId);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
            Encoding.UTF8,
            "application/json");
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return null;
        }

        return JsonSerializer.Deserialize<WesCommandResponse>(json, JsonOptions);
    }

    private static async Task<WesCommandResponse?> DeleteTaskAsync(
        HttpClient client,
        string externalTaskId,
        string requestId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        using var request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/tasks/{Uri.EscapeDataString(externalTaskId)}",
            correlationId);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", requestId);
        using HttpResponseMessage response = await client.SendAsync(request, cancellationToken);
        string json = await response.Content.ReadAsStringAsync(cancellationToken);
        return response.IsSuccessStatusCode
            ? JsonSerializer.Deserialize<WesCommandResponse>(json, JsonOptions)
            : null;
    }

    private static async Task<WesTaskStateRead?> GetTaskStateAsync(
        HttpClient client,
        string externalTaskId,
        string correlationId,
        CancellationToken cancellationToken)
    {
        string json = await GetStringAsync(
            client,
            $"/api/v1/tasks/{Uri.EscapeDataString(externalTaskId)}",
            correlationId,
            cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json);
        JsonElement root = document.RootElement;
        return new WesTaskStateRead(
            root.GetProperty("externalTaskId").GetString() ?? externalTaskId,
            root.GetProperty("rcsTaskId").GetString() ?? string.Empty,
            root.GetProperty("state").GetString() ?? string.Empty);
    }

    private int RequireHttpPort() =>
        _httpPort ?? throw new InvalidOperationException("WES HTTP 回环尚未启动。");

    private static HttpClient CreateHttpClient(int port) =>
        new()
        {
            BaseAddress = new Uri($"http://127.0.0.1:{port}/"),
            Timeout = TimeSpan.FromSeconds(5),
        };

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string correlationId,
        string protocolVersion = "1.0",
        string schemaVersion = "1")
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("X-Protocol-Version", protocolVersion);
        request.Headers.TryAddWithoutValidation("X-Schema-Version", schemaVersion);
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlationId);
        return request;
    }

    private sealed record HttpAttempt(HttpStatusCode StatusCode, string Body);

}
