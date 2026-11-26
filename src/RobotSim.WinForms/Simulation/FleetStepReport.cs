using RobotSim.Core.Simulation;

namespace RobotSim.WinForms.Simulation;

/// <summary>
/// 一轮推进的现场报告，交给 <see cref="SimulationHost.SetStepObserver"/> 注册的观察者。
/// </summary>
/// <param name="Fleet">引擎本体。观察者可以直接投递指令与目标——它就在仿真线程上。</param>
/// <param name="Snapshot">本轮的舰队快照。</param>
/// <param name="DeltaSeconds">本轮实际推进的仿真时长，等于「步数 × 步长」。可能为 0。</param>
/// <remarks>
/// 观察者的职责边界与 UI 相反：它可以改引擎状态（分拣调度要下发目标），
/// 但**不得**碰任何控件。界面那一侧仍然只读快照。
/// </remarks>
public sealed record FleetStepReport(
    FleetSimulation Fleet,
    FleetSnapshot Snapshot,
    double DeltaSeconds);
