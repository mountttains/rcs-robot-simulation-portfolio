namespace RobotSim.WesConsole;

internal static class WesConsoleStateNames
{
    private static readonly HashSet<string> TaskStates =
        new(
            new[]
            {
                "Created",
                "Assigned",
                "AwaitingReassignment",
                "ToPickup",
                "Picking",
                "ToDrop",
                "Dropping",
                "Returning",
                "Completed",
                "Failed",
                "Cancelled",
            },
            StringComparer.Ordinal);

    private static readonly HashSet<string> RobotStates =
        new(
            new[]
            {
                "Idle",
                "AwaitingReservation",
                "Executing",
                "Waiting",
                "Arrived",
                "Recovering",
                "DeadlockRecoveryFailed",
                "ManualDirect",
                "ExecutionFailed",
            },
            StringComparer.Ordinal);

    public static bool IsKnownTask(string value) =>
        TaskStates.Contains(value);

    public static bool IsKnownRobot(string value) =>
        RobotStates.Contains(value);
}

internal sealed record WesConsoleOptions
{
    public static WesConsoleOptions Default { get; } = new(
        new Uri("http://127.0.0.1:5199/"),
        5200,
        5201,
        "P1",
        "D1");

    public WesConsoleOptions(
        Uri baseAddress,
        int tcpEventPort,
        int udpObservationPort,
        string pickupStationId,
        string dropStationId)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);
        if (!baseAddress.IsAbsoluteUri)
        {
            throw new ArgumentException("RCS 地址必须是绝对 URI。", nameof(baseAddress));
        }

        if (tcpEventPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(tcpEventPort));
        }

        if (udpObservationPort is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(udpObservationPort));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(pickupStationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(dropStationId);

        BaseAddress = baseAddress;
        TcpEventPort = tcpEventPort;
        UdpObservationPort = udpObservationPort;
        PickupStationId = pickupStationId.Trim();
        DropStationId = dropStationId.Trim();
    }

    public Uri BaseAddress { get; }

    public int TcpEventPort { get; }

    public int UdpObservationPort { get; }

    public string PickupStationId { get; }

    public string DropStationId { get; }
}

internal sealed record WesCommandResponse(
    bool Accepted,
    string Code,
    string Message,
    bool Retryable,
    string? RequestId,
    string? RcsTaskId,
    DateTimeOffset ReceivedAt,
    string CorrelationId);

internal sealed record WesTaskStateRead(
    string ExternalTaskId,
    string RcsTaskId,
    string State,
    string? AssignedRobotId)
{
    public string? PickupStationId { get; init; }

    public string? DropStationId { get; init; }

    public int Priority { get; init; }

    public double CreatedSimTime { get; init; }

    public double? FinishedSimTime { get; init; }

    public string? FailureCode { get; init; }

    public string? FailureDetail { get; init; }

    public string? ExecutionFailureCode { get; init; }

    public string? ExecutionFailureDetail { get; init; }

    public long? SceneGeneration { get; init; }
}

internal sealed record WesRobotStateRead(
    string RobotId,
    double XMeters,
    double YMeters,
    double ThetaRadians,
    int CellRow,
    int CellColumn,
    string State,
    double SpeedMps,
    string? CurrentTaskId,
    long Sequence,
    double SampleSimTime,
    long? SceneGeneration = null,
    bool? HasValidCell = null,
    string? BlockingRobotId = null,
    long? WaitingSinceTick = null,
    int? BlockedCellRow = null,
    int? BlockedCellColumn = null,
    long? BlockedSinceTick = null,
    long? SampleTick = null,
    bool? ExecutionRetryExhausted = null,
    int? DeadlockRetreatTargetRow = null,
    int? DeadlockRetreatTargetColumn = null,
    int? DeadlockRetreatStepRow = null,
    int? DeadlockRetreatStepColumn = null,
    string? DeadlockVictimReason = null,
    bool DeadlockMetadataPresent = false)
{
    public bool IsCellValid => HasValidCell ?? true;

    public bool IsExecutionRetryExhausted =>
        ExecutionRetryExhausted == true;

    public bool HasBlockedCell =>
        BlockedCellRow is not null && BlockedCellColumn is not null;

    public bool HasDeadlockRetreat =>
        DeadlockRetreatTargetRow is not null &&
        DeadlockRetreatTargetColumn is not null;
}

