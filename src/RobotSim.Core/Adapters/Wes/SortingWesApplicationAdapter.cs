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
public sealed class SortingWesApplicationAdapter
    : IWesApplicationPort,
      IDisposable
{
    private const int MaxAcceptedRequestCacheEntries = 4_096;

    private readonly FleetSimulation _fleet;
    private readonly SortingDispatcher _dispatcher;
    private readonly StationMap _stations;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private int _disposed;
    private readonly object _mappingGate = new();
    private readonly Dictionary<string, string> _externalToRcs =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _rcsToExternal =
        new(StringComparer.Ordinal);
    private readonly WesAcceptedRequestCache _acceptedRequests =
        new(MaxAcceptedRequestCacheEntries);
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
        ArgumentNullException.ThrowIfNull(command);
        ThrowIfDisposed();
        if (!TryValidateCommand(
                command,
                WesOperation.CreateTask,
                out string? invalidReason))
        {
            return WesCommandExecutionResult.Reject(
                WesErrorCodes.InvalidRequest,
                invalidReason!);
        }

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            string requestKey = RequestExecutionKey(
                command.PrincipalId,
                command.Operation,
                command.RequestId);
            string requestIdentity =
                WesCommandExecutionIdentity.Create(command);
            WesAcceptedRequestLookupStatus acceptedStatus =
                _acceptedRequests.TryGet(
                    requestKey,
                    requestIdentity,
                    out WesCommandExecutionResult? acceptedResult);
            if (acceptedStatus == WesAcceptedRequestLookupStatus.Match)
            {
                return acceptedResult!;
            }

            if (acceptedStatus ==
                WesAcceptedRequestLookupStatus.IdentityMismatch)
            {
                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.DuplicateRequestConflict,
                    "同一请求号不能用于不同请求内容。");
            }

            string externalKey = ExternalKey(
                command.PrincipalId,
                command.ExternalTaskId);
            lock (_mappingGate)
            {
                if (_externalToRcs.TryGetValue(externalKey, out string? existing))
                {
                    SortingTask? existingTask = FindTask(existing);
                    bool reverseMatches =
                        _rcsToExternal.TryGetValue(
                            existing,
                            out string? mappedExternalTaskId)
                        && string.Equals(
                            mappedExternalTaskId,
                            command.ExternalTaskId,
                            StringComparison.Ordinal);
                    if (existingTask is not null)
                    {
                        if (!reverseMatches)
                        {
                            return WesCommandExecutionResult.Reject(
                                WesErrorCodes.InternalError,
                                "外部任务映射内部不一致。");
                        }

                        bool taskMatches =
                            string.Equals(
                                existingTask.PickupStationId,
                                command.PickupStationId,
                                StringComparison.Ordinal)
                            && string.Equals(
                                existingTask.DropStationId,
                                command.DropStationId,
                                StringComparison.Ordinal)
                            && existingTask.Priority == command.Priority;
                        return taskMatches
                            ? RememberAccepted(
                                requestKey,
                                requestIdentity,
                                existing)
                            : WesCommandExecutionResult.Reject(
                                WesErrorCodes.DuplicateRequestConflict,
                                "同一外部任务号对应了不同任务内容。");
                    }

                    _externalToRcs.Remove(externalKey);
                    if (reverseMatches)
                    {
                        _rcsToExternal.Remove(existing);
                    }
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
                    WesErrorCodes.StationNotFound,
                    "上料站或卸货站不存在或类型不符。");
            }

            SortingTask task = _dispatcher.CreateTask(
                pickup.Id,
                drop.Id,
                _fleet.GetSnapshot().SimulatedSeconds,
                command.Priority);
            lock (_mappingGate)
            {
                _externalToRcs[externalKey] = task.TaskId;
                _rcsToExternal[task.TaskId] = command.ExternalTaskId;
            }

            return RememberAccepted(
                requestKey,
                requestIdentity,
                task.TaskId);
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
        ArgumentNullException.ThrowIfNull(command);
        ThrowIfDisposed();
        if (!TryValidateCommand(
                command,
                WesOperation.CancelTask,
                out string? invalidReason))
        {
            return WesCommandExecutionResult.Reject(
                WesErrorCodes.InvalidRequest,
                invalidReason!);
        }

        await _commandGate.WaitAsync(cancellationToken);
        try
        {
            string requestKey = RequestExecutionKey(
                command.PrincipalId,
                command.Operation,
                command.RequestId);
            string requestIdentity =
                WesCommandExecutionIdentity.Create(command);
            WesAcceptedRequestLookupStatus acceptedStatus =
                _acceptedRequests.TryGet(
                    requestKey,
                    requestIdentity,
                    out WesCommandExecutionResult? acceptedResult);
            if (acceptedStatus == WesAcceptedRequestLookupStatus.Match)
            {
                return acceptedResult!;
            }

            if (acceptedStatus ==
                WesAcceptedRequestLookupStatus.IdentityMismatch)
            {
                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.DuplicateRequestConflict,
                    "同一请求号不能用于不同请求内容。");
            }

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
                    WesErrorCodes.TaskNotFound,
                    "外部任务不存在。");
            }

            FleetSnapshot fleet = _fleet.GetSnapshot();
            SortingTask? task = FindTask(taskId);
            if (task is null)
            {
                lock (_mappingGate)
                {
                    _externalToRcs.Remove(externalKey);
                    if (_rcsToExternal.TryGetValue(
                            taskId,
                            out string? mappedExternalTaskId)
                        && string.Equals(
                            mappedExternalTaskId,
                            command.ExternalTaskId,
                            StringComparison.Ordinal))
                    {
                        _rcsToExternal.Remove(taskId);
                    }
                }

                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.TaskNotFound,
                    "任务不存在。");
            }

            bool mappingConsistent;
            lock (_mappingGate)
            {
                mappingConsistent =
                    _rcsToExternal.TryGetValue(
                        taskId,
                        out string? mappedExternalTaskId)
                    && string.Equals(
                        mappedExternalTaskId,
                        command.ExternalTaskId,
                        StringComparison.Ordinal);
            }

            if (!mappingConsistent)
            {
                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.InternalError,
                    "外部任务映射内部不一致。");
            }

            if (task.IsTerminal)
            {
                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.TaskAlreadyTerminal,
                    "任务已处于终态，不能取消。");
            }

            WesCommandExecutionResult result = _dispatcher.CancelTask(
                    taskId,
                    fleet.SimulatedSeconds,
                    fleet.Robots)
                ? RememberAccepted(
                    requestKey,
                    requestIdentity,
                    taskId)
                : WesCommandExecutionResult.Reject(
                    WesErrorCodes.TaskNotCancellable,
                    "当前业务状态不允许取消。");
            return result;
        }
        finally
        {
            _commandGate.Release();
        }
    }

    public WesApplicationSnapshot CaptureSnapshot()
    {
        ThrowIfDisposed();
        long sequence = NextSequence();
        FleetSnapshot fleet = _fleet.GetSnapshot();
        IReadOnlyDictionary<string, (string PrincipalId, string ExternalTaskId)>
            mappingByRcs = CaptureMappingByRcs();

        var tasks = new List<WesTaskView>();
        Dictionary<string, AgvSnapshot> robotById = fleet.Robots
            .ToDictionary(robot => robot.RobotId, StringComparer.Ordinal);
        foreach (SortingTask task in _dispatcher.Tasks)
        {
            if (!mappingByRcs.TryGetValue(
                    task.TaskId,
                    out (string PrincipalId, string ExternalTaskId) mapping))
            {
                continue;
            }

            PathExecutionOutcome? executionFailure =
                task.AssignedRobotId is { } robotId &&
                robotById.TryGetValue(robotId, out AgvSnapshot assigned) &&
                assigned.ExecutionOutcome is { Kind: PathExecutionOutcomeKind.Failed } outcome
                    ? outcome
                    : null;
            tasks.Add(new WesTaskView(
                mapping.ExternalTaskId,
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.State.ToString(),
                task.AssignedRobotId,
                task.CreatedSeconds,
                task.FinishedSeconds,
                task.Priority,
                task.LastFailureCode,
                task.LastFailureDetail,
                executionFailure?.Code ?? task.LastExecutionFailureCode,
                executionFailure?.Reason ?? task.LastExecutionFailureDetail)
            {
                OwnerPrincipalId = mapping.PrincipalId,
            });
        }

        var robots = fleet.Robots
            .Select(robot => new WesRobotView(
                robot.RobotId,
                robot.Pose,
                robot.ValidCell ?? default,
                robot.State.ToString(),
                robot.SpeedMps,
                CurrentTaskId(tasks, robot.RobotId),
                sequence,
                fleet.SimulatedSeconds,
                robot.HasValidCell,
                robot.WaitingForRobotId,
                robot.WaitingSinceTick >= 0
                    ? robot.WaitingSinceTick
                    : null,
                robot.BlockedCell,
                robot.BlockedSinceTick >= 0
                    ? robot.BlockedSinceTick
                    : null,
                fleet.TickCount,
                robot.ExecutionRetryExhausted,
                robot.DeadlockRetreatTarget,
                robot.DeadlockRetreatStep,
                robot.DeadlockVictimReason))
            .ToArray();
        FleetRuntimeMetrics runtime = _fleet.GetRuntimeMetrics();
        MetricsSnapshot metrics = MetricRegistry.CreateSnapshot(
            sequence,
            _dispatcher.CaptureThroughputSnapshot(fleet.SimulatedSeconds),
            runtime,
            taskPreemptionCount: _dispatcher.PreemptionCount);

        return new WesApplicationSnapshot(
            sequence,
            fleet.TickCount,
            fleet.SimulatedSeconds,
            Array.AsReadOnly(tasks.ToArray()),
            Array.AsReadOnly(robots),
            metrics);
    }

    private long NextSequence()
    {
        while (true)
        {
            long current = Volatile.Read(ref _sequence);
            if (current == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "WES 快照序号已达到可表示上限。");
            }

            long next = current + 1;
            if (Interlocked.CompareExchange(
                    ref _sequence,
                    next,
                    current) == current)
            {
                return next;
            }
        }
    }

    /// <summary>返回与故障重放上下文兼容的外部任务关联只读副本。</summary>
    public IReadOnlyList<SimulationFaultExternalTaskReference>
        CaptureExternalTaskReferences()
    {
        ThrowIfDisposed();
        IReadOnlyDictionary<string, (string PrincipalId, string ExternalTaskId)>
            mappingByRcs = CaptureMappingByRcs();
        return Array.AsReadOnly(mappingByRcs
            .Where(pair => FindTask(pair.Key) is not null)
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new SimulationFaultExternalTaskReference(
                pair.Key,
                pair.Value.ExternalTaskId))
            .ToArray());
    }

    private IReadOnlyDictionary<string, (string PrincipalId, string ExternalTaskId)>
        CaptureMappingByRcs()
    {
        lock (_mappingGate)
        {
            if (_externalToRcs.Count != _rcsToExternal.Count)
            {
                throw new InvalidOperationException(
                    "外部任务映射正反集合大小不一致。");
            }

            var mappingByRcs =
                new Dictionary<string, (string PrincipalId, string ExternalTaskId)>(
                    StringComparer.Ordinal);
            foreach ((string externalKey, string rcsTaskId) in _externalToRcs)
            {
                int separator = externalKey.IndexOf('\u001f');
                if (separator <= 0 || separator >= externalKey.Length - 1)
                {
                    throw new InvalidOperationException(
                        "外部任务映射包含无效主体键。");
                }

                string principalId = externalKey[..separator];
                string externalTaskId = externalKey[(separator + 1)..];
                if (!_rcsToExternal.TryGetValue(
                        rcsTaskId,
                        out string? reverseExternalTaskId) ||
                    !string.Equals(
                        reverseExternalTaskId,
                        externalTaskId,
                        StringComparison.Ordinal))
                {
                    throw new InvalidOperationException(
                        "外部任务映射正反方向不一致。");
                }

                if (!mappingByRcs.TryAdd(
                        rcsTaskId,
                        (principalId, externalTaskId)))
                {
                    throw new InvalidOperationException(
                        "多个外部任务映射指向同一 RCS 任务。");
                }
            }

            return mappingByRcs;
        }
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

    private static string RequestExecutionKey(
        string principalId,
        WesOperation operation,
        string requestId) =>
        $"{principalId}\u001f{operation}\u001f{requestId}";

    private WesCommandExecutionResult RememberAccepted(
        string requestKey,
        string requestIdentity,
        string rcsTaskId)
    {
        WesCommandExecutionResult result =
            WesCommandExecutionResult.Accept(rcsTaskId);
        return _acceptedRequests.Remember(
            requestKey,
            requestIdentity,
            result);
    }

    private SortingTask? FindTask(string taskId) =>
        _dispatcher.Tasks.FirstOrDefault(candidate =>
            string.Equals(candidate.TaskId, taskId, StringComparison.Ordinal));

    /// <summary>释放命令互斥量；重复调用无副作用。</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
        {
            try
            {
                _commandGate.Dispose();
            }
            catch
            {
                Volatile.Write(ref _disposed, 0);
                throw;
            }
        }
    }

    private void ThrowIfDisposed() =>
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);

    private static bool TryValidateCommand(
        WesOutboxCommand command,
        WesOperation expectedOperation,
        out string? reason)
    {
        if (!Enum.IsDefined(command.Operation)
            || command.Operation != expectedOperation
            || !WesProtocolText.IsIdentifier(command.PrincipalId)
            || !WesProtocolText.IsIdentifier(command.RequestId)
            || !WesProtocolText.IsIdentifier(command.ExternalTaskId)
            || command.RequestedAt == default
            || command.Deadline is { } deadline &&
                deadline == default
            || command.Metadata is null
            || command.Metadata.Count
                > WesTaskAdmissionValidator.MaxMetadataEntries)
        {
            reason = "WES 应用命令包含无效操作、标识或时间。";
            return false;
        }

        if (expectedOperation == WesOperation.CreateTask)
        {
            if (!WesProtocolText.IsIdentifier(command.PickupStationId)
                || !WesProtocolText.IsIdentifier(command.DropStationId))
            {
                reason = "创建任务命令缺少有效上料站或卸货站。";
                return false;
            }
        }
        else if (command.PickupStationId is not null
                 || command.DropStationId is not null
                 || command.Priority != 0
                 || command.Deadline is not null
                 || command.Metadata.Count != 0)
        {
            reason = "取消任务命令不得携带创建任务字段。";
            return false;
        }

        var metadataKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string key, string value) in command.Metadata)
        {
            if (!WesProtocolText.IsIdentifier(key)
                || key.Length > WesTaskAdmissionValidator.MaxMetadataKeyLength
                || value is null
                || value.Length > WesTaskAdmissionValidator.MaxMetadataValueLength
                || !metadataKeys.Add(key))
            {
                reason = "创建任务 metadata 包含无效键或值。";
                return false;
            }
        }

        reason = null;
        return true;
    }
}
