using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace RobotSim.WesConsole;

/// <summary>
/// WES 测试客户端的协议实现。它只通过 RCS 对外接口协作，不引用仿真核心或直接修改状态。
/// </summary>
internal sealed class WesConsoleClient : IDisposable
{
    private const int SelfTestCheckCount = 9;
    private const int MaxHttpResponseBytes = 8 * 1024 * 1024;
    private const int MaxTcpResponseCharacters = 1024 * 1024;
    private const int MaxObservationTasks = 200_000;
    private const int MaxObservationRobots = 10_000;
    private const string AcceptedCode = "ACCEPTED";
    private const string TcpOkStatus = "OK";
    private const string TcpCursorExpiredStatus = "CursorExpired";
    private const string TcpRejectedStatus = "Rejected";
    private const string SceneGenerationFeature = "scene:generation";
    private const string AtomicObservationFeature = "observation:atomic";
    private const string RobotWaitingFeature = "robots:waiting";
    private const string OutboxBackgroundFeature = "outbox:background";
    private const string SystemStatusFeature = "system:status";
    private const string RobotExecutionRetryFeature =
        "robots:executionRetry";
    private const string RobotDeadlockFeature = "robots:deadlock";
    private const string CapabilityCheckName = "能力声明";
    private const string CreateTaskCheckName = "创建任务";
    private const string IdempotentReplayCheckName = "幂等重放";
    private const string QueryTaskCheckName = "任务查询";
    private const string RobotSnapshotCheckName = "机器人快照";
    private const string MetricsSnapshotCheckName = "指标快照";
    private const string CancelTaskCheckName = "取消任务";
    private const string TcpEventCheckName = "TCP 可靠事件";
    private const string UdpObservationCheckName = "UDP robotObservation";

    private static readonly string[] ExpectedSelfTestNames =
    {
        CapabilityCheckName,
        CreateTaskCheckName,
        IdempotentReplayCheckName,
        QueryTaskCheckName,
        RobotSnapshotCheckName,
        MetricsSnapshotCheckName,
        CancelTaskCheckName,
        TcpEventCheckName,
        UdpObservationCheckName,
    };

