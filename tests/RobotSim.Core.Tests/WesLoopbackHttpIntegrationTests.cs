using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class WesLoopbackHttpIntegrationTests
{
    [Fact]
    public async Task LoopbackApi_CreateReplayConflictCancelAndQueries()
    {
        await using TestServer fixture = await TestServer.StartAsync();
        using HttpClient client = fixture.CreateClient();
        WesExternalTaskRequest request = CreateRequest(
            requestId: "R-1",
            externalTaskId: "W-1");

        HttpResponseMessage created = await SendCreateAsync(
            client,
            request,
            idempotencyKey: request.RequestId!);
        string firstBody = await created.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using JsonDocument firstJson = JsonDocument.Parse(firstBody);
        Assert.True(firstJson.RootElement.GetProperty("accepted").GetBoolean());
        Assert.Equal(
            "RCS-0001",
            firstJson.RootElement.GetProperty("rcsTaskId").GetString());

        HttpResponseMessage replay = await SendCreateAsync(
            client,
            request,
            idempotencyKey: request.RequestId!);
        string replayBody = await replay.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        using JsonDocument replayJson = JsonDocument.Parse(replayBody);
        Assert.Equal(
            "RCS-0001",
            replayJson.RootElement.GetProperty("rcsTaskId").GetString());
        Assert.Single(fixture.Application.CreatedCommands);

        WesExternalTaskRequest conflictRequest = request with
        {
            DropStationId = "D2",
        };
        HttpResponseMessage conflict = await SendCreateAsync(
            client,
            conflictRequest,
            idempotencyKey: request.RequestId!);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using JsonDocument conflictJson = JsonDocument.Parse(
            await conflict.Content.ReadAsStringAsync());
        Assert.Equal(
            "DUPLICATE_REQUEST_CONFLICT",
            conflictJson.RootElement.GetProperty("errorCode").GetString());

        HttpResponseMessage cancelled = await SendDeleteAsync(
            client,
            "W-1",
            idempotencyKey: "R-CANCEL");
        Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);

        HttpResponseMessage task = await SendGetAsync(client, "/api/v1/tasks/W-1");
        string taskBody = await task.Content.ReadAsStringAsync();
        Assert.True(
            task.StatusCode == HttpStatusCode.OK,
            $"任务查询返回 {(int)task.StatusCode}：{taskBody}" +
            $"；服务器：{fixture.LastRequestError ?? "-"}");
        using JsonDocument taskJson = JsonDocument.Parse(
            taskBody);
        Assert.Equal(
            "Cancelled",
            taskJson.RootElement.GetProperty("state").GetString());
        Assert.Equal(1, taskJson.RootElement.GetProperty("priority").GetInt32());

        HttpResponseMessage robots = await SendGetAsync(client, "/api/v1/robots");
        Assert.Equal(HttpStatusCode.OK, robots.StatusCode);
        using JsonDocument robotsJson = JsonDocument.Parse(
            await robots.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Array, robotsJson.RootElement.ValueKind);
        Assert.Single(robotsJson.RootElement.EnumerateArray());

        HttpResponseMessage metrics = await SendGetAsync(
            client,
            "/api/v1/metrics/summary");
        Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
        using JsonDocument metricsJson = JsonDocument.Parse(
            await metrics.Content.ReadAsStringAsync());
        Assert.Equal(
            "rcs-metrics-v1",
            metricsJson.RootElement.GetProperty("schemaVersion").GetString());
        JsonElement[] samples = metricsJson.RootElement
            .GetProperty("metrics")
            .EnumerateArray()
            .ToArray();
        Assert.Equal(21, samples.Length);
        Assert.Equal(
            samples.Length,
            samples.Select(sample =>
                    sample.GetProperty("definition")
                        .GetProperty("metricId")
                        .GetString())
                .Distinct(StringComparer.Ordinal)
                .Count());

        AssertMetricMetadata(
            samples,
            MetricRegistry.FrontierPathPlanningId,
            MetricAggregation.Cumulative,
            MetricSource.Planning);
        AssertMetricMetadata(
            samples,
            MetricRegistry.FrontierPathAcceptedId,
            MetricAggregation.Cumulative,
            MetricSource.Planning);
    }

    [Fact]
    public async Task BadVersionAndIdempotencyMismatch_AreRejectedWithoutTask()
    {
        await using TestServer fixture = await TestServer.StartAsync();
        using HttpClient client = fixture.CreateClient();
        WesExternalTaskRequest request = CreateRequest("R-2", "W-2");

        HttpResponseMessage badProtocol = await SendCreateAsync(
            client,
            request,
            idempotencyKey: request.RequestId!,
            protocolVersion: "2.0");
        Assert.Equal(HttpStatusCode.UpgradeRequired, badProtocol.StatusCode);

        HttpResponseMessage badSchema = await SendCreateAsync(
            client,
            request,
            idempotencyKey: request.RequestId!,
            schemaVersion: "2");
        Assert.Equal(HttpStatusCode.UnsupportedMediaType, badSchema.StatusCode);

        HttpResponseMessage mismatch = await SendCreateAsync(
            client,
            request,
            idempotencyKey: "different-key");
        Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
        Assert.Empty(fixture.Application.CreatedCommands);
    }

    [Fact]
    public async Task MissingVersionHeaders_RequireNegotiation()
    {
        await using TestServer fixture = await TestServer.StartAsync();
        using HttpClient client = fixture.CreateClient();
        using var message = new HttpRequestMessage(HttpMethod.Get, "/api/v1/robots");

        HttpResponseMessage response = await client.SendAsync(message);
        using JsonDocument json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal(
            "VERSION_NEGOTIATION_REQUIRED",
            json.RootElement.GetProperty("errorCode").GetString());
    }

    [Fact]
    public async Task ClientDisconnect_DoesNotCreateDuplicateTaskAndReplayRecovers()
    {
        await using TestServer fixture = await TestServer.StartAsync();
        fixture.Application.CreateDelay = TimeSpan.FromMilliseconds(300);
        WesExternalTaskRequest request = CreateRequest("R-3", "W-3");

        using (var timeoutClient = fixture.CreateClient(
                   TimeSpan.FromMilliseconds(50)))
        {
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                SendCreateAsync(
                    timeoutClient,
                    request,
                    idempotencyKey: request.RequestId!));
        }

        await Task.Delay(450);
        fixture.Application.CreateDelay = TimeSpan.Zero;
        using HttpClient client = fixture.CreateClient();
        HttpResponseMessage replay = await SendCreateAsync(
            client,
            request,
            idempotencyKey: request.RequestId!);

        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Single(fixture.Application.CreatedCommands);
    }

    [Fact]
    public async Task SlowWesRequest_DoesNotStopSimulationTicks()
    {
        await using TestServer fixture = await TestServer.StartAsync();
        fixture.Application.CreateDelay = TimeSpan.FromMilliseconds(350);
        using HttpClient client = fixture.CreateClient(TimeSpan.FromSeconds(5));

        FleetSimulation fleet = CreateFleet();
        using var host = new SimulationHost(fleet, 0.05, maxStepsPerAdvance: 5);
        host.Start();
        Assert.True(
            SpinWait.SpinUntil(() => host.TotalSteps > 0, TimeSpan.FromSeconds(2)));
        long before = host.TotalSteps;

        Task<HttpResponseMessage> request = SendCreateAsync(
            client,
            CreateRequest("R-SLOW", "W-SLOW"),
            idempotencyKey: "R-SLOW");
        Thread.Sleep(150);

        Assert.True(host.TotalSteps > before);
        Assert.Equal(SimulationRunState.Running, host.RunState);
        HttpResponseMessage response = await request;
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    [Fact]
    public async Task Capabilities_ExplicitlyIdentifyDevelopmentLoopback()
    {
        await using TestServer fixture = await TestServer.StartAsync();
        using HttpClient client = fixture.CreateClient();

        HttpResponseMessage response = await client.GetAsync(
            "/api/v1/system/capabilities");
        using JsonDocument json = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(
            "DevelopmentLoopback",
            json.RootElement.GetProperty("profile").GetString());
        Assert.Contains(
            "DevelopmentLoopbackAnonymous",
            json.RootElement.GetProperty("authenticationProfiles")
                .EnumerateArray()
                .Select(value => value.GetString()));
    }

    [Fact]
    public async Task LoopbackApi_WritesAndCancelsActualSortingDispatcherTask()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            executionPort: new FleetTaskExecutionPort(
                fleet,
                TaskPathPreparationMode.None));
        var application = new SortingWesApplicationAdapter(
            fleet,
            dispatcher,
            stations);

        int port = GetFreeTestPort();
        string prefix = $"http://127.0.0.1:{port}/";
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RcsRobotSimulation",
            Guid.NewGuid().ToString("N"));
        await using var server = new WesLoopbackHttpServer(
            new WesLoopbackServerOptions { Prefix = prefix },
            new FileWesReliabilityStore(Path.Combine(directory, "wes.json")),
            application,
            id => stations.FindById(id)?.Kind);
        await server.StartAsync();

        try
        {
            using var client = new HttpClient
            {
                BaseAddress = new Uri(prefix),
                Timeout = TimeSpan.FromSeconds(5),
            };
            HttpResponseMessage created = await SendCreateAsync(
                client,
                CreateRequest("R-REAL", "W-REAL"),
                idempotencyKey: "R-REAL");
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);

            Core.Tasks.SortingTask task = Assert.Single(dispatcher.Tasks);
            Assert.Equal(TaskState.Created, task.State);
            Assert.Equal(1, task.Priority);

            FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
            dispatcher.Step(
                fleetSnapshot.Robots,
                0.05,
                fleetSnapshot.SimulatedSeconds);
            fleet.Step();

            HttpResponseMessage metrics = await SendGetAsync(
                client,
                "/api/v1/metrics/summary");
            Assert.Equal(HttpStatusCode.OK, metrics.StatusCode);
            using JsonDocument metricsJson = JsonDocument.Parse(
                await metrics.Content.ReadAsStringAsync());
            JsonElement[] samples = metricsJson.RootElement
                .GetProperty("metrics")
                .EnumerateArray()
                .ToArray();
            JsonElement frontierPlanning = GetMetricSample(
                samples,
                MetricRegistry.FrontierPathPlanningId);
            JsonElement frontierAccepted = GetMetricSample(
                samples,
                MetricRegistry.FrontierPathAcceptedId);
            Assert.Equal(1, frontierPlanning.GetProperty("value").GetDouble());
            Assert.Equal(1, frontierAccepted.GetProperty("value").GetDouble());

            HttpResponseMessage cancelled = await SendDeleteAsync(
                client,
                "W-REAL",
                idempotencyKey: "R-REAL-CANCEL");
            Assert.Equal(HttpStatusCode.OK, cancelled.StatusCode);
            Assert.Equal(TaskState.Cancelled, task.State);
        }
        finally
        {
            await server.StopAsync();
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task LoopbackTaskQuery_ReturnsExecutionFailureCode()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            executionPort: new RejectingExecutionPort());
        var application = new SortingWesApplicationAdapter(fleet, dispatcher, stations);
        int port = GetFreeTestPort();
        string prefix = $"http://127.0.0.1:{port}/";

        await using var server = new WesLoopbackHttpServer(
            new WesLoopbackServerOptions { Prefix = prefix },
            new InMemoryWesReliabilityStore(),
            application,
            id => stations.FindById(id)?.Kind);
        await server.StartAsync();

        using var client = new HttpClient
        {
            BaseAddress = new Uri(prefix),
            Timeout = TimeSpan.FromSeconds(5),
        };
        HttpResponseMessage created = await SendCreateAsync(
            client,
            CreateRequest("R-FAIL", "W-FAIL"),
            idempotencyKey: "R-FAIL");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        fleet.Step();
        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        dispatcher.Step(fleetSnapshot.Robots, 0.05, fleetSnapshot.SimulatedSeconds);

        HttpResponseMessage queried = await SendGetAsync(client, "/api/v1/tasks/W-FAIL");
        Assert.Equal(HttpStatusCode.OK, queried.StatusCode);
        using JsonDocument json = JsonDocument.Parse(
            await queried.Content.ReadAsStringAsync());
        Assert.Equal("Failed", json.RootElement.GetProperty("state").GetString());
        Assert.Equal(
            "EXEC_REJECTED",
            json.RootElement.GetProperty("failureCode").GetString());

        await server.StopAsync();
    }

    [Fact]
    public async Task LoopbackTaskQuery_ReturnsDeviceExecutionFailureWithoutTaskFailure()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            devicePortFactory: robot => new RejectingDevicePort(robot));
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var dispatcher = new SortingDispatcher(fleet, map, stations);
        var application = new SortingWesApplicationAdapter(fleet, dispatcher, stations);
        int port = GetFreeTestPort();
        string prefix = $"http://127.0.0.1:{port}/";

        await using var server = new WesLoopbackHttpServer(
            new WesLoopbackServerOptions { Prefix = prefix },
            new InMemoryWesReliabilityStore(),
            application,
            id => stations.FindById(id)?.Kind);
        await server.StartAsync();

        using var client = new HttpClient
        {
            BaseAddress = new Uri(prefix),
            Timeout = TimeSpan.FromSeconds(5),
        };
        HttpResponseMessage created = await SendCreateAsync(
            client,
            CreateRequest("R-DEVICE", "W-DEVICE"),
            idempotencyKey: "R-DEVICE");
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);

        FleetSnapshot fleetSnapshot = fleet.GetSnapshot();
        dispatcher.Step(fleetSnapshot.Robots, 0.05, fleetSnapshot.SimulatedSeconds);
        fleet.Step();

        HttpResponseMessage queried = await SendGetAsync(client, "/api/v1/tasks/W-DEVICE");
        Assert.Equal(HttpStatusCode.OK, queried.StatusCode);
        using JsonDocument json = JsonDocument.Parse(
            await queried.Content.ReadAsStringAsync());
        JsonElement task = json.RootElement;
        Assert.NotEqual("Failed", task.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, task.GetProperty("failureCode").ValueKind);
        Assert.Equal(
            "DEVICE_REJECTED",
            task.GetProperty("executionFailureCode").GetString());
        Assert.False(
            string.IsNullOrWhiteSpace(
                task.GetProperty("executionFailureDetail").GetString()));

        await server.StopAsync();
    }

    [Fact]
    public void NonLoopbackPrefix_IsRejectedBeforeListening()
    {
        Assert.Throws<ArgumentException>(() =>
            new WesLoopbackHttpServer(
                new WesLoopbackServerOptions
                {
                    Prefix = "http://0.0.0.0:5199/",
                },
                new InMemoryWesReliabilityStore(),
                new WesTestApplication(),
                _ => null));
    }

    private static WesExternalTaskRequest CreateRequest(
        string requestId,
        string externalTaskId) =>
        new(
            requestId,
            externalTaskId,
            "P1",
            "D1",
            Priority: 1,
            Deadline: DateTimeOffset.UtcNow.AddMinutes(5),
            RequestedAt: DateTimeOffset.UtcNow,
            new Dictionary<string, string> { ["source"] = "integration-test" });

    private static void AssertMetricMetadata(
        IReadOnlyList<JsonElement> samples,
        string metricId,
        MetricAggregation aggregation,
        MetricSource source)
    {
        JsonElement sample = GetMetricSample(samples, metricId);
        Assert.Equal(0, sample.GetProperty("value").GetDouble());
        Assert.Equal(1, sample.GetProperty("sampleCount").GetInt64());
        JsonElement definition = sample.GetProperty("definition");
        Assert.Equal("次", definition.GetProperty("unit").GetString());
        Assert.Equal(
            nameof(MetricTimeBasis.Count),
            definition.GetProperty("timeBasis").GetString());
        Assert.Equal(
            aggregation.ToString(),
            definition.GetProperty("aggregation").GetString());
        Assert.Equal(
            source.ToString(),
            definition.GetProperty("source").GetString());
        Assert.Equal(
            nameof(MetricMaturity.Implemented),
            definition.GetProperty("maturity").GetString());
    }

    private static JsonElement GetMetricSample(
        IReadOnlyList<JsonElement> samples,
        string metricId) =>
        Assert.Single(samples, candidate =>
            string.Equals(
                candidate.GetProperty("definition")
                    .GetProperty("metricId")
                    .GetString(),
                metricId,
                StringComparison.Ordinal));

    private static async Task<HttpResponseMessage> SendCreateAsync(
        HttpClient client,
        WesExternalTaskRequest request,
        string idempotencyKey,
        string protocolVersion = "1.0",
        string schemaVersion = "1")
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Post,
            "/api/v1/tasks")
        {
            Content = JsonContent.Create(request),
        };
        AddVersionHeaders(message, protocolVersion, schemaVersion);
        message.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(message);
    }

    private static async Task<HttpResponseMessage> SendDeleteAsync(
        HttpClient client,
        string externalTaskId,
        string idempotencyKey)
    {
        using var message = new HttpRequestMessage(
            HttpMethod.Delete,
            $"/api/v1/tasks/{externalTaskId}");
        AddVersionHeaders(message);
        message.Headers.Add("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(message);
    }

    private static async Task<HttpResponseMessage> SendGetAsync(
        HttpClient client,
        string path)
    {
        using var message = new HttpRequestMessage(HttpMethod.Get, path);
        AddVersionHeaders(message);
        return await client.SendAsync(message);
    }

    private static void AddVersionHeaders(
        HttpRequestMessage request,
        string protocolVersion = "1.0",
        string schemaVersion = "1")
    {
        request.Headers.Add("X-Protocol-Version", protocolVersion);
        request.Headers.Add("X-Schema-Version", schemaVersion);
        request.Headers.Add("X-Correlation-Id", Guid.NewGuid().ToString("N"));
    }

    private static FleetSimulation CreateFleet()
    {
        var map = new GridMap(20, 20, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        WorldPosition center = map.GetCellCenter(new GridPosition(5, 5));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        return fleet;
    }

    private static int GetFreeTestPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    private sealed class TestServer : IAsyncDisposable
    {
        private readonly WesLoopbackHttpServer _server;
        private readonly string _directory;

        private TestServer(
            WesLoopbackHttpServer server,
            WesTestApplication application,
            string directory,
            string prefix)
        {
            _server = server;
            Application = application;
            _directory = directory;
            Prefix = prefix;
        }

        public WesTestApplication Application { get; }

        public string? LastRequestError => _server.LastRequestError;

        public string Prefix { get; }

        public static async Task<TestServer> StartAsync()
        {
            int port = GetFreePort();
            string prefix = $"http://127.0.0.1:{port}/";
            string directory = Path.Combine(
                Path.GetTempPath(),
                "RcsRobotSimulation",
                Guid.NewGuid().ToString("N"));
            var store = new FileWesReliabilityStore(
                Path.Combine(directory, "wes-state.json"),
                outboxCapacity: 16);
            var application = new WesTestApplication();
            var server = new WesLoopbackHttpServer(
                new WesLoopbackServerOptions
                {
                    Prefix = prefix,
                    Profile = "DevelopmentLoopback",
                },
                store,
                application,
                id => id switch
                {
                    "P1" or "P2" => StationKind.Pickup,
                    "D1" or "D2" => StationKind.Drop,
                    _ => null,
                });
            await server.StartAsync();
            return new TestServer(server, application, directory, prefix);
        }

        public HttpClient CreateClient(TimeSpan? timeout = null)
        {
            var client = new HttpClient
            {
                BaseAddress = new Uri(Prefix),
                Timeout = timeout ?? TimeSpan.FromSeconds(5),
            };
            return client;
        }

        public async ValueTask DisposeAsync()
        {
            await _server.DisposeAsync();
            if (Directory.Exists(_directory))
            {
                Directory.Delete(_directory, recursive: true);
            }
        }

        private static int GetFreePort()
        {
            var listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            int port = ((IPEndPoint)listener.LocalEndpoint).Port;
            listener.Stop();
            return port;
        }
    }

    private sealed class RejectingExecutionPort : ITaskExecutionCommandPort
    {
        public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff) =>
            TaskExecutionHandoffResult.Rejected("EXEC_REJECTED", "注入拒绝");
    }

    private sealed class RejectingDevicePort : IRobotDevicePort
    {
        private readonly SimulationDeviceAdapter _inner;

        public RejectingDevicePort(AgvRobot robot)
        {
            RobotId = robot.RobotId;
            _inner = new SimulationDeviceAdapter(robot);
        }

        public string RobotId { get; }

        public DeviceCommandResult TrySubmit(RobotCommand command) =>
            new(DeviceCommandAcceptance.Rejected, "注入设备拒绝");

        public DeviceRobotState CaptureState() => _inner.CaptureState();
    }
}
