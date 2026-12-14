using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Map;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public class WesTaskAdmissionTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.Parse("2026-12-02T10:00:00Z");

    [Fact]
    public void ValidRequest_UsesPrincipalFromAuthenticationContext()
    {
        WesAdmissionResult result = Validate(
            principal: Principal("principal-a", "tasks:write"));

        Assert.True(result.Accepted);
        Assert.Equal("ACCEPTED", result.Code);
        Assert.NotNull(result.Command);
        Assert.Equal("principal-a", result.Command!.PrincipalId);
        Assert.Equal("R-100", result.Command.RequestId);
        Assert.Equal("W-100", result.Command.ExternalTaskId);
    }

    [Fact]
    public void MissingPrincipalAndScope_AreRejectedWithoutCommand()
    {
        WesAdmissionResult anonymous = Validate(authenticated: false);
        WesAdmissionResult readOnly =
            Validate(principal: Principal("reader", "tasks:read"));

        Assert.False(anonymous.Accepted);
        Assert.Equal("AUTH_REQUIRED", anonymous.Code);
        Assert.Null(anonymous.Command);

        Assert.False(readOnly.Accepted);
        Assert.Equal("FORBIDDEN", readOnly.Code);
        Assert.Null(readOnly.Command);
    }

    [Fact]
    public void EmptyAuthenticatedPrincipal_IsRejected()
    {
        WesAdmissionResult result = Validate(
            principal: Principal(" ", "tasks:write"));

        Assert.False(result.Accepted);
        Assert.Equal("AUTH_REQUIRED", result.Code);
        Assert.Null(result.Command);
    }

    [Fact]
    public void UnsupportedProtocolAndSchema_HaveDistinctCodes()
    {
        WesAdmissionResult protocol = Validate(protocolMajor: 2);
        WesAdmissionResult schema = Validate(schemaVersion: 2);

        Assert.Equal("PROTOCOL_VERSION_UNSUPPORTED", protocol.Code);
        Assert.Equal("SCHEMA_VERSION_UNSUPPORTED", schema.Code);
        Assert.Null(protocol.Command);
        Assert.Null(schema.Command);
    }

    [Fact]
    public void UnknownOrWrongStationKinds_AreRejected()
    {
        WesAdmissionResult result = Validate(
            stationLookup: id => id == "D1" ? StationKind.Pickup : null);

        Assert.False(result.Accepted);
        Assert.Equal("STATION_NOT_FOUND", result.Code);
        Assert.Null(result.Command);
    }

    [Fact]
    public void ExpiredDeadlineAndOversizedMetadata_AreRejected()
    {
        WesAdmissionResult expired = Validate(
            deadline: Now.AddSeconds(-1));
        var metadata = Enumerable.Range(0, WesTaskAdmissionValidator.MaxMetadataEntries + 1)
            .ToDictionary(index => $"k{index}", index => $"v{index}");
        WesAdmissionResult oversized = Validate(metadata: metadata);

        Assert.Equal("DEADLINE_EXPIRED", expired.Code);
        Assert.Equal("INVALID_REQUEST", oversized.Code);
        Assert.Null(expired.Command);
        Assert.Null(oversized.Command);
    }

    [Fact]
    public void Validation_DoesNotMutateRequestMetadata()
    {
        var metadata = new Dictionary<string, string> { ["source"] = "test" };

        WesAdmissionResult result = Validate(metadata: metadata);
        metadata["source"] = "changed";

        Assert.True(result.Accepted);
        Assert.Equal("test", result.Command!.Metadata["source"]);
    }

    private static WesAdmissionResult Validate(
        WesAuthenticatedPrincipal? principal = null,
        int protocolMajor = WesTaskAdmissionValidator.SupportedProtocolMajor,
        int protocolMinor = WesTaskAdmissionValidator.MaxSupportedProtocolMinor,
        int schemaVersion = WesTaskAdmissionValidator.SupportedSchemaVersion,
        DateTimeOffset? deadline = null,
        IReadOnlyDictionary<string, string>? metadata = null,
        Func<string, StationKind?>? stationLookup = null,
        bool authenticated = true)
    {
        var request = new WesExternalTaskRequest(
            RequestId: "R-100",
            ExternalTaskId: "W-100",
            PickupStationId: "P1",
            DropStationId: "D1",
            Priority: 1,
            Deadline: deadline,
            RequestedAt: Now,
            Metadata: metadata);
        WesAuthenticatedPrincipal? effectivePrincipal = authenticated
            ? principal ?? Principal("principal-a", "tasks:write")
            : null;
        return new WesTaskAdmissionValidator().Validate(
            request,
            effectivePrincipal,
            protocolMajor,
            protocolMinor,
            schemaVersion,
            Now,
            stationLookup ?? DefaultStations);
    }

    private static WesAuthenticatedPrincipal Principal(string id, params string[] scopes) =>
        new(id, new HashSet<string>(scopes, StringComparer.Ordinal));

    private static StationKind? DefaultStations(string id) => id switch
    {
        "P1" => StationKind.Pickup,
        "D1" => StationKind.Drop,
        _ => null,
    };
}
