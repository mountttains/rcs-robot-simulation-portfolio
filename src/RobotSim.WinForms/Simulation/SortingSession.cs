using System.Collections.Concurrent;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 分拣业务在仿真线程上的宿主：持有 <see cref="SortingDispatcher"/>，每轮推进一次，
/// 并向界面发布不可变投影。
/// </summary>
/// <remarks>
/// <para>
/// **线程归属**：本类所有可变状态（任务表、上一轮状态快照、失败标记）只在仿真线程上读写。
/// 界面只能做两件事：读最近发布的 <see cref="Report"/>、从 <see cref="DrainLog"/> 取留痕。
/// 这与 <see cref="SimulationHost"/> 对舰队的管理方式一致，界面没有任何途径碰到可变业务对象。
/// </para>
/// <para>
/// **为什么调度器不放进 FleetSimulation**：那样引擎会反向依赖任务业务层，
/// 违反设计方案 2.1 的分层。调度器挂在宿主的每步回调上，引擎仍只认 <c>Step</c>。
/// </para>
/// <para>
/// **为什么界面命令也要投递回仿真线程**：创建/取消任务都要写调度器内部表，
/// 且需要仿真时间（不是墙钟）作为时刻。界面直接调会把两个线程写同一张表。
/// </para>
/// </remarks>
public sealed class SortingSession
{
    private readonly SortingDispatcher _dispatcher;

    /// <summary>要写进事件流的留痕。仿真线程入队，UI 线程取走。</summary>
    private readonly ConcurrentQueue<SortingLogEntry> _pendingLog = new();

    /// <summary>上一轮各任务的状态，用于把状态变化翻译成留痕。</summary>
    private readonly Dictionary<string, TaskState> _lastStates = new(StringComparer.Ordinal);

    private volatile SortingReport _report = new(Array.Empty<TaskView>(), default);

    /// <summary>调度推进时的未处理异常文本。非 null 表示分拣已停止推进。</summary>
    private volatile string? _fault;

    private bool _stopped;

    /// <summary>宿主对象。设置后本类才开始每轮推进。</summary>
    private SimulationHost? _host;

    public SortingSession(FleetSimulation fleet, GridMap map, StationMap stations, DispatchOptions options)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(options);

