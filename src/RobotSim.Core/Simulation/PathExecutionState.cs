using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;

namespace RobotSim.Core.Simulation;

/// <summary>一次路径执行的结果分类。</summary>
public enum PathExecutionOutcomeKind
{
    Arrived,
    Cancelled,
    Failed,
    Rejected,
}

/// <summary>单条同向路径段的生命周期阶段。</summary>
public enum PathExecutionSegmentPhase
{
    Unrequested,
    Granted,
    Turning,
    Moving,
}

/// <summary>不可变的路径执行结果快照。</summary>
public sealed record PathExecutionOutcome
{
    public PathExecutionOutcome(
        PathExecutionOutcomeKind kind,
        GridPosition? cell,
        string? reason = null,
        long sequence = 0,
        string? code = null,
        long? pathRevision = null,
        long? eventTick = null)
    {
        if (!Enum.IsDefined(kind)
            || sequence < 0
            || pathRevision is < 0
            || eventTick is < 0
            || (pathRevision is null) != (eventTick is null)
            || cell is { Row: < 0 } or { Column: < 0 }
            || reason is { Length: > 4_096 }
            || reason?.Any(char.IsControl) == true
            || code is { Length: > 128 }
            || code?.Any(char.IsControl) == true
            || code is not null
                && !string.Equals(code, code.Trim(), StringComparison.Ordinal)
            || kind == PathExecutionOutcomeKind.Arrived
                && (cell is null || reason is not null || code is not null)
            || (kind is PathExecutionOutcomeKind.Failed
                    or PathExecutionOutcomeKind.Rejected)
                && (string.IsNullOrWhiteSpace(code)
                    || string.IsNullOrWhiteSpace(reason))
            || kind == PathExecutionOutcomeKind.Cancelled
                && (string.IsNullOrWhiteSpace(reason) || code is not null))
        {
            throw new ArgumentException(
                "路径执行结果的分类、格、原因、序号、稳定码或路径时间身份不一致。");
        }

        Kind = kind;
        Cell = cell;
        Reason = reason;
        Sequence = sequence;
        Code = code;
        PathRevision = pathRevision;
        EventTick = eventTick;
    }

    public PathExecutionOutcomeKind Kind { get; }

    public GridPosition? Cell { get; }

    public string? Reason { get; }

    public long Sequence { get; }

    public string? Code { get; }

    /// <summary>结果对应的活动路径版本；旧记录缺失时为 null。</summary>
    public long? PathRevision { get; }

    /// <summary>结果发布的仿真 tick；旧记录缺失时为 null。</summary>
    public long? EventTick { get; }
}

/// <summary>
/// 当前可续约的手动前进直线描述。
/// </summary>
/// <param name="StepRow">行方向符号，仅用于诊断。</param>
/// <param name="StepColumn">列方向符号，仅用于诊断。</param>
/// <param name="Direction">扫描和续约使用的单位方向向量。</param>
/// <param name="EndCell">已预约行程的远端格。</param>
/// <param name="LookaheadMeters">需要保持的前视行程；0 表示不续约。</param>
/// <param name="IsHoldCommand">true 表示生产手动长按，底盘收到长行程命令并以零值命令停止。</param>
/// <param name="StopRequested">是否已经发送零值停止命令。</param>
/// <param name="ReleaseRequested">操作者是否已经松开前进键。</param>
public readonly record struct ManualForwardRunState(
    int StepRow,
    int StepColumn,
    (double X, double Y) Direction,
    GridPosition EndCell,
    double LookaheadMeters,
    bool IsHoldCommand = false,
    bool StopRequested = false,
    bool ReleaseRequested = false);

/// <summary>一次已选定的死锁退让计划。</summary>
public readonly record struct DeadlockRetreatState(
    GridPosition Target,
    GridPosition? Step,
    bool RequiresReplan,
    string? SelectionReason = null);

