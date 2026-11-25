using System.Collections.Concurrent;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 仿真引擎。按设计方案 3.4 节：唯一拥有并修改机器人状态的线程是仿真循环，
/// 其他线程通过 <see cref="Enqueue"/> 投递命令，通过 <see cref="GetSnapshot"/> 读取只读快照。
/// </summary>
/// <remarks>
/// M1 只包含单个机器人。多机器人、碰撞与交通控制属于 M4，此处不提前引入，
/// 以免在只有一台车时先背上用不到的调度复杂度。
/// </remarks>
public sealed class SimulationEngine
{
    private readonly ConcurrentQueue<SimulationCommand> _commands = new();
    private readonly GridMap _map;
    private readonly object _stateLock = new();

    private Robot _robot;
    private long _tickCount;
    private double _simulatedSeconds;

    /// <summary>最近一次「前往目的地」的规划结果。UI 用它绘制路径并给出失败提示。</summary>
    private PathResult? _lastPath;

    /// <summary>最近一次导航的失败原因。成功时重置为 <see cref="PathFailureReason.None"/>。</summary>
    private PathFailureReason _lastNavigationFailure;

    public SimulationEngine(GridMap map, Robot robot)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(robot);

        _map = map;
        _robot = robot;
    }

    /// <summary>固定的仿真步长，单位秒。设计方案 3.4 节建议 0.05s（20Hz）。</summary>
    public double StepSeconds { get; init; } = 0.05;

    /// <summary>当前机器人（只读视图，供引擎内部与测试使用）。</summary>
    public Robot Robot => _robot;

    /// <summary>
    /// 最近一次导航的规划结果；从未导航过时为 null。
    /// 失败时同样返回失败结果，便于 UI 区分「没规划」与「规划失败」。
    /// </summary>
    public PathResult? LastPath
    {
        get
        {
            lock (_stateLock)
            {
                return _lastPath;
            }
        }
    }

    /// <summary>最近一次导航的失败原因。成功或从未导航时为 <see cref="PathFailureReason.None"/>。</summary>
    public PathFailureReason LastNavigationFailure
    {
        get
        {
            lock (_stateLock)
            {
                return _lastNavigationFailure;
            }
        }
    }

    /// <summary>从任意线程投递命令。命令在下一轮 <see cref="Step"/> 中被取出执行。</summary>
    public void Enqueue(SimulationCommand command)
    {
        ArgumentNullException.ThrowIfNull(command);
        _commands.Enqueue(command);
    }

    /// <summary>
    /// 推进一步：先清空命令队列，再推进运动。
    /// 命令先于运动执行，保证「按前进键」这一帧就开始加速，不会白等一个 tick。
    /// </summary>
    public void Step()
    {
        ApplyPendingCommands();
        _robot.Advance(StepSeconds);
        _tickCount++;
        _simulatedSeconds += StepSeconds;
    }

    /// <summary>按固定步长推进指定次数。用于单元测试与快进。</summary>
    public void StepMany(int steps)
    {
        if (steps < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(steps), steps, "步数不能为负。");
        }

        for (int i = 0; i < steps; i++)
        {
            Step();
        }
    }

    /// <summary>读取当前状态快照。UI 线程调用，返回的是复制后的只读数据。</summary>
    public SimulationSnapshot GetSnapshot()
    {
        // 锁只保护「读一组关联字段」，不做任何计算，开销极低。
        // 目标是把 Robot 的多个属性一次性取成一致的值，避免读到半更新状态。
        lock (_stateLock)
        {
            var snapshot = new RobotSnapshot(
                _robot.RobotId,
                _robot.Cell,
                _robot.Position,
                _robot.Heading,
                _robot.SpeedMps,
                _robot.MaxSpeedMps,
                _robot.AccelerationMps2,
                _robot.State,
                _robot.OperationMode);

            return new SimulationSnapshot(snapshot, _tickCount, _simulatedSeconds);
        }
    }

    private void ApplyPendingCommands()
    {
        while (_commands.TryDequeue(out SimulationCommand? command))
        {
            Execute(command);
        }
    }

    private void Execute(SimulationCommand command)
    {
        switch (command)
        {
            case SimulationCommand.MoveForward:
                _robot.TryMoveForward();
                break;

            case SimulationCommand.TurnLeft:
                _robot.TryTurnLeft();
                break;

            case SimulationCommand.TurnRight:
                _robot.TryTurnRight();
                break;

            case SimulationCommand.Stop:
                _robot.Stop();
                break;

            case SimulationCommand.FollowRoute route:
                _robot.StartRoute(route.Cells);
                break;

            case SimulationCommand.NavigateTo navigate:
                ExecuteNavigateTo(navigate);
                break;

            case SimulationCommand.ConfigureMotion configure:
                // 原地调整参数即可，不必重建 Robot——重建会丢掉正在执行的路线。
                _robot.ConfigureMotion(configure.MaxSpeedMps, configure.AccelerationMps2);
                break;

            default:
                throw new NotSupportedException($"未处理的仿真命令：{command.GetType().Name}");
        }
    }

    /// <summary>
    /// 执行「前往目的地」：规划后立即交给机器人跟随。
    /// </summary>
    /// <remarks>
    /// 规划放在仿真线程内、与状态修改同处一段，是为了让「阅读机器人位置 → 算路 → 开始执行」
    /// 三步之间不插入其他命令。若改由 UI 线程算好路线再投递，算路那一刻的机器人位置
    /// 可能已被别的命令改变，路线起点就会与实际位置不符。
    /// </remarks>
    private void ExecuteNavigateTo(SimulationCommand.NavigateTo navigate)
    {
        // 规划起点必须是「机器人接下来一定会到达的那一格」，不能直接用 Cell。
        //
        // 机器人处于在途状态时，Cell 是按连续位置反算出来的，可能已经越过半程、
        // 落在了旧目标格上；但它的位置并不在那一格的中心，而是偏向起点一侧。
        // 若以 Cell 为起点算路，路线首格可能与实际所在位置相差一整格，
        // 规划出的第一段就会指向一个机器人还没走到的格子。
        GridPosition planningOrigin = _robot.TargetCell ?? _robot.Cell;

        PathResult result = Pathfinder.FindPath(_map, planningOrigin, navigate.Goal);

        lock (_stateLock)
        {
            _lastPath = result;
            _lastNavigationFailure = result.Success ? PathFailureReason.None : result.FailureReason;
        }

        if (!result.Success)
        {
            // 规划失败不清空上一条有效路径（设计方案 6.3 节），
            // 机器人保持原状，由 UI 读 LastPath 给出提示。
            return;
        }

        // StartRoute 会先把在途目标格补到路线头部，保证机器人先落到格中心再转向。
        _robot.StartRoute(result.Cells);
    }
}
