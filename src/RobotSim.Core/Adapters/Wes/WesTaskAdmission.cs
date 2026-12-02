using RobotSim.Core.Sites;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>认证成功后的调用者上下文。principalId 不得由请求体提供。</summary>
public sealed record WesAuthenticatedPrincipal(
    string PrincipalId,
    IReadOnlySet<string> Scopes);

/// <summary>与传输协议无关的外部任务请求 DTO。</summary>
public sealed record WesExternalTaskRequest(
    string? RequestId,
    string? ExternalTaskId,
    string? PickupStationId,
    string? DropStationId,
    int Priority,
    DateTimeOffset? Deadline,
    DateTimeOffset RequestedAt,
    IReadOnlyDictionary<string, string>? Metadata);

/// <summary>通过准入后的内部应用命令；不包含传输头和凭据。</summary>
public sealed record AdmittedWesCreateTaskCommand(
    string PrincipalId,
    string Operation,
    string RequestId,
    string ExternalTaskId,
    string PickupStationId,
    string DropStationId,
    int Priority,
    DateTimeOffset? Deadline,
    DateTimeOffset RequestedAt,
    IReadOnlyDictionary<string, string> Metadata);

/// <summary>准入结果。失败时 Command 必为 null。</summary>
public sealed record WesAdmissionResult(
    bool Accepted,
    string Code,
    bool Retryable,
    string? RequestId,
    AdmittedWesCreateTaskCommand? Command);

/// <summary>
/// WES 任务写请求的纯准入校验。
/// </summary>
/// <remarks>
/// 本类型不监听网络、不持久化幂等记录、不创建任务。它只落实 ADR-0010 的首层边界：
/// 身份来自认证上下文、scope 显式、协议/schema 版本显式、字段和站点有上限校验。
/// 幂等存储、outbox、背压和网络协议仍未实现，ADR-0010 继续保持 Proposed。
/// </remarks>
public sealed class WesTaskAdmissionValidator
{
    public const int SupportedProtocolMajor = 1;
    public const int MaxSupportedProtocolMinor = 0;
    public const int SupportedSchemaVersion = 1;
    public const string CreateTaskScope = "tasks:write";
    public const string ReadTaskScope = "tasks:read";
    public const string ReadRobotsScope = "robots:read";
    public const int MaxMetadataEntries = 32;
    public const int MaxMetadataKeyLength = 64;
    public const int MaxMetadataValueLength = 512;

    public WesAdmissionResult Validate(
        WesExternalTaskRequest request,
        WesAuthenticatedPrincipal? principal,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion,
        DateTimeOffset now,
        Func<string, StationKind?> stationLookup)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(stationLookup);

        if (principal is null || string.IsNullOrWhiteSpace(principal.PrincipalId))
        {
            return Reject("AUTH_REQUIRED", retryable: false, request.RequestId);
        }

        if (!principal.Scopes.Contains(CreateTaskScope))
        {
            return Reject("FORBIDDEN", retryable: false, request.RequestId);
        }

        if (protocolMajor != SupportedProtocolMajor
            || protocolMinor < 0
            || protocolMinor > MaxSupportedProtocolMinor)
        {
            return Reject(
                "PROTOCOL_VERSION_UNSUPPORTED",
                retryable: false,
                request.RequestId);
        }

        if (schemaVersion != SupportedSchemaVersion)
        {
            return Reject(
                "SCHEMA_VERSION_UNSUPPORTED",
                retryable: false,
                request.RequestId);
        }

        if (!IsIdentifier(request.RequestId)
            || !IsIdentifier(request.ExternalTaskId)
            || !IsIdentifier(request.PickupStationId)
            || !IsIdentifier(request.DropStationId))
        {
            return Reject("INVALID_REQUEST", retryable: false, request.RequestId);
        }

        if (request.Deadline is { } deadline && deadline <= now)
        {
            return Reject("DEADLINE_EXPIRED", retryable: false, request.RequestId);
        }

        if (!TryValidateMetadata(request.Metadata, out IReadOnlyDictionary<string, string> metadata))
        {
            return Reject("INVALID_REQUEST", retryable: false, request.RequestId);
        }

        if (stationLookup(request.PickupStationId!) != StationKind.Pickup
            || stationLookup(request.DropStationId!) != StationKind.Drop)
        {
            return Reject("STATION_NOT_FOUND", retryable: false, request.RequestId);
        }

        return new WesAdmissionResult(
            Accepted: true,
            Code: "ACCEPTED",
            Retryable: false,
            RequestId: request.RequestId,
            Command: new AdmittedWesCreateTaskCommand(
                principal.PrincipalId,
                Operation: "CreateTask",
                request.RequestId!,
                request.ExternalTaskId!,
                request.PickupStationId!,
                request.DropStationId!,
                request.Priority,
                request.Deadline,
                request.RequestedAt,
                metadata));
    }

    public WesCancelAdmissionResult ValidateCancel(
        string? requestId,
        string? externalTaskId,
        WesAuthenticatedPrincipal? principal,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion)
    {
        if (principal is null || string.IsNullOrWhiteSpace(principal.PrincipalId))
        {
            return RejectCancel("AUTH_REQUIRED", retryable: false, requestId);
        }

        if (!principal.Scopes.Contains(CreateTaskScope))
        {
            return RejectCancel("FORBIDDEN", retryable: false, requestId);
        }

        if (protocolMajor != SupportedProtocolMajor
            || protocolMinor < 0
            || protocolMinor > MaxSupportedProtocolMinor)
        {
            return RejectCancel(
                "PROTOCOL_VERSION_UNSUPPORTED",
                retryable: false,
                requestId);
        }

        if (schemaVersion != SupportedSchemaVersion)
        {
            return RejectCancel(
                "SCHEMA_VERSION_UNSUPPORTED",
                retryable: false,
                requestId);
        }

        if (!IsIdentifier(requestId) || !IsIdentifier(externalTaskId))
        {
            return RejectCancel("INVALID_REQUEST", retryable: false, requestId);
        }

        return new WesCancelAdmissionResult(
            true,
            "ACCEPTED",
            Retryable: false,
            requestId,
            new AdmittedWesCancelTaskCommand(
                principal.PrincipalId,
                Operation: "CancelTask",
                requestId!,
                externalTaskId!));
    }

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character));

    private static bool TryValidateMetadata(
        IReadOnlyDictionary<string, string>? source,
        out IReadOnlyDictionary<string, string> metadata)
    {
        if (source is null || source.Count == 0)
        {
            metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            return true;
        }

        if (source.Count > MaxMetadataEntries)
        {
            metadata = new Dictionary<string, string>(StringComparer.Ordinal);
            return false;
        }

        var copy = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string key, string value) in source)
        {
            if (!IsIdentifier(key)
                || key.Length > MaxMetadataKeyLength
                || value.Length > MaxMetadataValueLength
                || !copy.TryAdd(key, value))
            {
                metadata = new Dictionary<string, string>(StringComparer.Ordinal);
                return false;
            }
        }

        metadata = copy;
        return true;
    }

    private static WesAdmissionResult Reject(
        string code,
        bool retryable,
        string? requestId) =>
        new(
            Accepted: false,
            code,
            retryable,
            string.IsNullOrWhiteSpace(requestId) ? null : requestId,
            Command: null);

    private static WesCancelAdmissionResult RejectCancel(
        string code,
        bool retryable,
        string? requestId) =>
        new(
            Accepted: false,
            code,
            retryable,
            string.IsNullOrWhiteSpace(requestId) ? null : requestId,
            Command: null);
}