/// <summary>
/// EXEC 的只读恢复检查点。保存逻辑执行阶段与游标；机器人运动进度和设备端口
/// 状态由同一执行任务仓库的物理检查点补充。
/// </summary>
public sealed record PathExecutionCheckpoint
{
    public PathExecutionCheckpoint(
        GridPosition? GoalCell,
        WorldPosition? ManualDirectTarget,
        ManualForwardRunState? ManualForwardRun,
        DeadlockRetreatState? DeadlockRetreat,
        IReadOnlyList<GridPosition> ActivePath,
        int PathIndex,
        PathExecutionSegmentPhase SegmentPhase,
        int SegmentEndIndex,
        string? WaitingForRobotId,
        long WaitingSinceTick,
        GridPosition? BlockedCell,
        long BlockedSinceTick,
        PathExecutionOutcome? LastOutcome,
        long OutcomeSequence,
        int ExecutionRetryCount,
        PathFailureReason LastFailure,
        long ExecutionRetryNotBeforeTick,
        bool ReservationShrunk,
        double? ManualTurnStartRadians,
        long LastEventReplanTick = -1,
        int EventReplanCount = 0)
    {
        ArgumentNullException.ThrowIfNull(ActivePath);
        GridPosition[] path = ActivePath.ToArray();
        bool hasPath = path.Length > 0;
        bool validWaitingRobot = WaitingForRobotId is null
            || !string.IsNullOrWhiteSpace(WaitingForRobotId)
                && WaitingForRobotId.Length <= 128
                && WaitingForRobotId.All(character =>
                    !char.IsControl(character))
                && string.Equals(
                    WaitingForRobotId,
                    WaitingForRobotId.Trim(),
                    StringComparison.Ordinal);
        if (!Enum.IsDefined(SegmentPhase)
            || !Enum.IsDefined(LastFailure)
            || GoalCell is { Row: < 0 } or { Column: < 0 }
            || BlockedCell is { Row: < 0 } or { Column: < 0 }
            || path.Any(cell => cell.Row < 0 || cell.Column < 0)
            || OutcomeSequence < 0
            || WaitingSinceTick < -1
            || BlockedSinceTick < -1
            || !validWaitingRobot
            || ExecutionRetryCount < 0
            || ExecutionRetryNotBeforeTick < 0
            || LastEventReplanTick < -1
            || EventReplanCount < 0
            || ManualTurnStartRadians is { } turnStart
                && !double.IsFinite(turnStart)
            || ManualDirectTarget is { } directTarget
                && (!double.IsFinite(directTarget.XMeters)
                    || !double.IsFinite(directTarget.YMeters))
            || ManualForwardRun is { } manualRun
                && !IsValidManualForwardRun(manualRun)
            || DeadlockRetreat is { } retreat
                && !IsValidDeadlockRetreat(retreat)
            || ManualDirectTarget is not null
                && (ManualForwardRun is not null
                    || DeadlockRetreat is not null
                    || hasPath
                    || GoalCell is not null)
            || ManualForwardRun is not null
                && (DeadlockRetreat is not null
                    || hasPath
                    || GoalCell is not null)
            || ManualTurnStartRadians is not null
                && (ManualDirectTarget is not null
                    || ManualForwardRun is not null
                    || DeadlockRetreat is not null
                    || hasPath
                    || GoalCell is not null)
            || !hasPath
                && (PathIndex != 0
                    || SegmentPhase !=
                        PathExecutionSegmentPhase.Unrequested
                    || SegmentEndIndex != 0)
            || hasPath
                && (PathIndex < 0
                    || PathIndex >= path.Length
                    || GoalCell is null
                    || GoalCell != path[^1]
                    || SegmentPhase ==
                        PathExecutionSegmentPhase.Unrequested
                        && SegmentEndIndex != 0
                    || SegmentPhase !=
                        PathExecutionSegmentPhase.Unrequested
                        && !IsValidActiveSegment(
                            path,
                            PathIndex,
                            SegmentEndIndex))
            || (BlockedCell is null) != (BlockedSinceTick < 0)
            || WaitingSinceTick >= 0
                && (BlockedCell is null
                    || BlockedSinceTick < WaitingSinceTick)
            || LastOutcome is not null
                && LastOutcome.Sequence != OutcomeSequence)
        {
            throw new ArgumentException(
                "路径执行检查点包含无效的路径、计时、等待或结果元数据。");
        }

        this.GoalCell = GoalCell;
        this.ManualDirectTarget = ManualDirectTarget;
        this.ManualForwardRun = ManualForwardRun;
        this.DeadlockRetreat = DeadlockRetreat;
        this.ActivePath = Array.AsReadOnly(path);
        this.PathIndex = PathIndex;
        this.SegmentPhase = SegmentPhase;
        this.SegmentEndIndex = SegmentEndIndex;
        this.WaitingForRobotId = WaitingForRobotId;
        this.WaitingSinceTick = WaitingSinceTick;
        this.BlockedCell = BlockedCell;
        this.BlockedSinceTick = BlockedSinceTick;
        this.LastOutcome = LastOutcome;
        this.OutcomeSequence = OutcomeSequence;
        this.ExecutionRetryCount = ExecutionRetryCount;
        this.LastFailure = LastFailure;
        this.ExecutionRetryNotBeforeTick =
            ExecutionRetryNotBeforeTick;
        this.ReservationShrunk = ReservationShrunk;
        this.ManualTurnStartRadians = ManualTurnStartRadians;
        this.LastEventReplanTick = LastEventReplanTick;
        this.EventReplanCount = EventReplanCount;
    }

