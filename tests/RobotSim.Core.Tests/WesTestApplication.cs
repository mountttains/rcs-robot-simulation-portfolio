using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

internal sealed class WesTestApplication : IWesApplicationPort
{
    private readonly object _gate = new();
    private readonly Dictionary<string, WesTaskView> _tasks = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _requestToRcs =
        new(StringComparer.Ordinal);
    private int _nextTaskId;

    public TimeSpan CreateDelay { get; set; } = TimeSpan.Zero;

    public List<WesOutboxCommand> CreatedCommands { get; } = new();

    public async Task<WesCommandExecutionResult> CreateTaskAsync(
        WesOutboxCommand command,
        CancellationToken cancellationToken = default)
    {
        if (CreateDelay > TimeSpan.Zero)
        {
            await Task.Delay(CreateDelay, cancellationToken);
        }

        lock (_gate)
        {
            CreatedCommands.Add(command);
            if (_requestToRcs.TryGetValue(command.RequestId, out string? existing))
            {
                return WesCommandExecutionResult.Accept(existing);
            }

            string externalKey = ExternalKey(command.PrincipalId, command.ExternalTaskId);
            if (_tasks.TryGetValue(externalKey, out WesTaskView? existingTask))
            {
                _requestToRcs[command.RequestId] = existingTask.RcsTaskId;
                return WesCommandExecutionResult.Accept(existingTask.RcsTaskId);
            }

            string rcsTaskId = $"RCS-{++_nextTaskId:0000}";
            _requestToRcs[command.RequestId] = rcsTaskId;
            _tasks[externalKey] = new WesTaskView(
                command.ExternalTaskId,
                rcsTaskId,
                command.PickupStationId ?? string.Empty,
                command.DropStationId ?? string.Empty,
                "Created",
                AssignedRobotId: null,
                CreatedSimTime: 0.0,
                FinishedSimTime: null,
                Priority: command.Priority)
            {
                OwnerPrincipalId = command.PrincipalId,
            };
            return WesCommandExecutionResult.Accept(rcsTaskId);
        }
    }

    public Task<WesCommandExecutionResult> CancelTaskAsync(
        WesOutboxCommand command,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            string key = ExternalKey(command.PrincipalId, command.ExternalTaskId);
            if (!_tasks.TryGetValue(key, out WesTaskView? task))
            {
                return Task.FromResult(
                    WesCommandExecutionResult.Reject(
                        "TASK_NOT_FOUND",
                        "外部任务不存在。"));
            }

            if (task.State is "Completed" or "Failed" or "Cancelled")
            {
                return Task.FromResult(
                    WesCommandExecutionResult.Reject(
                        "TASK_ALREADY_TERMINAL",
                        "任务已处于终态。"));
            }

            _tasks[key] = task with
            {
                State = "Cancelled",
                FinishedSimTime = 1.0,
                FailureCode = "TASK_CANCELLED",
                FailureDetail = "外部任务已取消。",
            };
            return Task.FromResult(WesCommandExecutionResult.Accept(task.RcsTaskId));
        }
    }

    public WesApplicationSnapshot CaptureSnapshot()
    {
        lock (_gate)
        {
            var runtime = new FleetRuntimeMetrics();
            WesTaskView[] tasks = _tasks.Values
                .OrderBy(task => task.RcsTaskId, StringComparer.Ordinal)
                .ToArray();
            return new WesApplicationSnapshot(
                sequence: 1,
                sampleTick: 20,
                sampleSimTime: 1.0,
                Array.AsReadOnly(tasks),
                new[]
                {
                    new WesRobotView(
                        "R01",
                        new Pose2D(1.0, 2.0, 0.0),
                        new GridPosition(2, 1),
                        "Idle",
                        SpeedMps: 0.0,
                        CurrentTaskId: null,
                        Sequence: 1,
                        SampleSimTime: 1.0),
                },
                MetricRegistry.CreateSnapshot(1, new ThroughputSnapshot(0, 0, 0, 0, null), runtime));
        }
    }

    private static string ExternalKey(string principalId, string externalTaskId) =>
        $"{principalId}\u001f{externalTaskId}";
}
