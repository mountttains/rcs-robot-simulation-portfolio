using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 把 WES HTTP 应用端口接到生产分拣场景宿主，所有写命令仍经 SIM 命令队列执行。
/// </summary>
public sealed class SortingScenarioWesApplication : IWesApplicationPort
{
    private readonly Func<SortingScenarioHost> _hostProvider;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly object _mappingGate = new();
    private readonly Dictionary<string, string> _externalToRcs =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _rcsToExternal =
        new(StringComparer.Ordinal);

    public SortingScenarioWesApplication(SortingScenarioHost host)
        : this(() => host)
    {
    }

    public SortingScenarioWesApplication(Func<SortingScenarioHost> hostProvider)
    {
        ArgumentNullException.ThrowIfNull(hostProvider);
        _hostProvider = hostProvider;
    }

    public async Task<WesCommandExecutionResult> CreateTaskAsync(
        WesOutboxCommand command,
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            string externalKey = ExternalKey(
                command.PrincipalId,
                command.ExternalTaskId);
            lock (_mappingGate)
            {
                if (_externalToRcs.TryGetValue(externalKey, out string? existing))
                {
                    return WesCommandExecutionResult.Accept(existing);
                }
            }

            string? taskId = null;
            SortingCommandResult result = default;
            SortingScenarioHost host = _hostProvider();
            SimulationCommandTicket<SortingCommandResult> ticket = host.Submit(
                scenario =>
                {
                    result = scenario.TryIssueTask(
                        command.PickupStationId ?? string.Empty,
                        command.DropStationId ?? string.Empty,
                        out taskId);
                    return result;
                });
            try
            {
                await ticket.Task.WaitAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                return WesCommandExecutionResult.Reject(
                    "COMMAND_RESULT_UNKNOWN",
                    ex.Message,
                    retryable: true);
            }

            if (!result.IsAccepted || taskId is null)
            {
                return WesCommandExecutionResult.Reject(
                    "STATION_NOT_FOUND",
                    result.Reason ?? "任务创建被拒绝。");
            }

            lock (_mappingGate)
            {
                _externalToRcs[externalKey] = taskId!;
                _rcsToExternal[taskId!] = command.ExternalTaskId;
            }

            return WesCommandExecutionResult.Accept(taskId!);
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public async Task<WesCommandExecutionResult> CancelTaskAsync(
        WesOutboxCommand command,
        CancellationToken cancellationToken = default)
    {
        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            string externalKey = ExternalKey(
                command.PrincipalId,
                command.ExternalTaskId);
            string? taskId;
            lock (_mappingGate)
            {
                _externalToRcs.TryGetValue(externalKey, out taskId);
            }

            if (taskId is null)
            {
                return WesCommandExecutionResult.Reject(
                    "TASK_NOT_FOUND",
                    "外部任务不存在。");
            }

            SortingScenarioHost host = _hostProvider();
            SimulationCommandTicket<SortingCommandResult> ticket =
                host.Submit(scenario => scenario.TryCancelTask(taskId));
            SortingCommandResult result;
            try
            {
                result = await ticket.Task.WaitAsync(cancellationToken);
            }
            catch (Exception ex)
            {
                return WesCommandExecutionResult.Reject(
                    "COMMAND_RESULT_UNKNOWN",
                    ex.Message,
                    retryable: true);
            }

            return result.IsAccepted
                ? WesCommandExecutionResult.Accept(taskId)
                : WesCommandExecutionResult.Reject(
                    result.Failure == SortingCommandFailure.TaskTerminal
                        ? "TASK_ALREADY_TERMINAL"
                        : "TASK_NOT_CANCELLABLE",
                    result.Reason ?? "任务不可取消。");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WesApplicationSnapshot CaptureSnapshot()
    {
        SortingRuntimeSnapshot runtime = _hostProvider().Snapshot;
        Dictionary<string, string> externalByRcs;
        lock (_mappingGate)
        {
            externalByRcs = new Dictionary<string, string>(
                _rcsToExternal,
                StringComparer.Ordinal);
        }

        var tasks = new List<WesTaskView>();
        foreach (SortingTaskSnapshot task in runtime.Tasks)
        {
            if (externalByRcs.TryGetValue(task.TaskId, out string? externalTaskId))
            {
                tasks.Add(new WesTaskView(
                    externalTaskId,
                    task.TaskId,
                    task.PickupStationId,
                    task.DropStationId,
                    task.State.ToString(),
                    task.AssignedRobotId,
                    task.CreatedSeconds,
                    task.FinishedSeconds));
            }
        }

        var robots = runtime.Fleet.Robots
            .Select(robot => new WesRobotView(
                robot.RobotId,
                robot.Pose,
                robot.Cell,
                robot.State.ToString(),
                robot.SpeedMps,
                CurrentTaskId(tasks, robot.RobotId),
                runtime.Version,
                runtime.Fleet.SimulatedSeconds))
            .ToArray();

        return new WesApplicationSnapshot(
            runtime.Version,
            runtime.Fleet.TickCount,
            runtime.Fleet.SimulatedSeconds,
            Array.AsReadOnly(tasks.ToArray()),
            Array.AsReadOnly(robots),
            runtime.Metrics);
    }

    private static string? CurrentTaskId(
        IEnumerable<WesTaskView> tasks,
        string robotId) =>
        tasks.FirstOrDefault(task =>
            string.Equals(task.AssignedRobotId, robotId, StringComparison.Ordinal)
            && task.State is not (
                nameof(TaskState.Completed)
                or nameof(TaskState.Failed)
                or nameof(TaskState.Cancelled)))?.RcsTaskId;

    private static string ExternalKey(string principalId, string externalTaskId) =>
        $"{principalId}\u001f{externalTaskId}";
}