    public GridPosition? GoalCell { get; }

    public WorldPosition? ManualDirectTarget { get; }

    public ManualForwardRunState? ManualForwardRun { get; }

    public DeadlockRetreatState? DeadlockRetreat { get; }

    public IReadOnlyList<GridPosition> ActivePath { get; }

    public bool HasActivePath => ActivePath.Count > 0;

    public int PathIndex { get; }

    public PathExecutionSegmentPhase SegmentPhase { get; }

    public int SegmentEndIndex { get; }

    public string? WaitingForRobotId { get; }

    public long WaitingSinceTick { get; }

    public GridPosition? BlockedCell { get; }

    public long BlockedSinceTick { get; }

    public PathExecutionOutcome? LastOutcome { get; }

    public long OutcomeSequence { get; }

    public int ExecutionRetryCount { get; }

    public PathFailureReason LastFailure { get; }

    public long ExecutionRetryNotBeforeTick { get; }

    public bool ReservationShrunk { get; }

    public double? ManualTurnStartRadians { get; }

    /// <summary>最近一次事件驱动重规划的 tick；-1 表示尚未发生。</summary>
    public long LastEventReplanTick { get; }

    /// <summary>当前自动目标已消费的事件重规划次数。</summary>
    public int EventReplanCount { get; }

    private static bool IsValidManualForwardRun(
        ManualForwardRunState run) =>
        run.EndCell.Row >= 0
        && run.EndCell.Column >= 0
        && double.IsFinite(run.Direction.X)
        && double.IsFinite(run.Direction.Y)
        && run.Direction is not { X: 0.0, Y: 0.0 }
        && double.IsFinite(run.LookaheadMeters)
        && run.LookaheadMeters >= 0.0;

    private static bool IsValidDeadlockRetreat(
        DeadlockRetreatState retreat) =>
        retreat.Target.Row >= 0
        && retreat.Target.Column >= 0
        && (retreat.Step is not { } step
            || step.Row >= 0 && step.Column >= 0)
        && (retreat.SelectionReason is not { } reason
            || !string.IsNullOrWhiteSpace(reason)
                && reason.Length <= 512
                && reason.All(character =>
                    !char.IsControl(character))
                && string.Equals(
                    reason,
                    reason.Trim(),
                    StringComparison.Ordinal));

