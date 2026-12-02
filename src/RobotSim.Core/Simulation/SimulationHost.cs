using System.Diagnostics;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;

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

    private readonly FleetSimulation _fleet;
    private readonly SimulationClock _clock;
    private readonly Thread _thread;
    private readonly ManualResetEventSlim _stopSignal = new(false);
    private readonly object _commandLock = new();
    private readonly int _commandCapacity;
    private readonly SimulationRunControl _runControl = new();
    private readonly InvariantSupervisor _invariantSupervisor = new();

    /// <summary>待执行命令。持有锁只做入队/整段取走，不在锁内调用引擎。</summary>
    private readonly List<QueuedCommand> _commands = new();
    private long _nextCommandId;

    private volatile FleetSnapshot? _snapshot;
    private volatile InvariantViolation? _invariantViolation;
    private long _lastTimestamp;
    private volatile bool _disposed;
    private volatile int _speedMultiplier = 1;
    private Action<FleetStepReport>? _stepObserver;
    private bool _started;

    public SimulationHost(
        FleetSimulation fleet,
        double stepSeconds,
        int maxStepsPerAdvance,
        int commandCapacity = 256)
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
    public Exception? Fault { get; private set; }

    /// <summary>
    /// 最近一次系统级不变量违反；没有违反时为 null。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Fault"/> 分开：后者表示后台线程抛异常，本属性表示快照本身
    /// 违反了系统不变量。两者都会阻止继续推进，但证据和处置原因不同。
    /// </remarks>
    public InvariantViolation? InvariantViolation => _invariantViolation;

    /// <summary>最近一次发布的快照。启动前为 null。</summary>
    public FleetSnapshot? Snapshot => _snapshot;

    /// <summary>累计因超出单轮上限而丢弃的步数。持续增长说明机器跟不上仿真频率。</summary>
    public long DroppedSteps => _clock.DroppedSteps;

    /// <summary>已实际执行的仿真步数。</summary>
    /// <remarks>
    /// 取 Fleet 的实际 tick，而不是时钟本轮的应执行步数：暂停或停止可能在
    /// 同一批补算中途生效，未执行的步数不能计入“已推进”。
    /// </remarks>
    public long TotalSteps => _fleet.TickCount;

    /// <summary>命令队列容量。</summary>
    public int CommandCapacity => _commandCapacity;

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
        if (_started)
        {
            throw new InvalidOperationException("推进回调必须在 Start() 之前设置。");
        }

        _stepObserver = observer;
    }

    /// <summary>启动仿真循环。</summary>
    /// <param name="runImmediately">
    /// true 时同时进入 Running；false 时线程启动但保持 Stopped，等待外部显式开始。
    /// </param>
    public void Start(bool runImmediately = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_started)
        {
            throw new InvalidOperationException("仿真宿主已经启动。");
        }

        if (runImmediately && !_runControl.TryStartNewRun())
        {
            throw new InvalidOperationException(
                _runControl.LastRejectionReason ?? "当前运行状态不能直接启动。");
        }

        // 起表必须在循环启动前：否则第一轮会把「对象构造到线程真正跑起来」
        // 这段不确定间隔当经过时间，直接顶到单轮上限并记一笔丢弃。
        _started = true;
        _lastTimestamp = Stopwatch.GetTimestamp();
        _thread.Start();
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
        return _runControl.TryStop();
    }

    /// <summary>设置仿真倍速；只改变推进步数，不改变固定步长。</summary>
    public void SetSpeedMultiplier(int multiplier)
    {
        if (multiplier < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(multiplier), multiplier, "倍速至少为 1。");
        }

        _speedMultiplier = multiplier;
    }

    /// <summary>
    /// 投递一条命令，由仿真线程在下一轮开头执行。可从任意线程调用。
    /// </summary>
    public void Post(Action<FleetSimulation> command)
    {
        ArgumentNullException.ThrowIfNull(command);
        ObjectDisposedException.ThrowIf(_disposed, this);

        long commandId = Interlocked.Increment(ref _nextCommandId);
        if (!TryEnqueue(new ActionCommand(commandId, command)))
        {
            throw new InvalidOperationException(
                $"命令队列已满（容量 {_commandCapacity}），命令 {commandId} 被拒绝。");
        }
    }

    /// <summary>
    /// 投递有返回值的命令，并立即返回命令编号与异步结果。
    /// </summary>
    public SimulationCommandTicket<T> Submit<T>(Func<FleetSimulation, T> command)
    {
        ArgumentNullException.ThrowIfNull(command);

        long commandId = Interlocked.Increment(ref _nextCommandId);
        if (_disposed)
        {
            return RejectedTicket<T>(
                commandId,
                new ObjectDisposedException(nameof(SimulationHost)));
        }

        var pending = new ResultCommand<T>(commandId, command);
        if (!TryEnqueue(pending))
        {
            return RejectedTicket<T>(
                commandId,
                new InvalidOperationException(
                    $"命令队列已满（容量 {_commandCapacity}），命令 {commandId} 被拒绝。"));
        }

        return new SimulationCommandTicket<T>(commandId, pending.Task);
    }

    private bool TryEnqueue(QueuedCommand command)
    {
        lock (_commandLock)
        {
            if (_disposed || _commands.Count >= _commandCapacity)
            {
                return false;
            }

            _commands.Add(command);
            return true;
        }
    }

    /// <summary>设置目标格。<paramref name="goal"/> 为 null 表示清除目标。</summary>
    public void SetGoal(string robotId, GridPosition goal) =>
        Post(fleet => fleet.SetGoal(robotId, goal));

    /// <summary>立即停止全部机器人并丢弃目标。</summary>
    public void StopAll() => Post(fleet => fleet.StopAll());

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
        });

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
        Post(fleet => fleet.PutManualCommand(robotId, command));

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stopSignal.Set();

        // 必须等线程真正退出：否则它可能还在 Step() 时 UI 已开始拆控件。
        // 5 秒是兜底上限——正常一轮 Pump 远小于此，等到超时说明循环里有阻塞调用。
        if (_started)
        {
            _thread.Join(TimeSpan.FromSeconds(5));
        }

        FailPending(new ObjectDisposedException(nameof(SimulationHost)));
        _stopSignal.Dispose();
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
                DrainCommands();

                int steps = 0;
                SimulationRunState state = _runControl.State;
                if (state == SimulationRunState.Running)
                {
                    long now = Stopwatch.GetTimestamp();
                    if (resuming)
                    {
                        _lastTimestamp = now;
                        resuming = false;
                    }

                    double elapsedSeconds =
                        (now - _lastTimestamp) / (double)Stopwatch.Frequency;
                    _lastTimestamp = now;
                    int requestedSteps = Math.Min(
                        _clock.Advance(elapsedSeconds) * _speedMultiplier,
                        _clock.MaxStepsPerAdvance);

                    for (int i = 0; i < requestedSteps && !_disposed; i++)
                    {
                        if (_runControl.State != SimulationRunState.Running)
                        {
                            break;
                        }

                        _fleet.Step();
                        steps++;
                    }
                }
                else if (state == SimulationRunState.Stepping)
                {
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

                // 无步可推进时也发布一次快照：命令可能改了状态（如 StopAll）而没有 Step。
                FleetSnapshot candidate = _fleet.GetSnapshot();

                // 观察者在快照发布**之前**执行：调度器在同一轮里下发的目标虽然要等下一份快照
                // 才能看到，但把回调放在发布之后会让它在「界面已看过旧状态」的窗口里改状态，
                // 反而多出一帧不一致。
                _stepObserver?.Invoke(new FleetStepReport(
                    _fleet,
                    candidate,
                    steps * _fleet.StepSeconds));

                IReadOnlyList<InvariantViolation> violations =
                    _invariantSupervisor.Check(candidate);
                if (violations.Count > 0)
                {
                    InvariantViolation violation = violations[0];
                    _invariantViolation = violation;
                    _snapshot = candidate;
                    _runControl.TryFault(violation.Message);
                    FailPending(new InvalidOperationException(
                        $"{violation.Code}: {violation.Message}"));
                    return;
                }

                _snapshot = candidate;
            }
            catch (Exception ex)
            {
                // 后台线程的异常不会传到 UI，静默吞掉会让仿真「莫名其妙停住」而无任何线索。
                // 先记下现场并停止推进，由 UI 侧发现 IsRunning 变化后展示。
                Fault = ex;
                _runControl.TryFault(ex.Message);
                FailPending(ex);
                return;
            }

            // 用「等待停止信号」而不是 Thread.Sleep 来睡：Dispose 时能立即醒来退出，
            // 不用陪睡满一个帧间隔。
            WaitHandle.WaitAny(waitHandles, 1);
        }
    }

    private void DrainCommands()
    {
        QueuedCommand[] pending;
        lock (_commandLock)
        {
            if (_commands.Count == 0)
            {
                return;
            }

            pending = _commands.ToArray();
            _commands.Clear();
        }

        // 锁外执行：命令里可能做寻路，耗时不可控，持锁会阻塞投递方。
        for (int i = 0; i < pending.Length; i++)
        {
            try
            {
                pending[i].Execute(_fleet);
            }
            catch (Exception ex)
            {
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
            pending = _commands.ToArray();
            _commands.Clear();
        }

        foreach (QueuedCommand command in pending)
        {
            command.Fail(exception);
        }
    }

    private static SimulationCommandTicket<T> RejectedTicket<T>(
        long commandId,
        Exception exception) =>
        new(commandId, Task.FromException<T>(exception));

    private abstract class QueuedCommand(long commandId)
    {
        public long CommandId { get; } = commandId;

        public abstract void Execute(FleetSimulation fleet);

        public abstract void Fail(Exception exception);
    }

    private sealed class ActionCommand(
        long commandId,
        Action<FleetSimulation> command) : QueuedCommand(commandId)
    {
        public override void Execute(FleetSimulation fleet) => command(fleet);

        public override void Fail(Exception exception)
        {
            // 无返回值命令没有等待方；故障仍由宿主的 Fault 字段统一发布。
        }
    }

    private sealed class ResultCommand<T>(
        long commandId,
        Func<FleetSimulation, T> command) : QueuedCommand(commandId)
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