internal sealed record WesObservationSnapshotRead(
    IReadOnlyList<WesTaskStateRead> Tasks,
    IReadOnlyList<WesRobotStateRead> Robots,
    long? SceneGeneration);

internal sealed record WesHttpResult(
    string Json,
    System.Net.HttpStatusCode Status,
    int? RetryAfterMs);

internal sealed record WesCapabilitiesView(
    string Profile,
    string MinProtocolVersion,
    string MaxProtocolVersion,
    IReadOnlyList<int> SupportedSchemaVersions,
    IReadOnlyList<string> Features,
    IReadOnlyList<string> AuthenticationProfiles,
    string ServerInstanceId);

internal sealed record WesSystemStatusView(
    string Profile,
    string ProtocolVersion,
    int SchemaVersion,
    string ServerInstanceId,
    bool BackgroundOutboxPumpSupported,
    bool BackgroundOutboxPumpRunning,
    string? BackgroundOutboxPumpLastError,
    DateTimeOffset ObservedAtUtc);

internal sealed record WesTcpEventInspection(
    string Status,
    string? ErrorCode,
    long LatestSequence,
    int EventCount);

internal sealed record WesUdpRobotObservation
{
    public WesUdpRobotObservation(
        string robotId,
        double xMeters,
        double yMeters,
        double thetaRadians,
        double speedMps,
        string state,
        double sampleSimTime,
        long sequence,
        bool hasValidCell = true,
        string? blockingRobotId = null,
        long? waitingSinceTick = null,
        int? blockedCellRow = null,
        int? blockedCellColumn = null,
        long? blockedSinceTick = null,
        long? sampleTick = null)
    {
        bool hasWaitMetadata = blockingRobotId is not null ||
            waitingSinceTick is not null ||
            blockedCellRow is not null ||
            blockedCellColumn is not null ||
            blockedSinceTick is not null;
        if (!IsIdentifier(robotId)
            || !IsState(state)
            || !double.IsFinite(xMeters)
            || !double.IsFinite(yMeters)
            || !double.IsFinite(thetaRadians)
            || !double.IsFinite(speedMps)
            || speedMps < 0.0
            || !double.IsFinite(sampleSimTime)
            || sampleSimTime < 0.0
            || sequence < 0
            || blockingRobotId is not null
                && (!IsIdentifier(blockingRobotId) ||
                    string.Equals(
                        blockingRobotId,
                        robotId,
                        StringComparison.Ordinal))
            || waitingSinceTick is < 0
            || blockedSinceTick is < 0
            || sampleTick is < 0
            || hasWaitMetadata && sampleTick is null
            || waitingSinceTick is { } waitingTick &&
                sampleTick is { } sampleTickValue &&
                waitingTick > sampleTickValue
            || blockedSinceTick is { } blockedTick &&
                sampleTick is { } blockedSampleTick &&
                blockedTick > blockedSampleTick
            || (blockedCellRow is null) != (blockedCellColumn is null)
            || (blockedCellRow is null) != (blockedSinceTick is null)
            || blockedCellRow is < 0
            || blockedCellColumn is < 0
            || waitingSinceTick is { } waitingSince
                && (blockedCellRow is null ||
                    blockedSinceTick < waitingSince)
            || !hasValidCell
                && state is not (
                    "ExecutionFailed" or
                    "DeadlockRecoveryFailed"))
        {
            throw new ArgumentException("UDP 机器人观测字段无效。");
        }

        RobotId = robotId;
        XMeters = xMeters;
        YMeters = yMeters;
        ThetaRadians = thetaRadians;
        SpeedMps = speedMps;
        State = state;
        SampleSimTime = sampleSimTime;
        Sequence = sequence;
        HasValidCell = hasValidCell;
        BlockingRobotId = blockingRobotId;
        WaitingSinceTick = waitingSinceTick;
        BlockedCellRow = blockedCellRow;
        BlockedCellColumn = blockedCellColumn;
        BlockedSinceTick = blockedSinceTick;
        SampleTick = sampleTick;
    }