    private static bool IsValidActiveSegment(
        IReadOnlyList<GridPosition> path,
        int pathIndex,
        int endIndex)
    {
        if (endIndex <= pathIndex || endIndex >= path.Count)
        {
            return false;
        }

        int rowStep = Math.Sign(
            path[pathIndex + 1].Row - path[pathIndex].Row);
        int columnStep = Math.Sign(
            path[pathIndex + 1].Column - path[pathIndex].Column);
        if (Math.Abs(rowStep) + Math.Abs(columnStep) != 1)
        {
            return false;
        }

        for (int index = pathIndex; index < endIndex; index++)
        {
            if (path[index + 1].Row - path[index].Row != rowStep
                || path[index + 1].Column - path[index].Column
                    != columnStep)
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>
/// EXEC 对一条已确认活动路径的不可变持有快照。
/// </summary>
/// <remarks>
/// 当前接管活动路径、游标、当前段、段生命周期、完整等待归因、
/// 到达/取消/失败结果与预约收缩状态。
/// 预约申请由 <see cref="PathExecutionController"/> 调用 TRAF 完成；
/// 死锁恢复的受害者选择与业务处置仍由 Fleet 编排。
/// 本类型不读取任务、不申请交通资源，也不下发机器人指令。
/// </remarks>
public sealed class PathExecutionState
{
    private const int MaxOutcomeCodeCharacters = 128;
    private const int MaxOutcomeReasonCharacters = 4_096;
    private const int MaxRobotIdCharacters = 128;

    public const string UnspecifiedFailureCode = "EXEC_FAILED";

    private IReadOnlyList<GridPosition>? _activePath;
    private long _outcomeSequence;
    private long _pathRevision;

    /// <summary>当前自动执行目标；无目标或人工接管后为 null。</summary>
    public GridPosition? GoalCell { get; private set; }

    /// <summary>人工直连导航的目标点；非直连状态为 null。</summary>
    public WorldPosition? ManualDirectTarget { get; private set; }

    /// <summary>当前可续约的手动前进；null 表示没有活动前进窗口。</summary>
    public ManualForwardRunState? ManualForwardRun { get; private set; }

    /// <summary>当前已选定的死锁退让；null 表示没有活动退让。</summary>
    public DeadlockRetreatState? DeadlockRetreat { get; private set; }

    public IReadOnlyList<GridPosition>? ActivePath => _activePath;

    public bool HasActivePath => _activePath is { Count: > 0 };

    /// <summary>
    /// 已接受活动路径的单调版本号。每次安装新路径时递增，供实验观测绑定路径身份。
    /// </summary>
    /// <remarks>
    /// 该版本只标识“路径已被重新接受”，不表达交通状态，也不参与执行决策。
    /// </remarks>
    public long PathRevision => _pathRevision;

    public int PathIndex { get; private set; }

    public PathExecutionSegmentPhase SegmentPhase { get; private set; }

    public bool NeedsTurn => SegmentPhase == PathExecutionSegmentPhase.Turning;

    public bool SegmentMoving => SegmentPhase == PathExecutionSegmentPhase.Moving;

    public int SegmentEndIndex { get; private set; }

    /// <summary>当前等待的直接阻塞方；未等待或非机器人阻塞时为 null。</summary>
    public string? WaitingForRobotId { get; private set; }

    /// <summary>进入等待的 tick；−1 表示当前不在等待。</summary>
    public long WaitingSinceTick { get; private set; } = -1;

    /// <summary>持续阻塞的方格；换格时重新计时。</summary>
    public GridPosition? BlockedCell { get; private set; }

    /// <summary>开始持续等待当前阻塞格的 tick；−1 表示当前不计时。</summary>
    public long BlockedSinceTick { get; private set; } = -1;

    /// <summary>最近一次已发布的执行结果；接收新路径后清除。</summary>
    public PathExecutionOutcome? LastOutcome { get; private set; }

    /// <summary>连续执行失败后的自动重试次数；设备受理动作或重新下达目标时归零。</summary>
    public int ExecutionRetryCount { get; private set; }

    /// <summary>最近一次导致执行无法继续的失败分类。</summary>
    public PathFailureReason LastFailure { get; private set; }

    /// <summary>执行失败后最早允许自动重试的 tick；0 表示未设置。</summary>
    public long ExecutionRetryNotBeforeTick { get; private set; }

    /// <summary>到达/收尾后是否已把交通预约收缩到脚下单格。</summary>
    public bool ReservationShrunk { get; private set; }

    /// <summary>手动长按转向按下时的真实朝向；null 表示当前未跟踪手动转向。</summary>
    public double? ManualTurnStartRadians { get; private set; }

    public long LastEventReplanTick { get; private set; } = -1;

    /// <summary>当前自动目标已消费的事件重规划次数。</summary>
    public int EventReplanCount { get; private set; }

    /// <summary>
    /// 全局交通调度连续暂缓新增预约的起始 tick；−1 表示当前未被暂缓。
    /// </summary>
    public long TrafficSchedulingDeferSinceTick { get; private set; } = -1;

    /// <summary>接收或替换单台机器人的自动执行目标。</summary>
    public void AssignGoal(GridPosition goal)
    {
        ValidateCell(goal, nameof(goal));
        if (GoalCell != goal)
        {
            EventReplanCount = 0;
            LastEventReplanTick = -1;
        }

        GoalCell = goal;
    }

    /// <summary>停止、取消或人工接管时丢弃自动执行目标。</summary>
    public void ClearGoal()
    {
        GoalCell = null;
        EventReplanCount = 0;
        LastEventReplanTick = -1;
        ClearTrafficSchedulingDefer();
    }

    public void SetManualDirectTarget(WorldPosition target)
    {
        if (!double.IsFinite(target.XMeters)
            || !double.IsFinite(target.YMeters))
        {
            throw new ArgumentException(
                "人工直连目标坐标必须是有限数值。",
                nameof(target));
        }

        ManualDirectTarget = target;
    }

    public void ClearManualDirectTarget()
    {
        ManualDirectTarget = null;
    }

    public void BeginManualForwardRun(ManualForwardRunState run)
    {
        ValidateManualForwardRun(run);
        ManualForwardRun = run;
    }

    public void UpdateManualForwardRun(ManualForwardRunState run)
    {
        ValidateManualForwardRun(run);
        ManualForwardRun = run;
    }

    public void ClearManualForwardRun()
    {
        ManualForwardRun = null;
    }

    public void TrackManualTurnStart(double startRadians)
    {
        if (!double.IsFinite(startRadians))
        {
            throw new ArgumentOutOfRangeException(
                nameof(startRadians),
                startRadians,
                "手动转向起始角必须是有限数值。");
        }

        ManualTurnStartRadians ??= startRadians;
    }

    public bool TryGetManualTurnStart(out double startRadians)
    {
        if (ManualTurnStartRadians is { } tracked)
        {
            startRadians = tracked;
            return true;
        }

        startRadians = 0.0;
        return false;
    }

    public void ClearManualTurnStart()
    {
        ManualTurnStartRadians = null;
    }

    public void BeginDeadlockRetreat(DeadlockRetreatState retreat)
    {
        ValidateCell(retreat.Target, nameof(retreat));
        if (retreat.Step is { } step)
        {
            ValidateCell(step, nameof(retreat));
        }

        if (retreat.SelectionReason is { } reason
            && (string.IsNullOrWhiteSpace(reason)
                || reason.Length > 512
                || reason.Any(char.IsControl)
                || !string.Equals(
                    reason,
                    reason.Trim(),
                    StringComparison.Ordinal)))
        {
            throw new ArgumentException(
                "死锁退让选择原因必须非空白、最多 512 字符、不含控制字符且没有首尾空白。",
                nameof(retreat));
        }

        DeadlockRetreat = retreat;
    }

    public void ClearDeadlockRetreat()
    {
        DeadlockRetreat = null;
    }

    /// <summary>接收整条已确认路径并复制为只读快照。</summary>
    public void Accept(IReadOnlyList<GridPosition> path)
    {
        ArgumentNullException.ThrowIfNull(path);
        GridPosition[] snapshot = path.ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException("活动路径不能为空。", nameof(path));
        }

        foreach (GridPosition cell in snapshot)
        {
            ValidateCell(cell, nameof(path));
        }

        if (_pathRevision == long.MaxValue)
        {
            throw new InvalidOperationException(
                "活动路径版本已达到可表示上限。");
        }

        _pathRevision++;
        _activePath = Array.AsReadOnly(snapshot);
        PathIndex = 0;
        ResetSegment();
        LastOutcome = null;
        LastEventReplanTick = -1;
        ClearTrafficSchedulingDefer();
    }

    /// <summary>取消、到达或重新规划前整体作废旧路径。</summary>
    public void Clear()
    {
        _activePath = null;
        PathIndex = 0;
        ResetSegment();
        LastEventReplanTick = -1;
        ClearTrafficSchedulingDefer();
    }

    /// <summary>记录全局交通调度开始暂缓新增预约的 tick。</summary>
    public void MarkTrafficSchedulingDeferred(long tick)
    {
        ValidateTick(tick, nameof(tick));
        if (TrafficSchedulingDeferSinceTick < 0)
        {
            TrafficSchedulingDeferSinceTick = tick;
            return;
        }

        if (tick < TrafficSchedulingDeferSinceTick)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                tick,
                "当前 tick 不得早于全局交通调度暂缓起点。");
        }
    }

