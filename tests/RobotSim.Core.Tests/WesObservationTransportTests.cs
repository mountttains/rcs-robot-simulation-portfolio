using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Tests;

public class WesObservationTransportTests
{
    [Fact]
    public async Task TcpReliableEvents_ReturnOrderedEventsAfterCursor()
    {
        var journal = new BoundedWesEventJournal(capacity: 8);
        Append(journal, "A");
        Append(journal, "B");
        Append(journal, "C");
        await using var server = new WesLoopbackTcpEventServer(journal);
        await server.StartAsync();

        WesTcpEventResponse response = await SendTcpRequestAsync(
            server.Port,
            new WesTcpEventRequest("1.0", 1, Cursor: 1));

        Assert.Equal("OK", response.Status);
        Assert.Equal(new long[] { 2, 3 }, response.Events.Select(item => item.Sequence));
        Assert.Equal(new[] { "B", "C" }, response.Events.Select(item => item.Payload));
    }

    [Fact]
    public async Task TcpExpiredCursor_ReturnsExplicitError()
    {
        var journal = new BoundedWesEventJournal(capacity: 2);
        for (int i = 1; i <= 4; i++)
        {
            Append(journal, i.ToString());
        }

        await using var server = new WesLoopbackTcpEventServer(journal);
        await server.StartAsync();
        WesTcpEventResponse response = await SendTcpRequestAsync(
            server.Port,
            new WesTcpEventRequest("1.0", 1, Cursor: 1));

        Assert.Equal("CursorExpired", response.Status);
        Assert.Equal("EVENT_CURSOR_EXPIRED", response.ErrorCode);
        Assert.Empty(response.Events);
    }