    public string RobotId { get; }

    public double XMeters { get; }

    public double YMeters { get; }

    public double ThetaRadians { get; }

    public double SpeedMps { get; }

    public string State { get; }

    public double SampleSimTime { get; }

    public long Sequence { get; }

    public bool HasValidCell { get; }

    public string? BlockingRobotId { get; }

    public long? WaitingSinceTick { get; }

    public int? BlockedCellRow { get; }

    public int? BlockedCellColumn { get; }

    public long? BlockedSinceTick { get; }

    public long? SampleTick { get; }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsState(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 64
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal)
        && WesConsoleStateNames.IsKnownRobot(value);
}

internal sealed record WesSelfTestCheck
{
    public WesSelfTestCheck(
        string Name,
        bool Passed,
        string Detail,
        bool Retryable = false,
        int? RetryAfterMs = null,
        string? ServerInstanceId = null,
        long? SceneGeneration = null)
    {
        if (!IsBoundedText(Name, 128)
            || Passed && Retryable
            || RetryAfterMs is <= 0
            || RetryAfterMs.HasValue && !Retryable
            || ServerInstanceId is not null &&
                !IsBoundedText(ServerInstanceId, 128)
            || SceneGeneration is < 0)
        {
            throw new ArgumentException(
                "WES 自检项的身份、状态或重试元数据不一致。");
        }

        this.Name = Name;
        this.Passed = Passed;
        this.Detail = NormalizeDetail(Detail);
        this.Retryable = Retryable;
        this.RetryAfterMs = RetryAfterMs;
        this.ServerInstanceId = ServerInstanceId;
        this.SceneGeneration = SceneGeneration;
    }

    public string Name { get; }

    public bool Passed { get; }

    public string Detail { get; }

    public bool Retryable { get; }

    public int? RetryAfterMs { get; }

    public string? ServerInstanceId { get; }

    public long? SceneGeneration { get; }

    private static string NormalizeDetail(string? detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            throw new ArgumentException(
                "WES 自检项详情不能为空。",
                nameof(detail));
        }

        var builder = new System.Text.StringBuilder(
            Math.Min(detail.Length, 4_096));
        foreach (char character in detail)
        {
            if (builder.Length == 4_095)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        if (normalized.Length == 0)
        {
            throw new ArgumentException(
                "WES 自检项详情不能为空。",
                nameof(detail));
        }

        return normalized;
    }

    private static bool IsBoundedText(string? value, int maxLength) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= maxLength
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}

internal static class WesSelfTestPresentation
{
    public static IReadOnlyList<WesSelfTestCheck> ForDisplay(
        IEnumerable<WesSelfTestCheck> checks)
    {
        ArgumentNullException.ThrowIfNull(checks);
        return Array.AsReadOnly(checks
            .Select((check, index) => new
            {
                Check = check,
                Index = index,
                Rank = check.Passed ? 2 : check.Retryable ? 1 : 0,
            })
            .OrderBy(item => item.Rank)
            .ThenBy(item => item.Index)
            .Select(item => item.Check)
            .ToArray());
    }
}

internal sealed class WesClientException : Exception
{
    public WesClientException(
        string message,
        System.Net.HttpStatusCode statusCode,
        string? errorCode = null,
        string? correlationId = null,
        bool retryable = false,
        int? retryAfterMs = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        ErrorCode = errorCode;
        CorrelationId = correlationId;
        Retryable = retryable;
        RetryAfterMs = retryAfterMs;
    }

    public System.Net.HttpStatusCode StatusCode { get; }

    public string? ErrorCode { get; }

    public string? CorrelationId { get; }

    public bool Retryable { get; }

    public int? RetryAfterMs { get; }
}
