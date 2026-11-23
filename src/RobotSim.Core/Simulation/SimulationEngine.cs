using System.Collections.Concurrent;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 仿真引擎。按手册 3.4 节：唯一拥有并修改机器人状态的线程是仿真循环，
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

    public SimulationEngine(GridMap map, Robot robot)
    {
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(robot);

        _map = map;
        _robot = robot;
    }

    /// <summary>固定的仿真步长，单位秒。手册 3.4 节建议 0.05s（20Hz）。</summary>
    public double StepSeconds { get; init; } = 0.05;

    /// <summary>当前机器人（只读视图，供引擎内部与测试使用）。</summary>
    public Robot Robot => _robot;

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
                _robot.State);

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

            case SimulationCommand.ConfigureMotion configure:
                _robot = ReconfigureMotion(configure.MaxSpeedMps, configure.AccelerationMps2);
                break;

            default:
                throw new NotSupportedException($"未处理的仿真命令：{command.GetType().Name}");
        }
    }

    private Robot ReconfigureMotion(double maxSpeedMps, double accelerationMps2)
    {
        // 速度与加速度是构造时只读的，改配置等价于换一个机器人实例；
        // 位置/朝向沿用当前值，保证改参数不会让机器人瞬移。
        GridPosition cell = _robot.Cell;
        var reconfigured = new Robot(
            _robot.RobotId,
            _map,
            cell,
            _robot.Heading,
            maxSpeedMps,
            accelerationMps2);

        if (_robot.TargetCell is { } target && _robot.State == RobotState.Moving)
        {
            // 运动中改参数：重新开始这一腿，避免用新加速度续算旧轨迹导致位置跳变。
            reconfigured.StartRoute(new[] { cell, target });
        }

        return reconfigured;
    }
}
