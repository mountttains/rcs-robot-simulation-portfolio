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
    public const int MaxTransitionReasonCharacters = 4_096;

    private readonly object _gate = new();
    private readonly Queue<SimulationRunTransition> _transitions = new();
    private SimulationRunState _state = SimulationRunState.Stopped;
    private string? _lastRejectionReason;
    private bool _requiresNewScene;
    private long _nextTransitionSequence;
    private long _droppedTransitionCount;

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
    public string? LastRejectionReason
    {
        get
        {
            lock (_gate)
            {
                return _lastRejectionReason;
            }
        }
    }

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

    /// <summary>因迁移日志容量上限而淘汰的事件总数。</summary>
    public long DroppedTransitionCount
    {
        get
        {
            lock (_gate)
            {
                return _droppedTransitionCount;
            }
        }
    }

    /// <summary>
    /// 下一次开始前是否必须重建场景。
    /// </summary>
    public bool RequiresNewScene
    {
        get
        {
            lock (_gate)
            {
                return _requiresNewScene;
            }
        }
    }

    /// <summary>尝试开始一次新的运行。仅 Stopped 且没有待处理场景重建请求时受理。</summary>
    public bool TryStartNewRun()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Stopped || _requiresNewScene)
            {
                return Reject($"状态 {_state} 不能开始新运行。");
            }

            TransitionTo(SimulationRunState.Running);
            _lastRejectionReason = null;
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
            _lastRejectionReason = null;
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
            _lastRejectionReason = null;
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
            _lastRejectionReason = null;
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
            _lastRejectionReason = null;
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
            _lastRejectionReason = null;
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
            _requiresNewScene = true;
            _lastRejectionReason = null;
            return true;
        }
    }

    /// <summary>系统级异常或已证实的不变量破坏进入 Faulted；局部单车失败不得调用本方法。</summary>
    public bool TryFault(string reason) =>
        TryFault(reason, onTransition: null);

    /// <summary>
    /// 进入 Faulted，并在状态锁内把首次迁移交给宿主关联故障证据。
    /// 已处于 Faulted 时幂等返回，不追加自迁移，也不覆盖首个根因证据。
    /// </summary>
    public bool TryFault(
        string reason,
        Action<SimulationRunTransition>? onTransition)
    {
        string normalizedReason = NormalizeTransitionReason(
            reason,
            "未提供故障原因");
        lock (_gate)
        {
            if (_state == SimulationRunState.Faulted)
            {
                return true;
            }

            SimulationRunTransition transition =
                TransitionTo(SimulationRunState.Faulted, normalizedReason);
            _lastRejectionReason = null;
            onTransition?.Invoke(transition);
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
            _requiresNewScene = true;
            _lastRejectionReason = null;
            return true;
        }
    }

    /// <summary>新建场景后清零迁移前置条件。</summary>
    public void ResetForNewScene()
    {
        lock (_gate)
        {
            if (_state != SimulationRunState.Stopped)
            {
                TransitionTo(
                    SimulationRunState.Stopped,
                    reason: "new-scene");
            }

            _requiresNewScene = false;
            _lastRejectionReason = null;
        }
    }

    private SimulationRunTransition TransitionTo(
        SimulationRunState next,
        string? reason = null)
    {
        if (_nextTransitionSequence == long.MaxValue)
        {
            throw new InvalidOperationException(
                "仿真运行迁移序号已达到可表示上限。");
        }

        string? normalizedReason = reason is null
            ? null
            : NormalizeTransitionReason(reason, "未提供迁移原因");
        SimulationRunState previous = _state;
        _state = next;
        var transition = new SimulationRunTransition(
            ++_nextTransitionSequence,
            previous,
            next,
            normalizedReason);
        _transitions.Enqueue(transition);

        while (_transitions.Count > TransitionCapacity)
        {
            _transitions.Dequeue();
            if (_droppedTransitionCount < long.MaxValue)
            {
                _droppedTransitionCount++;
            }
        }

        return transition;
    }

    private static string NormalizeTransitionReason(
        string? reason,
        string fallback)
    {
        if (string.IsNullOrWhiteSpace(reason))
        {
            return fallback;
        }

        var builder = new System.Text.StringBuilder(
            Math.Min(reason.Length, MaxTransitionReasonCharacters));
        foreach (char character in reason)
        {
            if (builder.Length == MaxTransitionReasonCharacters - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? fallback : normalized;
    }

    private bool Reject(string reason)
    {
        _lastRejectionReason = reason;
        return false;
    }
}