    /// <summary>本拍已允许新增预约，清除连续暂缓计时。</summary>
    public void ClearTrafficSchedulingDefer()
    {
        TrafficSchedulingDeferSinceTick = -1;
    }

    /// <summary>事件驱动重规划是否已过冷却且允许从当前路径切换。</summary>
    public bool CanEventReplan(long tick, int cooldownTicks)
        => CanEventReplan(tick, cooldownTicks, int.MaxValue);

    /// <summary>
    /// 事件驱动重规划是否已过冷却、且当前自动目标仍有预算。
    /// </summary>
    public bool CanEventReplan(
        long tick,
        int cooldownTicks,
        int maxEventReplansPerGoal)
    {
        ValidateTick(tick, nameof(tick));
        if (cooldownTicks < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cooldownTicks),
                cooldownTicks,
                "重规划冷却不能为负。");
        }

        if (maxEventReplansPerGoal < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxEventReplansPerGoal),
                maxEventReplansPerGoal,
                "每个自动目标的重规划预算不能为负。");
        }

        if (EventReplanCount >= maxEventReplansPerGoal)
        {
            return false;
        }

        if (LastEventReplanTick < 0)
        {
            return true;
        }

        if (tick < LastEventReplanTick)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                tick,
                "当前 tick 不得早于最近事件重规划 tick。");
        }

        return tick - LastEventReplanTick >= cooldownTicks;
    }

    public void MarkEventReplan(long tick)
    {
        ValidateTick(tick, nameof(tick));
        LastEventReplanTick = tick;
        if (EventReplanCount < int.MaxValue)
        {
            EventReplanCount++;
        }
    }

    /// <summary>
    /// 记录一次“已检查但决定继续等待”的重规划评估。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="MarkEventReplan"/> 不同，本方法不消耗每目标重规划预算，
    /// 只刷新冷却检查点，避免阻塞仍然存在时每 tick 重复规划。
    /// </remarks>
    public void MarkEventReplanEvaluation(long tick)
    {
        ValidateTick(tick, nameof(tick));
        LastEventReplanTick = tick;
    }

    /// <summary>正常执行中只允许向前推进路径游标。</summary>
    public void AdvanceTo(int index)
    {
        ValidateCursorIndex(index);
        if (index < PathIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"游标不能从 {PathIndex} 自动后退到 {index}。");
        }

        PathIndex = index;
    }

    /// <summary>仅用于死锁退让等显式恢复动作，将游标退回到安全格。</summary>
    public void RewindTo(int index)
    {
        ValidateCursorIndex(index);
        if (index > PathIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"游标不能从 {PathIndex} 通过恢复动作前进到 {index}。");
        }

        PathIndex = index;
    }

    /// <summary>为下一同向段登记终点；此时尚未转向，也未下发位移。</summary>
    public void BeginSegment(int endIndex)
    {
        ValidateCursorIndex(endIndex);
        if (endIndex < PathIndex)
        {
            throw new ArgumentOutOfRangeException(
                nameof(endIndex),
                endIndex,
                "段终点不能位于当前游标之前。");
        }

        if (SegmentPhase is
            PathExecutionSegmentPhase.Turning or
            PathExecutionSegmentPhase.Moving)
        {
            throw new InvalidOperationException("当前段尚未完成，不能登记下一段。");
        }

        SegmentEndIndex = endIndex;
        SegmentPhase = PathExecutionSegmentPhase.Granted;
    }

    /// <summary>
    /// 在位移尚未结束时延长当前段终点，保持同一运动指令与当前速度。
    /// </summary>
    public bool TryExtendMovingSegment(int endIndex)
    {
        ValidateCursorIndex(endIndex);
        if (SegmentPhase != PathExecutionSegmentPhase.Moving ||
            endIndex <= SegmentEndIndex)
        {
            return false;
        }

        SegmentEndIndex = endIndex;
        return true;
    }

    public void MarkTurning()
    {
        if (SegmentPhase != PathExecutionSegmentPhase.Granted)
        {
            throw new InvalidOperationException("只有已授予的段才能开始转向。");
        }

        SegmentPhase = PathExecutionSegmentPhase.Turning;
    }

    public void CompleteTurn()
    {
        if (SegmentPhase != PathExecutionSegmentPhase.Turning)
        {
            throw new InvalidOperationException("当前段不在转向阶段。");
        }

        SegmentPhase = PathExecutionSegmentPhase.Granted;
    }

    public void MarkMoving()
    {
        if (SegmentPhase != PathExecutionSegmentPhase.Granted)
        {
            throw new InvalidOperationException("只有已授予且转向完成的段才能开始位移。");
        }

        SegmentPhase = PathExecutionSegmentPhase.Moving;
    }

    public void RecordWaitingFor(string? robotId)
    {
        if (robotId is not null &&
            (string.IsNullOrWhiteSpace(robotId) ||
             robotId.Length > MaxRobotIdCharacters ||
             robotId.Any(char.IsControl)))
        {
            throw new ArgumentException(
                $"等待归因的机器人编号最多 {MaxRobotIdCharacters} 字符且不得为空白或包含控制字符。",
                nameof(robotId));
        }

        WaitingForRobotId = robotId;
    }

    public void BeginWaiting(long tick)
    {
        ValidateTick(tick, nameof(tick));
        if (WaitingSinceTick < 0)
        {
            WaitingSinceTick = tick;
        }
    }

    public void ClearWaiting()
    {
        WaitingForRobotId = null;
        WaitingSinceTick = -1;
    }

    public void ObserveBlockedCell(GridPosition? cell, long tick)
    {
        ValidateTick(tick, nameof(tick));
        if (cell is null)
        {
            ClearBlockedCell();
            return;
        }

        ValidateCell(cell.Value, nameof(cell));
        if (BlockedCell != cell || BlockedSinceTick < 0)
        {
            BlockedCell = cell;
            BlockedSinceTick = tick;
        }
    }

    public void ClearBlockedCell()
    {
        BlockedCell = null;
        BlockedSinceTick = -1;
    }

    public void PublishArrival(
        GridPosition cell,
        long? eventTick = null)
    {
        ValidateCell(cell, nameof(cell));
        LastOutcome = new PathExecutionOutcome(
            PathExecutionOutcomeKind.Arrived,
            cell,
            sequence: NextOutcomeSequence(),
            pathRevision: eventTick is null ? null : _pathRevision,
            eventTick: eventTick);
    }

    public void PublishCancellation(
        string reason,
        GridPosition? cell = null,
        long? eventTick = null)
    {
        ValidateCancellationReason(reason);
        ValidateOptionalCell(cell, nameof(cell));
        LastOutcome = new PathExecutionOutcome(
            PathExecutionOutcomeKind.Cancelled,
            cell,
            reason,
            NextOutcomeSequence(),
            pathRevision: eventTick is null ? null : _pathRevision,
            eventTick: eventTick);
    }

    public void PublishFailure(
        string reason,
        GridPosition? cell = null,
        long? eventTick = null)
    {
        ValidateFailureOutcome(UnspecifiedFailureCode, reason);
        ValidateOptionalCell(cell, nameof(cell));
        LastOutcome = new PathExecutionOutcome(
            PathExecutionOutcomeKind.Failed,
            cell,
            reason,
            NextOutcomeSequence(),
            UnspecifiedFailureCode,
            eventTick is null ? null : _pathRevision,
            eventTick);
    }

    public void PublishFailure(
        string code,
        string detail,
        GridPosition? cell = null,
        long? eventTick = null)
    {
        ValidateFailureOutcome(code, detail);
        ValidateOptionalCell(cell, nameof(cell));
        LastOutcome = new PathExecutionOutcome(
            PathExecutionOutcomeKind.Failed,
            cell,
            detail,
            NextOutcomeSequence(),
            code,
            eventTick is null ? null : _pathRevision,
            eventTick);
    }

    public void PublishRejection(
        string code,
        string detail,
        GridPosition? cell = null,
        long? eventTick = null)
    {
        ValidateFailureOutcome(code, detail);
        ValidateOptionalCell(cell, nameof(cell));
        LastOutcome = new PathExecutionOutcome(
            PathExecutionOutcomeKind.Rejected,
            cell,
            detail,
            NextOutcomeSequence(),
            code,
            eventTick is null ? null : _pathRevision,
            eventTick);
    }

    public void ClearOutcome()
    {
        LastOutcome = null;
    }

    internal static void ValidateFailureOutcome(
        string code,
        string? detail)
    {
        ValidateOutcomeCode(code, nameof(code));
        ValidateOutcomeReason(detail ?? code, nameof(detail));
    }

    internal static void ValidateCancellationReason(string reason)
    {
        ValidateOutcomeReason(reason, nameof(reason));
    }

    private long NextOutcomeSequence()
    {
        EnsureCanPublishOutcome();

        return ++_outcomeSequence;
    }

    internal void EnsureCanPublishOutcome()
    {
        if (_outcomeSequence == long.MaxValue)
        {
            throw new InvalidOperationException(
                "执行结果序号已达到可表示上限。");
        }
    }

    public void IncrementExecutionRetryCount()
    {
        if (ExecutionRetryCount == int.MaxValue)
        {
            throw new InvalidOperationException(
                "执行重试次数已达到可表示上限。");
        }

        ExecutionRetryCount++;
    }

    public void ResetExecutionRetryCount()
    {
        ExecutionRetryCount = 0;
    }

    public void DeferExecutionRetryUntil(long tick)
    {
        ValidateTick(tick, nameof(tick));
        ExecutionRetryNotBeforeTick = tick;
    }

    public void ClearExecutionRetryDeferral()
    {
        ExecutionRetryNotBeforeTick = 0;
    }

    public void RecordFailureReason(PathFailureReason reason)
    {
        if (!Enum.IsDefined(typeof(PathFailureReason), reason))
        {
            throw new ArgumentOutOfRangeException(
                nameof(reason),
                reason,
                "未定义的执行失败分类。");
        }

        LastFailure = reason;
    }

    public void MarkReservationShrunk()
    {
        ReservationShrunk = true;
    }

    public void ResetReservationShrink()
    {
        ReservationShrunk = false;
    }

    internal PathExecutionCheckpoint CaptureCheckpoint() =>
        new(
            GoalCell,
            ManualDirectTarget,
            ManualForwardRun,
            DeadlockRetreat,
            ActivePath?.ToArray() ?? Array.Empty<GridPosition>(),
            PathIndex,
            SegmentPhase,
            SegmentEndIndex,
            WaitingForRobotId,
            WaitingSinceTick,
            BlockedCell,
            BlockedSinceTick,
            LastOutcome,
            _outcomeSequence,
            ExecutionRetryCount,
            LastFailure,
            ExecutionRetryNotBeforeTick,
            ReservationShrunk,
            ManualTurnStartRadians,
            LastEventReplanTick,
            EventReplanCount);

    internal void RestoreCheckpoint(
        PathExecutionCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        _activePath = checkpoint.HasActivePath
            ? Array.AsReadOnly(checkpoint.ActivePath.ToArray())
            : null;
        PathIndex = checkpoint.PathIndex;
        SegmentPhase = checkpoint.SegmentPhase;
        SegmentEndIndex = checkpoint.SegmentEndIndex;
        GoalCell = checkpoint.GoalCell;
        ManualDirectTarget = checkpoint.ManualDirectTarget;
        ManualForwardRun = checkpoint.ManualForwardRun;
        DeadlockRetreat = checkpoint.DeadlockRetreat;
        WaitingForRobotId = checkpoint.WaitingForRobotId;
        WaitingSinceTick = checkpoint.WaitingSinceTick;
        BlockedCell = checkpoint.BlockedCell;
        BlockedSinceTick = checkpoint.BlockedSinceTick;
        LastOutcome = checkpoint.LastOutcome;
        _outcomeSequence = checkpoint.OutcomeSequence;
        ExecutionRetryCount = checkpoint.ExecutionRetryCount;
        LastFailure = checkpoint.LastFailure;
        ExecutionRetryNotBeforeTick =
            checkpoint.ExecutionRetryNotBeforeTick;
        ReservationShrunk = checkpoint.ReservationShrunk;
        ManualTurnStartRadians = checkpoint.ManualTurnStartRadians;
        LastEventReplanTick = checkpoint.LastEventReplanTick;
        EventReplanCount = Math.Max(
            checkpoint.EventReplanCount,
            checkpoint.LastEventReplanTick >= 0 ? 1 : 0);
    }

    /// <summary>段位移完成后结算游标并清除本段生命周期。</summary>
    public void CompleteSegment()
    {
        if (SegmentPhase != PathExecutionSegmentPhase.Moving)
        {
            throw new InvalidOperationException("当前没有正在执行的位移段。");
        }

        AdvanceTo(Math.Max(PathIndex, SegmentEndIndex));
        ResetSegment();
    }

    public void ResetSegment()
    {
        SegmentPhase = PathExecutionSegmentPhase.Unrequested;
        SegmentEndIndex = 0;
    }

    private void ValidateCursorIndex(int index)
    {
        IReadOnlyList<GridPosition> path =
            _activePath ?? throw new InvalidOperationException("没有活动路径。");
        if (index < 0 || index >= path.Count)
        {
            throw new ArgumentOutOfRangeException(
                nameof(index),
                index,
                $"路径游标必须在 0..{path.Count - 1} 内。");
        }
    }

    private static void ValidateOutcomeCode(
        string? code,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code, parameterName);
        if (code.Length > MaxOutcomeCodeCharacters ||
            code.Any(char.IsControl) ||
            !string.Equals(
                code,
                code.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"执行结果码必须规范化、最多 {MaxOutcomeCodeCharacters} 字符且不含控制字符。",
                parameterName);
        }
    }

    private static void ValidateOutcomeReason(
        string? reason,
        string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(reason, parameterName);
        if (reason.Length > MaxOutcomeReasonCharacters ||
            reason.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"执行结果原因最多 {MaxOutcomeReasonCharacters} 字符且不得包含控制字符。",
                parameterName);
        }
    }

    private static void ValidateManualForwardRun(ManualForwardRunState run)
    {
        ValidateCell(run.EndCell, nameof(run));
        if (!double.IsFinite(run.Direction.X)
            || !double.IsFinite(run.Direction.Y)
            || run.Direction is { X: 0.0, Y: 0.0 }
            || !double.IsFinite(run.LookaheadMeters)
            || run.LookaheadMeters < 0.0)
        {
            throw new ArgumentException(
                "手动前进方向必须是有限非零向量，前视距离必须是非负有限数。",
                nameof(run));
        }
    }

    private static void ValidateOptionalCell(
        GridPosition? cell,
        string parameterName)
    {
        if (cell is { } value)
        {
            ValidateCell(value, parameterName);
        }
    }

    private static void ValidateCell(GridPosition cell, string parameterName)
    {
        if (cell.Row < 0 || cell.Column < 0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                cell,
                "格坐标不能为负。");
        }
    }

    private static void ValidateTick(long tick, string parameterName)
    {
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                tick,
                "tick 不能为负。");
        }
    }
}
