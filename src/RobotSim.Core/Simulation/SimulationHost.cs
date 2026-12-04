using System.Diagnostics;
using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Simulation;

/// <summary>一次异步仿真命令的编号与完成票据。</summary>
public readonly record struct SimulationCommandTicket<T>(
    long CommandId,
    Task<T> Task);

/// <summary>
/// 独立仿真循环：拥有 <see cref="FleetSimulation"/> 并在自己的线程上推进它。
/// </summary>
/// <remarks>
/// <para>
/// **为什么单独一层**：UI 曾直接由定时器
/// 直接调 <c>FleetSimulation.Step()</c>。单机演示时看不出问题，
/// 但交通控制一旦有等待与重试，一次 <c>Step()</c> 的耗时会随车数上升，
/// UI 抖动直接变成调度节奏抖动——仿真快慢取决于界面画得多快，这是错的。
/// </para>
/// <para>
/// **线程约定**（对应 <see cref="AgvRobot"/> 类注释里那条约束）：
/// <list type="bullet">
///   <item>仿真线程独占一切会改变仿真状态的方法：<c>Step</c>、<c>SetGoal</c>、<c>StopAll</c>、
///         <c>AddRobot</c>、<c>ReconfigureMotion</c>、<c>PutCommand</c>；</item>
///   <item>UI 线程只做两件事：**投递命令**到队列、**读取最近发布快照**。</item>
/// </list>
/// 命令不是直接调用，而是入队后由仿真线程消费，因此没有跨线程改状态的问题。
/// </para>
/// <para>
/// **快照发布是整体替换**：仿真线程每轮算出一份完整 <see cref="FleetSnapshot"/>
/// 并原子替换引用，UI 线程拿到的永远是某一轮的完整结果，不会读到「一半新一半旧」。
/// 快照里的集合在发布后不再被修改（<see cref="FleetSnapshot"/> 由引擎新建），
/// 所以 UI 可以在自己线程上安心遍历。
/// </para>
/// <para>
/// **指令槽覆盖语义与队列的配合**：<see cref="RobotCommand"/> 的覆盖语义意味着
/// 同一台车连续投递多条时只有最后一条生效。命令队列只保证「投递顺序 == 执行顺序」，
/// 不改变覆盖语义——这里刻意不做去重或合并，否则会与真机行为分叉。
/// </para>
/// </remarks>
public sealed class SimulationHost : IDisposable
{
    /// <summary>单轮最多补算的步数，避免机器卡顿后一次性补几千步。</summary>
    private const int MaxStepsPerPump = 5;
    private const int MaxTaskBindingEvidence = 200_000;
    private const int MaxTaskEventEvidence = 4_096;
    private const int MaxEvidenceIdentifierCharacters = 128;
    private const int HostTraceCapacity =
        SimulationHostInputTrace.Capacity;

    private readonly FleetSimulation _fleet;
    private readonly SimulationClock _clock;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly object _commandLock = new();
    private readonly int _commandCapacity;
    private readonly Func<SimulationFaultReplayContext>? _faultReplayContextProvider;
    private readonly Func<IReadOnlyList<SimulationTaskBindingSnapshot>>?
        _taskBindingProvider;
    private readonly Func<IReadOnlyList<SimulationTaskEventSnapshot>>?
        _taskEventProvider;
    private readonly SimulationRunControl _runControl = new();
    private readonly InvariantSupervisor _invariantSupervisor = new();

    /// <summary>待执行命令。持有锁只做入队/整段取走，不在锁内调用引擎。</summary>
    private readonly List<QueuedCommand> _commands = new();
    private readonly Queue<SimulationHostTraceEntry> _hostTrace = new();
    private long _nextCommandId;
    private long _nextHostTraceSequence;
    private long _droppedHostTraceEntries;
    private SimulationHostFailurePhase _currentFailurePhase =
        SimulationHostFailurePhase.Lifecycle;
    private SimulationRunState _lastObservedTraceRunState =
        SimulationRunState.Stopped;
    private SimulationRunState _runStateAtFailure =
        SimulationRunState.Stopped;

    private volatile FleetSnapshot? _snapshot;
    private Exception? _fault;
    private volatile InvariantViolation? _invariantViolation;
    private volatile SimulationFaultEvidence? _faultEvidence;
    private long _lastTimestamp;
    private long _droppedSteps;
    private long _baseClockDroppedSteps;
    private volatile bool _shutdownTimedOut;
    private volatile bool _disposed;
    private volatile bool _acceptingCommands = true;
    private int _disposeState;
    private int _startState;
    private Task? _deferredStopSignalCleanup;
    private readonly object _lifecycleGate = new();
    private volatile int _speedMultiplier = 1;
    private Action<FleetStepReport>? _stepObserver;
    private volatile bool _started;

