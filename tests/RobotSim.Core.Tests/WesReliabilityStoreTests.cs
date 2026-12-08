using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public class WesReliabilityStoreTests
{
    private static readonly DateTimeOffset Now =
        DateTimeOffset.Parse("2026-12-02T10:00:00Z");

    [Fact]
    public async Task SameKeySameHash_ReplaysStoredResult()
    {
        var store = new InMemoryWesReliabilityStore();
        WesOutboxCommand command = CreateCommand("R-1", "W-1");
        WesClaimResult first = await store.ClaimAndEnqueueAsync(
            command.PrincipalId,
            command.Operation,
            command.RequestId,
            "hash-a",
            command,
            Now);
        Assert.Equal(WesClaimStatus.New, first.Status);
        await store.CompleteAsync(
            first.Entry!.OutboxId,
            WesCommandExecutionResult.Accept("RCS-1"),
            Now);

        WesClaimResult replay = await store.ClaimAndEnqueueAsync(
            command.PrincipalId,
            command.Operation,
            command.RequestId,
            "hash-a",
            command,
            Now.AddSeconds(1));

        Assert.Equal(WesClaimStatus.Replay, replay.Status);
        Assert.Equal("RCS-1", replay.Record!.RcsTaskId);
        Assert.Empty(await store.ReadPendingAsync(10));
    }

    [Fact]
    public async Task SameKeyDifferentHash_ReturnsConflict()
    {
        var store = new InMemoryWesReliabilityStore();
        WesOutboxCommand command = CreateCommand("R-1", "W-1");
        await store.ClaimAndEnqueueAsync(
            command.PrincipalId,
            command.Operation,
            command.RequestId,
            "hash-a",
            command,
            Now);

        WesClaimResult conflict = await store.ClaimAndEnqueueAsync(
            command.PrincipalId,
            command.Operation,
            command.RequestId,
            "hash-b",
            command,
            Now.AddSeconds(1));

        Assert.Equal(WesClaimStatus.Conflict, conflict.Status);
        Assert.Single(await store.ReadPendingAsync(10));
    }

    [Fact]
    public async Task FullOutbox_DoesNotPersistTransientRejection()
    {
        var store = new InMemoryWesReliabilityStore(outboxCapacity: 1);
        WesOutboxCommand first = CreateCommand("R-1", "W-1");
        WesOutboxCommand second = CreateCommand("R-2", "W-2");

        Assert.Equal(
            WesClaimStatus.New,
            (await store.ClaimAndEnqueueAsync(
                first.PrincipalId,
                first.Operation,
                first.RequestId,
                "hash-1",
                first,
                Now)).Status);
        Assert.Equal(
            WesClaimStatus.CapacityExceeded,
            (await store.ClaimAndEnqueueAsync(
                second.PrincipalId,
                second.Operation,
                second.RequestId,
                "hash-2",
                second,
                Now)).Status);
        Assert.Null(await store.GetRecordAsync(
            second.PrincipalId,
            second.Operation,
            second.RequestId));
    }

    [Fact]
    public async Task QueueCapacityRejection_IsRetryableWithoutPersistentRejection()
    {
        var store = new InMemoryWesReliabilityStore(outboxCapacity: 1);
        WesOutboxCommand first = CreateCommand("R-1", "W-1");
        WesClaimResult claimed = await store.ClaimAndEnqueueAsync(
            first.PrincipalId,
            first.Operation,
            first.RequestId,
            "hash-1",
            first,
            Now);
        var ingress = new WesIngressService(
            store,
            id => id switch
            {
                "P1" => StationKind.Pickup,
                "D1" => StationKind.Drop,
                _ => null,
            });
        WesExternalTaskRequest request = CreateExternalRequest("R-2", "W-2");
        WesAuthenticatedPrincipal principal = Principal();

        WesIngressResult rejected = await ingress.SubmitCreateAsync(
            request,
            principal,
            request.RequestId,
            1,
            0,
            1,
            Now);

        Assert.False(rejected.Admitted);
        Assert.Equal("QUEUE_CAPACITY_EXCEEDED", rejected.Code);
        Assert.True(rejected.Retryable);
        Assert.Null(await store.GetRecordAsync(
            principal.PrincipalId,
            WesOperation.CreateTask,
            request.RequestId!));

        await store.CompleteAsync(
            claimed.Entry!.OutboxId,
            WesCommandExecutionResult.Accept("RCS-1"),
            Now);
        WesIngressResult retried = await ingress.SubmitCreateAsync(
            request,
            principal,
            request.RequestId,
            1,
            0,
            1,
            Now.AddSeconds(1));
        Assert.True(retried.Admitted);
    }

    [Fact]
    public void Fingerprint_IgnoresMetadataDictionaryOrder()
    {
        WesExternalTaskRequest first = CreateExternalRequest("R-1", "W-1") with
        {
            Metadata = new Dictionary<string, string>
            {
                ["a"] = "1",
                ["b"] = "2",
            },
        };
        WesExternalTaskRequest second = first with
        {
            Metadata = new Dictionary<string, string>
            {
                ["b"] = "2",
                ["a"] = "1",
            },
        };

        Assert.Equal(
            WesRequestFingerprint.Create(first),
            WesRequestFingerprint.Create(second));
    }

    [Fact]
    public async Task FileStore_RecoversCommittedOutboxAfterRestartWithoutDuplicateTask()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RcsRobotSimulation",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "wes.json");

        try
        {
            var firstStore = new FileWesReliabilityStore(path);
            WesOutboxCommand command = CreateCommand("R-1", "W-1");
            WesClaimResult claimed = await firstStore.ClaimAndEnqueueAsync(
                command.PrincipalId,
                command.Operation,
                command.RequestId,
                "hash-a",
                command,
                Now);
            Assert.Equal(WesClaimStatus.New, claimed.Status);

            // Simulated crash: the process stops here after the atomic claim/outbox commit.
            var recoveredStore = new FileWesReliabilityStore(path);
            var application = new WesTestApplication();
            var dispatcher = new WesOutboxDispatcher(recoveredStore, application);

            WesDispatchBatchResult batch = await dispatcher.ProcessPendingAsync();
            WesIdempotencyRecord? record = await recoveredStore.GetRecordAsync(
                command.PrincipalId,
                command.Operation,
                command.RequestId);

            Assert.Equal(1, batch.Processed);
            Assert.Equal(0, batch.Failed);
            Assert.Equal(WesIdempotencyState.Accepted, record!.State);
            Assert.Equal("RCS-0001", record.RcsTaskId);
            Assert.Empty(await recoveredStore.ReadPendingAsync(10));

            WesClaimResult replay = await recoveredStore.ClaimAndEnqueueAsync(
                command.PrincipalId,
                command.Operation,
                command.RequestId,
                "hash-a",
                command,
                Now.AddSeconds(1));
            Assert.Equal(WesClaimStatus.Replay, replay.Status);
            Assert.Single(application.CreatedCommands);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task FileStore_MigratesLegacyStateWithoutEventWindow()
    {
        string directory = Path.Combine(
            Path.GetTempPath(),
            "RcsRobotSimulation",
            Guid.NewGuid().ToString("N"));
        string path = Path.Combine(directory, "wes.json");

        try
        {
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                path,
                """
                {
                  "records": {},
                  "outbox": []
                }
                """);

            var store = new FileWesReliabilityStore(path);
            WesOutboxCommand command = CreateCommand("R-legacy", "W-legacy");
            WesClaimResult claimed = await store.ClaimAndEnqueueAsync(
                command.PrincipalId,
                command.Operation,
                command.RequestId,
                "hash-legacy",
                command,
                Now);

            Assert.Equal(WesClaimStatus.New, claimed.Status);
            Assert.Single(await store.ReadPendingAsync(10));

            var recovered = new FileWesReliabilityStore(path);
            Assert.Single(await recovered.ReadPendingAsync(10));
            string migrated = await File.ReadAllTextAsync(path);
            Assert.Contains("\"schemaVersion\":1", migrated);
            Assert.Contains("\"events\":[]", migrated);
            Assert.Contains("\"eventSequenceHighWater\":0", migrated);
        }
        finally
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
    }

    [Fact]
    public void BoundedEventJournal_ReturnsCursorExpiredInsteadOfSilentGap()
    {
        var journal = new BoundedWesEventJournal(capacity: 3);
        for (int i = 1; i <= 5; i++)
        {
            journal.Append(new WesEvent(
                0,
                "TEST",
                "Info",
                RcsTaskId: null,
                ExternalTaskId: null,
                SimulatedSeconds: null,
                Payload: i.ToString()));
        }

        WesEventReadResult expired = journal.ReadAfter(1);
        WesEventReadResult current = journal.ReadAfter(3);

        Assert.Equal(WesEventReadStatus.CursorExpired, expired.Status);
        Assert.Equal(
            new long[] { 4, 5 },
            current.Events.Select(item => item.Sequence));
    }

    private static WesOutboxCommand CreateCommand(
        string requestId,
        string externalTaskId) =>
        new(
            "principal-a",
            WesOperation.CreateTask,
            requestId,
            externalTaskId,
            "P1",
            "D1",
            Priority: 1,
            Deadline: null,
            Now,
            new Dictionary<string, string>());

    private static WesExternalTaskRequest CreateExternalRequest(
        string requestId,
        string externalTaskId) =>
        new(
            requestId,
            externalTaskId,
            "P1",
            "D1",
            1,
            Deadline: null,
            Now,
            new Dictionary<string, string>());

    private static WesAuthenticatedPrincipal Principal() =>
        new(
            "principal-a",
            new HashSet<string>(
                new[] { WesTaskAdmissionValidator.CreateTaskScope },
                StringComparer.Ordinal));
}
