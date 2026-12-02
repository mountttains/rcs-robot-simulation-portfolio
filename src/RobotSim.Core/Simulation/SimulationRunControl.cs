namespace RobotSim.Core.Simulation;

/// <summary>ADR-0006 暂定采用的完整仿真运行状态。</summary>
public enum SimulationRunState
{
    Stopped = 0,
    Running = 1,
    Paused = 2,
    Stepping = 3,
    Stopping = 4,
    Faulted = 5,
}

/// <summary>一次成功的运行状态迁移。</summary>
public readonly record struct SimulationRunTransition(
    long Sequence,
    SimulationRunState From,
    SimulationRunState To,
    string? Reason);

/// <summary>
/// 纯运行状态控制器。它不持有场景、时钟或 UI，只决定迁移是否被受理。
/// </summary>
/// <remarks>
/// <para>
/// ADR-0006 当前为 Provisional。本类型实现其六态与迁移结论，但状态不能因此宣称
/// “ADR 已 Accepted”或“故障收敛已完成”。
/// </para>
/// <para>
/// 所有迁移在同一个锁内完成，因此仿真线程与 UI 线程可以查询和提交控制请求；
/// 业务状态仍由仿真线程独占，本类型不提供对 Fleet、任务或交通状态的访问。
/// </para>
/// </remarks>
public sealed class SimulationRunControl
{
    public const int TransitionCapacity = 128;

    private readonly object _gate = new();
    private readonly Queue<SimulationRunTransition> _transitions = new();
    private SimulationRunState _state = SimulationRunState.Stopped;
    private long _nextTransitionSequence;

    /// <summary>当前运行状态。</summary>
    public SimulationRunState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    /// <summary>最近一次被拒绝的迁移原因；初始与成功后为 null。</summary>
    public string? LastRejectionReason { get; private set; }

    /// <summary>是否处于未开始或已完成停止的稳定状态。</summary>
    public bool IsStopped => State == SimulationRunState.Stopped;

    /// <summary>
    /// 是否处于一次已开始但尚未完成停止的运行。
    /// </summary>
    public bool IsActive => State != SimulationRunState.Stopped;

    /// <summary>是否允许本拍推进；连续运行和单步阶段为 true。</summary>
    public bool CanAdvance =>
        State is SimulationRunState.Running or SimulationRunState.Stepping;

    /// <summary>当前是否单步阶段。</summary>
    public bool IsStepping => State == SimulationRunState.Stepping;

    /// <summary>当前是否正在完成停止屏障。</summary>
    public bool IsStopping => State == SimulationRunState.Stopping;

    /// <summary>当前是否处于系统级故障。</summary>
    public bool IsFaulted => State == SimulationRunState.Faulted;

    /// <summary>当前保留的有序运行迁移事件；旧事件超过容量后从队首淘汰。</summary>
    public IReadOnlyList<SimulationRunTransition> GetTransitions()
    {
        lock (_gate)
        {
            return Array.AsReadOnly(_transitions.ToArray());
        }
    }

    /// <summary>
    /// 下一次开始前是否必须重建场景。
    /// </summary>
    public bool RequiresNewScene { get; private set; }

    /// <summary>尝试开始一次新的运行。仅 Stopped 且没有待处理场景重建请求时受理。</summary>
    public bool TryStartNewRun()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Stopped || RequiresNewScene)
            {
                return Reject($"状态 {_state} 不能开始新运行。");
            }

            TransitionTo(SimulationRunState.Running);
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>尝试暂停当前运行。仅 Running 状态受理，生效点为下一拍边界。</summary>
    public bool TryPause()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Running)
            {
                return Reject($"状态 {_state} 不能暂停。");
            }

            TransitionTo(SimulationRunState.Paused);
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>尝试继续当前运行。仅 Paused 状态受理。</summary>
    public bool TryResume()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Paused)
            {
                return Reject($"状态 {_state} 不能继续。");
            }

            TransitionTo(SimulationRunState.Running);
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>请求单步一个固定 tick。仅 Paused 状态受理。</summary>
    public bool TryStep()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Paused)
            {
                return Reject($"状态 {_state} 不能单步。");
            }

            TransitionTo(SimulationRunState.Stepping);
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>由 SIM 在单步 tick 完成并发布拍末快照后调用。</summary>
    public bool CompleteStep()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Stepping)
            {
                return Reject($"状态 {_state} 没有待完成的单步。");
            }

            TransitionTo(SimulationRunState.Paused);
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>请求停止。仅 Running / Paused / Stepping 受理，先进入 Stopping。</summary>
    public bool TryStop()
    {
        lock (_gate)
        {
            if (_state is not (
                SimulationRunState.Running
                or SimulationRunState.Paused
                or SimulationRunState.Stepping))
            {
                return Reject($"状态 {_state} 不能请求停止。");
            }

            TransitionTo(SimulationRunState.Stopping);
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>由 SIM 在停止屏障完成后调用，最终进入 Stopped 并请求下次重建场景。</summary>
    public bool CompleteStop()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Stopping)
            {
                return Reject($"状态 {_state} 没有待完成的停止。");
            }

            TransitionTo(SimulationRunState.Stopped);
            RequiresNewScene = true;
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>系统级异常或已证实的不变量破坏进入 Faulted；局部单车失败不得调用本方法。</summary>
    public bool TryFault(string reason)
    {
        lock (_gate)
        {
            TransitionTo(SimulationRunState.Faulted, reason);
            LastRejectionReason = string.IsNullOrWhiteSpace(reason) ? null : reason;
            return true;
        }
    }

    /// <summary>人工确认故障后复位。复位后必须重建场景，不允许直接回到 Running。</summary>
    public bool TryResetFromFault()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Faulted)
            {
                return Reject($"状态 {_state} 不是 Faulted。");
            }

            TransitionTo(SimulationRunState.Stopped);
            RequiresNewScene = true;
            LastRejectionReason = null;
            return true;
        }
    }

    /// <summary>新建场景后清零迁移前置条件。</summary>
    public void ResetForNewScene()
    {
        lock (_gate)
        {
            _state = SimulationRunState.Stopped;
            RequiresNewScene = false;
            LastRejectionReason = null;
        }
    }

    private void TransitionTo(SimulationRunState next, string? reason = null)
    {
        SimulationRunState previous = _state;
        _state = next;
        _transitions.Enqueue(new SimulationRunTransition(
            Interlocked.Increment(ref _nextTransitionSequence),
            previous,
            next,
            reason));

        while (_transitions.Count > TransitionCapacity)
        {
            _transitions.Dequeue();
        }
    }

    private bool Reject(string reason)
    {
        LastRejectionReason = reason;
        return false;
    }
}