    public SimulationHost(
        FleetSimulation fleet,
        double stepSeconds,
        int maxStepsPerAdvance,
        int commandCapacity = 256,
        Func<SimulationFaultReplayContext>? faultReplayContextProvider = null,
        Func<IReadOnlyList<SimulationTaskBindingSnapshot>>? taskBindingProvider = null,
        Func<IReadOnlyList<SimulationTaskEventSnapshot>>? taskEventProvider = null)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        if (commandCapacity < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(commandCapacity),
                commandCapacity,
                "命令队列容量至少为 1。");
        }

        _fleet = fleet;
        _clock = new SimulationClock(stepSeconds, maxStepsPerAdvance);
        _commandCapacity = commandCapacity;
        _faultReplayContextProvider = faultReplayContextProvider;
        _taskBindingProvider = taskBindingProvider;
        _taskEventProvider = taskEventProvider;

        _thread = new Thread(Run)
        {
            IsBackground = true,
            Name = "RobotSim.SimulationLoop",
        };
    }

    /// <summary>仿真线程是否仍在推进。</summary>
    public bool IsRunning => _started && !_disposed && _thread.IsAlive;

    /// <summary>运行状态控制器。推进许可由该状态机统一决定。</summary>
    public SimulationRunControl RunControl => _runControl;

    /// <summary>当前运行状态。</summary>
    public SimulationRunState RunState => _runControl.State;

    /// <summary>是否处于暂停状态。暂停时仍消费命令，但不推进仿真步。</summary>
    public bool IsPaused => RunState == SimulationRunState.Paused;

    /// <summary>当前是否允许本拍推进。</summary>
    public bool IsAdvancing => IsRunning && _runControl.CanAdvance;

    /// <summary>
    /// 仿真线程因未处理异常退出时的异常对象；正常运行时为 null。
    /// </summary>
    /// <remarks>
    /// 后台线程抛出的异常不会自动传到 UI，没有这个字段的话界面上只会表现为
    /// 「机器人不动了」，而日志里一片安静。
    /// </remarks>
    public Exception? Fault => Volatile.Read(ref _fault);

    /// <summary>
    /// 最近一次系统级不变量违反；没有违反时为 null。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Fault"/> 分开：后者表示后台线程抛异常，本属性表示快照本身
    /// 违反了系统不变量。两者都会阻止继续推进，但证据和处置原因不同。
    /// </remarks>
    public InvariantViolation? InvariantViolation => _invariantViolation;

    /// <summary>最近一次系统级故障及其人工复位关联证据。</summary>
    public SimulationFaultEvidence? FaultEvidence => _faultEvidence;

    /// <summary>最近一次发布的快照。启动前为 null。</summary>
    public FleetSnapshot? Snapshot => _snapshot;

    /// <summary>累计因超出单轮上限而丢弃的步数。持续增长说明机器跟不上仿真频率。</summary>
    public long DroppedSteps => Interlocked.Read(ref _droppedSteps);

    /// <summary>已实际执行的仿真步数。</summary>
    /// <remarks>
    /// 取 Fleet 的实际 tick，而不是时钟本轮的应执行步数：暂停或停止可能在
    /// 同一批补算中途生效，未执行的步数不能计入“已推进”。
    /// </remarks>
    public long TotalSteps => _fleet.TickCount;

    /// <summary>命令队列容量。</summary>
    public int CommandCapacity => _commandCapacity;

    /// <summary>释放时是否未能在 5 秒内等待后台线程退出。</summary>
    public bool ShutdownTimedOut => _shutdownTimedOut;

    /// <summary>
    /// 释放超时后的后台收尾任务；线程最终退出后释放停止句柄。
    /// 未发生超时时返回已完成任务。
    /// </summary>
    public Task ShutdownCleanup =>
        Volatile.Read(ref _deferredStopSignalCleanup)
        ?? Task.CompletedTask;

    /// <summary>当前尚未被仿真线程取走的命令数。</summary>
    public int PendingCommandCount
    {
        get
        {
            lock (_commandLock)
            {
                return _commands.Count;
            }
        }
    }

    /// <summary>
    /// 注册「每轮推进完成」的回调。回调在**仿真线程**上执行，可以安全地读改引擎状态。
    /// </summary>
    /// <remarks>
    /// <para>
    /// **为什么用「持续生效的回调」而不是让界面每帧 Post 一条命令**：分拣调度器必须是
    /// 仿真时钟上的常驻参与者（每 tick 推一次状态机），而 Post 的语义是「下一轮执行一次」，
    /// 想在仿真里做到「每 tick 都跑」就得每帧从 UI 重新投递一次。那样调度器的推进节奏
    /// 就重新取决于界面画得多快，正是拆线程要断开的那条耦合（设计方案 11.8）。
    /// </para>
    /// <para>
    /// **为什么不是把调度器塞进 FleetSimulation**：那会让仿真引擎反过来依赖任务业务，
    /// 违反设计方案 2.1 的分层原则。回调让「谁参与推进」成为宿主的外部决定，
    /// 引擎本身仍然只认 <c>Step</c>。
    /// </para>
    /// <para>
    /// 只能在本对象启动前设置。启动后再换回调会与正在跑的循环竞争，
    /// 而「有时生效有时不生效」的观察者比没有更难排查。
    /// </para>
    /// </remarks>
    public void SetStepObserver(Action<FleetStepReport>? observer)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started)
            {
                throw new InvalidOperationException(
                    "推进回调必须在 Start() 之前设置。");
            }

            _stepObserver = observer;
        }
    }

    /// <summary>启动仿真循环。</summary>
    /// <param name="runImmediately">
    /// true 时同时进入 Running；false 时线程启动但保持 Stopped，等待外部显式开始。
    /// </param>
    public void Start(bool runImmediately = true)
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started || _startState != 0)
            {
                throw new InvalidOperationException(
                    _started
                        ? "仿真宿主已经启动。"
                        : "仿真宿主启动已失败，不能再次启动。");
            }

            _startState = 1;
            if (runImmediately && !_runControl.TryStartNewRun())
            {
                _startState = 0;
                throw new InvalidOperationException(
                    _runControl.LastRejectionReason ?? "当前运行状态不能直接启动。");
            }

            // 起表必须在循环启动前：否则第一轮会把「对象构造到线程真正跑起来」
            // 这段不确定间隔当经过时间，直接顶到单轮上限并记一笔丢弃。
            _lastTimestamp = Stopwatch.GetTimestamp();
            try
            {
                _thread.Start();
                _started = true;
            }
            catch (Exception ex)
            {
                _startState = 2;
                _acceptingCommands = false;
                _runControl.ResetForNewScene();
                FailPending(ex);
                throw;
            }
        }
    }

    /// <summary>暂停仿真推进。命令仍可在暂停状态下投递并被消费。</summary>
    public bool Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _runControl.TryPause();
    }

    /// <summary>继续仿真推进。</summary>
    public bool Resume()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _runControl.TryResume();
    }

    /// <summary>请求单步一个固定 tick；仅 Paused 状态受理，完成后回到 Paused。</summary>
    public bool RequestSingleStep()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        return _runControl.TryStep();
    }

    /// <summary>请求在最迟当前拍结束后停止；随后由宿主完成 Stopping → Stopped。</summary>
    public bool RequestStop()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        QueuedCommand[] pending;
        lock (_commandLock)
        {
            if (!_runControl.TryStop())
            {
                return false;
            }

            _acceptingCommands = false;
            pending = TakePendingCommandsLocked();
        }

        FailCommands(
            pending,
            new InvalidOperationException(
                "仿真已进入停止屏障，尚未执行的命令被拒绝。"));
        return true;
    }

    /// <summary>设置仿真倍速；只改变推进步数，不改变固定步长。</summary>
    public void SetSpeedMultiplier(int multiplier)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (multiplier < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(multiplier), multiplier, "倍速至少为 1。");
        }

        _speedMultiplier = multiplier;
    }

    /// <summary>
    /// 投递一条命令，由仿真线程在下一轮开头执行。可从任意线程调用。
    /// </summary>
    internal void Post(
        Action<FleetSimulation> command,
        string? operation = null)
    {
        ArgumentNullException.ThrowIfNull(command);
        ObjectDisposedException.ThrowIf(_disposed, this);

        long commandId = NextCommandId();
        CommandEnqueueResult result =
            TryEnqueue(new ActionCommand(
                commandId,
                command,
                NormalizeTraceDetail(
                    operation,
                    "custom-fleet-command")));
        if (result != CommandEnqueueResult.Enqueued)
        {
            throw CreateCommandEnqueueException(commandId, result);
        }
    }

    /// <summary>
    /// 投递有返回值的命令，并立即返回命令编号与异步结果。
    /// </summary>
    internal SimulationCommandTicket<T> Submit<T>(
        Func<FleetSimulation, T> command,
        string? operation = null)
    {
        ArgumentNullException.ThrowIfNull(command);

        long commandId = NextCommandId();
        if (_disposed)
        {
            return RejectedTicket<T>(
                commandId,
                new ObjectDisposedException(nameof(SimulationHost)));
        }

        var pending = new ResultCommand<T>(
            commandId,
            command,
            NormalizeTraceDetail(
                operation,
                "custom-fleet-result-command"));
        CommandEnqueueResult result = TryEnqueue(pending);
        if (result != CommandEnqueueResult.Enqueued)
        {
            return RejectedTicket<T>(
                commandId,
                CreateCommandEnqueueException(commandId, result));
        }

        return new SimulationCommandTicket<T>(commandId, pending.Task);
    }

    private CommandEnqueueResult TryEnqueue(QueuedCommand command)
    {
        lock (_commandLock)
        {
            if (_disposed)
            {
                return CommandEnqueueResult.Disposed;
            }

            if (!_acceptingCommands || _runControl.IsFaulted)
            {
                return CommandEnqueueResult.NotAccepting;
            }

            if (_commands.Count >= _commandCapacity)
            {
                return CommandEnqueueResult.QueueFull;
            }

            _commands.Add(command);
            return CommandEnqueueResult.Enqueued;
        }
    }

    private Exception CreateCommandEnqueueException(
        long commandId,
        CommandEnqueueResult result) =>
        result switch
        {
            CommandEnqueueResult.Disposed =>
                new ObjectDisposedException(nameof(SimulationHost)),
            CommandEnqueueResult.NotAccepting =>
                new InvalidOperationException(
                    _runControl.IsFaulted
                        ? "仿真宿主处于 Faulted，不能接收新命令。"
                        : "仿真宿主已停止接收新命令。"),
            CommandEnqueueResult.QueueFull =>
                new InvalidOperationException(
                    $"命令队列已满（容量 {_commandCapacity}），" +
                    $"命令 {commandId} 被拒绝。"),
            _ => new InvalidOperationException("命令未进入队列。"),
        };

    private long NextCommandId()
    {
        while (true)
        {
            long current = Volatile.Read(ref _nextCommandId);
            if (current == long.MaxValue)
            {
                throw new InvalidOperationException(
                    "仿真命令编号已达到可表示上限。");
            }

            long next = current + 1;
            if (Interlocked.CompareExchange(
                    ref _nextCommandId,
                    next,
                    current) == current)
            {
                return next;
            }
        }
    }

    /// <summary>设置目标格。<paramref name="goal"/> 为 null 表示清除目标。</summary>
    public void SetGoal(string robotId, GridPosition goal) =>
        Post(
            fleet => fleet.SetGoal(robotId, goal),
            $"set-goal robot={robotId} " +
            $"cell=({goal.Row},{goal.Column})");

    /// <summary>立即停止全部机器人并丢弃目标。</summary>
    public void StopAll() =>
        Post(fleet => fleet.StopAll(), "stop-all");

    /// <summary>改某台机器人的速度与加速度上限，保留当前速度与已走距离。</summary>
    public void ReconfigureMotion(string robotId, double speedMps, double accelerationMps2) =>
        Post(fleet =>
        {
            foreach (AgvRobot robot in fleet.Robots)
            {
                if (string.Equals(robot.RobotId, robotId, StringComparison.Ordinal))
                {
                    robot.ReconfigureMotion(speedMps, accelerationMps2);
                    return;
                }
            }
        },
        $"reconfigure-motion robot={robotId} " +
        $"speed={speedMps:0.###} acceleration={accelerationMps2:0.###}");

    /// <summary>
    /// 给指定机器人下一条**手动**指令，经交通仲裁后才落地。
    /// </summary>
    /// <returns>
    /// 命令是否被接受。<c>false</c> 表示目标格被他人占用，机器人原地不动。
    /// </returns>
    /// <remarks>
    /// 与 <see cref="Post"/> 直接改机器人不同：这里必须走
    /// <see cref="FleetSimulation.PutManualCommand"/>，否则命令会绕过交通层。
    /// 实测直接下发会让两车中心距压到 0.248 m 并从画面上互相穿过。
    /// </remarks>
    public void PutManualCommand(string robotId, RobotCommand command) =>
        Post(
            fleet => fleet.PutManualCommand(robotId, command),
            $"manual-command robot={robotId} " +
            $"command={DescribeRobotCommand(command)}");

    public void Dispose()
    {
        if (Volatile.Read(ref _disposeState) != 0)
        {
            return;
        }

        lock (_lifecycleGate)
        {
            if (Interlocked.CompareExchange(ref _disposeState, 1, 0) != 0)
            {
                return;
            }

            _disposed = true;
            _acceptingCommands = false;
            _stopSignal.Set();

            // 必须等线程真正退出：否则它可能还在 Step() 时 UI 已开始拆控件。
            // 5 秒是兜底上限——正常一轮 Pump 远小于此，等到超时说明循环里有阻塞调用。
            bool threadStopped = true;
            if (_started)
            {
                threadStopped = _thread.Join(TimeSpan.FromSeconds(5));
                _shutdownTimedOut = !threadStopped;
            }

            FailPending(new ObjectDisposedException(nameof(SimulationHost)));
            if (threadStopped)
            {
                _stopSignal.Dispose();
            }
            else
            {
                Task cleanup = Task.Factory.StartNew(
                    () =>
                    {
                        _thread.Join();
                        _stopSignal.Dispose();
                    },
                    CancellationToken.None,
                    TaskCreationOptions.LongRunning,
                    TaskScheduler.Default);
                Volatile.Write(ref _deferredStopSignalCleanup, cleanup);
            }
        }
    }

    private void Run()
    {
        WaitHandle[] waitHandles = { _stopSignal.WaitHandle };
        bool resuming = true;

        while (!_disposed)
        {
            try
            {
                // 命令在推进前执行：设定目标/下发指令应当作用于本轮，而不是等到下一轮，
                // 否则用户点了地图要等一个完整帧间隔才看到反应。
                _currentFailurePhase =
                    SimulationHostFailurePhase.DrainCommands;
                DrainCommands();

                int steps = 0;
                SimulationRunState state = _runControl.State;
                RecordRunStateChange(state);
                if (state == SimulationRunState.Running)
                {
                    _currentFailurePhase =
                        SimulationHostFailurePhase.AdvanceClock;
                    long now = Stopwatch.GetTimestamp();
                    if (resuming)
                    {
                        _lastTimestamp = now;
                        resuming = false;
                    }

                    double elapsedSeconds =
                        (now - _lastTimestamp) / (double)Stopwatch.Frequency;
                    _lastTimestamp = now;
                    int baseSteps = _clock.Advance(elapsedSeconds);
                    long currentBaseDropped = _clock.DroppedSteps;
                    long baseDroppedDelta =
                        currentBaseDropped - _baseClockDroppedSteps;
                    _baseClockDroppedSteps = currentBaseDropped;
                    int multiplier = _speedMultiplier;
                    long baseDueSteps = SaturatingAdd(
                        baseSteps,
                        baseDroppedDelta);
                    long desiredSteps = SaturatingMultiply(
                        baseDueSteps,
                        multiplier);
                    int requestedSteps = (int)Math.Min(
                        desiredSteps,
                        _clock.MaxStepsPerAdvance);
                    long scaledDropped =
                        desiredSteps - requestedSteps;
                    if (scaledDropped > 0)
                    {
                        AddDroppedSteps(scaledDropped);
                    }

                    RecordHostTrace(
                        SimulationHostTraceEntryKind.PumpStarted,
                        null,
                        $"running elapsed={elapsedSeconds:0.######}s " +
                        $"baseSteps={baseSteps} multiplier={multiplier} " +
                        $"requestedSteps={requestedSteps} " +
                        $"scaledDropped={scaledDropped}");
                    for (int i = 0; i < requestedSteps && !_disposed; i++)
                    {
                        if (_runControl.State != SimulationRunState.Running)
                        {
                            break;
                        }

                        _currentFailurePhase =
                            SimulationHostFailurePhase.FleetStep;
                        _fleet.Step();
                        steps++;
                    }
                }
                else if (state == SimulationRunState.Stepping)
                {
                    RecordHostTrace(
                        SimulationHostTraceEntryKind.PumpStarted,
                        null,
                        "single-step requestedSteps=1");
                    _currentFailurePhase =
                        SimulationHostFailurePhase.FleetStep;
                    _fleet.Step();
                    steps = 1;
                    _runControl.CompleteStep();
                    resuming = true;
                }
                else if (state == SimulationRunState.Stopping)
                {
                    _runControl.CompleteStop();
                    resuming = true;
                }
                else
                {
                    resuming = true;
                }

                if (steps > 0)
                {
                    RecordHostTrace(
                        SimulationHostTraceEntryKind.PumpCompleted,
                        null,
                        $"completedSteps={steps}");
                }

                // 无步可推进时也发布一次快照：命令可能改了状态（如 StopAll）而没有 Step。
                _currentFailurePhase =
                    SimulationHostFailurePhase.Snapshot;
                FleetSnapshot candidate = _fleet.GetSnapshot();

                // 观察者在快照发布**之前**执行：调度器在同一轮里下发的目标虽然要等下一份快照
                // 才能看到，但把回调放在发布之后会让它在「界面已看过旧状态」的窗口里改状态，
                // 反而多出一帧不一致。
                _currentFailurePhase =
                    SimulationHostFailurePhase.StepObserver;
                _stepObserver?.Invoke(new FleetStepReport(
                    _fleet,
                    candidate,
                    steps * _fleet.StepSeconds));

                _currentFailurePhase =
                    SimulationHostFailurePhase.TaskBindings;
                IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings =
                    CaptureTaskBindingsForStep();
                _currentFailurePhase =
                    SimulationHostFailurePhase.TaskEvents;
                IReadOnlyList<SimulationTaskEventSnapshot>? taskEvents =
                    CaptureTaskEventsForStep();
                _currentFailurePhase =
                    SimulationHostFailurePhase.InvariantSupervisor;
                IReadOnlyList<InvariantViolation> violations =
                    _invariantSupervisor.Check(
                        candidate,
                        taskBindings,
                        taskEvents);
                if (violations.Count > 0)
                {
                    InvariantViolation violation = violations[0];
                    _invariantViolation = violation;
                    _snapshot = candidate;
                    _acceptingCommands = false;
                    _runControl.TryFault(
                        violation.Message,
                        transition =>
                        {
                            try
                            {
                                _faultEvidence = CreateInvariantEvidence(
                                    violations,
                                    candidate,
                                    taskBindings,
                                    taskEvents,
                                    transition.Sequence);
                            }
                            catch (Exception evidenceFailure)
                            {
                                _faultEvidence =
                                    CreateInvariantEvidenceFallback(
                                        violations,
                                        candidate,
                                        taskBindings,
                                        taskEvents,
                                        transition.Sequence,
                                        evidenceFailure);
                            }
                        });
                    FailPending(new InvalidOperationException(
                        $"{violation.Code}: {violation.Message}"));
                    return;
                }

                _snapshot = candidate;
                _currentFailurePhase =
                    SimulationHostFailurePhase.Lifecycle;
            }
            catch (Exception ex)
            {
                // 后台线程的异常不会传到 UI，静默吞掉会让仿真「莫名其妙停住」而无任何线索。
                // 先记下现场并停止推进，由 UI 侧发现 IsRunning 变化后展示。
                _acceptingCommands = false;
                SimulationHostFailurePhase failingPhase =
                    _currentFailurePhase;
                _runStateAtFailure = _runControl.State;
                _currentFailurePhase =
                    SimulationHostFailurePhase.PublishSnapshot;
                PublishFaultSnapshot();
                _currentFailurePhase = failingPhase;
                string exceptionDescription = DescribeException(ex);
                RecordHostTrace(
                    SimulationHostTraceEntryKind.Exception,
                    null,
                    $"phase={_currentFailurePhase} " +
                    exceptionDescription);
                Volatile.Write(ref _fault, ex);
                _runControl.TryFault(
                    exceptionDescription,
                    transition =>
                    {
                        try
                        {
                            _faultEvidence = CreateHostExceptionEvidence(
                                ex,
                                transition.Sequence);
                        }
                        catch (Exception evidenceFailure)
                        {
                            _faultEvidence =
                                CreateHostExceptionEvidenceFallback(
                                    ex,
                                    transition.Sequence,
                                    evidenceFailure);
                        }
                    });
                FailPending(ex);
                return;
            }

            // 用「等待停止信号」而不是 Thread.Sleep 来睡：Dispose 时能立即醒来退出，
            // 不用陪睡满一个帧间隔。
            WaitHandle.WaitAny(waitHandles, 1);
        }
    }

    /// <summary>人工确认故障并复位；保留原始证据并记录复位迁移序号。</summary>
    public bool ResetFromFault()
    {
        lock (_lifecycleGate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!_runControl.TryResetFromFault())
            {
                return false;
            }

            if (_faultEvidence is { } evidence)
            {
                _faultEvidence = evidence with
                {
                    ResetTransitionSequence = LastTransitionSequence(),
                };
            }

            return true;
        }
    }

    private SimulationFaultEvidence CreateInvariantEvidence(
        IReadOnlyList<InvariantViolation> violations,
        FleetSnapshot snapshot,
        IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings,
        IReadOnlyList<SimulationTaskEventSnapshot>? taskEvents,
        long faultTransitionSequence)
    {
        InvariantViolation violation = violations[0];
        string? snapshotProblem =
            DescribeUnusableEvidenceSnapshot(snapshot);
        if (snapshotProblem is not null)
        {
            throw new InvalidOperationException(
                $"不变量触发快照无法生成完整故障证据：{snapshotProblem}");
        }

        string? taskEvidenceProblem =
            DescribeUnusableTaskBindings(taskBindings);
        if (taskEvidenceProblem is not null)
        {
            taskBindings = null;
        }

        string? taskEventProblem =
            DescribeUnusableTaskEvents(taskEvents);
        if (taskEventProblem is not null)
        {
            taskEvents = null;
        }

        string? evidenceCaptureError = CombineEvidenceErrors(
            taskEvidenceProblem is null
                ? null
                : $"TASK 绑定快照未纳入证据：{taskEvidenceProblem}",
            taskEventProblem is null
                ? null
                : $"TASK 事件快照未纳入证据：{taskEventProblem}");
        (SimulationFaultReplayContext? replayContext, string? replayError) =
            CaptureReplayContext();
        long evidenceTick = Math.Max(
            snapshot.TickCount,
            _fleet.TickCount);
        double evidenceSimTime = Math.Max(
            snapshot.SimulatedSeconds,
            SafeEvidenceSimulatedSeconds());
        if (taskEvents is not null)
        {
            foreach (SimulationTaskEventSnapshot taskEvent in taskEvents)
            {
                evidenceTick = Math.Max(
                    evidenceTick,
                    taskEvent.TickCount);
                evidenceSimTime = Math.Max(
                    evidenceSimTime,
                    taskEvent.SimulatedSeconds);
            }
        }

        return new SimulationFaultEvidence(
            SimulationFaultSource.InvariantViolation,
            violation.Code,
            violation.Message,
            evidenceTick,
            evidenceSimTime,
            Array.AsReadOnly(violation.RobotIds.ToArray()),
            snapshot,
            faultTransitionSequence,
            ReplayContext: replayContext,
            ReplayContextError: replayError,
            InvariantViolations: Array.AsReadOnly(violations.ToArray()),
            EvidenceCaptureError: evidenceCaptureError,
            TaskBindings: taskBindings is null
                ? null
                : Array.AsReadOnly(taskBindings.ToArray()),
            TaskEvents: taskEvents is null
                ? null
                : Array.AsReadOnly(taskEvents.ToArray()));
    }

    private SimulationFaultEvidence CreateHostExceptionEvidence(
        Exception exception,
        long faultTransitionSequence)
    {
        (FleetSnapshot? snapshot, bool snapshotCapturedLive, string? evidenceError) =
            CaptureEvidenceSnapshot();
        (IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings,
            string? bindingError) = CaptureTaskBindingEvidence();
        (IReadOnlyList<SimulationTaskEventSnapshot>? taskEvents,
            string? taskEventError) = CaptureTaskEventEvidence();
        (SimulationHostInputTrace? hostInputTrace,
            string? hostTraceError) =
            CaptureHostInputTraceEvidence();
        string? captureError = CombineEvidenceErrors(
            CombineEvidenceErrors(
                CombineEvidenceErrors(evidenceError, bindingError),
                taskEventError),
            hostTraceError);
        string[] robotIds = snapshot is null
            ? Array.Empty<string>()
            : snapshot.Robots
                .Select(robot => robot.RobotId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
        long evidenceTick = snapshot is null
            ? SafeEvidenceTickCount()
            : Math.Max(snapshot.TickCount, _fleet.TickCount);
        double evidenceSimTime = snapshot is null
            ? SafeEvidenceSimulatedSeconds()
            : Math.Max(
                snapshot.SimulatedSeconds,
                SafeEvidenceSimulatedSeconds());
        if (taskEvents is not null)
        {
            foreach (SimulationTaskEventSnapshot taskEvent in taskEvents)
            {
                evidenceTick = Math.Max(
                    evidenceTick,
                    taskEvent.TickCount);
                evidenceSimTime = Math.Max(
                    evidenceSimTime,
                    taskEvent.SimulatedSeconds);
            }
        }

        (SimulationFaultReplayContext? replayContext, string? replayError) =
            CaptureReplayContext();
        return new SimulationFaultEvidence(
            SimulationFaultSource.HostException,
            "HOST_EXCEPTION",
            DeviceResultNormalization.NormalizeReason(
                DescribeException(exception)) ??
            $"{exception.GetType().Name}",
            evidenceTick,
            evidenceSimTime,
            Array.AsReadOnly(robotIds),
            snapshot,
            faultTransitionSequence,
            ReplayContext: replayContext,
            ReplayContextError: replayError,
            EvidenceCaptureError: captureError,
            TaskBindings: taskBindings,
            TaskEvents: taskEvents,
            SnapshotCapturedLive: snapshotCapturedLive,
            SnapshotCaptureError: evidenceError,
            HostInputTrace: hostInputTrace,
            HostInputTraceError: hostTraceError);
    }

    private SimulationFaultEvidence CreateInvariantEvidenceFallback(
        IReadOnlyList<InvariantViolation> violations,
        FleetSnapshot snapshot,
        IReadOnlyList<SimulationTaskBindingSnapshot>? taskBindings,
        IReadOnlyList<SimulationTaskEventSnapshot>? taskEvents,
        long faultTransitionSequence,
        Exception evidenceFailure)
    {
        InvariantViolation violation = violations[0];
        string? snapshotProblem =
            DescribeUnusableEvidenceSnapshot(snapshot);
        string robotIdsError =
            $"不变量故障证据生成失败：{evidenceFailure.GetType().Name}: " +
            evidenceFailure.Message;
        string? snapshotError = snapshotProblem is null
            ? null
            : $"降级证据没有可用的不变量触发快照：{snapshotProblem}";
        FleetSnapshot? evidenceSnapshot =
            snapshotProblem is null ? snapshot : null;
        string? bindingProblem =
            DescribeUnusableTaskBindings(taskBindings);
        if (bindingProblem is not null)
        {
            taskBindings = null;
        }

        string? eventProblem =
            DescribeUnusableTaskEvents(taskEvents);
        if (eventProblem is not null)
        {
            taskEvents = null;
        }

        bool exportInvariantDetails =
            HasExportableInvariantTimeline(violations);
        long safeTickCount = Math.Max(
            SafeEvidenceTickCount(),
            evidenceSnapshot?.TickCount ?? 0);
        double safeSimulatedSeconds = Math.Max(
            SafeEvidenceSimulatedSeconds(),
            evidenceSnapshot?.SimulatedSeconds ?? 0.0);
        long evidenceTick = exportInvariantDetails
            ? Math.Max(violation.TickCount, safeTickCount)
            : safeTickCount;
        double evidenceSimulatedSeconds = exportInvariantDetails
            ? Math.Max(
                violation.SimulatedSeconds,
                safeSimulatedSeconds)
            : safeSimulatedSeconds;
        if (taskEvents is not null)
        {
            foreach (SimulationTaskEventSnapshot taskEvent in taskEvents)
            {
                evidenceTick = Math.Max(
                    evidenceTick,
                    taskEvent.TickCount);
                evidenceSimulatedSeconds = Math.Max(
                    evidenceSimulatedSeconds,
                    taskEvent.SimulatedSeconds);
            }
        }

        string? invariantTimelineError = exportInvariantDetails
            ? null
            : "主不变量违反项时间不可作为一致证据导出；" +
              "降级证据使用 Fleet 时钟并省略不变量明细。";
        string? taskError = CombineEvidenceErrors(
            bindingProblem is null
                ? null
                : $"TASK 绑定快照未纳入降级证据：{bindingProblem}",
            eventProblem is null
                ? null
                : $"TASK 事件快照未纳入降级证据：{eventProblem}");
        return new SimulationFaultEvidence(
            SimulationFaultSource.InvariantViolation,
            violation.Code,
            violation.Message,
            evidenceTick,
            evidenceSimulatedSeconds,
            Array.AsReadOnly(violation.RobotIds.ToArray()),
            evidenceSnapshot,
            faultTransitionSequence,
            InvariantViolations: exportInvariantDetails
                ? Array.AsReadOnly(violations.ToArray())
                : null,
            EvidenceCaptureError: CombineEvidenceErrors(
                CombineEvidenceErrors(
                    snapshotError,
                    taskError),
                CombineEvidenceErrors(
                    invariantTimelineError,
                    DeviceResultNormalization.NormalizeReason(robotIdsError) ??
                    "不变量故障证据生成失败。")),
            TaskBindings: taskBindings is null
                ? null
                : Array.AsReadOnly(taskBindings.ToArray()),
            TaskEvents: taskEvents is null
                ? null
                : Array.AsReadOnly(taskEvents.ToArray()),
            SnapshotCapturedLive: snapshotError is null,
            SnapshotCaptureError: snapshotError);
    }

    private SimulationFaultEvidence CreateHostExceptionEvidenceFallback(
        Exception exception,
        long faultTransitionSequence,
        Exception evidenceFailure)
    {
        (SimulationHostInputTrace? hostInputTrace,
            string? hostTraceError) =
            CaptureHostInputTraceEvidence();
        FleetSnapshot? snapshot = _snapshot;
        string? snapshotProblem =
            DescribeUnusableEvidenceSnapshot(snapshot);
        FleetSnapshot? evidenceSnapshot =
            snapshotProblem is null ? snapshot : null;
        string[] robotIds = evidenceSnapshot is null
            ? Array.Empty<string>()
            : evidenceSnapshot.Robots
                .Select(robot => robot.RobotId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
        string captureError =
            DeviceResultNormalization.NormalizeReason(
                $"宿主异常故障证据生成失败：" +
                $"{evidenceFailure.GetType().Name}: {evidenceFailure.Message}") ??
            "宿主异常故障证据生成失败。";
        string? snapshotError = snapshotProblem is null
            ? null
            : $"降级证据没有可用的最近发布快照：{snapshotProblem}";
        long evidenceTick = evidenceSnapshot is null
            ? SafeEvidenceTickCount()
            : Math.Max(evidenceSnapshot.TickCount, _fleet.TickCount);
        double evidenceSimulatedSeconds = evidenceSnapshot is null
            ? SafeEvidenceSimulatedSeconds()
            : Math.Max(
                evidenceSnapshot.SimulatedSeconds,
                SafeEvidenceSimulatedSeconds());
        return new SimulationFaultEvidence(
            SimulationFaultSource.HostException,
            "HOST_EXCEPTION",
            DeviceResultNormalization.NormalizeReason(
                DescribeException(exception)) ??
            exception.GetType().Name,
            evidenceTick,
            evidenceSimulatedSeconds,
            Array.AsReadOnly(robotIds),
            evidenceSnapshot,
            faultTransitionSequence,
            EvidenceCaptureError: CombineEvidenceErrors(
                snapshotError,
                CombineEvidenceErrors(
                    captureError,
                    hostTraceError)),
            SnapshotCapturedLive: snapshotError is null,
            SnapshotCaptureError: snapshotError,
            HostInputTrace: hostInputTrace,
            HostInputTraceError: hostTraceError);
    }

    private static string DescribeException(Exception exception)
    {
        const int maxNestedExceptions = 16;
        var builder = new System.Text.StringBuilder();
        builder.Append(exception.GetType().Name);
        builder.Append(": ");
        builder.Append(exception.Message);

        IReadOnlyList<Exception> nested = exception is AggregateException aggregate
            ? aggregate.Flatten().InnerExceptions.ToArray()
            : exception.InnerException is { } inner
                ? new[] { inner }
                : Array.Empty<Exception>();
        foreach (Exception nestedException in nested.Take(maxNestedExceptions))
        {
            builder.Append(" | ");
            builder.Append(nestedException.GetType().Name);
            builder.Append(": ");
            builder.Append(nestedException.Message);
        }

        if (nested.Count > maxNestedExceptions)
        {
            builder.Append(" | …另有 ");
            builder.Append(nested.Count - maxNestedExceptions);
            builder.Append(" 个内层异常");
        }

        return builder.ToString();
    }

    private (FleetSnapshot? Snapshot, bool CapturedLive, string? Error)
        CaptureEvidenceSnapshot()
    {
        try
        {
            FleetSnapshot snapshot = _fleet.GetSnapshot();
            if (snapshot is null)
            {
                FleetSnapshot? fallback = _snapshot;
                string? fallbackProblem =
                    DescribeUnusableEvidenceSnapshot(fallback);
                return (
                    fallbackProblem is null ? fallback : null,
                    false,
                    "故障现场快照采集失败：提供方返回 null。");
            }

            string? snapshotProblem =
                DescribeUnusableEvidenceSnapshot(snapshot);
            if (snapshotProblem is not null)
            {
                FleetSnapshot? fallback = _snapshot;
                string? fallbackProblem =
                    DescribeUnusableEvidenceSnapshot(fallback);
                string liveError =
                    $"故障现场快照采集失败：{snapshotProblem}";
                return (
                    fallbackProblem is null ? fallback : null,
                    false,
                    fallbackProblem is null
                        ? liveError
                        : CombineEvidenceErrors(
                            liveError,
                            $"最近发布快照同样不可用：{fallbackProblem}"));
            }

            return (snapshot, true, null);
        }
        catch (Exception ex)
        {
            FleetSnapshot? fallback = _snapshot;
            string? fallbackProblem =
                DescribeUnusableEvidenceSnapshot(fallback);
            string liveError =
                DeviceResultNormalization.NormalizeReason(
                    $"故障现场快照采集失败：{ex.GetType().Name}: {ex.Message}") ??
                $"故障现场快照采集失败：{ex.GetType().Name}";
            return (
                fallbackProblem is null ? fallback : null,
                false,
                fallbackProblem is null
                    ? liveError
                    : CombineEvidenceErrors(
                        liveError,
                        $"最近发布快照同样不可用：{fallbackProblem}"));
        }
    }

    private (IReadOnlyList<SimulationTaskBindingSnapshot>? Bindings, string? Error)
        CaptureTaskBindingEvidence()
    {
        if (_taskBindingProvider is null)
        {
            return (null, null);
        }

        try
        {
            IReadOnlyList<SimulationTaskBindingSnapshot>? bindings =
                _taskBindingProvider();
            if (bindings is null)
            {
                return (
                    null,
                    "TASK 绑定快照采集失败：提供方返回 null。");
            }

            IReadOnlyList<SimulationTaskBindingSnapshot> snapshot =
                SnapshotTaskBindings(bindings);
            string? problem = DescribeUnusableTaskBindings(snapshot);
            return problem is null
                ? (snapshot, null)
                : (
                    null,
                    DeviceResultNormalization.NormalizeReason(
                        $"TASK 绑定快照采集失败：{problem}") ??
                    "TASK 绑定快照采集失败。");
        }
        catch (Exception ex)
        {
            return (
                null,
                DeviceResultNormalization.NormalizeReason(
                    $"TASK 绑定快照采集失败：{ex.GetType().Name}: {ex.Message}") ??
                $"TASK 绑定快照采集失败：{ex.GetType().Name}");
        }
    }

    private static string? CombineEvidenceErrors(
        string? first,
        string? second)
    {
        const int maxCharacters = 4_096;
        string? normalizedFirst =
            DeviceResultNormalization.NormalizeReason(first);
        string? normalizedSecond =
            DeviceResultNormalization.NormalizeReason(second);
        if (normalizedFirst is null)
        {
            return normalizedSecond;
        }

        if (normalizedSecond is null)
        {
            return normalizedFirst;
        }

        const string separator = "; ";
        int remaining = maxCharacters -
            normalizedFirst.Length -
            separator.Length;
        if (remaining <= 0)
        {
            return normalizedFirst;
        }

        if (normalizedSecond.Length > remaining)
        {
            normalizedSecond = remaining == 1
                ? "…"
                : normalizedSecond[..(remaining - 1)] + "…";
        }

        return normalizedFirst + separator + normalizedSecond;
    }

    private (IReadOnlyList<SimulationTaskEventSnapshot>? Events, string? Error)
        CaptureTaskEventEvidence()
    {
        if (_taskEventProvider is null)
        {
            return (null, null);
        }

        try
        {
            IReadOnlyList<SimulationTaskEventSnapshot>? events =
                _taskEventProvider();
            if (events is null)
            {
                return (
                    null,
                    "TASK 事件快照采集失败：提供方返回 null。");
            }

            IReadOnlyList<SimulationTaskEventSnapshot> snapshot =
                SnapshotTaskEvents(events);
            string? problem = DescribeUnusableTaskEvents(snapshot);
            return problem is null
                ? (snapshot, null)
                : (
                    null,
                    DeviceResultNormalization.NormalizeReason(
                        $"TASK 事件快照采集失败：{problem}") ??
                    "TASK 事件快照采集失败。");
        }
        catch (Exception ex)
        {
            return (
                null,
                DeviceResultNormalization.NormalizeReason(
                    $"TASK 事件快照采集失败：{ex.GetType().Name}: {ex.Message}") ??
                $"TASK 事件快照采集失败：{ex.GetType().Name}");
        }
    }

    private (
        SimulationHostInputTrace? Trace,
        string? Error) CaptureHostInputTraceEvidence()
    {
        try
        {
            return (CaptureHostInputTrace(), null);
        }
        catch (Exception ex)
        {
            return (
                null,
                DeviceResultNormalization.NormalizeReason(
                    $"宿主输入轨迹采集失败：" +
                    $"{ex.GetType().Name}: {ex.Message}") ??
                $"宿主输入轨迹采集失败：{ex.GetType().Name}");
        }
    }

    private static string? DescribeUnusableEvidenceSnapshot(
        FleetSnapshot? snapshot)
    {
        if (snapshot is null)
        {
            return "快照缺失。";
        }

        if (snapshot.Robots is null)
        {
            return "快照缺少机器人集合。";
        }

        if (snapshot.DeadlockCycle is null)
        {
            return "快照缺少死锁环集合。";
        }

        if (snapshot.TickCount < 0 ||
            !double.IsFinite(snapshot.SimulatedSeconds) ||
            snapshot.SimulatedSeconds < 0.0)
        {
            return "快照 tick 或仿真时间非法。";
        }

        foreach (string robotId in snapshot.DeadlockCycle)
        {
            if (!IsBoundedEvidenceIdentifier(robotId))
            {
                return "死锁环包含非法机器人编号。";
            }
        }

        var robotIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            if (!IsBoundedEvidenceIdentifier(robot.RobotId))
            {
                return "快照包含非法机器人编号。";
            }

            robotIds.Add(robot.RobotId);
            if (robot.RemainingPath is null ||
                robot.ReservedPath is null)
            {
                return $"机器人 {robot.RobotId} 的路径字段缺失。";
            }

            if (!Enum.IsDefined(robot.State))
            {
                return $"机器人 {robot.RobotId} 的调度状态未定义。";
            }

            if (robot.Cell.Row < 0 ||
                robot.Cell.Column < 0 ||
                !robot.HasValidCell && robot.Cell != default ||
                !robot.HasValidCell &&
                    robot.State is not (
                        DispatchState.ExecutionFailed or
                        DispatchState.DeadlockRecoveryFailed))
            {
                return $"机器人 {robot.RobotId} 的格或位姿有效性矛盾。";
            }

            if (robot.GoalCell is { } goal &&
                (goal.Row < 0 || goal.Column < 0) ||
                robot.RecoveryAttempts < 0 ||
                robot.ExecutionRetryCount < 0)
            {
                return $"机器人 {robot.RobotId} 的目标格或计数非法。";
            }

            if (!IsBoundedEvidencePath(robot.RemainingPath) ||
                !IsBoundedEvidencePath(robot.ReservedPath))
            {
                return $"机器人 {robot.RobotId} 的路径包含负格。";
            }

            if (robot.WaitingSinceTick < -1 ||
                robot.BlockedSinceTick < -1 ||
                robot.WaitingSinceTick > snapshot.TickCount ||
                robot.BlockedSinceTick > snapshot.TickCount ||
                robot.BlockedCell is { } blocked &&
                    (blocked.Row < 0 || blocked.Column < 0) ||
                (robot.BlockedCell is null) !=
                    (robot.BlockedSinceTick < 0) ||
                robot.WaitingSinceTick >= 0 &&
                    (robot.BlockedCell is null ||
                     robot.BlockedSinceTick < robot.WaitingSinceTick))
            {
                return $"机器人 {robot.RobotId} 的等待或阻塞元数据非法。";
            }

            if (robot.WaitingForRobotId is { } blockingRobotId &&
                !IsBoundedEvidenceIdentifier(blockingRobotId))
            {
                return $"机器人 {robot.RobotId} 的等待归因非法。";
            }

            if (robot.ExecutionOutcome is { } outcome)
            {
                if (outcome.Sequence <= 0 ||
                    !Enum.IsDefined(outcome.Kind) ||
                    outcome.Cell is { } outcomeCell &&
                        (outcomeCell.Row < 0 ||
                         outcomeCell.Column < 0))
                {
                    return $"机器人 {robot.RobotId} 的执行结果元数据非法。";
                }

                try
                {
                    if (outcome.Kind is
                        PathExecutionOutcomeKind.Failed or
                        PathExecutionOutcomeKind.Rejected)
                    {
                        PathExecutionState.ValidateFailureOutcome(
                            outcome.Code ?? string.Empty,
                            outcome.Reason);
                    }
                    else if (outcome.Kind ==
                        PathExecutionOutcomeKind.Cancelled)
                    {
                        PathExecutionState.ValidateCancellationReason(
                            outcome.Reason ?? string.Empty);
                    }
                    else if (outcome.Kind ==
                            PathExecutionOutcomeKind.Arrived &&
                        outcome.Cell is null)
                    {
                        return
                            $"机器人 {robot.RobotId} 的到达结果缺少格。";
                    }
                }
                catch (ArgumentException)
                {
                    return $"机器人 {robot.RobotId} 的执行结果文本非法。";
                }
            }

            if (!robot.HasValidCell &&
                (robot.ExecutionOutcome is not
                    {
                        Kind: PathExecutionOutcomeKind.Failed
                    } invalidPoseOutcome ||
                 !string.Equals(
                     invalidPoseOutcome.Code,
                     PathExecutionController.InvalidPoseFailureCode,
                     StringComparison.Ordinal)))
            {
                return
                    $"机器人 {robot.RobotId} 的无效位姿缺少专用失败结果。";
            }

            if (!double.IsFinite(robot.Pose.XMeters) ||
                !double.IsFinite(robot.Pose.YMeters) ||
                !double.IsFinite(robot.Pose.ThetaRadians) ||
                !double.IsFinite(robot.SpeedMps) ||
                robot.SpeedMps < 0.0)
            {
                return $"机器人 {robot.RobotId} 含非有限数值或负速度。";
            }
        }

        foreach (AgvSnapshot robot in snapshot.Robots)
        {
            if (robot.WaitingForRobotId is { } blockingRobotId &&
                !robotIds.Contains(blockingRobotId))
            {
                return "等待归因引用了不存在的机器人。";
            }
        }

        foreach (string robotId in snapshot.DeadlockCycle)
        {
            if (!robotIds.Contains(robotId))
            {
                return "死锁环引用了不存在的机器人。";
            }
        }

        return null;
    }

    // 场景提供方位于宿主信任边界之外。故障时只纳入已通过导出契约的 TASK 投影，
    // 避免一个坏集合把整份故障证据拖成不可回读文件。
    private static string? DescribeUnusableTaskBindings(
        IReadOnlyList<SimulationTaskBindingSnapshot>? bindings)
    {
        if (bindings is null)
        {
            return null;
        }

        if (bindings.Count > MaxTaskBindingEvidence)
        {
            return $"绑定数量超过 {MaxTaskBindingEvidence}。";
        }

        var taskIds = new HashSet<string>(StringComparer.Ordinal);
        for (int index = 0; index < bindings.Count; index++)
        {
            SimulationTaskBindingSnapshot? binding = bindings[index];
            if (binding is null)
            {
                return $"绑定[{index}] 为 null。";
            }

            if (!IsBoundedEvidenceIdentifier(binding.TaskId))
            {
                return $"绑定[{index}] 的 taskId 非法。";
            }

            if (!taskIds.Add(binding.TaskId))
            {
                return $"绑定[{index}] 的 taskId 重复。";
            }

            bool hasKnownState =
                Enum.TryParse(
                    binding.State,
                    ignoreCase: false,
                    out TaskState state) &&
                Enum.IsDefined(state) &&
                string.Equals(
                    binding.State,
                    state.ToString(),
                    StringComparison.Ordinal);
            bool isTerminal =
                hasKnownState &&
                state is
                    TaskState.Completed or
                    TaskState.Failed or
                    TaskState.Cancelled;
            bool requiresRobot =
                hasKnownState &&
                state is
                    TaskState.Assigned or
                    TaskState.ToPickup or
                    TaskState.Picking or
                    TaskState.ToDrop or
                    TaskState.Dropping or
                    TaskState.Returning;
            bool forbidsRobot =
                hasKnownState &&
                (state is
                    TaskState.Created or
                    TaskState.AwaitingReassignment ||
                 isTerminal);
            bool hasInvalidRobot =
                binding.AssignedRobotId is { } robotId &&
                !IsBoundedEvidenceIdentifier(robotId);
            bool hasInvalidGoal =
                binding.ExpectedGoalCell is { } expectedGoal &&
                (expectedGoal.Row < 0 || expectedGoal.Column < 0);
            if (!hasKnownState ||
                binding.IsTerminal != isTerminal ||
                hasInvalidRobot ||
                hasInvalidGoal ||
                forbidsRobot && binding.ExpectedGoalCell is not null ||
                requiresRobot && binding.AssignedRobotId is null ||
                forbidsRobot && binding.AssignedRobotId is not null)
            {
                return $"绑定[{index}] 的状态、终态标记或机器人/目标绑定非法。";
            }
        }

        return null;
    }

    private static string? DescribeUnusableTaskEvents(
        IReadOnlyList<SimulationTaskEventSnapshot>? events)
    {
        if (events is null)
        {
            return null;
        }

        if (events.Count > MaxTaskEventEvidence)
        {
            return $"事件数量超过 {MaxTaskEventEvidence}。";
        }

        long previousSequence = 0;
        bool hasEvents = false;
        for (int index = 0; index < events.Count; index++)
        {
            SimulationTaskEventSnapshot? taskEvent = events[index];
            if (taskEvent is null)
            {
                return $"事件[{index}] 为 null。";
            }

            bool hasKnownState = taskEvent.ToState is null ||
                Enum.TryParse(
                    taskEvent.ToState,
                    ignoreCase: false,
                    out TaskState state) &&
                Enum.IsDefined(state) &&
                string.Equals(
                    taskEvent.ToState,
                    state.ToString(),
                    StringComparison.Ordinal);
            bool terminalState = taskEvent.ToState is
                nameof(TaskState.Completed) or
                nameof(TaskState.Failed) or
                nameof(TaskState.Cancelled);
            bool invalidDropTime =
                taskEvent.DropCompletedSeconds is { } dropCompleted &&
                (!double.IsFinite(dropCompleted) ||
                 dropCompleted < 0.0 ||
                 dropCompleted >
                    taskEvent.SimulatedSeconds + 1e-9);
            bool invalidText =
                !TaskEventTrace.IsValidCode(taskEvent.Code) ||
                !TaskEventTrace.IsValidDetail(taskEvent.Detail);
            if (taskEvent.Sequence <= 0 ||
                hasEvents &&
                    (previousSequence == long.MaxValue ||
                     taskEvent.Sequence != previousSequence + 1) ||
                taskEvent.TickCount < 0 ||
                !double.IsFinite(taskEvent.SimulatedSeconds) ||
                taskEvent.SimulatedSeconds < 0.0 ||
                !IsBoundedEvidenceIdentifier(taskEvent.TaskId) ||
                !hasKnownState ||
                taskEvent.IsTerminalState != terminalState ||
                invalidDropTime ||
                invalidText)
            {
                return $"事件[{index}] 的序号、时间、状态或任务引用非法。";
            }

            previousSequence = taskEvent.Sequence;
            hasEvents = true;
        }

        return null;
    }

    private static bool IsBoundedEvidenceIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) &&
        value.Length <= MaxEvidenceIdentifierCharacters &&
        value.All(character => !char.IsControl(character)) &&
        string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);

    private static bool IsBoundedEvidencePath(
        IReadOnlyList<GridPosition> path) =>
        path.All(cell => cell.Row >= 0 && cell.Column >= 0);

    private static bool HasExportableInvariantTimeline(
        IReadOnlyList<InvariantViolation> violations)
    {
        if (violations.Count == 0 || violations[0] is not { } first)
        {
            return false;
        }

        if (first.TickCount < 0 ||
            !double.IsFinite(first.SimulatedSeconds) ||
            first.SimulatedSeconds < 0.0)
        {
            return false;
        }

        for (int index = 1; index < violations.Count; index++)
        {
            if (violations[index] is not { } violation ||
                violation.TickCount != first.TickCount ||
                !double.IsFinite(violation.SimulatedSeconds) ||
                violation.SimulatedSeconds < 0.0 ||
                Math.Abs(
                    violation.SimulatedSeconds -
                    first.SimulatedSeconds) > 1e-9)
            {
                return false;
            }
        }

        return true;
    }

    private long SafeEvidenceTickCount() =>
        Math.Max(0, _fleet.TickCount);

    private double SafeEvidenceSimulatedSeconds()
    {
        double value = _fleet.TickCount * _fleet.StepSeconds;
        return double.IsFinite(value) && value >= 0.0
            ? value
            : 0.0;
    }

    private IReadOnlyList<SimulationTaskBindingSnapshot>?
        CaptureTaskBindingsForStep()
    {
        if (_taskBindingProvider is null)
        {
            return null;
        }

        IReadOnlyList<SimulationTaskBindingSnapshot>? bindings =
            _taskBindingProvider();
        if (bindings is null)
        {
            throw new InvalidOperationException(
                "TASK 绑定快照提供方返回 null，无法执行系统不变量监督。");
        }

        return SnapshotTaskBindings(bindings);
    }

    private IReadOnlyList<SimulationTaskEventSnapshot>?
        CaptureTaskEventsForStep()
    {
        if (_taskEventProvider is null)
        {
            return null;
        }

        IReadOnlyList<SimulationTaskEventSnapshot>? events =
            _taskEventProvider();
        if (events is null)
        {
            throw new InvalidOperationException(
                "TASK 事件快照提供方返回 null，无法执行系统不变量监督。");
        }

        return SnapshotTaskEvents(events);
    }

    private static IReadOnlyList<SimulationTaskBindingSnapshot>
        SnapshotTaskBindings(
            IReadOnlyList<SimulationTaskBindingSnapshot> bindings) =>
        Array.AsReadOnly(bindings
            .OrderBy(task => task.TaskId, StringComparer.Ordinal)
            .ToArray());

    private static IReadOnlyList<SimulationTaskEventSnapshot>
        SnapshotTaskEvents(
            IReadOnlyList<SimulationTaskEventSnapshot> events) =>
        Array.AsReadOnly(events
            .OrderBy(taskEvent => taskEvent.Sequence)
            .ToArray());

    private (SimulationFaultReplayContext? Context, string? Error)
        CaptureReplayContext()
    {
        if (_faultReplayContextProvider is null)
        {
            return (null, null);
        }

        try
        {
            SimulationFaultReplayContext? context =
                _faultReplayContextProvider();
            if (context is null)
            {
                return (
                    null,
                    "重放上下文采集失败：提供方返回 null。");
            }

            return (context, null);
        }
        catch (Exception ex)
        {
            return (
                null,
                DeviceResultNormalization.NormalizeReason(
                    $"重放上下文采集失败：{ex.GetType().Name}: {ex.Message}") ??
                $"重放上下文采集失败：{ex.GetType().Name}");
        }
    }

    private long LastTransitionSequence() =>
        _runControl.GetTransitions() is { Count: > 0 } transitions
            ? transitions[^1].Sequence
            : 0;

    private void RecordRunStateChange(SimulationRunState state)
    {
        if (state == _lastObservedTraceRunState)
        {
            return;
        }

        RecordHostTrace(
            SimulationHostTraceEntryKind.StateChanged,
            null,
            $"state {_lastObservedTraceRunState} -> {state}");
        _lastObservedTraceRunState = state;
    }

    private void RecordHostTrace(
        SimulationHostTraceEntryKind kind,
        long? commandId,
        string detail)
    {
        if (_nextHostTraceSequence == long.MaxValue)
        {
            _droppedHostTraceEntries =
                _droppedHostTraceEntries == long.MaxValue
                    ? long.MaxValue
                    : _droppedHostTraceEntries + 1;
            return;
        }

        long tickCount;
        double simulatedSeconds;
        try
        {
            tickCount = SafeEvidenceTickCount();
            simulatedSeconds = SafeEvidenceSimulatedSeconds();
        }
        catch
        {
            FleetSnapshot? snapshot = _snapshot;
            tickCount = snapshot is { TickCount: >= 0 }
                ? snapshot.TickCount
                : 0;
            simulatedSeconds =
                snapshot is not null
                && double.IsFinite(snapshot.SimulatedSeconds)
                && snapshot.SimulatedSeconds >= 0.0
                    ? snapshot.SimulatedSeconds
                    : 0.0;
        }

        _nextHostTraceSequence++;
        if (_hostTrace.Count >= HostTraceCapacity)
        {
            _hostTrace.Dequeue();
            _droppedHostTraceEntries =
                _droppedHostTraceEntries == long.MaxValue
                    ? long.MaxValue
                    : _droppedHostTraceEntries + 1;
        }

        _hostTrace.Enqueue(new SimulationHostTraceEntry(
            _nextHostTraceSequence,
            kind,
            tickCount,
            simulatedSeconds,
            commandId,
            NormalizeTraceDetail(detail, "host-trace")));
    }

    private SimulationHostInputTrace CaptureHostInputTrace()
    {
        long tickCount = SafeEvidenceTickCount();
        double simulatedSeconds = SafeEvidenceSimulatedSeconds();
        return new SimulationHostInputTrace(
            _currentFailurePhase,
            _runStateAtFailure,
            tickCount,
            simulatedSeconds,
            Array.AsReadOnly(_hostTrace.ToArray()),
            _droppedHostTraceEntries);
    }

    private static string NormalizeTraceDetail(
        string? value,
        string fallback)
    {
        const int maxLength =
            SimulationHostTraceEntry.MaxDetailCharacters;
        string source = string.IsNullOrWhiteSpace(value)
            ? fallback
            : value.Trim();
        var builder = new System.Text.StringBuilder(
            Math.Min(source.Length, maxLength));
        foreach (char character in source)
        {
            if (builder.Length == maxLength - 1)
            {
                builder.Append('…');
                break;
            }

            builder.Append(char.IsControl(character) ? ' ' : character);
        }

        string normalized = builder.ToString().Trim();
        return normalized.Length == 0 ? fallback : normalized;
    }

    private static string DescribeRobotCommand(RobotCommand command) =>
        command switch
        {
            RobotCommand.Move move =>
                $"Move({move.DistanceMeters:0.######})",
            RobotCommand.Turn turn =>
                $"Turn({turn.AngleDegrees:0.######})",
            _ => command.GetType().Name,
        };

    private void DrainCommands()
    {
        QueuedCommand[] pending;
        lock (_commandLock)
        {
            SimulationRunState state = _runControl.State;
            if (!_acceptingCommands
                || state is
                    SimulationRunState.Stopping or
                    SimulationRunState.Faulted)
            {
                return;
            }

            pending = TakePendingCommandsLocked();
        }

        if (pending.Length == 0)
        {
            return;
        }

        // 锁外执行：命令里可能做寻路，耗时不可控，持锁会阻塞投递方。
        for (int i = 0; i < pending.Length; i++)
        {
            RecordHostTrace(
                SimulationHostTraceEntryKind.CommandStarted,
                pending[i].CommandId,
                $"{pending[i].Kind}: {pending[i].Detail}");
            try
            {
                pending[i].Execute(_fleet);
                RecordHostTrace(
                    SimulationHostTraceEntryKind.CommandCompleted,
                    pending[i].CommandId,
                    pending[i].Kind);
            }
            catch (Exception ex)
            {
                RecordHostTrace(
                    SimulationHostTraceEntryKind.CommandFailed,
                    pending[i].CommandId,
                    $"{pending[i].Kind}: {DescribeException(ex)}");
                // Fail the ticket only after the externally visible snapshot
                // reflects any side effects that happened before the command threw.
                PublishFaultSnapshot();
                pending[i].Fail(ex);
                for (int remaining = i + 1; remaining < pending.Length; remaining++)
                {
                    pending[remaining].Fail(ex);
                }

                throw;
            }
        }
    }

    private void FailPending(Exception exception)
    {
        QueuedCommand[] pending;
        lock (_commandLock)
        {
            pending = TakePendingCommandsLocked();
        }

        FailCommands(pending, exception);
    }

    private void PublishFaultSnapshot()
    {
        try
        {
            // A command can mutate the Fleet and then fail during external cleanup.
            // Publish the actual post-failure state instead of leaving the last
            // successful snapshot as if the failed operation had no side effects.
            _snapshot = _fleet.GetSnapshot();
        }
        catch
        {
            // Fault evidence captures its own snapshot and records capture errors.
            // A second failure here must not hide the original command exception.
        }
    }

    private QueuedCommand[] TakePendingCommandsLocked()
    {
        if (_commands.Count == 0)
        {
            return Array.Empty<QueuedCommand>();
        }

        QueuedCommand[] pending = _commands.ToArray();
        _commands.Clear();
        return pending;
    }

    private static void FailCommands(
        IReadOnlyList<QueuedCommand> pending,
        Exception exception)
    {
        foreach (QueuedCommand command in pending)
        {
            command.Fail(exception);
        }
    }

    private static SimulationCommandTicket<T> RejectedTicket<T>(
        long commandId,
        Exception exception) =>
        new(commandId, Task.FromException<T>(exception));

    private static long SaturatingAdd(long left, long right) =>
        left > long.MaxValue - right
            ? long.MaxValue
            : left + right;

    private static long SaturatingMultiply(long value, int multiplier) =>
        value > long.MaxValue / multiplier
            ? long.MaxValue
            : value * multiplier;

    private void AddDroppedSteps(long count)
    {
        if (count <= 0)
        {
            return;
        }

        while (true)
        {
            long current = Interlocked.Read(ref _droppedSteps);
            long next = current > long.MaxValue - count
                ? long.MaxValue
                : current + count;
            if (next == current
                || Interlocked.CompareExchange(
                    ref _droppedSteps,
                    next,
                    current) == current)
            {
                return;
            }
        }
    }

    private abstract class QueuedCommand(
        long commandId,
        string kind,
        string detail)
    {
        public long CommandId { get; } = commandId;

        public string Kind { get; } = kind;

        public string Detail { get; } = detail;

        public abstract void Execute(FleetSimulation fleet);

        public abstract void Fail(Exception exception);
    }

    private enum CommandEnqueueResult
    {
        Enqueued,
        Disposed,
        NotAccepting,
        QueueFull,
    }

    private sealed class ActionCommand(
        long commandId,
        Action<FleetSimulation> command,
        string detail) : QueuedCommand(
            commandId,
            "fleet-action",
            detail)
    {
        public override void Execute(FleetSimulation fleet) => command(fleet);

        public override void Fail(Exception exception)
        {
            // 无返回值命令没有等待方；故障仍由宿主的 Fault 字段统一发布。
        }
    }

    private sealed class ResultCommand<T>(
        long commandId,
        Func<FleetSimulation, T> command,
        string detail) : QueuedCommand(
            commandId,
            "fleet-result-command",
            detail)
    {
        private readonly TaskCompletionSource<T> _completion =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<T> Task => _completion.Task;

        public override void Execute(FleetSimulation fleet)
        {
            try
            {
                _completion.TrySetResult(command(fleet));
            }
            catch (Exception ex)
            {
                _completion.TrySetException(ex);
                throw;
            }
        }

        public override void Fail(Exception exception) =>
            _completion.TrySetException(exception);
    }
}