    [Fact]
    public async Task TcpFollowingConnection_SendsNewEventsInOrder()
    {
        var journal = new BoundedWesEventJournal(capacity: 16);
        Append(journal, "A");
        Append(journal, "B");
        await using var server = new WesLoopbackTcpEventServer(journal);
        await server.StartAsync();

        using var client = new TcpClient();
        await client.ConnectAsync(
            System.Net.IPAddress.Loopback,
            server.Port);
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
                new WesTcpEventRequest("1.0", 1, Cursor: 0, Follow: true)));
        WesTcpEventResponse initial = JsonSerializer.Deserialize<WesTcpEventResponse>(
            await reader.ReadLineAsync() ?? string.Empty,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(new long[] { 1, 2 }, initial.Events.Select(item => item.Sequence));

        Append(journal, "C");
        WesTcpEventFrame frame = JsonSerializer.Deserialize<WesTcpEventFrame>(
            await reader.ReadLineAsync() ?? string.Empty,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.Equal("Event", frame.FrameType);
        Assert.Equal(3, frame.Event!.Sequence);
        Assert.Equal("C", frame.Event.Payload);
    }

    [Fact]
    public async Task TcpFollowingConnection_StopsAtUnacknowledgedWindow()
    {
        var journal = new BoundedWesEventJournal(capacity: 16);
        for (int i = 1; i <= 5; i++)
        {
            Append(journal, i.ToString());
        }

        await using var server = new WesLoopbackTcpEventServer(
            journal,
            port: 0,
            maxUnacknowledgedEvents: 2);
        await server.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(System.Net.IPAddress.Loopback, server.Port);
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
                new WesTcpEventRequest("1.0", 1, Cursor: 0, Follow: true)));
        WesTcpEventResponse initial = JsonSerializer.Deserialize<WesTcpEventResponse>(
            await reader.ReadLineAsync() ?? string.Empty,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;

        Assert.Equal(new long[] { 1, 2 }, initial.Events.Select(item => item.Sequence));

        await writer.WriteLineAsync(
            JsonSerializer.Serialize(new WesTcpAckRequest(2)));
        WesTcpEventFrame first = ReadFrame(await reader.ReadLineAsync());
        WesTcpEventFrame second = ReadFrame(await reader.ReadLineAsync());
        Assert.Equal(new long[] { 3, 4 }, new[]
        {
            first.Event!.Sequence,
            second.Event!.Sequence,
        });

        await writer.WriteLineAsync(
            JsonSerializer.Serialize(new WesTcpAckRequest(4)));
        WesTcpEventFrame third = ReadFrame(await reader.ReadLineAsync());
        Assert.Equal(5, third.Event!.Sequence);
    }

    [Fact]
    public async Task UdpSink_AcceptsObservationAndRejectsControlMessage()
    {
        await using var server = new WesLoopbackUdpObservationServer();
        await server.StartAsync();
        using var client = new UdpClient();
        byte[] observation = Encoding.UTF8.GetBytes(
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
        await client.SendAsync(
            observation,
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, server.Port));
        Assert.True(
            SpinWait.SpinUntil(
                () => server.Latest is not null,
                TimeSpan.FromSeconds(2)));
        WesUdpRobotObservation accepted = server.Latest!;

        byte[] command = Encoding.UTF8.GetBytes(
            """
            {
              "messageType": "createTask",
              "protocolMajor": 1,
              "schemaVersion": 1,
              "robotId": "R01",
              "sequence": 51
            }
            """);
        await client.SendAsync(
            command,
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, server.Port));
        Assert.True(
            SpinWait.SpinUntil(
                () => server.RejectedDatagrams == 1,
                TimeSpan.FromSeconds(2)));

        Assert.Equal(accepted, server.Latest);
        Assert.Equal("R01", server.Latest!.RobotId);
    }

    [Fact]
    public async Task SlowTcpSubscriber_DoesNotBlockJournalOrSimulationTicks()
    {
        var journal = new BoundedWesEventJournal(capacity: 1024);
        await using var server = new WesLoopbackTcpEventServer(journal);
        await server.StartAsync();
        using var client = new TcpClient();
        await client.ConnectAsync(
            System.Net.IPAddress.Loopback,
            server.Port);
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
                new WesTcpEventRequest("1.0", 1, Cursor: 0, Follow: true)));
        _ = await reader.ReadLineAsync();

        Core.Map.GridMap map = CreateMap();
        var fleet = new Core.Simulation.FleetSimulation(
            map,
            new Core.Traffic.IntersectionMap(map),
            0.05);
        using var host = new Core.Simulation.SimulationHost(
            fleet,
            0.05,
            maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.TotalSteps > 0, TimeSpan.FromSeconds(2)));
        long beforeTicks = host.TotalSteps;

        string largePayload = new(
            'x',
            BoundedWesEventJournal.MaxPayloadCharacters);
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 128; i++)
        {
            Append(journal, largePayload);
        }

        stopwatch.Stop();
        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(2),
            $"慢订阅者阻塞了 journal append：{stopwatch.Elapsed}。");
        Assert.True(
            SpinWait.SpinUntil(
                () => host.TotalSteps > beforeTicks,
                TimeSpan.FromSeconds(2)),
            "慢 TCP 订阅者阻塞了 SIM tick。");
    }

    [Fact]
    public async Task UdpPublisher_SendsReadOnlyRobotObservation()
    {
        using var receiver = new UdpClient(
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        int port = ((System.Net.IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        var metrics = MetricRegistry.CreateSnapshot(
            7,
            new ThroughputSnapshot(0, 0, 0, 0, null),
            new Core.Simulation.FleetRuntimeMetrics());
        var snapshot = new WesApplicationSnapshot(
            7,
            14,
            0.7,
            Array.Empty<WesTaskView>(),
            new[]
            {
                new WesRobotView(
                    "R01",
                    new Pose2D(1.5, 2.5, 0.5),
                    new GridPosition(4, 2),
                    "Executing",
                    1.2,
                    CurrentTaskId: null,
                    Sequence: 7,
                    SampleSimTime: 0.7),
            },
            metrics);
        await using var publisher = new WesLoopbackUdpObservationPublisher(
            () => snapshot,
            port,
            frequencyHz: 20);

        await publisher.StartAsync();
        UdpReceiveResult received = await receiver.ReceiveAsync()
            .WaitAsync(TimeSpan.FromSeconds(2));
        bool decoded = WesUdpObservationDecoder.TryDecode(
            received.Buffer,
            out WesUdpRobotObservation? observation,
            out string code);

        Assert.True(decoded);
        Assert.Equal("ACCEPTED", code);
        Assert.Equal("R01", observation!.RobotId);
        Assert.Equal("Executing", observation.State);
        Assert.Equal(7, observation.Sequence);
    }

    [Fact]
    public async Task UdpPublisher_IgnoresInboundCommandsAndContinuesPublishing()
    {
        var application = new WesTestApplication();
        WesApplicationSnapshot before = application.CaptureSnapshot();
        using var receiver = new UdpClient(
            new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        int port = ((System.Net.IPEndPoint)receiver.Client.LocalEndPoint!).Port;
        await using var publisher = new WesLoopbackUdpObservationPublisher(
            application.CaptureSnapshot,
            port,
            frequencyHz: 20);

        await publisher.StartAsync();
        UdpReceiveResult first = await receiver.ReceiveAsync()
            .WaitAsync(TimeSpan.FromSeconds(2));
        byte[] forgedCommand = Encoding.UTF8.GetBytes(
            """
            {
              "messageType": "createTask",
              "protocolMajor": 1,
              "schemaVersion": 1,
              "externalTaskId": "W-UDP-CONTROL"
            }
            """);

        await receiver.SendAsync(forgedCommand, first.RemoteEndPoint);
        UdpReceiveResult second = await receiver.ReceiveAsync()
            .WaitAsync(TimeSpan.FromSeconds(2));
        WesApplicationSnapshot after = application.CaptureSnapshot();

        Assert.True(
            WesUdpObservationDecoder.TryDecode(
                second.Buffer,
                out WesUdpRobotObservation? observation,
                out _));
        Assert.Equal("robotObservation", DecodeMessageType(second.Buffer));
        Assert.Equal("R01", observation!.RobotId);
        Assert.Empty(application.CreatedCommands);
        Assert.Equal(before.Tasks.Count, after.Tasks.Count);
    }

    private static void Append(BoundedWesEventJournal journal, string payload) =>
        journal.Append(new WesEvent(
            0,
            "TEST",
            "Info",
            RcsTaskId: null,
            ExternalTaskId: null,
            SimulatedSeconds: 1.0,
            Payload: payload));

    private static WesTcpEventFrame ReadFrame(string? line) =>
        JsonSerializer.Deserialize<WesTcpEventFrame>(
            line ?? string.Empty,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
        ?? throw new InvalidOperationException("TCP 事件帧为空或格式错误。");

    private static string? DecodeMessageType(byte[] payload) =>
        JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(payload)
            ?.TryGetValue("messageType", out JsonElement value) == true
            ? value.GetString()
            : null;

    private static Core.Map.GridMap CreateMap() =>
        new(10, 10, 0.55);

    private static async Task<WesTcpEventResponse> SendTcpRequestAsync(
        int port,
        WesTcpEventRequest request)
    {
        using var client = new TcpClient();
        await client.ConnectAsync(
            System.Net.IPAddress.Loopback,
            port);
        await using NetworkStream stream = client.GetStream();
        using var writer = new StreamWriter(
            stream,
            new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
            leaveOpen: true)
        {
            AutoFlush = true,
        };
        await writer.WriteLineAsync(JsonSerializer.Serialize(request));

        using var reader = new StreamReader(stream);
        string? response = await reader.ReadLineAsync();
        return JsonSerializer.Deserialize<WesTcpEventResponse>(
            response ?? string.Empty,
            new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidOperationException("TCP 响应为空或格式错误。");
    }
}
