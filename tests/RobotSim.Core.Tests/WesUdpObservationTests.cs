using System.Text;
using RobotSim.Core.Adapters.Wes;

namespace RobotSim.Core.Tests;

public class WesUdpObservationTests
{
    [Fact]
    public void RobotObservation_DecodesAsReadOnlyValue()
    {
        byte[] payload = Encoding.UTF8.GetBytes(
            """
            {
              "messageType": "robotObservation",
              "protocolMajor": 1,
              "schemaVersion": 1,
              "robotId": "R01",
              "xMeters": 1.5,
              "yMeters": 2.5,
              "thetaRadians": 0.5,
              "speedMps": 1.2,
              "state": "Executing",
              "sampleSimTime": 10.0,
              "sequence": 50
            }
            """);

        bool accepted = WesUdpObservationDecoder.TryDecode(
            payload,
            out WesUdpRobotObservation? observation,
            out string code);

        Assert.True(accepted);
        Assert.Equal("ACCEPTED", code);
        Assert.Equal("R01", observation!.RobotId);
        Assert.Equal(50, observation.Sequence);
    }

    [Fact]
    public void UdpCommandMessage_IsRejectedAndCannotReachApplication()
    {
        var application = new WesTestApplication();
        WesApplicationSnapshot before = application.CaptureSnapshot();
        byte[] payload = Encoding.UTF8.GetBytes(
            """
            {
              "messageType": "createTask",
              "protocolMajor": 1,
              "schemaVersion": 1,
              "robotId": "R01",
              "externalTaskId": "W-CONTROL"
            }
            """);

        bool accepted = WesUdpObservationDecoder.TryDecode(
            payload,
            out WesUdpRobotObservation? observation,
            out string code);
        WesApplicationSnapshot after = application.CaptureSnapshot();

        Assert.False(accepted);
        Assert.Null(observation);
        Assert.Equal("INVALID_REQUEST", code);
        Assert.Equal(before.Tasks.Count, after.Tasks.Count);
        Assert.Empty(application.CreatedCommands);
    }
}
