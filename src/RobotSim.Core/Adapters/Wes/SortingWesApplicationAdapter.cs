using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Sites;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Adapters.Wes;

/// <summary>
/// 将 WES 已准入命令映射到现有分拣调度器，并把当前仿真快照投影为外部只读视图。
/// </summary>
/// <remarks>
/// 该适配器必须在仿真所有者线程或受其保护的串行入口内使用。当前不持久化 RCS 任务历史，
/// 因此外部任务映射生命周期与当前进程/场景一致。
/// </remarks>
public sealed class SortingWesApplicationAdapter : IWesApplicationPort
{
    private readonly FleetSimulation _fleet;
    private readonly SortingDispatcher _dispatcher;
    private readonly StationMap _stations;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private readonly object _mappingGate = new();
    private readonly Dictionary<string, string> _externalToRcs =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _rcsToExternal =
        new(StringComparer.Ordinal);
    private long _sequence;

    public SortingWesApplicationAdapter(
        FleetSimulation fleet,
        SortingDispatcher dispatcher,
        StationMap stations)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(dispatcher);
        ArgumentNullException.ThrowIfNull(stations);
        _fleet = fleet;
        _dispatcher = dispatcher;
        _stations = stations;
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

            Station? pickup = command.PickupStationId is { } pickupId
                ? _stations.FindById(pickupId)
                : null;
            Station? drop = command.DropStationId is { } dropId
                ? _stations.FindById(dropId)
                : null;
            if (pickup?.Kind != StationKind.Pickup || drop?.Kind != StationKind.Drop)
            {
                return WesCommandExecutionResult.Reject(
                    "STATION_NOT_FOUND",
                    "上料站或卸货站不存在或类型不符。");
            }

            SortingTask task = _dispatcher.CreateTask(
                pickup.Id,
                drop.Id,
                _fleet.GetSnapshot().SimulatedSeconds);
            lock (_mappingGate)
            {
                _externalToRcs[externalKey] = task.TaskId;
                _rcsToExternal[task.TaskId] = command.ExternalTaskId;
            }

            return WesCommandExecutionResult.Accept(task.TaskId);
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

            SortingCommandResult result = _dispatcher.CancelTask(
                    taskId,
                    _fleet.GetSnapshot().SimulatedSeconds)
                ? SortingCommandResult.Accepted
                : SortingCommandResult.Reject(
                    SortingCommandFailure.Rejected,
                    "当前业务状态不允许取消。");
            return result.IsAccepted
                ? WesCommandExecutionResult.Accept(taskId)
                : WesCommandExecutionResult.Reject(
                    "TASK_NOT_CANCELLABLE",
                    result.Reason ?? "任务不可取消。");
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WesApplicationSnapshot CaptureSnapshot()
    {
        FleetSnapshot fleet = _fleet.GetSnapshot();
        Dictionary<string, string> externalByRcs;
        lock (_mappingGate)
        {
            externalByRcs = new Dictionary<string, string>(
                _rcsToExternal,
                StringComparer.Ordinal);
        }

        var tasks = new List<WesTaskView>();
        foreach (SortingTask task in _dispatcher.Tasks)
        {
            if (!externalByRcs.TryGetValue(task.TaskId, out string? externalTaskId))
            {
                continue;
            }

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

        long sequence = Interlocked.Increment(ref _sequence);
        var robots = fleet.Robots
            .Select(robot => new WesRobotView(
                robot.RobotId,
                robot.Pose,
                robot.Cell,
                robot.State.ToString(),
                robot.SpeedMps,
                CurrentTaskId(tasks, robot.RobotId),
                sequence,
                fleet.SimulatedSeconds))
            .ToArray();
        FleetRuntimeMetrics runtime = _fleet.GetRuntimeMetrics();
        MetricsSnapshot metrics = MetricRegistry.CreateSnapshot(
            sequence,
            _dispatcher.Metrics.GetSnapshot(fleet.SimulatedSeconds),
            runtime);

        return new WesApplicationSnapshot(
            sequence,
            fleet.TickCount,
            fleet.SimulatedSeconds,
            Array.AsReadOnly(tasks.ToArray()),
            Array.AsReadOnly(robots),
            metrics);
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
