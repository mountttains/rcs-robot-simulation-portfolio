using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Persistence;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 分拣场景的后台所有者与快照发布器。
/// </summary>
/// <remarks>
/// 创建后立即启动为暂停状态：后台线程可以消费命令和发布快照，但不会推进仿真。
/// UI 只能通过 <see cref="Submit{T}"/> / <see cref="Post{T}"/> 提交封闭命令，
/// 并通过 <see cref="Snapshot"/> 读取。
/// </remarks>
public sealed class SortingScenarioHost : IDisposable
{
    private readonly SortingScenario _scenario;
    private readonly SimulationHost _host;
    private long _version;
    private volatile SortingRuntimeSnapshot _snapshot;

    public SortingScenarioHost(SortingScenario scenario)
        : this(scenario, deferredCleanupResources: null)
    {
    }

    /// <summary>
    /// 构造失败时把仍未能释放的内部资源交给调用方延迟重试。
    /// </summary>
    public static SortingScenarioHost Create(
        SortingScenario scenario,
        ICollection<IDisposable> deferredCleanupResources)
    {
        ArgumentNullException.ThrowIfNull(scenario);
        ArgumentNullException.ThrowIfNull(deferredCleanupResources);
        return new SortingScenarioHost(
            scenario,
            deferredCleanupResources);
    }

    private SortingScenarioHost(
        SortingScenario scenario,
        ICollection<IDisposable>? deferredCleanupResources)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        _scenario = scenario;
        SimulationHost? host = null;
        try
        {
            _snapshot = scenario.CaptureRuntimeSnapshot(version: 0);
            host = new SimulationHost(
                scenario.Fleet,
                RobotDefaults.SimulationStepSeconds,
                maxStepsPerAdvance: 8,
                faultReplayContextProvider: _scenario.CreateFaultReplayContext,
                taskBindingProvider: _scenario.CaptureTaskBindings,
                taskEventProvider: _scenario.CaptureTaskEvents);
            _host = host;
            _host.SetStepObserver(OnStep);
            _host.Start(runImmediately: false);
        }
        catch (Exception failure)
        {
            var cleanupFailures = new List<Exception>();
            if (host is not null)
            {
                try
                {
                    host.Dispose();
                }
                catch (Exception cleanupFailure)
                {
                    deferredCleanupResources?.Add(host);
                    cleanupFailures.Add(cleanupFailure);
                }
            }

            try
            {
                scenario.Dispose();
            }
            catch (Exception cleanupFailure)
            {
                deferredCleanupResources?.Add(scenario);
                cleanupFailures.Add(cleanupFailure);
            }

            if (cleanupFailures.Count > 0)
            {
                throw new AggregateException(
                    "场景宿主构造失败且资源清理未完全成功。",
                    new[] { failure }.Concat(cleanupFailures));
            }

            throw;
        }
    }

    public SortingRuntimeSnapshot Snapshot => _snapshot;

    public GridMap Map => _scenario.Map;

    public StationMap Stations => _scenario.Stations;

    public ZoneMap Zones => _scenario.Zones;

    public ShowcaseVenue Venue => _scenario.Venue;

    public IReadOnlyList<GridPosition> StandbyCells => _scenario.StandbyCells;

    public bool IsPaused => _host.IsPaused;

    public SimulationRunControl RunControl => _host.RunControl;

    public Exception? Fault => _host.Fault;

    public InvariantViolation? InvariantViolation => _host.InvariantViolation;

    public SimulationFaultEvidence? FaultEvidence => _host.FaultEvidence;

    public bool Pause() => _host.Pause();

    public bool Resume() => _host.Resume();

    public bool RequestSingleStep() => _host.RequestSingleStep();

    public bool RequestStop() => _host.RequestStop();

    public bool ResetFromFault() => _host.ResetFromFault();

    /// <summary>
    /// 异步请求场景所有者线程采集重放上下文，避免 UI 阻塞和并发读取任务事件。
    /// </summary>
    public Task<SimulationFaultReplayContext> CreateFaultReplayContextAsync() =>
        Submit(new CreateFaultReplayContextCommand()).Task;

    /// <summary>在场景所有者线程采集任务流持久化快照。</summary>
    public Task<TaskFlowSnapshot> CaptureTaskFlowSnapshotAsync() =>
        Submit(new CaptureTaskFlowSnapshotCommand()).Task;

    /// <summary>在场景所有者线程采集完整任务仓库文档。</summary>
    public Task<TaskRepositoryDocument> CaptureTaskRepositoryDocumentAsync() =>
        Submit(new CaptureTaskRepositoryDocumentCommand()).Task;

    public Task<TaskRepositoryRestoreResult> RestoreTaskRepositoryAsync(
        TaskRepositoryDocument document) =>
        Submit(new RestoreTaskRepositoryCommand(document)).Task;

    public void SetSpeedMultiplier(int multiplier) =>
        _host.SetSpeedMultiplier(multiplier);

    /// <summary>异步提交场景命令并立即获得命令编号与完成票据。</summary>
    public SimulationCommandTicket<T> Submit<T>(
        SortingScenarioCommand<T> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return _host.Submit(
            _ => ExecuteCommand(command, NextVersion()),
            command.Operation);
    }

    /// <summary>异步提交无返回值命令。</summary>
    public void Post<T>(SortingScenarioCommand<T> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _host.Post(
            _fleet =>
            {
                _ = ExecuteCommand(command, NextVersion());
            },
            command.Operation);
    }

    public ManualTakeoverDecision EvaluateManualTakeover(string robotId) =>
        ManualTakeoverPolicy.Evaluate(robotId, Snapshot.Tasks);

    public void Dispose()
    {
        var failures = new List<Exception>();
        try
        {
            _host.Dispose();
        }
        catch (Exception ex)
        {
            failures.Add(ex);
        }

        try
        {
            _scenario.Dispose();
        }
        catch (Exception ex)
        {
            failures.Add(ex);
        }

        if (failures.Count == 1)
        {
            throw new AggregateException(
                "场景宿主释放失败。",
                failures);
        }

        if (failures.Count > 1)
        {
            throw new AggregateException(
                "仿真宿主与场景端口清理均失败。",
                failures);
        }
    }

    private void OnStep(FleetStepReport report)
    {
        if (report.DeltaSeconds <= 0.0)
        {
            return;
        }

        long version = NextVersion();
        _scenario.AdvanceBusiness(
            report.Snapshot,
            report.DeltaSeconds);
        _snapshot = _scenario.CaptureRuntimeSnapshot(version);
    }

    private T ExecuteCommand<T>(
        SortingScenarioCommand<T> command,
        long version)
    {
        try
        {
            T result = command.Execute(_scenario, version);
            _snapshot = _scenario.CaptureRuntimeSnapshot(version);
            return result;
        }
        catch (Exception commandFailure)
        {
            try
            {
                _snapshot = _scenario.CaptureRuntimeSnapshot(version);
            }
            catch (Exception snapshotFailure)
            {
                throw new AggregateException(
                    "场景命令失败且失败后的业务快照采集失败。",
                    commandFailure,
                    snapshotFailure);
            }

            throw;
        }
    }

    private long NextVersion()
    {
        while (true)
        {
            long current = Volatile.Read(ref _version);
            if (current == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "场景快照版本已达到可表示上限。");
            }

            long next = current + 1;
            if (Interlocked.CompareExchange(
                    ref _version,
                    next,
                    current) == current)
            {
                return next;
            }
        }
    }
}