        _dispatcher = new SortingDispatcher(fleet, map, stations, options);
        Fleet = fleet;
        Map = map;
        Stations = stations;
        Options = options;
    }

    internal FleetSimulation Fleet { get; }

    public GridMap Map { get; }

    public StationMap Stations { get; }

    public DispatchOptions Options { get; }

    /// <summary>最近一轮发布的投影。启动前为一份空报告。</summary>
    public SortingReport Report => _report;

    /// <summary>调度推进时的未处理异常文本；正常为 null。</summary>
    public string? Fault => _fault;

    /// <summary>
    /// 挂到宿主上：注册每步回调。必须在 <see cref="SimulationHost.Start"/> 之前调用。
    /// </summary>
    public void Attach(SimulationHost host)
    {
        ArgumentNullException.ThrowIfNull(host);

        _host = host;
        host.SetStepObserver(OnStep);
    }

    /// <summary>
    /// 请求创建一个分拣任务。**投递**到仿真线程执行，本方法不返回任务对象。
    /// </summary>
    /// <remarks>
    /// 不返回结果是有意的：任务编号由调度器在仿真线程上分配，界面若同步等待结果
    /// 就会把 UI 线程阻塞在一次跨线程往返上。界面需要的只是「下一帧报告里能看到它」。
    /// 参数错误（站点不存在等）由调度器抛出，这里转成事件流留痕而不是抛给调用方——
    /// 界面是唯一调用方，抛异常只会变成一次未处理异常弹窗。
    /// </remarks>
    public void RequestCreateTask(string pickupStationId, string dropStationId)
    {
        SimulationHost? host = _host;
        if (host is null)
        {
            return;
        }

        host.Post(fleet =>
        {
            double now = fleet.GetSnapshot().SimulatedSeconds;

            try
            {
                SortingTask task = _dispatcher.CreateTask(pickupStationId, dropStationId, now);
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务",
                    $"{task.TaskId} 创建 · {task.PickupStationId} → {task.DropStationId}"));
            }
            catch (ArgumentException ex)
            {
                _pendingLog.Enqueue(new SortingLogEntry("警示", $"创建任务被拒绝 · {ex.Message}"));
            }
        });
    }

    /// <summary>请求取消指定任务。同样投递到仿真线程执行。</summary>
    public void RequestCancelTask(string taskId)
    {
        SimulationHost? host = _host;
        if (host is null)
        {
            return;
        }

        host.Post(fleet =>
        {
            FleetSnapshot snapshot = fleet.GetSnapshot();
            bool cancelled = _dispatcher.CancelTask(taskId, snapshot.SimulatedSeconds, snapshot.Robots);

            _pendingLog.Enqueue(cancelled
                ? new SortingLogEntry("系统", $"{taskId} 取消 · 机器人释放")
                : new SortingLogEntry("警示", $"{taskId} 无法取消 · 已完成或已终态"));
        });
    }

    /// <summary>取走并清空累计留痕。只允许 UI 线程调用。</summary>
    public IReadOnlyList<SortingLogEntry> DrainLog()
    {
        var entries = new List<SortingLogEntry>();
        while (_pendingLog.TryDequeue(out SortingLogEntry entry))
        {
            entries.Add(entry);
        }

        return entries;
    }

    /// <summary>每轮推进：调度器走一步，再发布投影与留痕。**只在仿真线程调用**。</summary>
    private void OnStep(FleetStepReport report)
    {
        if (_stopped)
        {
            return;
        }

        double now = report.Snapshot.SimulatedSeconds;

        try
        {
            _dispatcher.Step(report.Snapshot.Robots, report.DeltaSeconds, now);
        }
        catch (Exception ex)
        {
            // 调度器抛异常意味着状态机或站点表已不自洽。继续每轮重试会让异常刷屏、
            // 且每轮都可能在半途改了一半状态；停掉分拣并把现场透出到事件流，
            // 由人来判断——这比静默停住或无限刷错都更容易定位。
            _stopped = true;
            _fault = $"{ex.GetType().Name}: {ex.Message}";
            return;
        }

        var views = new List<TaskView>(_dispatcher.Tasks.Count);
        foreach (SortingTask task in _dispatcher.Tasks)
        {
            views.Add(new TaskView(
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.State,
                task.AssignedRobotId,
                task.CycleSeconds));

            EmitTransition(task, now);
        }

        _report = new SortingReport(
            views,
            _dispatcher.CaptureThroughputSnapshot(now));
    }

    /// <summary>把一次状态变化翻译成事件流留痕。同一状态不重复写。</summary>
    private void EmitTransition(SortingTask task, double nowSeconds)
    {
        if (_lastStates.TryGetValue(task.TaskId, out TaskState previous) && previous == task.State)
        {
            return;
        }

        _lastStates[task.TaskId] = task.State;

        string robot = task.AssignedRobotId ?? "—";

        switch (task.State)
        {
            case TaskState.Created:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务", $"{task.TaskId} 待分配 · {task.PickupStationId} → {task.DropStationId}"));
                break;

            case TaskState.Assigned:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务", $"{task.TaskId} 分配 {robot} · 去上货 {task.PickupStationId}"));
                break;

            case TaskState.ToPickup:
                // 与 Assigned 同一轮迁移，上面那条已经说明了「谁去哪里」，不重复刷。
                break;

            case TaskState.Picking:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务", $"{task.TaskId} 上货中 @ {task.PickupStationId}"));
                break;

            case TaskState.ToDrop:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务", $"{task.TaskId} 去卸货 {task.DropStationId}"));
                break;

            case TaskState.Dropping:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务", $"{task.TaskId} 卸货中 @ {task.DropStationId}"));
                break;

            case TaskState.Returning:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "任务", $"{task.TaskId} 回流 {task.ReturnCell} · 等 {robot} 到位后收尾"));
                break;

            case TaskState.Completed:
                _pendingLog.Enqueue(new SortingLogEntry(
                    "产能", $"{task.TaskId} 完成 · 周期 {FormatSeconds(task.CycleSeconds)}"));
                break;

            case TaskState.Failed:
                _pendingLog.Enqueue(new SortingLogEntry("警示", $"{task.TaskId} 失败 · {DescribeFailure(task, nowSeconds)}"));
                break;

            case TaskState.Cancelled:
                _pendingLog.Enqueue(new SortingLogEntry("系统", $"{task.TaskId} 已取消 · 不计入产能"));
                break;
        }
    }

    /// <summary>
    /// 描述失败原因。
    /// </summary>
    /// <remarks>
    /// **推断而非事实**：<c>SortingTask</c> 没有失败原因字段，Core 也不在本次改动范围内，
    /// 因此只能按「距上次可观察进展已超过阈值」反推超时。这条措辞刻意写明是推断，
    /// 免得事件流把「机器人被移除」之类的原因也一律说成超时。
    /// </remarks>
    private string DescribeFailure(SortingTask task, double nowSeconds)
    {
        if (Options.NoProgressTimeoutSeconds is not { } limit || !double.IsFinite(limit))
        {
            return "停机或目标不可达（原因未记录）";
        }

        double idle = Math.Max(0.0, nowSeconds - task.ProgressSeconds);
        return idle >= limit
            ? $"无进展 {idle:0} s 超过阈值 {limit:0} s（按计时推断为超时；Core 未记录失败原因）"
            : $"距上次进展仅 {idle:0} s（非超时，原因未记录）";
    }

    private static string FormatSeconds(double? seconds) =>
        seconds is { } value ? $"{value:0.0} s" : "—";
}
