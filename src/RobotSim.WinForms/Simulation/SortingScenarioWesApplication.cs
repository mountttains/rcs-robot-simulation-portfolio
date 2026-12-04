using RobotSim.Core.Adapters.Wes;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Tasks;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 把 WES HTTP 应用端口接到生产分拣场景宿主，所有写命令仍经 SIM 命令队列执行。
/// </summary>
public sealed class SortingScenarioWesApplication
    : IWesApplicationPort,
      IDisposable
{
    private const int MaxAcceptedRequestCacheEntries = 4_096;

    private readonly Func<SortingScenarioHost> _hostProvider;
    private readonly SemaphoreSlim _commandGate = new(1, 1);
    private int _disposed;
    private readonly object _mappingGate = new();
    private readonly Dictionary<string, string> _externalToRcs =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _rcsToExternal =
        new(StringComparer.Ordinal);
    private readonly WesAcceptedRequestCache _acceptedRequests =
        new(MaxAcceptedRequestCacheEntries);
    private SortingScenarioHost? _boundHost;
    private long _bindingGeneration;
    private long _snapshotSequence;

    public SortingScenarioWesApplication(SortingScenarioHost host)
        : this(() => host, initialSceneGeneration: 0)
    {
    }

    public SortingScenarioWesApplication(Func<SortingScenarioHost> hostProvider)
        : this(hostProvider, initialSceneGeneration: 0)
    {
    }

    internal SortingScenarioWesApplication(
        Func<SortingScenarioHost> hostProvider,
        long initialSceneGeneration)
    {
        ArgumentNullException.ThrowIfNull(hostProvider);
        if (initialSceneGeneration < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialSceneGeneration),
                initialSceneGeneration,
                "WES 初始场景代次不能为负。");
        }

        _hostProvider = hostProvider;
        _bindingGeneration = initialSceneGeneration;
        _boundHost = hostProvider();
    }

    /// <summary>
    /// 原子替换场景宿主，并清理旧场景的任务映射和幂等结果。
    /// </summary>
    /// <remarks>
    /// 这里只清理应用适配器持有的进程内状态；持久可靠性存储中的幂等记录
    /// 仍按 WES 服务生命周期管理，不由场景重置删除。
    /// </remarks>
    public void ResetForNewScene(Action switchSceneHost)
    {
        ArgumentNullException.ThrowIfNull(switchSceneHost);
        ThrowIfDisposed();
        lock (_mappingGate)
        {
            EnsureSceneBindingGenerationCanAdvance();
            switchSceneHost();
            _boundHost = _hostProvider();
            ClearSceneBindingsLocked();
        }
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
            string externalKey = ExternalKey(
                command.PrincipalId,
                command.ExternalTaskId);
            long bindingGeneration;
            SortingScenarioHost host;
            string? existingTaskId = null;
            bool reverseMatches = false;
            lock (_mappingGate)
            {
                host = BindCurrentHostLocked();
                bindingGeneration = _bindingGeneration;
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

                if (_externalToRcs.TryGetValue(
                        externalKey,
                        out existingTaskId))
                {
                    reverseMatches =
                        _rcsToExternal.TryGetValue(
                            existingTaskId,
                            out string? reverseExternalTaskId)
                        && string.Equals(
                            reverseExternalTaskId,
                            command.ExternalTaskId,
                            StringComparison.Ordinal);
                }
            }

            if (existingTaskId is not null)
            {
                if (!reverseMatches)
                {
                    return WesCommandExecutionResult.Reject(
                        WesErrorCodes.InternalError,
                        "外部任务映射内部不一致。");
                }

                SortingTaskSnapshot? existingTask = host.Snapshot.Tasks
                    .FirstOrDefault(task => string.Equals(
                        task.TaskId,
                        existingTaskId,
                        StringComparison.Ordinal));
                if (existingTask is not null)
                {
                    bool taskMatches =
                        string.Equals(
                            existingTask.Value.PickupStationId,
                            command.PickupStationId,
                            StringComparison.Ordinal)
                        && string.Equals(
                            existingTask.Value.DropStationId,
                            command.DropStationId,
                            StringComparison.Ordinal)
                        && existingTask.Value.Priority == command.Priority;
                    if (taskMatches)
                    {
                        return RememberAccepted(
                            requestKey,
                            requestIdentity,
                            existingTaskId,
                            bindingGeneration);
                    }

                    lock (_mappingGate)
                    {
                        _ = BindCurrentHostLocked();
                        if (_bindingGeneration != bindingGeneration)
                        {
                            return WesCommandExecutionResult.Reject(
                                "COMMAND_RESULT_UNKNOWN",
                                "场景在任务重放检查前已切换，请使用新的请求重试。",
                                retryable: true);
                        }
                    }

                    return WesCommandExecutionResult.Reject(
                        WesErrorCodes.DuplicateRequestConflict,
                        "同一外部任务号对应了不同任务内容。");
                }

                lock (_mappingGate)
                {
                    _ = BindCurrentHostLocked();
                    if (_bindingGeneration != bindingGeneration)
                    {
                        return WesCommandExecutionResult.Reject(
                            "COMMAND_RESULT_UNKNOWN",
                            "场景在任务重放检查前已切换，请使用新的请求重试。",
                            retryable: true);
                    }

                    _externalToRcs.Remove(externalKey);
                    _rcsToExternal.Remove(existingTaskId);
                }
            }

            string? taskId = null;
            SortingCommandResult result = default;
            SimulationCommandTicket<ManualTaskCommandResult> ticket;
            lock (_mappingGate)
            {
                if (!ReferenceEquals(BindCurrentHostLocked(), host)
                    || _bindingGeneration != bindingGeneration)
                {
                    return WesCommandExecutionResult.Reject(
                        "COMMAND_RESULT_UNKNOWN",
                        "场景在任务创建提交前已切换，请使用新的请求重试。",
                        retryable: true);
                }

                ticket = host.Submit(new IssueTaskCommand(
                    command.PickupStationId ?? string.Empty,
                    command.DropStationId ?? string.Empty,
                    command.ExternalTaskId));
            }

            ManualTaskCommandResult commandResult;
            try
            {
                commandResult = await ticket.Task.WaitAsync(
                    cancellationToken);
            }
            catch (Exception ex)
            {
                return WesCommandExecutionResult.Reject(
                    "COMMAND_RESULT_UNKNOWN",
                    ex.Message,
                    retryable: true);
            }

            result = commandResult.Result;
            taskId = commandResult.TaskId;
            if (!result.IsAccepted || taskId is null)
            {
                return WesCommandExecutionResult.Reject(
                    "STATION_NOT_FOUND",
                    result.Reason ?? "任务创建被拒绝。");
            }

            lock (_mappingGate)
            {
                _ = BindCurrentHostLocked();
                if (_bindingGeneration != bindingGeneration)
                {
                    return WesCommandExecutionResult.Reject(
                        "COMMAND_RESULT_UNKNOWN",
                        "场景在任务创建完成前已切换，请使用新的请求重试。",
                        retryable: true);
                }

                _externalToRcs[externalKey] = taskId!;
                _rcsToExternal[taskId!] = command.ExternalTaskId;
            }

            return RememberAccepted(
                requestKey,
                requestIdentity,
                taskId!,
                bindingGeneration);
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
            string externalKey = ExternalKey(
                command.PrincipalId,
                command.ExternalTaskId);
            string? taskId;
            long bindingGeneration;
            SortingScenarioHost host;
            bool reverseMatches = false;
            lock (_mappingGate)
            {
                host = BindCurrentHostLocked();
                bindingGeneration = _bindingGeneration;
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

                if (_externalToRcs.TryGetValue(externalKey, out taskId))
                {
                    reverseMatches =
                        _rcsToExternal.TryGetValue(
                            taskId,
                            out string? reverseExternalTaskId)
                        && string.Equals(
                            reverseExternalTaskId,
                            command.ExternalTaskId,
                            StringComparison.Ordinal);
                }
            }

            if (taskId is null)
            {
                return WesCommandExecutionResult.Reject(
                    "TASK_NOT_FOUND",
                    "外部任务不存在。");
            }

            if (!reverseMatches)
            {
                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.InternalError,
                    "外部任务映射内部不一致。");
            }

            SortingTaskSnapshot? existingTask = host.Snapshot.Tasks
                .FirstOrDefault(task => string.Equals(
                    task.TaskId,
                    taskId,
                    StringComparison.Ordinal));
            if (existingTask is null)
            {
                lock (_mappingGate)
                {
                    _ = BindCurrentHostLocked();
                    if (_bindingGeneration != bindingGeneration)
                    {
                        return WesCommandExecutionResult.Reject(
                            "COMMAND_RESULT_UNKNOWN",
                            "场景在任务取消检查前已切换，请使用新的请求重试。",
                            retryable: true);
                    }

                    _externalToRcs.Remove(externalKey);
                    _rcsToExternal.Remove(taskId);
                }

                return WesCommandExecutionResult.Reject(
                    WesErrorCodes.TaskNotFound,
                    "任务不存在。");
            }

            SimulationCommandTicket<SortingCommandResult> ticket;
            lock (_mappingGate)
            {
                if (!ReferenceEquals(BindCurrentHostLocked(), host)
                    || _bindingGeneration != bindingGeneration)
                {
                    return WesCommandExecutionResult.Reject(
                        "COMMAND_RESULT_UNKNOWN",
                        "场景在任务取消提交前已切换，请使用新的请求重试。",
                        retryable: true);
                }

                ticket = host.Submit(new CancelTaskCommand(
                    taskId,
                    command.ExternalTaskId));
            }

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

            lock (_mappingGate)
            {
                _ = BindCurrentHostLocked();
                if (_bindingGeneration != bindingGeneration)
                {
                    return WesCommandExecutionResult.Reject(
                        "COMMAND_RESULT_UNKNOWN",
                        "场景在任务取消完成前已切换，请使用新的请求重试。",
                        retryable: true);
                }
            }

            return result.IsAccepted
                ? RememberAccepted(
                    requestKey,
                    requestIdentity,
                    taskId,
                    bindingGeneration)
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

    public WesApplicationSnapshot CaptureSnapshot()
    {
        ThrowIfDisposed();
        long sequence = NextSnapshotSequence();
        SortingRuntimeSnapshot runtime;
        IReadOnlyDictionary<string, (string PrincipalId, string ExternalTaskId)>
            mappingByRcs;
        long sceneGeneration;
        lock (_mappingGate)
        {
            runtime = BindCurrentHostLocked().Snapshot;
            sceneGeneration = _bindingGeneration;
            mappingByRcs = CaptureMappingByRcsLocked();
        }

        var tasks = new List<WesTaskView>();
        Dictionary<string, AgvSnapshot> robotById = runtime.Fleet.Robots
            .ToDictionary(robot => robot.RobotId, StringComparer.Ordinal);
        foreach (SortingTaskSnapshot task in runtime.Tasks)
        {
            if (mappingByRcs.TryGetValue(
                    task.TaskId,
                    out (string PrincipalId, string ExternalTaskId) mapping))
            {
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
                    task.FailureCode,
                    task.FailureDetail,
                    executionFailure?.Code ?? task.ExecutionFailureCode,
                    executionFailure?.Reason ?? task.ExecutionFailureDetail)
                {
                    OwnerPrincipalId = mapping.PrincipalId,
                    SceneGeneration = sceneGeneration,
                });
            }
        }

        var robots = runtime.Fleet.Robots
            .Select(robot => new WesRobotView(
                robot.RobotId,
                robot.Pose,
                robot.ValidCell ?? default,
                robot.State.ToString(),
                robot.SpeedMps,
                CurrentTaskId(tasks, robot.RobotId),
                sequence,
                runtime.Fleet.SimulatedSeconds,
                robot.HasValidCell,
                robot.WaitingForRobotId,
                robot.WaitingSinceTick >= 0
                    ? robot.WaitingSinceTick
                    : null,
                robot.BlockedCell,
                robot.BlockedSinceTick >= 0
                    ? robot.BlockedSinceTick
                    : null,
                runtime.Fleet.TickCount,
                robot.ExecutionRetryExhausted,
                robot.DeadlockRetreatTarget,
                robot.DeadlockRetreatStep,
                robot.DeadlockVictimReason)
            {
                SceneGeneration = sceneGeneration,
            })
            .ToArray();
        MetricsSnapshot metrics = new(
            runtime.Metrics.SchemaVersion,
            sequence,
            runtime.Metrics.SampleTick,
            runtime.Metrics.SampleSimTime,
            runtime.Metrics.Metrics,
            runtime.Metrics.ThroughputBuckets);

        return new WesApplicationSnapshot(
            sequence,
            runtime.Fleet.TickCount,
            runtime.Fleet.SimulatedSeconds,
            Array.AsReadOnly(tasks.ToArray()),
            Array.AsReadOnly(robots),
            metrics)
        {
            SceneGeneration = sceneGeneration,
        };
    }

    private long NextSnapshotSequence()
    {
        while (true)
        {
            long current = Volatile.Read(ref _snapshotSequence);
            if (current == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "WES 快照序号已达到可表示上限。");
            }

            long next = current + 1;
            if (Interlocked.CompareExchange(
                    ref _snapshotSequence,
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
        SortingRuntimeSnapshot runtime;
        IReadOnlyDictionary<string, (string PrincipalId, string ExternalTaskId)>
            mappingByRcs;
        lock (_mappingGate)
        {
            runtime = BindCurrentHostLocked().Snapshot;
            mappingByRcs = CaptureMappingByRcsLocked();
        }

        HashSet<string> taskIds = runtime.Tasks
            .Select(task => task.TaskId)
            .ToHashSet(StringComparer.Ordinal);
        return Array.AsReadOnly(mappingByRcs
            .Where(pair => taskIds.Contains(pair.Key))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new SimulationFaultExternalTaskReference(
                pair.Key,
                pair.Value.ExternalTaskId))
            .ToArray());
    }

    private SortingScenarioHost BindCurrentHostLocked()
    {
        SortingScenarioHost host = _hostProvider();
        if (!ReferenceEquals(_boundHost, host))
        {
            _boundHost = host;
            ClearSceneBindingsLocked();
        }

        return host;
    }

    private void ClearSceneBindingsLocked()
    {
        EnsureSceneBindingGenerationCanAdvance();
        _bindingGeneration++;
        _externalToRcs.Clear();
        _rcsToExternal.Clear();
        _acceptedRequests.Clear();
    }

    private void EnsureSceneBindingGenerationCanAdvance()
    {
        if (_bindingGeneration == long.MaxValue)
        {
            throw new InvalidOperationException(
                "WES 场景绑定代次已达到可表示上限。");
        }
    }

    private IReadOnlyDictionary<string, (string PrincipalId, string ExternalTaskId)>
        CaptureMappingByRcsLocked()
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
        string rcsTaskId,
        long bindingGeneration)
    {
        WesCommandExecutionResult result =
            WesCommandExecutionResult.Accept(rcsTaskId);
        lock (_mappingGate)
        {
            _ = BindCurrentHostLocked();
            if (_bindingGeneration != bindingGeneration)
            {
                return WesCommandExecutionResult.Reject(
                    "COMMAND_RESULT_UNKNOWN",
                    "场景在命令结果提交前已切换，请使用新的请求重试。",
                    retryable: true);
            }

            return _acceptedRequests.Remember(
                requestKey,
                requestIdentity,
                result);
        }
    }

    private static bool TryValidateCommand(
        WesOutboxCommand command,
        WesOperation expectedOperation,
        out string? reason)
    {
        if (!Enum.IsDefined(command.Operation)
            || command.Operation != expectedOperation
            || !IsIdentifier(command.PrincipalId)
            || !IsIdentifier(command.RequestId)
            || !IsIdentifier(command.ExternalTaskId)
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
            if (!IsIdentifier(command.PickupStationId)
                || !IsIdentifier(command.DropStationId))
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
            if (!IsIdentifier(key)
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

    private static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}
