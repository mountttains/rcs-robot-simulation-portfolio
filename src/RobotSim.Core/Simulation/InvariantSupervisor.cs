namespace RobotSim.Core.Simulation;

/// <summary>一次只读不变量检查发现的问题。</summary>
public sealed record InvariantViolation(
    string Code,
    string Message,
    long TickCount,
    double SimulatedSeconds,
    IReadOnlyList<string> RobotIds);

/// <summary>
/// 系统级仿真不变量监督器。
/// </summary>
/// <remarks>
/// <para>
/// 本组件只接收不可变快照，只返回违反项。它不持有 Fleet、任务、交通表或运行状态，
/// 也不提供任何写方法。处置由 <see cref="SimulationHost"/> 调用运行状态机完成。
/// </para>
/// <para>
/// 单台机器人进入 <see cref="DispatchState.DeadlockRecoveryFailed"/> 属于局部失败，
/// 不在本监督器中升级；只有快照自身违反系统级性质才产生 `<c>INV-S8</c>`。
/// </para>
/// </remarks>
public sealed class InvariantSupervisor
{
    public const string DuplicateRobotIdCode = "INV-SIM-ROBOT-ID-UNIQUE";
    public const string SameCellConflictCode = "INV-S8";
    public const string CurrentCellReservationCode = "INV-SIM-CURRENT-CELL-RESERVED";

    /// <summary>检查一份完整拍末快照，返回全部违反项。</summary>
    public IReadOnlyList<InvariantViolation> Check(FleetSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);

        var violations = new List<InvariantViolation>();

        foreach (IGrouping<string, AgvSnapshot> duplicateId in snapshot.Robots
                     .GroupBy(robot => robot.RobotId, StringComparer.Ordinal)
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key, StringComparer.Ordinal))
        {
            string[] ids = duplicateId
                .Select(robot => robot.RobotId)
                .Order(StringComparer.Ordinal)
                .ToArray();
            violations.Add(CreateViolation(
                snapshot,
                DuplicateRobotIdCode,
                $"机器人编号 {duplicateId.Key} 在快照中出现 {ids.Length} 次。",
                ids));
        }

        foreach (IGrouping<(int Row, int Column), AgvSnapshot> conflict in snapshot.Robots
                     .GroupBy(robot => (robot.Cell.Row, robot.Cell.Column))
                     .Where(group => group.Count() > 1)
                     .OrderBy(group => group.Key.Row)
                     .ThenBy(group => group.Key.Column))
        {
            string[] ids = conflict
                .Select(robot => robot.RobotId)
                .Order(StringComparer.Ordinal)
                .ToArray();
            violations.Add(CreateViolation(
                snapshot,
                SameCellConflictCode,
                $"格 ({conflict.Key.Row}, {conflict.Key.Column}) 同时存在机器人 {string.Join(", ", ids)}。",
                ids));
        }

        // 物理位置与交通预约必须始终一致。只检查“当前格包含在自己持有的格中”：
        // 占用表由 Fleet 单线程维护，监督器只消费快照，不反向读取或修改 Fleet。
        foreach (AgvSnapshot robot in snapshot.Robots
                     .OrderBy(robot => robot.RobotId, StringComparer.Ordinal))
        {
            if (robot.ReservedPath?.Contains(robot.Cell) == true)
            {
                continue;
            }

            string held = robot.ReservedPath is { Count: > 0 } reserved
                ? string.Join(
                    ", ",
                    reserved.Select(cell => $"({cell.Row}, {cell.Column})"))
                : "无";
            violations.Add(CreateViolation(
                snapshot,
                CurrentCellReservationCode,
                $"机器人 {robot.RobotId} 位于格 ({robot.Cell.Row}, {robot.Cell.Column})，" +
                $"但未持有该格；当前持有格：{held}。",
                new[] { robot.RobotId }));
        }

        return Array.AsReadOnly(violations.ToArray());
    }

    private static InvariantViolation CreateViolation(
        FleetSnapshot snapshot,
        string code,
        string message,
        IReadOnlyList<string> robotIds) =>
        new(
            code,
            message,
            snapshot.TickCount,
            snapshot.SimulatedSeconds,
            Array.AsReadOnly(robotIds.ToArray()));
}
