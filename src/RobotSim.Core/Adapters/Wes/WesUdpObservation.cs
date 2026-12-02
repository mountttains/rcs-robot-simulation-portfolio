using System.Text.Json;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>UDP 允许承载的唯一消息：机器人只读观测。</summary>
public sealed record WesUdpRobotObservation(
    string RobotId,
    double XMeters,
    double YMeters,
    double ThetaRadians,
    double SpeedMps,
    string State,
    double SampleSimTime,
    long Sequence);

/// <summary>UDP 解码器没有应用端口依赖，因此不可能通过该通道修改任务。</summary>
public static class WesUdpObservationDecoder
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    public static bool TryDecode(
        ReadOnlySpan<byte> payload,
        out WesUdpRobotObservation? observation,
        out string errorCode)
    {
        try
        {
            UdpEnvelope? envelope = JsonSerializer.Deserialize<UdpEnvelope>(
                payload,
                Options);
            if (envelope is null
                || !string.Equals(
                    envelope.MessageType,
                    "robotObservation",
                    StringComparison.Ordinal)
                || envelope.ProtocolMajor != WesTaskAdmissionValidator.SupportedProtocolMajor
                || envelope.SchemaVersion != WesTaskAdmissionValidator.SupportedSchemaVersion
                || string.IsNullOrWhiteSpace(envelope.RobotId))
            {
                observation = null;
                errorCode = "INVALID_REQUEST";
                return false;
            }

            observation = new WesUdpRobotObservation(
                envelope.RobotId!,
                envelope.XMeters,
                envelope.YMeters,
                envelope.ThetaRadians,
                envelope.SpeedMps,
                envelope.State ?? "Unknown",
                envelope.SampleSimTime,
                envelope.Sequence);
            errorCode = "ACCEPTED";
            return true;
        }
        catch (JsonException)
        {
            observation = null;
            errorCode = "INVALID_REQUEST";
            return false;
        }
    }

    private sealed class UdpEnvelope
    {
        public string? MessageType { get; init; }

        public int ProtocolMajor { get; init; }

        public int SchemaVersion { get; init; }

        public string? RobotId { get; init; }

        public double XMeters { get; init; }

        public double YMeters { get; init; }

        public double ThetaRadians { get; init; }

        public double SpeedMps { get; init; }

        public string? State { get; init; }

        public double SampleSimTime { get; init; }

        public long Sequence { get; init; }
    }
}
