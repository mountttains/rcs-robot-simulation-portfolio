using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>准入后、outbox 声明后的请求状态。</summary>
public sealed record WesIngressResult(
    bool Admitted,
    string Code,
    bool Retryable,
    string? Message,
    WesClaimResult? Claim);

/// <summary>
/// 共享 WES 写请求入口：认证/版本/字段准入 → 持久幂等声明 + outbox。
/// </summary>
public sealed class WesIngressService
{
    private readonly WesTaskAdmissionValidator _validator;
    private readonly IWesReliabilityStore _store;
    private readonly Func<string, StationKind?> _stationLookup;

    public WesIngressService(
        IWesReliabilityStore store,
        Func<string, StationKind?> stationLookup,
        WesTaskAdmissionValidator? validator = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(stationLookup);

        _store = store;
        _stationLookup = stationLookup;
        _validator = validator ?? new WesTaskAdmissionValidator();
    }

    public async Task<WesIngressResult> SubmitCreateAsync(
        WesExternalTaskRequest request,
        WesAuthenticatedPrincipal? principal,
        string? idempotencyKey,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        WesAdmissionResult admission = _validator.Validate(
            request,
            principal,
            protocolMajor,
            protocolMinor,
            schemaVersion,
            now,
            _stationLookup);
        if (!admission.Accepted)
        {
            return RejectedAdmission(admission.Code, admission.Retryable);
        }

        if (!string.Equals(
                idempotencyKey,
                admission.Command!.RequestId,
                StringComparison.Ordinal))
        {
            return RejectedAdmission("INVALID_REQUEST", retryable: false);
        }

        AdmittedWesCreateTaskCommand admitted = admission.Command;
        var command = new WesOutboxCommand(
            admitted.PrincipalId,
            WesOperation.CreateTask,
            admitted.RequestId,
            admitted.ExternalTaskId,
            admitted.PickupStationId,
            admitted.DropStationId,
            admitted.Priority,
            admitted.Deadline,
            admitted.RequestedAt,
            admitted.Metadata);
        string hash = WesRequestFingerprint.Create(request);
        WesClaimResult claim = await _store.ClaimAndEnqueueAsync(
            admitted.PrincipalId,
            WesOperation.CreateTask,
            admitted.RequestId,
            hash,
            command,
            now,
            cancellationToken);
        return AcceptedClaim(claim);
    }

    public async Task<WesIngressResult> SubmitCancelAsync(
        string? externalTaskId,
        string? requestId,
        WesAuthenticatedPrincipal? principal,
        string? idempotencyKey,
        int protocolMajor,
        int protocolMinor,
        int schemaVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        WesCancelAdmissionResult admission = _validator.ValidateCancel(
            requestId,
            externalTaskId,
            principal,
            protocolMajor,
            protocolMinor,
            schemaVersion);
        if (!admission.Accepted)
        {
            return RejectedAdmission(admission.Code, admission.Retryable);
        }

        if (!string.Equals(
                idempotencyKey,
                admission.Command!.RequestId,
                StringComparison.Ordinal))
        {
            return RejectedAdmission("INVALID_REQUEST", retryable: false);
        }

        AdmittedWesCancelTaskCommand admitted = admission.Command;
        var command = new WesOutboxCommand(
            admitted.PrincipalId,
            WesOperation.CancelTask,
            admitted.RequestId,
            admitted.ExternalTaskId,
            PickupStationId: null,
            DropStationId: null,
            Priority: 0,
            Deadline: null,
            RequestedAt: now,
            new Dictionary<string, string>(StringComparer.Ordinal));
        string hash = WesRequestFingerprint.CreateCancel(admitted.ExternalTaskId);
        WesClaimResult claim = await _store.ClaimAndEnqueueAsync(
            admitted.PrincipalId,
            WesOperation.CancelTask,
            admitted.RequestId,
            hash,
            command,
            now,
            cancellationToken);
        return AcceptedClaim(claim);
    }

    private static WesIngressResult AcceptedClaim(WesClaimResult claim) =>
        claim.Status switch
        {
            WesClaimStatus.New => new(true, "REQUEST_ACCEPTED", false, null, claim),
            WesClaimStatus.Replay => new(true, "REPLAYED", false, null, claim),
            WesClaimStatus.InProgress =>
                new(true, "REQUEST_IN_PROGRESS", true, null, claim),
            WesClaimStatus.Conflict =>
                new(false, "DUPLICATE_REQUEST_CONFLICT", false, "同一幂等键的载荷不同。", claim),
            WesClaimStatus.CapacityExceeded =>
                new(false, "QUEUE_CAPACITY_EXCEEDED", true, "持久 outbox 已满。", claim),
            _ => throw new ArgumentOutOfRangeException(nameof(claim)),
        };

    private static WesIngressResult RejectedAdmission(string code, bool retryable) =>
        new(false, code, retryable, "请求未通过准入。", Claim: null);
}

/// <summary>规范化载荷哈希；认证头、传输头和 correlation id 不参与。</summary>
public static class WesRequestFingerprint
{
    public static string Create(WesExternalTaskRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var canonical = new
        {
            request.ExternalTaskId,
            request.PickupStationId,
            request.DropStationId,
            request.Priority,
            Deadline = request.Deadline?.ToUniversalTime().ToString("O"),
            RequestedAt = request.RequestedAt.ToUniversalTime().ToString("O"),
            Metadata = (request.Metadata ?? new Dictionary<string, string>())
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair => new[] { pair.Key, pair.Value })
                .ToArray(),
        };
        return Hash(JsonSerializer.Serialize(canonical));
    }

    public static string CreateCancel(string externalTaskId) =>
        Hash(JsonSerializer.Serialize(new { Operation = "CancelTask", externalTaskId }));

    private static string Hash(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
}
