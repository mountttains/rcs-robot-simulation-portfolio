using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 分拣场景的后台所有者与快照发布器。
/// </summary>
/// <remarks>
/// 创建后立即启动为暂停状态：后台线程可以消费命令和发布快照，但不会推进仿真。
/// UI 只能通过 <see cref="Invoke{T}"/> 写场景，通过 <see cref="Snapshot"/> 读取。
/// </remarks>
public sealed class SortingScenarioHost : IDisposable
{
    private readonly SortingScenario _scenario;
    private readonly SimulationHost _host;
    private long _version;
    private volatile SortingRuntimeSnapshot _snapshot;

    public SortingScenarioHost(SortingScenario scenario)
    {
        ArgumentNullException.ThrowIfNull(scenario);

        _scenario = scenario;
        _snapshot = scenario.CaptureRuntimeSnapshot(version: 0);
        _host = new SimulationHost(
            scenario.Fleet,
            RobotDefaults.SimulationStepSeconds,
            maxStepsPerAdvance: 8);
        _host.SetStepObserver(OnStep);
        _host.Start(runImmediately: false);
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

    public bool Pause() => _host.Pause();

    public bool Resume() => _host.Resume();

    public bool RequestSingleStep() => _host.RequestSingleStep();

    public bool RequestStop() => _host.RequestStop();

    public void SetSpeedMultiplier(int multiplier) =>
        _host.SetSpeedMultiplier(multiplier);

    /// <summary>异步提交场景命令并立即获得命令编号与完成票据。</summary>
    public SimulationCommandTicket<T> Submit<T>(Func<SortingScenario, T> command)
    {
        ArgumentNullException.ThrowIfNull(command);

        return _host.Submit(_ =>
        {
            T result = command(_scenario);
            long version = Interlocked.Increment(ref _version);
            _snapshot = _scenario.CaptureRuntimeSnapshot(version);
            return result;
        });
    }

    /// <summary>异步提交无返回值命令。</summary>
    public long Post(Action<SortingScenario> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Submit(scenario =>
        {
            command(scenario);
            return true;
        }).CommandId;
    }

    public ManualTakeoverDecision EvaluateManualTakeover(string robotId) =>
        ManualTakeoverPolicy.Evaluate(robotId, Snapshot.Tasks);

    /// <summary>
    /// 在仿真线程执行一次有返回值的命令，并等待结果。
    /// </summary>
    /// <remarks>
    /// 这是接线阶段的同步边界：不会解决 UI 阻塞问题，但先保证状态只有一个写者。
    /// 后续可替换为命令编号与异步回执。
    /// </remarks>
    public T Invoke<T>(Func<SortingScenario, T> command)
    {
        SimulationCommandTicket<T> ticket = Submit(command);
        if (!ticket.Task.Wait(TimeSpan.FromSeconds(5)))
        {
            throw new TimeoutException(
                $"仿真命令 {ticket.CommandId} 在 5 秒内未完成。");
        }

        return ticket.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action<SortingScenario> command)
    {
        Invoke(scenario =>
        {
            command(scenario);
            return true;
        });
    }

    public void Dispose() => _host.Dispose();

    private void OnStep(FleetStepReport report)
    {
        if (report.DeltaSeconds <= 0.0)
        {
            return;
        }

        _scenario.AdvanceBusiness(report.Snapshot);
        long version = Interlocked.Increment(ref _version);
        _snapshot = _scenario.CaptureRuntimeSnapshot(version);
    }
}