    private static readonly string[] ExpectedMetricIds =
    {
        "STAT-TASK-COMPLETED-001",
        "STAT-TASK-FAILED-001",
        "STAT-TASK-CANCELLED-001",
        "STAT-TASK-PREEMPTION-001",
        "STAT-TASK-THROUGHPUT-001",
        "STAT-TASK-CYCLE-AVG-001",
        "STAT-FLEET-DISTANCE-001",
        "STAT-FLEET-TURN-001",
        "STAT-FLEET-WAITING-001",
        "STAT-TRAF-REJECTION-001",
        "STAT-PLAN-COUNT-001",
        "STAT-PLAN-ELAPSED-WALL-001",
        "STAT-TRAF-DEADLOCK-RECOVERY-001",
        "STAT-TRAF-DEADLOCK-RETRY-001",
        "STAT-TRAF-RECOVERY-EPISODE-001",
        "STAT-TRAF-RECOVERY-DURATION-P50-001",
        "STAT-TRAF-RECOVERY-DURATION-P95-001",
        "STAT-TRAF-RECOVERY-REENTRY-RATE-001",
        "STAT-EXEC-FAILURE-001",
        "STAT-EXEC-RETRY-001",
        "STAT-EXEC-PATH-PREPARED-001",
        "STAT-EXEC-PATH-ACCEPTED-001",
        "STAT-EXEC-PATH-REJECTED-001",
        "STAT-PLAN-FRONTIER-001",
        "STAT-EXEC-FRONTIER-ACCEPTED-001",
        "STAT-TRAF-RESERVED-MAX-001",
    };

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        AllowDuplicateProperties = false,
    };

    private static readonly JsonDocumentOptions DocumentOptions = new()
    {
        AllowDuplicateProperties = false,
    };

    private readonly HttpClient _http;
    private readonly int _tcpEventPort;
    private readonly int _udpObservationPort;

    public string? LastServerInstanceId { get; private set; }

    public WesConsoleClient(
        Uri baseAddress,
        int tcpEventPort,
        int udpObservationPort)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        _tcpEventPort = tcpEventPort;
        _udpObservationPort = udpObservationPort;
        _http = new HttpClient
        {
            BaseAddress = baseAddress,
            Timeout = TimeSpan.FromSeconds(5),
        };
    }

    public async Task<WesCapabilitiesView> GetCapabilitiesAsync(
        CancellationToken cancellationToken = default)
    {
        string json = await GetStringAsync(
            "/api/v1/system/capabilities",
            Guid.NewGuid().ToString("N"),
            cancellationToken);
        WesCapabilitiesView capabilities =
            JsonSerializer.Deserialize<WesCapabilitiesView>(json, JsonOptions)
            ?? throw new InvalidOperationException("能力响应格式错误。");
        ValidateCapabilities(capabilities);
        LastServerInstanceId = capabilities.ServerInstanceId;
        return capabilities;
    }

    public async Task<WesSystemStatusView> GetSystemStatusAsync(
        CancellationToken cancellationToken = default)
    {
        string json = await GetStringAsync(
            "/api/v1/system/status",
            Guid.NewGuid().ToString("N"),
            cancellationToken);
        WesSystemStatusView status =
            JsonSerializer.Deserialize<WesSystemStatusView>(
                json,
                JsonOptions)
            ?? throw new InvalidOperationException("系统状态响应格式错误。");
        ValidateSystemStatus(status);
        if (LastServerInstanceId is { } expectedInstanceId
            && !string.Equals(
                expectedInstanceId,
                status.ServerInstanceId,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "系统状态响应与能力响应的服务实例不一致。");
        }

        return status;
    }

    public async Task<WesCommandResponse> CreateTaskAsync(
        string externalTaskId,
        string pickupStationId,
        string dropStationId,
        int priority,
        CancellationToken cancellationToken = default)
    {
        (WesCommandResponse response, _) = await CreateTaskCoreAsync(
            externalTaskId,
            pickupStationId,
            dropStationId,
            priority,
            requestId: null,
            requestedAt: null,
            cancellationToken);
        return response;
    }

    public async Task<WesTaskStateRead> QueryTaskAsync(
        string externalTaskId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalTaskId);
        string json = await GetStringAsync(
            $"/api/v1/tasks/{Uri.EscapeDataString(externalTaskId)}",
            Guid.NewGuid().ToString("N"),
            cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json, DocumentOptions);
        return ParseTaskStateRead(
            document.RootElement,
            expectedExternalTaskId: externalTaskId);
    }

    private static WesTaskStateRead ParseTaskStateRead(
        JsonElement root,
        string? expectedExternalTaskId)
    {
        string returnedExternalTaskId =
            RequireIdentifier(root, "externalTaskId", "任务查询");
        string taskId = RequireIdentifier(root, "rcsTaskId", "任务查询");
        string pickupStationId =
            RequireIdentifier(root, "pickupStationId", "任务查询");
        string dropStationId =
            RequireIdentifier(root, "dropStationId", "任务查询");
        string state = RequireIdentifier(root, "state", "任务查询");
        string? assignedRobotId =
            ReadOptionalIdentifier(root, "assignedRobotId", "任务查询");
        int priority = RequireInt32(root, "priority", "任务查询");
        double createdSimTime =
            RequireNonNegativeFiniteDouble(
                root,
                "createdSimTime",
                "任务查询");
        double? finishedSimTime =
            ReadOptionalNonNegativeFiniteDouble(
                root,
                "finishedSimTime",
                "任务查询");
        string? failureCode =
            ReadOptionalIdentifier(root, "failureCode", "任务查询");
        string? failureDetail =
            ReadOptionalText(root, "failureDetail", "任务查询", 4_096);
        string? executionFailureCode =
            ReadOptionalIdentifier(
                root,
                "executionFailureCode",
                "任务查询");
        string? executionFailureDetail =
            ReadOptionalText(
                root,
                "executionFailureDetail",
                "任务查询",
                4_096);
        long? sceneGeneration = ReadOptionalNonNegativeInt64(
            root,
            "sceneGeneration",
            "任务查询");
        bool requiresRobotBinding = state is
            "Assigned" or
            "ToPickup" or
            "Picking" or
            "ToDrop" or
            "Dropping" or
            "Returning";
        bool forbidsRobotBinding = state is
            "Created" or
            "AwaitingReassignment" or
            "Completed" or
            "Failed" or
            "Cancelled";
        bool isTerminal = state is "Completed" or "Failed" or "Cancelled";
        bool hasFailureCode = failureCode is not null;
        bool hasFailureDetail = failureDetail is not null;
        bool hasExecutionFailureCode = executionFailureCode is not null;
        bool hasExecutionFailureDetail = executionFailureDetail is not null;
        if ((expectedExternalTaskId is not null
                && !string.Equals(
                    returnedExternalTaskId,
                    expectedExternalTaskId,
                    StringComparison.Ordinal)) ||
            !WesConsoleStateNames.IsKnownTask(state) ||
            requiresRobotBinding && assignedRobotId is null ||
            forbidsRobotBinding && assignedRobotId is not null ||
            finishedSimTime is { } finished &&
                finished < createdSimTime ||
            (finishedSimTime is not null) != isTerminal ||
            hasFailureCode != hasFailureDetail ||
            (state is "Failed" or "Cancelled") &&
                !hasFailureCode ||
            hasExecutionFailureCode != hasExecutionFailureDetail)
        {
            throw new InvalidOperationException(
                "任务查询响应包含不一致的身份、状态、绑定、时间或失败字段。");
        }

        return new WesTaskStateRead(
            returnedExternalTaskId,
            taskId,
            state,
            assignedRobotId)
        {
            PickupStationId = pickupStationId,
            DropStationId = dropStationId,
            Priority = priority,
            CreatedSimTime = createdSimTime,
            FinishedSimTime = finishedSimTime,
            FailureCode = failureCode,
            FailureDetail = failureDetail,
            ExecutionFailureCode = executionFailureCode,
            ExecutionFailureDetail = executionFailureDetail,
            SceneGeneration = sceneGeneration,
        };
    }

    public async Task<IReadOnlyList<WesRobotStateRead>> QueryRobotSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        string json = await GetStringAsync(
            "/api/v1/robots",
            Guid.NewGuid().ToString("N"),
            cancellationToken);
        return ParseRobotSnapshot(json);
    }

    public async Task<WesObservationSnapshotRead>
        QueryObservationSnapshotAsync(
            CancellationToken cancellationToken = default)
    {
        string json = await GetStringAsync(
            "/api/v1/observations/snapshot",
            Guid.NewGuid().ToString("N"),
            cancellationToken);
        using JsonDocument document = JsonDocument.Parse(json, DocumentOptions);
        JsonElement root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                "原子观测响应顶层必须为对象。");
        }

        long sequence = RequireNonNegativeInt64(
            root,
            "sequence",
            "原子观测");
        long sampleTick = RequireNonNegativeInt64(
            root,
            "sampleTick",
            "原子观测");
        double sampleSimTime = RequireNonNegativeFiniteDouble(
            root,
            "sampleSimTime",
            "原子观测");
        long? sceneGeneration = ReadOptionalNonNegativeInt64(
            root,
            "sceneGeneration",
            "原子观测");
        JsonElement tasksElement = RequireArray(
            root,
            "tasks",
            "原子观测");
        JsonElement robotsElement = RequireArray(
            root,
            "robots",
            "原子观测");
        if (tasksElement.GetArrayLength() > MaxObservationTasks ||
            robotsElement.GetArrayLength() > MaxObservationRobots)
        {
            throw new InvalidOperationException(
                "原子观测超过任务或机器人数量上限。");
        }

        var tasks = new List<WesTaskStateRead>();
        var externalTaskIds = new HashSet<string>(StringComparer.Ordinal);
        var rcsTaskIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (JsonElement taskElement in tasksElement.EnumerateArray())
        {
            WesTaskStateRead task = ParseTaskStateRead(
                taskElement,
                expectedExternalTaskId: null);
            if (!externalTaskIds.Add(task.ExternalTaskId) ||
                !rcsTaskIds.Add(task.RcsTaskId))
            {
                throw new InvalidOperationException(
                    "原子观测包含重复外部任务或 RCS 任务编号。");
            }

            if (task.SceneGeneration != sceneGeneration)
            {
                throw new InvalidOperationException(
                    "原子观测的任务与顶层场景代次不一致。");
            }

            tasks.Add(task);
        }

        IReadOnlyList<WesRobotStateRead> robots =
            ParseRobotSnapshot(robotsElement, sampleTick);
        ValidateAtomicObservationBindings(tasks, robots);
        foreach (WesRobotStateRead robot in robots)
        {
            if (robot.Sequence != sequence ||
                Math.Abs(robot.SampleSimTime - sampleSimTime) > 1e-9 ||
                robot.SceneGeneration != sceneGeneration)
            {
                throw new InvalidOperationException(
                    "原子观测中的机器人序号、采样时间或场景代次不一致。");
            }
        }

        return new WesObservationSnapshotRead(
            Array.AsReadOnly(tasks.ToArray()),
            robots,
            sceneGeneration);
    }

    public async Task<WesCommandResponse> CancelTaskAsync(
        string externalTaskId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalTaskId);
        string correlationId = Guid.NewGuid().ToString("N");
        string requestId = $"wes-console-cancel-{Guid.NewGuid():N}";
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Delete,
            $"/api/v1/tasks/{Uri.EscapeDataString(externalTaskId)}",
            correlationId);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", requestId);
        WesHttpResult response = await SendAsync(request, cancellationToken);
        if (response.Status is not HttpStatusCode.OK and not HttpStatusCode.NoContent)
        {
            throw CreateException(response);
        }

        WesCommandResponse commandResponse =
            JsonSerializer.Deserialize<WesCommandResponse>(
                response.Json,
                JsonOptions)
            ?? throw new InvalidOperationException("取消响应格式错误。");
        ValidateCommandResponse(commandResponse, "取消");
        return commandResponse;
    }

    public async Task<WesTcpEventInspection> ReadTcpEventsAsync(
        long cursor = 0,
        CancellationToken cancellationToken = default)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(
            IPAddress.Loopback,
            _tcpEventPort,
            cancellationToken);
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
                new
                {
                    protocolVersion = "1.0",
                    schemaVersion = 1,
                    cursor,
                    follow = false,
                },
                JsonOptions).AsMemory(),
            cancellationToken);
        string? line = await ReadBoundedLineAsync(
            reader,
            MaxTcpResponseCharacters,
            cancellationToken);
        if (line is null)
        {
            throw new InvalidOperationException("RCS TCP 事件服务未返回响应。");
        }

        using JsonDocument document = JsonDocument.Parse(line, DocumentOptions);
        JsonElement root = document.RootElement;
        string status = RequireIdentifier(root, "status", "TCP 事件");
        long latestSequence = root.GetProperty("latestSequence").GetInt64();
        if (latestSequence < 0 ||
            !root.TryGetProperty("events", out JsonElement events) ||
            events.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                "TCP 事件响应缺少有效 latestSequence 或 events 数组。");
        }

        string? errorCode =
            ReadOptionalIdentifier(root, "errorCode", "TCP 事件");
        bool ok = string.Equals(status, TcpOkStatus, StringComparison.Ordinal);
        bool cursorExpired = string.Equals(
            status,
            TcpCursorExpiredStatus,
            StringComparison.Ordinal);
        bool rejected = string.Equals(
            status,
            TcpRejectedStatus,
            StringComparison.Ordinal);
        if (ok && errorCode is not null ||
            !ok && (string.IsNullOrWhiteSpace(errorCode) ||
                !cursorExpired && !rejected) ||
            cursorExpired &&
                !string.Equals(
                    errorCode,
                    "EVENT_CURSOR_EXPIRED",
                    StringComparison.Ordinal) ||
            !ok && events.GetArrayLength() != 0)
        {
            throw new InvalidOperationException(
                "TCP 事件响应状态、错误码或事件集合不一致。");
        }

        long previousSequence = 0;
        foreach (JsonElement item in events.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object ||
                !item.TryGetProperty("sequence", out JsonElement sequenceElement) ||
                !sequenceElement.TryGetInt64(out long sequence) ||
                sequence <= previousSequence ||
                sequence > latestSequence)
            {
                throw new InvalidOperationException(
                    "TCP 事件响应包含空事件、乱序序号或超前序号。");
            }

            _ = RequireIdentifier(
                item,
                "eventType",
                "TCP 事件",
                maxLength: 64);
            _ = RequireIdentifier(
                item,
                "severity",
                "TCP 事件",
                maxLength: 32);
            _ = ReadOptionalIdentifier(item, "rcsTaskId", "TCP 事件");
            _ = ReadOptionalIdentifier(item, "externalTaskId", "TCP 事件");
            _ = ReadOptionalNonNegativeFiniteDouble(
                item,
                "simulatedSeconds",
                "TCP 事件");
            _ = RequireText(item, "payload", "TCP 事件", 4_096);
            previousSequence = sequence;
        }

        return new WesTcpEventInspection(
            status,
            errorCode,
            latestSequence,
            events.GetArrayLength());
    }

    private static async Task<string?> ReadBoundedLineAsync(
        StreamReader reader,
        int maxCharacters,
        CancellationToken cancellationToken)
    {
        if (maxCharacters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maxCharacters));
        }

        var value = new StringBuilder();
        char[] buffer = new char[4_096];
        while (true)
        {
            int read = await reader.ReadAsync(
                buffer.AsMemory(),
                cancellationToken);
            if (read == 0)
            {
                return value.Length == 0
                    ? null
                    : value.ToString();
            }

            int newline = Array.IndexOf(buffer, '\n', 0, read);
            int length = newline >= 0 ? newline : read;
            if (value.Length > maxCharacters - length)
            {
                throw new InvalidOperationException(
                    $"RCS TCP 响应超过 {maxCharacters} 字符上限。");
            }

            value.Append(buffer, 0, length);
            if (newline >= 0)
            {
                if (value.Length > 0 && value[^1] == '\r')
                {
                    value.Length--;
                }

                return value.ToString();
            }
        }
    }

    public async Task<WesUdpRobotObservation?> ProbeUdpObservationAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(timeout),
                "UDP 观测等待时间必须为正数。");
        }

        using var receiver = new UdpClient(
            new IPEndPoint(IPAddress.Loopback, _udpObservationPort));
        using CancellationTokenSource timeoutSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutSource.CancelAfter(timeout);
        try
        {
            while (true)
            {
                UdpReceiveResult received =
                    await receiver.ReceiveAsync(timeoutSource.Token);
                if (TryDecodeUdpObservation(
                        received.Buffer,
                        out WesUdpRobotObservation? observation))
                {
                    return observation;
                }
            }
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<WesSelfTestCheck>> RunSelfTestAsync(
        string pickupStationId,
        string dropStationId,
        CancellationToken cancellationToken = default)
    {
        var checks = new List<WesSelfTestCheck>();

        WesCapabilitiesView? capabilities = null;
        bool sceneGenerationSupported = false;
        bool atomicObservationSupported = false;
        bool robotWaitingSupported = false;
        bool robotExecutionRetrySupported = false;
        bool robotDeadlockSupported = false;
        bool outboxBackgroundSupported = false;
        bool systemStatusSupported = false;
        WesSystemStatusView? systemStatus = null;
        bool legacyWaitingCapability = false;
        try
        {
            capabilities = await GetCapabilitiesAsync(cancellationToken);
            sceneGenerationSupported = capabilities.Features.Contains(
                SceneGenerationFeature,
                StringComparer.Ordinal);
            atomicObservationSupported = capabilities.Features.Contains(
                AtomicObservationFeature,
                StringComparer.Ordinal);
            robotWaitingSupported = capabilities.Features.Contains(
                RobotWaitingFeature,
                StringComparer.Ordinal);
            robotExecutionRetrySupported = capabilities.Features.Contains(
                RobotExecutionRetryFeature,
                StringComparer.Ordinal);
            robotDeadlockSupported = capabilities.Features.Contains(
                RobotDeadlockFeature,
                StringComparer.Ordinal);
            outboxBackgroundSupported = capabilities.Features.Contains(
                OutboxBackgroundFeature,
                StringComparer.Ordinal);
            systemStatusSupported = capabilities.Features.Contains(
                SystemStatusFeature,
                StringComparer.Ordinal);
            if (systemStatusSupported)
            {
                systemStatus = await GetSystemStatusAsync(cancellationToken);
                ValidateSystemStatusMatchesCapabilities(
                    systemStatus,
                    capabilities);
            }

            legacyWaitingCapability = !robotWaitingSupported;
            bool capabilityHealthy =
                capabilities.Profile == "DevelopmentLoopback"
                && (systemStatus is null
                    || !systemStatus.BackgroundOutboxPumpSupported
                    || systemStatus.BackgroundOutboxPumpRunning
                        && systemStatus.BackgroundOutboxPumpLastError is null);
            checks.Add(new WesSelfTestCheck(
                CapabilityCheckName,
                capabilityHealthy,
                $"{capabilities.Profile} · protocol " +
                $"{capabilities.MinProtocolVersion}–" +
                $"{capabilities.MaxProtocolVersion}" +
                (sceneGenerationSupported ? " · scene:generation" : string.Empty) +
                (atomicObservationSupported
                    ? " · observation:atomic"
                    : string.Empty) +
                (robotWaitingSupported
                    ? " · robots:waiting"
                    : legacyWaitingCapability
                        ? " · robots:waiting 未声明（旧服务兼容）"
                        : string.Empty) +
                (robotDeadlockSupported
                    ? " · robots:deadlock"
                    : " · robots:deadlock 旧服务兼容") +
                (robotExecutionRetrySupported
                    ? " · robots:executionRetry"
                    : " · robots:executionRetry 未声明（旧服务兼容）") +
                (outboxBackgroundSupported
                    ? " · outbox:background"
                    : " · outbox:background 未声明（旧服务兼容）") +
                (systemStatusSupported
                    ? " · system:status" +
                      (systemStatus!.BackgroundOutboxPumpSupported
                          ? systemStatus.BackgroundOutboxPumpRunning
                              ? systemStatus.BackgroundOutboxPumpLastError
                                  is null
                                  ? "（pump 运行）"
                                  : "（pump 运行但存在最后错误）"
                              : "（pump 未运行）"
                          : "（无后台 pump）")
                    : " · system:status 未声明（旧服务兼容）"),
                ServerInstanceId: capabilities.ServerInstanceId));
        }
        catch (Exception ex)
        {
            checks.Add(FailedCheck(CapabilityCheckName, ex));
        }

        string externalTaskId = $"WES-CONSOLE-{Guid.NewGuid():N}";
        string? rcsTaskId = null;
        WesTaskStateRead? taskBeforeRobotSnapshot = null;
        long? robotSceneGeneration = null;
        string createRequestId =
            $"wes-console-self-test-{Guid.NewGuid():N}";
        DateTimeOffset requestedAt = DateTimeOffset.UtcNow;
        WesCommandResponse? created = null;
        Exception? createFailure = null;
        try
        {
            (WesCommandResponse first, string requestId) = await CreateTaskCoreAsync(
                externalTaskId,
                pickupStationId,
                dropStationId,
                priority: 1,
                createRequestId,
                requestedAt,
                cancellationToken);
            created = first;
            createRequestId = requestId;
            rcsTaskId = first.RcsTaskId;
            checks.Add(new WesSelfTestCheck(
                CreateTaskCheckName,
                first.Accepted && first.RcsTaskId is not null,
                first.RcsTaskId ?? first.Message));
        }
        catch (Exception ex)
        {
            createFailure = ex;
            checks.Add(FailedCheck(CreateTaskCheckName, ex));
        }

        if (created is null)
        {
            checks.Add(BlockedCheck(
                IdempotentReplayCheckName,
                "创建任务失败，未执行幂等重放。",
                createFailure));
        }
        else
        {
            try
            {
                WesCommandResponse replayed = await ReplayCreateAsync(
                    externalTaskId,
                    pickupStationId,
                    dropStationId,
                    priority: 1,
                    createRequestId,
                    requestedAt,
                    cancellationToken);
                checks.Add(new WesSelfTestCheck(
                    IdempotentReplayCheckName,
                    created.RcsTaskId is not null
                        && created.RcsTaskId == replayed.RcsTaskId,
                    $"{created.RcsTaskId ?? "-"} / {replayed.RcsTaskId ?? "-"}"));
            }
            catch (Exception ex)
            {
                checks.Add(FailedCheck(IdempotentReplayCheckName, ex));
            }
        }

        if (rcsTaskId is not null)
        {
            try
            {
                WesTaskStateRead task = await QueryTaskAsync(
                    externalTaskId,
                    cancellationToken);
                if (sceneGenerationSupported &&
                    task.SceneGeneration is null)
                {
                    throw new InvalidOperationException(
                        "服务器声明 scene:generation，但任务查询缺少场景代次。");
                }

                taskBeforeRobotSnapshot = task;
                checks.Add(new WesSelfTestCheck(
                    QueryTaskCheckName,
                    task.RcsTaskId == rcsTaskId,
                    $"{task.RcsTaskId} · {task.State}",
                    SceneGeneration: task.SceneGeneration));
            }
            catch (Exception ex)
            {
                checks.Add(FailedCheck(QueryTaskCheckName, ex));
            }
        }
        else
        {
            checks.Add(BlockedCheck(
                QueryTaskCheckName,
                "创建任务失败，无可查询任务。",
                createFailure));
        }

        try
        {
            IReadOnlyList<WesRobotStateRead> robots;
            string bindingDetail;
            if (atomicObservationSupported)
            {
                WesObservationSnapshotRead observation =
                    await QueryObservationSnapshotAsync(
                        cancellationToken);
                robots = observation.Robots;
                robotSceneGeneration = observation.SceneGeneration ??
                    taskBeforeRobotSnapshot?.SceneGeneration ??
                    robots.FirstOrDefault()?.SceneGeneration;
                bindingDetail =
                    "任务与机器人来自同一原子观测快照";
                if (rcsTaskId is not null)
                {
                    WesTaskStateRead taskInSnapshot =
                        observation.Tasks.FirstOrDefault(task =>
                            string.Equals(
                                task.ExternalTaskId,
                                externalTaskId,
                                StringComparison.Ordinal) &&
                            string.Equals(
                                task.RcsTaskId,
                                rcsTaskId,
                                StringComparison.Ordinal))
                        ?? throw new InvalidOperationException(
                            "原子观测中找不到刚创建的测试任务。");
                    if (taskInSnapshot.AssignedRobotId is null)
                    {
                        bindingDetail += "，任务无活动机器人绑定";
                    }
                    else
                    {
                        ValidateTaskRobotConsistency(
                            taskInSnapshot,
                            robots);
                        bindingDetail += "，机器人绑定已交叉校验";
                    }
                }
            }
            else
            {
                robots = await QueryRobotSnapshotAsync(
                    cancellationToken);
                robotSceneGeneration =
                    taskBeforeRobotSnapshot?.SceneGeneration ??
                    robots.FirstOrDefault()?.SceneGeneration;
                bindingDetail =
                    "未取得任务，未执行跨请求绑定断言";
                if (taskBeforeRobotSnapshot is not null)
                {
                    WesTaskStateRead taskAfterRobotSnapshot =
                        await QueryTaskAsync(
                            externalTaskId,
                            cancellationToken);
                    bool stable =
                        string.Equals(
                            taskBeforeRobotSnapshot.RcsTaskId,
                            taskAfterRobotSnapshot.RcsTaskId,
                            StringComparison.Ordinal)
                        && string.Equals(
                            taskBeforeRobotSnapshot.State,
                            taskAfterRobotSnapshot.State,
                            StringComparison.Ordinal)
                        && string.Equals(
                            taskBeforeRobotSnapshot.AssignedRobotId,
                            taskAfterRobotSnapshot.AssignedRobotId,
                            StringComparison.Ordinal)
                        && taskBeforeRobotSnapshot.SceneGeneration
                            == taskAfterRobotSnapshot.SceneGeneration;
                    if (stable)
                    {
                        if (taskBeforeRobotSnapshot.AssignedRobotId is null)
                        {
                            bindingDetail =
                                "任务观测稳定且无活动机器人绑定";
                        }
                        else
                        {
                            ValidateTaskRobotConsistency(
                                taskBeforeRobotSnapshot,
                                robots);
                            bindingDetail =
                                "任务观测稳定，机器人绑定已交叉校验";
                        }
                    }
                    else
                    {
                        bindingDetail =
                            "任务在快照期间发生变化，已跳过绑定断言";
                    }
                }
            }

            if (sceneGenerationSupported &&
                robotSceneGeneration is null)
            {
                throw new InvalidOperationException(
                    "服务器声明 scene:generation，但机器人快照缺少场景代次。");
            }

            int waitingEvidenceCount = robots.Count(robot =>
                robot.HasBlockedCell ||
                robot.BlockingRobotId is not null ||
                robot.WaitingSinceTick is not null ||
                robot.BlockedSinceTick is not null);
            int sampleTickCount = robots.Count(robot =>
                robot.SampleTick is not null);
            int executionRetryFieldCount = robots.Count(robot =>
                robot.ExecutionRetryExhausted is not null);
            int deadlockMetadataFieldCount = robots.Count(robot =>
                robot.DeadlockMetadataPresent);
            if (robotExecutionRetrySupported &&
                executionRetryFieldCount != robots.Count)
            {
                throw new InvalidOperationException(
                    "服务器声明 robots:executionRetry，但并非所有机器人" +
                    "都携带 executionRetryExhausted。");
            }

            if (robotDeadlockSupported &&
                deadlockMetadataFieldCount != robots.Count)
            {
                throw new InvalidOperationException(
                    "服务器声明 robots:deadlock，但并非所有机器人" +
                    "都携带死锁退让元数据字段。");
            }

            checks.Add(new WesSelfTestCheck(
                RobotSnapshotCheckName,
                true,
                $"{robots.Count} 台机器人 · 状态和位姿有效 · " +
                bindingDetail +
                (robotWaitingSupported
                    ? $" · waiting metadata {waitingEvidenceCount} 台有证据" +
                      $" · sampleTick {sampleTickCount}/{robots.Count}"
                    : legacyWaitingCapability
                        ? " · robots:waiting 未声明，按旧服务兼容"
                        : string.Empty) +
                (robotExecutionRetrySupported
                    ? $" · executionRetry {executionRetryFieldCount}/{robots.Count}"
                    : " · executionRetry 旧服务兼容") +
                (robotDeadlockSupported
                    ? $" · deadlock metadata {deadlockMetadataFieldCount}/{robots.Count}"
                    : " · robots:deadlock 旧服务兼容") +
                (robots.FirstOrDefault()?.SceneGeneration is { } generation
                    ? $" · scene {generation}"
                    : string.Empty),
                SceneGeneration: robotSceneGeneration));
        }
        catch (Exception ex)
        {
            checks.Add(FailedCheck(RobotSnapshotCheckName, ex));
        }

        try
        {
            string metrics = await GetStringAsync(
                "/api/v1/metrics/summary",
                Guid.NewGuid().ToString("N"),
                cancellationToken);
            (bool valid, string detail, long? sceneGeneration) =
                InspectMetrics(metrics);
            if (valid &&
                sceneGenerationSupported &&
                sceneGeneration is null)
            {
                throw new InvalidOperationException(
                    "服务器声明 scene:generation，但指标摘要缺少场景代次。");
            }

            if (valid &&
                robotSceneGeneration is { } robotScene &&
                sceneGeneration is { } metricsScene &&
                robotScene != metricsScene)
            {
                throw new InvalidOperationException(
                    $"指标场景代次 {metricsScene} 与机器人快照 " +
                    $"{robotScene} 不一致。");
            }

            checks.Add(new WesSelfTestCheck(
                MetricsSnapshotCheckName,
                valid,
                detail,
                SceneGeneration: sceneGeneration));
        }
        catch (Exception ex)
        {
            checks.Add(FailedCheck(MetricsSnapshotCheckName, ex));
        }

        if (rcsTaskId is not null)
        {
            try
            {
                WesCommandResponse cancelled = await CancelTaskAsync(
                    externalTaskId,
                    cancellationToken);
                WesTaskStateRead state = await QueryTaskAsync(
                    externalTaskId,
                    cancellationToken);
                checks.Add(new WesSelfTestCheck(
                    CancelTaskCheckName,
                    cancelled.Accepted && state.State == "Cancelled",
                    $"{state.State} · {cancelled.Code}"));
            }
            catch (Exception ex)
            {
                checks.Add(FailedCheck(CancelTaskCheckName, ex));
            }
        }
        else
        {
            checks.Add(BlockedCheck(
                CancelTaskCheckName,
                "创建任务失败，无可取消任务。",
                createFailure));
        }

        try
        {
            WesTcpEventInspection events =
                await ReadTcpEventsAsync(cursor: 0, cancellationToken);
            checks.Add(new WesSelfTestCheck(
                TcpEventCheckName,
                events.Status == "OK" && events.EventCount > 0,
                $"status={events.Status}, events={events.EventCount}, " +
                $"latest={events.LatestSequence}"));
        }
        catch (Exception ex)
        {
            checks.Add(FailedCheck(TcpEventCheckName, ex));
        }

        try
        {
            WesUdpRobotObservation? observation =
                await ProbeUdpObservationAsync(
                    TimeSpan.FromSeconds(2),
                    cancellationToken);
            checks.Add(new WesSelfTestCheck(
                UdpObservationCheckName,
                observation is not null,
                observation is null
                    ? "未收到合法观测。"
                    : $"{observation.RobotId} · sequence {observation.Sequence}" +
                      (observation.SampleTick is { } tick
                          ? $" · sampleTick {tick}"
                          : string.Empty) +
                      (observation.BlockingRobotId is not null ||
                       observation.WaitingSinceTick is not null ||
                       observation.BlockedCellRow is not null ||
                       observation.BlockedSinceTick is not null
                          ? " · waiting evidence"
                          : legacyWaitingCapability
                              ? " · 旧服务等待元数据兼容"
                              : string.Empty)));
        }
        catch (Exception ex)
        {
            checks.Add(FailedCheck(UdpObservationCheckName, ex));
        }

        if (checks.Count != SelfTestCheckCount)
        {
            throw new InvalidOperationException(
                $"WES 自检应产生 {SelfTestCheckCount} 项，实际 {checks.Count} 项。");
        }

        if (checks.Any(check =>
                check is null ||
                string.IsNullOrWhiteSpace(check.Name) ||
                check.Name.Length > 128 ||
                check.Name.Any(char.IsControl))
            || checks
                .Select(check => check.Name)
                .Distinct(StringComparer.Ordinal)
                .Count() != checks.Count)
        {
            throw new InvalidOperationException(
                "WES 自检项名称必须非空、有界且唯一。");
        }

        string[] expectedNames = ExpectedSelfTestNames
            .Order(StringComparer.Ordinal)
            .ToArray();
        string[] actualNames = checks
            .Select(check => check.Name)
            .Order(StringComparer.Ordinal)
            .ToArray();
        if (!actualNames.SequenceEqual(
                expectedNames,
                StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "WES 自检项名称集合与固定套件不一致。");
        }

        return Array.AsReadOnly(checks.ToArray());
    }

    public void Dispose() => _http.Dispose();

    private async Task<(WesCommandResponse Response, string RequestId)> CreateTaskCoreAsync(
        string externalTaskId,
        string pickupStationId,
        string dropStationId,
        int priority,
        string? requestId,
        DateTimeOffset? requestedAt,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(externalTaskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(pickupStationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(dropStationId);

        string effectiveRequestId =
            requestId ?? $"wes-console-{Guid.NewGuid():N}";
        string correlationId = Guid.NewGuid().ToString("N");
        var payload = new
        {
            requestId = effectiveRequestId,
            externalTaskId,
            pickupStationId,
            dropStationId,
            priority,
            deadline = (string?)null,
            requestedAt = requestedAt ?? DateTimeOffset.UtcNow,
            metadata = new Dictionary<string, string>
            {
                ["source"] = "robot-sim-wes-console",
            },
        };
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Post,
            "/api/v1/tasks",
            correlationId);
        request.Headers.TryAddWithoutValidation("Idempotency-Key", effectiveRequestId);
        request.Content = new StringContent(
            JsonSerializer.Serialize(payload, JsonOptions),
            Encoding.UTF8,
            "application/json");
        WesHttpResult httpResult = await SendAsync(request, cancellationToken);
        if (httpResult.Status is not HttpStatusCode.Created and not HttpStatusCode.OK)
        {
            throw CreateException(httpResult);
        }

        WesCommandResponse response =
            JsonSerializer.Deserialize<WesCommandResponse>(
                httpResult.Json,
                JsonOptions)
            ?? throw new InvalidOperationException("创建响应格式错误。");
        ValidateCommandResponse(response, "创建");
        return (response, effectiveRequestId);
    }

    private async Task<WesCommandResponse> ReplayCreateAsync(
        string externalTaskId,
        string pickupStationId,
        string dropStationId,
        int priority,
        string requestId,
        DateTimeOffset requestedAt,
        CancellationToken cancellationToken)
    {
        (WesCommandResponse response, _) = await CreateTaskCoreAsync(
            externalTaskId,
            pickupStationId,
            dropStationId,
            priority,
            requestId,
            requestedAt,
            cancellationToken);
        return response;
    }

    private async Task<string> GetStringAsync(
        string path,
        string correlationId,
        CancellationToken cancellationToken)
    {
        using HttpRequestMessage request = CreateRequest(
            HttpMethod.Get,
            path,
            correlationId);
        WesHttpResult response = await SendAsync(request, cancellationToken);
        if (!IsSuccess(response.Status))
        {
            throw CreateException(response);
        }

        return response.Json;
    }

    private async Task<WesHttpResult> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        using HttpResponseMessage response =
            await _http.SendAsync(request, cancellationToken);
        return new WesHttpResult(
            await ReadBoundedResponseTextAsync(
                response.Content,
                cancellationToken),
            response.StatusCode,
            ReadRetryAfterMilliseconds(response));
    }

    private static async Task<string> ReadBoundedResponseTextAsync(
        HttpContent content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);
        if (content.Headers.ContentLength is > MaxHttpResponseBytes)
        {
            throw new InvalidOperationException(
                $"RCS 响应超过 {MaxHttpResponseBytes} 字节上限。");
        }

        await using Stream stream =
            await content.ReadAsStreamAsync(cancellationToken);
        using var buffer = new MemoryStream(
            content.Headers.ContentLength is > 0 and <= MaxHttpResponseBytes
                ? (int)content.Headers.ContentLength.Value
                : 16 * 1024);
        byte[] chunk = new byte[81_920];
        long total = 0;
        while (true)
        {
            int read = await stream.ReadAsync(
                chunk.AsMemory(),
                cancellationToken);
            if (read == 0)
            {
                break;
            }

            total += read;
            if (total > MaxHttpResponseBytes)
            {
                throw new InvalidOperationException(
                    $"RCS 响应超过 {MaxHttpResponseBytes} 字节上限。");
            }

            buffer.Write(chunk, 0, read);
        }

        try
        {
            if (!buffer.TryGetBuffer(out ArraySegment<byte> bytes))
            {
                throw new InvalidOperationException(
                    "RCS 响应缓冲区不可读取。");
            }

            ReadOnlySpan<byte> utf8 = bytes.AsSpan();
            if (utf8.StartsWith(Encoding.UTF8.Preamble))
            {
                utf8 = utf8[Encoding.UTF8.Preamble.Length..];
            }

            return new UTF8Encoding(
                    encoderShouldEmitUTF8Identifier: false,
                    throwOnInvalidBytes: true)
                .GetString(utf8);
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidOperationException(
                "RCS 响应不是有效 UTF-8。",
                ex);
        }
    }

    private static HttpRequestMessage CreateRequest(
        HttpMethod method,
        string path,
        string correlationId)
    {
        var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("X-Protocol-Version", "1.0");
        request.Headers.TryAddWithoutValidation("X-Schema-Version", "1");
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlationId);
        return request;
    }

    private static bool IsSuccess(HttpStatusCode status) =>
        (int)status is >= 200 and <= 299;

    private static int? ReadRetryAfterMilliseconds(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta)
        {
            return ClampDelay(delta);
        }

        if (response.Headers.RetryAfter?.Date is { } date)
        {
            return ClampDelay(date - DateTimeOffset.UtcNow);
        }

        return null;
    }

    private static int ClampDelay(TimeSpan delay)
    {
        double milliseconds = Math.Ceiling(delay.TotalMilliseconds);
        if (!double.IsFinite(milliseconds) || milliseconds <= 0.0)
        {
            return 1;
        }

        return milliseconds >= int.MaxValue
            ? int.MaxValue
            : (int)milliseconds;
    }

    private static WesClientException CreateException(WesHttpResult response)
    {
        string? errorCode = null;
        string message = $"RCS 返回 HTTP {(int)response.Status}。";
        string? correlationId = null;
        bool retryable = response.Status is
            HttpStatusCode.TooManyRequests or
            HttpStatusCode.ServiceUnavailable;
        int? retryAfterMs = response.RetryAfterMs;
        bool? bodyRetryable = null;
        int? bodyRetryAfterMs = null;
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                response.Json,
                DocumentOptions);
            JsonElement root = document.RootElement;
            if (root.TryGetProperty("errorCode", out JsonElement code))
            {
                errorCode = code.GetString();
            }

            if (root.TryGetProperty("message", out JsonElement detail))
            {
                message = detail.GetString() ?? message;
            }

            if (root.TryGetProperty("correlationId", out JsonElement correlation))
            {
                correlationId = correlation.GetString();
            }

            if (root.TryGetProperty("retryable", out JsonElement retry) &&
                retry.ValueKind is JsonValueKind.True or JsonValueKind.False)
            {
                bodyRetryable = retry.GetBoolean();
            }

            if (root.TryGetProperty("retryAfterMs", out JsonElement retryAfter) &&
                retryAfter.TryGetInt32(out int bodyRetryAfter) &&
                bodyRetryAfter > 0)
            {
                bodyRetryAfterMs = bodyRetryAfter;
            }
        }
        catch (JsonException)
        {
        }

        retryable = bodyRetryable ?? retryable;
        retryAfterMs = retryable
            ? bodyRetryAfterMs ?? retryAfterMs ?? 1000
            : null;

        return new WesClientException(
            errorCode is null ? message : $"{errorCode} · {message}",
            response.Status,
            errorCode,
            correlationId,
            retryable,
            retryAfterMs);
    }

    private static (bool Valid, string Detail, long? SceneGeneration)
        InspectMetrics(string json)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(
                json,
                DocumentOptions);
            JsonElement root = document.RootElement;
            const string context = "指标快照";
            string schemaVersion = RequireText(
                root,
                "schemaVersion",
                context,
                128);
            _ = RequireNonNegativeInt64(
                root,
                "sampleSequence",
                context);
            _ = RequireNonNegativeInt64(root, "sampleTick", context);
            double sampleSimTime = RequireNonNegativeFiniteDouble(
                root,
                "sampleSimTime",
                context);
            JsonElement[] samples = RequireArray(root, "metrics", context)
                .EnumerateArray()
                .ToArray();
            var ids = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonElement sample in samples)
            {
                if (sample.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(
                        "指标快照的 metrics 必须只包含对象。");
                }

                JsonElement definition = RequireObject(
                    sample,
                    "definition",
                    context);
                string metricId = RequireIdentifier(
                    definition,
                    "metricId",
                    context);
                _ = RequireText(
                    definition,
                    "displayName",
                    context,
                    4_096);
                _ = RequireIdentifier(definition, "unit", context);
                string timeBasis = RequireIdentifier(
                    definition,
                    "timeBasis",
                    context);
                string aggregation = RequireIdentifier(
                    definition,
                    "aggregation",
                    context);
                string source = RequireIdentifier(
                    definition,
                    "source",
                    context);
                string maturity = RequireIdentifier(
                    definition,
                    "maturity",
                    context);
                if (!IsKnownMetricTimeBasis(timeBasis)
                    || !IsKnownMetricAggregation(aggregation)
                    || !IsKnownMetricSource(source)
                    || !IsKnownMetricMaturity(maturity))
                {
                    throw new InvalidOperationException(
                        $"指标 {metricId} 包含未知时间基准、聚合、来源或成熟度。");
                }

                _ = ReadOptionalIdentifier(
                    definition,
                    "numerator",
                    context);
                _ = ReadOptionalIdentifier(
                    definition,
                    "denominator",
                    context);
                _ = RequireText(
                    definition,
                    "description",
                    context,
                    4_096);
                if (!sample.TryGetProperty("value", out JsonElement value)
                    || value.ValueKind != JsonValueKind.Number
                    && value.ValueKind != JsonValueKind.Null
                    || value.ValueKind == JsonValueKind.Number
                    && (!value.TryGetDouble(out double number)
                        || !double.IsFinite(number)))
                {
                    throw new InvalidOperationException(
                        $"指标 {metricId} 的 value 必须为有限数值或 null。");
                }

                _ = RequireNonNegativeInt64(
                    sample,
                    "sampleCount",
                    context);
                if (!ids.Add(metricId))
                {
                    throw new InvalidOperationException(
                        $"指标快照包含重复 metricId {metricId}。");
                }
            }

            ValidateMetricBuckets(root, sampleSimTime);
            bool exactMetricSet =
                ids.Count == ExpectedMetricIds.Length
                && ExpectedMetricIds.All(ids.Contains);
            bool valid =
                schemaVersion == "rcs-metrics-v1"
                && samples.Length == ExpectedMetricIds.Length
                && exactMetricSet;
            long? sceneGeneration = ReadOptionalNonNegativeInt64(
                root,
                "sceneGeneration",
                context);
            return (
                valid,
                $"{schemaVersion} · {samples.Length} 指标 · " +
                $"唯一 {ids.Count} · 契约 {ExpectedMetricIds.Count(ids.Contains)}" +
                (sceneGeneration is { } scene
                    ? $" · scene {scene}"
                    : string.Empty),
                sceneGeneration);
        }
        catch (Exception ex) when (
            ex is JsonException or KeyNotFoundException or InvalidOperationException)
        {
            return (
                false,
                $"指标快照解析失败：{ex.Message}",
                null);
        }
    }

    private static void ValidateMetricBuckets(
        JsonElement root,
        double sampleSimTime)
    {
        const string context = "指标快照";
        const double toleranceSeconds = 1e-9;
        double? previousStart = null;
        double? previousEnd = null;
        foreach (JsonElement bucket in
                 RequireArray(root, "throughputBuckets", context)
                     .EnumerateArray())
        {
            double start = RequireNonNegativeFiniteDouble(
                bucket,
                "bucketStartSimTime",
                context);
            double width = RequireFiniteDouble(
                bucket,
                "widthSeconds",
                context);
            double end = start + width;
            _ = RequireNonNegativeInt32(
                bucket,
                "completedTasks",
                context);
            if (width <= 0.0
                || !double.IsFinite(end)
                || start > sampleSimTime + toleranceSeconds
                || previousStart is { } priorStart
                    && start <= priorStart
                || previousEnd is { } priorEnd
                    && start < priorEnd - toleranceSeconds)
            {
                throw new InvalidOperationException(
                    "指标分时桶包含非法宽度、乱序区间、重叠区间或晚于采样时间的起点。");
            }

            previousStart = start;
            previousEnd = end;
        }
    }

    private static bool IsKnownMetricTimeBasis(string value) =>
        value is "Count" or "Simulation" or "WallClock";

    private static bool IsKnownMetricAggregation(string value) =>
        value is "Cumulative" or "Average" or "Maximum" or "Percentile";

    private static bool IsKnownMetricSource(string value) =>
        value is "Task" or "Fleet" or "Traffic" or "Planning" or "Simulation";

    private static bool IsKnownMetricMaturity(string value) =>
        value is "Implemented" or "Partial" or "Target";

    private static bool TryDecodeUdpObservation(
        ReadOnlySpan<byte> payload,
        out WesUdpRobotObservation? observation)
    {
        const int maxPayloadBytes = 4_096;
        if (payload.Length > maxPayloadBytes)
        {
            observation = null;
            return false;
        }

        try
        {
            UdpEnvelope? envelope =
                JsonSerializer.Deserialize<UdpEnvelope>(payload, JsonOptions);
            bool hasValidCell = envelope?.HasValidCell ?? true;
            if (envelope is null
                || envelope.MessageType != "robotObservation"
                || envelope.ProtocolMajor != 1
                || envelope.SchemaVersion != 1
                || envelope.XMeters is not { } xMeters
                || !double.IsFinite(xMeters)
                || envelope.YMeters is not { } yMeters
                || !double.IsFinite(yMeters)
                || envelope.ThetaRadians is not { } thetaRadians
                || !double.IsFinite(thetaRadians)
                || envelope.SpeedMps is not { } speedMps
                || !double.IsFinite(speedMps)
                || speedMps < 0.0
                || envelope.State is null
                || envelope.SampleSimTime is not { } sampleSimTime
                || !double.IsFinite(sampleSimTime)
                || sampleSimTime < 0.0
                || envelope.Sequence is not { } sequence
                || sequence < 0
                || envelope.BlockingRobotId is { } blockingRobotId &&
                    (!IsProtocolIdentifier(blockingRobotId) ||
                     string.Equals(
                         blockingRobotId,
                         envelope.RobotId,
                         StringComparison.Ordinal))
                || envelope.WaitingSinceTick is < 0
                || envelope.BlockedSinceTick is < 0
                || envelope.SampleTick is < 0
                || envelope.WaitingSinceTick is { } waitingTick &&
                    envelope.SampleTick is { } sampleTickValue &&
                    waitingTick > sampleTickValue
                || envelope.BlockedSinceTick is { } blockedTick &&
                    envelope.SampleTick is { } blockedSampleTick &&
                    blockedTick > blockedSampleTick
                || envelope.BlockedCell is { } blockedCell &&
                    (blockedCell.Row is not { } blockedRow ||
                     blockedRow < 0 ||
                     blockedCell.Column is not { } blockedColumn ||
                     blockedColumn < 0)
                || envelope.BlockedCell is null &&
                    envelope.BlockedSinceTick is not null
                || envelope.BlockedCell is not null &&
                    envelope.BlockedSinceTick is null
                || envelope.WaitingSinceTick is { } waitingSince &&
                    (envelope.BlockedCell is null ||
                     envelope.BlockedSinceTick < waitingSince)
                || !hasValidCell
                    && envelope.State is not (
                        "ExecutionFailed" or
                        "DeadlockRecoveryFailed"))
            {
                observation = null;
                return false;
            }

            observation = new WesUdpRobotObservation(
                envelope.RobotId!,
                xMeters,
                yMeters,
                thetaRadians,
                speedMps,
                envelope.State,
                sampleSimTime,
                sequence,
                hasValidCell,
                envelope.BlockingRobotId,
                envelope.WaitingSinceTick,
                envelope.BlockedCell?.Row,
                envelope.BlockedCell?.Column,
                envelope.BlockedSinceTick,
                envelope.SampleTick);
            return true;
        }
        catch (Exception exception) when (
            exception is JsonException or ArgumentException)
        {
            observation = null;
            return false;
        }
    }

    private static string RequireIdentifier(
        JsonElement root,
        string propertyName,
        string context,
        int maxLength = 128)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"{context}响应缺少字符串字段 {propertyName}。");
        }

        string? text = value.GetString();
        if (!IsProtocolIdentifier(text, maxLength))
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 为空、超过 {maxLength} " +
                "字符或包含控制字符。");
        }

        return text!;
    }

    private static string? ReadOptionalIdentifier(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 必须为字符串或 null。");
        }

        string? text = value.GetString();
        if (!IsProtocolIdentifier(text))
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 为空、过长或包含控制字符。");
        }

        return text;
    }

    private static IReadOnlyList<WesRobotStateRead> ParseRobotSnapshot(
        string json)
    {
        using JsonDocument document = JsonDocument.Parse(json, DocumentOptions);
        return ParseRobotSnapshot(document.RootElement);
    }

    private static IReadOnlyList<WesRobotStateRead> ParseRobotSnapshot(
        JsonElement root,
        long? sampleTick = null)
    {
        if (root.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                "机器人快照响应顶层必须为数组。");
        }

        if (root.GetArrayLength() > MaxObservationRobots)
        {
            throw new InvalidOperationException(
                $"机器人快照不能超过 {MaxObservationRobots} 台。");
        }

        var robots = new List<WesRobotStateRead>();
        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        var currentTaskIds = new HashSet<string>(StringComparer.Ordinal);
        long? snapshotSequence = null;
        double? snapshotSampleSimTime = null;
        long? snapshotSceneGeneration = null;
        long? snapshotRobotSampleTick = null;
        int sceneGenerationCount = 0;
        int sampleTickCount = 0;
        foreach (JsonElement item in root.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidOperationException(
                    "机器人快照包含非对象元素。");
            }

            string robotId = RequireIdentifier(
                item,
                "robotId",
                "机器人快照");
            if (!robotIds.Add(robotId))
            {
                throw new InvalidOperationException(
                    $"机器人快照包含重复 robotId：{robotId}。");
            }

            JsonElement pose = RequireObject(
                item,
                "pose",
                "机器人快照");
            double xMeters = RequireFiniteDouble(
                pose,
                "xMeters",
                "机器人位姿");
            double yMeters = RequireFiniteDouble(
                pose,
                "yMeters",
                "机器人位姿");
            double thetaRadians = RequireFiniteDouble(
                pose,
                "thetaRadians",
                "机器人位姿");

            JsonElement cell = RequireObject(
                item,
                "cell",
                "机器人快照");
            int row = RequireNonNegativeInt32(
                cell,
                "row",
                "机器人当前格");
            int column = RequireNonNegativeInt32(
                cell,
                "column",
                "机器人当前格");
            string state = RequireIdentifier(
                item,
                "state",
                "机器人快照");
            if (!WesConsoleStateNames.IsKnownRobot(state))
            {
                throw new InvalidOperationException(
                    $"机器人快照包含未知调度状态：{state}。");
            }

            double speedMps = RequireFiniteDouble(
                item,
                "speedMps",
                "机器人快照");
            if (speedMps < 0.0)
            {
                throw new InvalidOperationException(
                    "机器人快照的 speedMps 不能为负。");
            }

            long sequence = RequireNonNegativeInt64(
                item,
                "sequence",
                "机器人快照");
            double sampleSimTime = RequireFiniteDouble(
                item,
                "sampleSimTime",
                "机器人快照");
            if (sampleSimTime < 0.0)
            {
                throw new InvalidOperationException(
                    "机器人快照的 sampleSimTime 不能为负。");
            }

            string? currentTaskId = ReadOptionalIdentifier(
                item,
                "currentTaskId",
                "机器人快照");
            long? sceneGeneration = ReadOptionalNonNegativeInt64(
                item,
                "sceneGeneration",
                "机器人快照");
            bool? hasValidCell = null;
            if (item.TryGetProperty("hasValidCell", out JsonElement validCell))
            {
                if (validCell.ValueKind is not (
                        JsonValueKind.True or JsonValueKind.False))
                {
                    throw new InvalidOperationException(
                        "机器人快照的 hasValidCell 必须为布尔值。");
                }

                hasValidCell = validCell.GetBoolean();
            }

            string? blockingRobotId = ReadOptionalIdentifier(
                item,
                "blockingRobotId",
                "机器人快照");
            long? waitingSinceTick = ReadOptionalNonNegativeInt64(
                item,
                "waitingSinceTick",
                "机器人快照");
            long? blockedSinceTick = ReadOptionalNonNegativeInt64(
                item,
                "blockedSinceTick",
                "机器人快照");
            long? robotSampleTick = ReadOptionalNonNegativeInt64(
                item,
                "sampleTick",
                "机器人快照");
            bool? executionRetryExhausted = null;
            if (item.TryGetProperty(
                    "executionRetryExhausted",
                    out JsonElement retryExhausted))
            {
                if (retryExhausted.ValueKind is not (
                        JsonValueKind.True or JsonValueKind.False))
                {
                    throw new InvalidOperationException(
                        "机器人快照的 executionRetryExhausted 必须为布尔值。");
                }

                executionRetryExhausted = retryExhausted.GetBoolean();
            }
            bool deadlockMetadataPresent =
                item.TryGetProperty("deadlockRetreatTarget", out _) &&
                item.TryGetProperty("deadlockRetreatStep", out _) &&
                item.TryGetProperty("deadlockVictimReason", out _);
            int? deadlockRetreatTargetRow = null;
            int? deadlockRetreatTargetColumn = null;
            if (item.TryGetProperty(
                    "deadlockRetreatTarget",
                    out JsonElement deadlockRetreatTarget) &&
                deadlockRetreatTarget.ValueKind != JsonValueKind.Null)
            {
                if (deadlockRetreatTarget.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(
                        "机器人快照的 deadlockRetreatTarget 必须为对象或 null。");
                }

                deadlockRetreatTargetRow = RequireNonNegativeInt32(
                    deadlockRetreatTarget,
                    "row",
                    "机器人死锁退让目标");
                deadlockRetreatTargetColumn = RequireNonNegativeInt32(
                    deadlockRetreatTarget,
                    "column",
                    "机器人死锁退让目标");
            }

            int? deadlockRetreatStepRow = null;
            int? deadlockRetreatStepColumn = null;
            if (item.TryGetProperty(
                    "deadlockRetreatStep",
                    out JsonElement deadlockRetreatStep) &&
                deadlockRetreatStep.ValueKind != JsonValueKind.Null)
            {
                if (deadlockRetreatStep.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(
                        "机器人快照的 deadlockRetreatStep 必须为对象或 null。");
                }

                deadlockRetreatStepRow = RequireNonNegativeInt32(
                    deadlockRetreatStep,
                    "row",
                    "机器人死锁退让下一步");
                deadlockRetreatStepColumn = RequireNonNegativeInt32(
                    deadlockRetreatStep,
                    "column",
                    "机器人死锁退让下一步");
            }

            string? deadlockVictimReason = ReadOptionalText(
                item,
                "deadlockVictimReason",
                "机器人快照",
                512);
            int? blockedCellRow = null;
            int? blockedCellColumn = null;
            if (item.TryGetProperty("blockedCell", out JsonElement blockedCell) &&
                blockedCell.ValueKind != JsonValueKind.Null)
            {
                if (blockedCell.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(
                        "机器人快照的 blockedCell 必须为对象或 null。");
                }

                blockedCellRow = RequireNonNegativeInt32(
                    blockedCell,
                    "row",
                    "机器人阻塞格");
                blockedCellColumn = RequireNonNegativeInt32(
                    blockedCell,
                    "column",
                    "机器人阻塞格");
            }

            if (blockingRobotId is not null &&
                string.Equals(
                    blockingRobotId,
                    robotId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"机器人 {robotId} 的 blockingRobotId 不能指向自身。");
            }

            if ((blockedCellRow is null) !=
                    (blockedCellColumn is null) ||
                (blockedCellRow is null) !=
                    (blockedSinceTick is null) ||
                waitingSinceTick is { } waitingSince &&
                (blockedCellRow is null ||
                 blockedSinceTick < waitingSince))
            {
                throw new InvalidOperationException(
                    $"机器人 {robotId} 的等待/阻塞元数据配对关系非法。");
            }

            bool hasWaitMetadata =
                blockingRobotId is not null ||
                waitingSinceTick is not null ||
                blockedCellRow is not null ||
                blockedSinceTick is not null;
            if (hasWaitMetadata && robotSampleTick is null)
            {
                throw new InvalidOperationException(
                    $"机器人 {robotId} 的等待/阻塞元数据缺少 sampleTick。");
            }

            if (sampleTick is { } currentTick &&
                (waitingSinceTick is { } snapshotWaitingTick &&
                    snapshotWaitingTick > currentTick ||
                 blockedSinceTick is { } snapshotBlockedTick &&
                    snapshotBlockedTick > currentTick))
            {
                throw new InvalidOperationException(
                    $"机器人 {robotId} 的等待/阻塞 tick 晚于快照。");
            }

            if (robotSampleTick is { } currentRobotTick &&
                (waitingSinceTick is { } robotWaitingTick &&
                     robotWaitingTick > currentRobotTick ||
                 blockedSinceTick is { } robotBlockedTick &&
                     robotBlockedTick > currentRobotTick))
            {
                throw new InvalidOperationException(
                    $"机器人 {robotId} 的等待/阻塞 tick 晚于 sampleTick。");
            }

            if (sampleTick is { } expectedSampleTick &&
                robotSampleTick is { } actualSampleTick &&
                actualSampleTick != expectedSampleTick)
            {
                throw new InvalidOperationException(
                    $"机器人 {robotId} 的 sampleTick 与顶层快照不一致。");
            }

            if (robotSampleTick is { } robotTickValue)
            {
                if (snapshotRobotSampleTick is { } expectedRobotTick &&
                    expectedRobotTick != robotTickValue)
                {
                    throw new InvalidOperationException(
                        "机器人快照包含不一致的 sampleTick。");
                }

                snapshotRobotSampleTick ??= robotTickValue;
                sampleTickCount++;
            }

            if (hasValidCell is false && (row != 0 || column != 0))
            {
                throw new InvalidOperationException(
                    "机器人快照标记位姿无效时，兼容格必须为 (0,0)。");
            }

            if (hasValidCell is false
                && state is not (
                    "ExecutionFailed" or
                    "DeadlockRecoveryFailed"))
            {
                throw new InvalidOperationException(
                    "机器人快照标记位姿无效时必须处于局部失败态。");
            }

            if (executionRetryExhausted == true
                && state != "ExecutionFailed")
            {
                throw new InvalidOperationException(
                    "机器人快照标记执行重试耗尽时必须处于 ExecutionFailed。");
            }

            if ((deadlockRetreatTargetRow is null) !=
                    (deadlockRetreatTargetColumn is null) ||
                (deadlockRetreatStepRow is null) !=
                    (deadlockRetreatStepColumn is null) ||
                deadlockRetreatTargetRow is null &&
                (deadlockRetreatStepRow is not null ||
                 deadlockVictimReason is not null) ||
                deadlockRetreatTargetRow is not null &&
                state != "Recovering")
            {
                throw new InvalidOperationException(
                    "机器人快照的死锁退让目标、下一步、原因或调度状态不一致。");
            }

            if (currentTaskId is not null &&
                !currentTaskIds.Add(currentTaskId))
            {
                throw new InvalidOperationException(
                    $"机器人快照中多个机器人绑定了同一任务 {currentTaskId}。");
            }

            if (snapshotSequence is { } expectedSequence &&
                sequence != expectedSequence)
            {
                throw new InvalidOperationException(
                    "机器人快照包含不一致的 sequence。");
            }

            if (snapshotSampleSimTime is { } expectedSampleSimTime &&
                !snapshotSampleSimTime.Equals(sampleSimTime))
            {
                throw new InvalidOperationException(
                    "机器人快照包含不一致的 sampleSimTime。");
            }

            if (sceneGeneration is { } generation)
            {
                if (snapshotSceneGeneration is { } expectedGeneration &&
                    generation != expectedGeneration)
                {
                    throw new InvalidOperationException(
                        "机器人快照包含不一致的 sceneGeneration。");
                }

                snapshotSceneGeneration ??= generation;
                sceneGenerationCount++;
            }

            snapshotSequence ??= sequence;
            snapshotSampleSimTime ??= sampleSimTime;
            robots.Add(new WesRobotStateRead(
                robotId,
                xMeters,
                yMeters,
                thetaRadians,
                row,
                column,
                state,
                speedMps,
                currentTaskId,
                sequence,
                sampleSimTime,
                sceneGeneration,
                hasValidCell,
                blockingRobotId,
                waitingSinceTick,
                blockedCellRow,
                blockedCellColumn,
                blockedSinceTick,
                robotSampleTick,
                executionRetryExhausted,
                deadlockRetreatTargetRow,
                deadlockRetreatTargetColumn,
                deadlockRetreatStepRow,
                deadlockRetreatStepColumn,
                deadlockVictimReason,
                deadlockMetadataPresent));
        }

        if (sceneGenerationCount != 0 &&
            sceneGenerationCount != robots.Count)
        {
            throw new InvalidOperationException(
                "机器人快照仅部分机器人包含 sceneGeneration。");
        }

        if (sampleTickCount != 0 &&
            sampleTickCount != robots.Count)
        {
            throw new InvalidOperationException(
                "机器人快照仅部分机器人包含 sampleTick。");
        }

        foreach (WesRobotStateRead robot in robots)
        {
            if (robot.BlockingRobotId is { } blockingRobotId &&
                !robotIds.Contains(blockingRobotId))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 等待不存在的机器人 " +
                    $"{blockingRobotId}。");
            }
        }

        return Array.AsReadOnly(robots.ToArray());
    }

    private static void ValidateTaskRobotConsistency(
        WesTaskStateRead task,
        IReadOnlyList<WesRobotStateRead> robots)
    {
        if (task.SceneGeneration is { } taskSceneGeneration &&
            robots.FirstOrDefault()?.SceneGeneration is { } robotSceneGeneration &&
            taskSceneGeneration != robotSceneGeneration)
        {
            throw new InvalidOperationException(
                $"任务场景代次 {taskSceneGeneration} 与机器人快照 " +
                $"{robotSceneGeneration} 不一致。");
        }

        if (task.AssignedRobotId is not { } assignedRobotId)
        {
            return;
        }

        WesRobotStateRead? assignedRobot = robots.FirstOrDefault(
            robot => string.Equals(
                robot.RobotId,
                assignedRobotId,
                StringComparison.Ordinal));
        if (assignedRobot is null)
        {
            throw new InvalidOperationException(
                $"任务 {task.RcsTaskId} 的 assignedRobotId " +
                $"{assignedRobotId} 不在机器人快照中。");
        }

        if (!string.Equals(
                assignedRobot.CurrentTaskId,
                task.RcsTaskId,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"机器人 {assignedRobotId} 的 currentTaskId 与任务 " +
                $"{task.RcsTaskId} 不一致。");
        }
    }

    private static void ValidateAtomicObservationBindings(
        IReadOnlyList<WesTaskStateRead> tasks,
        IReadOnlyList<WesRobotStateRead> robots)
    {
        Dictionary<string, WesTaskStateRead> taskByRcs = tasks
            .ToDictionary(task => task.RcsTaskId, StringComparer.Ordinal);
        Dictionary<string, WesRobotStateRead> robotById = robots
            .ToDictionary(robot => robot.RobotId, StringComparer.Ordinal);

        foreach (WesRobotStateRead robot in robots)
        {
            if (robot.CurrentTaskId is not { } currentTaskId)
            {
                continue;
            }

            if (!taskByRcs.TryGetValue(
                    currentTaskId,
                    out WesTaskStateRead? task))
            {
                throw new InvalidOperationException(
                    $"机器人 {robot.RobotId} 的 currentTaskId " +
                    $"{currentTaskId} 不在同一原子观测中。");
            }

            if (!string.Equals(
                    task.AssignedRobotId,
                    robot.RobotId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"任务 {task.RcsTaskId} 与机器人 " +
                    $"{robot.RobotId} 的双向绑定不一致。");
            }
        }

        foreach (WesTaskStateRead task in tasks)
        {
            if (task.AssignedRobotId is not { } robotId)
            {
                continue;
            }

            if (!robotById.TryGetValue(
                    robotId,
                    out WesRobotStateRead? robot) ||
                !string.Equals(
                    robot.CurrentTaskId,
                    task.RcsTaskId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"任务 {task.RcsTaskId} 与机器人 {robotId} " +
                    "的双向绑定不一致。");
            }
        }
    }

    private static JsonElement RequireObject(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException(
                $"{context}响应缺少对象字段 {propertyName}。");
        }

        return value;
    }

    private static JsonElement RequireArray(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException(
                $"{context}响应缺少数组字段 {propertyName}。");
        }

        return value;
    }

    private static double RequireFiniteDouble(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out double number) ||
            !double.IsFinite(number))
        {
            throw new InvalidOperationException(
                $"{context}响应缺少有限数值字段 {propertyName}。");
        }

        return number;
    }

    private static double RequireNonNegativeFiniteDouble(
        JsonElement root,
        string propertyName,
        string context)
    {
        double number = RequireFiniteDouble(root, propertyName, context);
        if (number < 0.0)
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 不能为负。");
        }

        return number;
    }

    private static double? ReadOptionalNonNegativeFiniteDouble(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetDouble(out double number) ||
            !double.IsFinite(number) ||
            number < 0.0)
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 必须为非负有限数值或 null。");
        }

        return number;
    }

    private static int RequireInt32(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out int number))
        {
            throw new InvalidOperationException(
                $"{context}响应缺少整数字段 {propertyName}。");
        }

        return number;
    }

    private static string? ReadOptionalText(
        JsonElement root,
        string propertyName,
        string context,
        int maxLength)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 必须为字符串或 null。");
        }

        string? text = value.GetString()?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 超过 {maxLength} 字符或包含控制字符。");
        }

        return text;
    }

    private static string RequireText(
        JsonElement root,
        string propertyName,
        string context,
        int maxLength)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.String)
        {
            throw new InvalidOperationException(
                $"{context}响应缺少字符串字段 {propertyName}。");
        }

        string text = value.GetString() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 不能为空。");
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 超过 {maxLength} 字符或包含控制字符。");
        }

        return text;
    }

    private static int RequireNonNegativeInt32(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt32(out int number) ||
            number < 0)
        {
            throw new InvalidOperationException(
                $"{context}响应缺少非负整数字段 {propertyName}。");
        }

        return number;
    }

    private static long RequireNonNegativeInt64(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out long number) ||
            number < 0)
        {
            throw new InvalidOperationException(
                $"{context}响应缺少非负整数字段 {propertyName}。");
        }

        return number;
    }

    private static long? ReadOptionalNonNegativeInt64(
        JsonElement root,
        string propertyName,
        string context)
    {
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty(propertyName, out JsonElement value) ||
            value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.Number ||
            !value.TryGetInt64(out long number) ||
            number < 0)
        {
            throw new InvalidOperationException(
                $"{context}响应的 {propertyName} 必须为非负整数或 null。");
        }

        return number;
    }

    private static bool IsProtocolIdentifier(
        string? value,
        int maxLength = 128) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static void ValidateCommandResponse(
        WesCommandResponse response,
        string operation)
    {
        if (!response.Accepted ||
            !string.Equals(response.Code, AcceptedCode, StringComparison.Ordinal) ||
            response.Retryable ||
            !IsProtocolIdentifier(response.RequestId) ||
            !IsProtocolIdentifier(response.RcsTaskId) ||
            string.IsNullOrWhiteSpace(response.Message) ||
            response.Message.Length > 4_096 ||
            !IsProtocolIdentifier(response.CorrelationId) ||
            response.ReceivedAt == default)
        {
            throw new InvalidOperationException(
                $"{operation}响应包含不完整或矛盾的受理字段。");
        }
    }

    private static void ValidateSystemStatus(WesSystemStatusView status)
    {
        if (!IsProtocolIdentifier(status.Profile)
            || !IsProtocolIdentifier(status.ProtocolVersion)
            || !TryParseProtocolVersion(
                status.ProtocolVersion,
                out _)
            || status.SchemaVersion < 1
            || !IsProtocolIdentifier(status.ServerInstanceId)
            || (!status.BackgroundOutboxPumpSupported
                && (status.BackgroundOutboxPumpRunning
                    || status.BackgroundOutboxPumpLastError is not null))
            || (status.BackgroundOutboxPumpLastError is { } error
                && (error.Length > 512
                    || error.Any(char.IsControl)))
            || status.ObservedAtUtc == default)
        {
            throw new InvalidOperationException(
                "系统状态响应包含无效标识、版本、pump 状态或观测时间。");
        }
    }

    internal static void ValidateSystemStatusMatchesCapabilities(
        WesSystemStatusView status,
        WesCapabilitiesView capabilities)
    {
        ArgumentNullException.ThrowIfNull(status);
        ArgumentNullException.ThrowIfNull(capabilities);
        if (!string.Equals(
                status.Profile,
                capabilities.Profile,
                StringComparison.Ordinal)
            || !TryParseProtocolVersion(
                status.ProtocolVersion,
                out (int StatusMajor, int StatusMinor) statusVersion)
            || !TryParseProtocolVersion(
                capabilities.MinProtocolVersion,
                out (int MinMajor, int MinMinor) minimumVersion)
            || !TryParseProtocolVersion(
                capabilities.MaxProtocolVersion,
                out (int MaxMajor, int MaxMinor) maximumVersion)
            || CompareProtocolVersions(
                    statusVersion,
                    minimumVersion) < 0
            || CompareProtocolVersions(
                    statusVersion,
                    maximumVersion) > 0
            || !capabilities.SupportedSchemaVersions.Contains(
                status.SchemaVersion)
            || status.BackgroundOutboxPumpSupported !=
                capabilities.Features.Contains(
                    OutboxBackgroundFeature,
                    StringComparer.Ordinal))
        {
            throw new InvalidOperationException(
                "系统状态响应的 profile、协议版本、schema 或后台 outbox 能力与能力响应不一致。");
        }
    }

    private static int CompareProtocolVersions(
        (int Major, int Minor) left,
        (int Major, int Minor) right)
    {
        int majorComparison = left.Major.CompareTo(right.Major);
        return majorComparison != 0
            ? majorComparison
            : left.Minor.CompareTo(right.Minor);
    }

    private static void ValidateCapabilities(WesCapabilitiesView capabilities)
    {
        if (!IsProtocolIdentifier(capabilities.Profile) ||
            !IsProtocolIdentifier(capabilities.MinProtocolVersion) ||
            !IsProtocolIdentifier(capabilities.MaxProtocolVersion) ||
            !TryParseProtocolVersion(
                capabilities.MinProtocolVersion,
                out (int MinMajor, int MinMinor) minimumVersion) ||
            !TryParseProtocolVersion(
                capabilities.MaxProtocolVersion,
                out (int MaxMajor, int MaxMinor) maximumVersion) ||
            minimumVersion.MinMajor > maximumVersion.MaxMajor ||
            minimumVersion.MinMajor == maximumVersion.MaxMajor &&
                minimumVersion.MinMinor > maximumVersion.MaxMinor ||
            !IsProtocolIdentifier(capabilities.ServerInstanceId) ||
            capabilities.SupportedSchemaVersions is not { Count: > 0 } ||
            capabilities.SupportedSchemaVersions.Any(version => version <= 0) ||
            capabilities.SupportedSchemaVersions.Distinct().Count() !=
                capabilities.SupportedSchemaVersions.Count ||
            capabilities.Features is not { Count: > 0 } ||
            capabilities.Features.Any(value => !IsProtocolIdentifier(value)) ||
            capabilities.Features.Distinct(StringComparer.Ordinal).Count() !=
                capabilities.Features.Count ||
            capabilities.AuthenticationProfiles is null ||
            capabilities.AuthenticationProfiles.Any(
                value => !IsProtocolIdentifier(value)) ||
            capabilities.AuthenticationProfiles
                .Distinct(StringComparer.Ordinal)
                .Count() != capabilities.AuthenticationProfiles.Count)
        {
            throw new InvalidOperationException(
                "能力响应包含空值、重复项或非法版本/标识。");
        }
    }

    private static bool TryParseProtocolVersion(
        string value,
        out (int Major, int Minor) version)
    {
        version = default;
        string[] parts = value.Split('.');
        if (parts.Length != 2
            || !int.TryParse(
                parts[0],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out int major)
            || !int.TryParse(
                parts[1],
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out int minor)
            || major < 1)
        {
            return false;
        }

        version = (major, minor);
        return true;
    }

    private static WesSelfTestCheck FailedCheck(
        string name,
        Exception exception) =>
        exception is WesClientException
        {
            Retryable: true,
            RetryAfterMs: { } delay,
        } clientException
            ? new WesSelfTestCheck(
                name,
                false,
                DescribeException(clientException),
                Retryable: true,
                RetryAfterMs: delay)
            : new WesSelfTestCheck(
                name,
                false,
                DescribeException(exception));

    private static WesSelfTestCheck BlockedCheck(
        string name,
        string detail,
        Exception? upstream) =>
        upstream is WesClientException
        {
            Retryable: true,
            RetryAfterMs: { } delay,
        }
            ? new WesSelfTestCheck(
                name,
                false,
                detail,
                Retryable: true,
                RetryAfterMs: delay)
            : new WesSelfTestCheck(name, false, detail);

    private static string DescribeException(Exception exception)
    {
        if (exception is WesClientException
            {
                Retryable: true,
                RetryAfterMs: { } delay,
            } clientException)
        {
            return $"可重试暂时失败（{delay} ms）：{clientException.Message}";
        }

        return $"{exception.GetType().Name}: {exception.Message}";
    }

    private sealed class UdpEnvelope
    {
        public string? MessageType { get; init; }

        public int? ProtocolMajor { get; init; }

        public int? SchemaVersion { get; init; }

        public string? RobotId { get; init; }

        public double? XMeters { get; init; }

        public double? YMeters { get; init; }

        public double? ThetaRadians { get; init; }

        public double? SpeedMps { get; init; }

        public string? State { get; init; }

        public double? SampleSimTime { get; init; }

        public long? Sequence { get; init; }

        public bool? HasValidCell { get; init; }

        public string? BlockingRobotId { get; init; }

        public long? WaitingSinceTick { get; init; }

        public UdpBlockedCell? BlockedCell { get; init; }

        public long? BlockedSinceTick { get; init; }

        public long? SampleTick { get; init; }
    }

    private sealed class UdpBlockedCell
    {
        public int? Row { get; init; }

        public int? Column { get; init; }
    }
}
