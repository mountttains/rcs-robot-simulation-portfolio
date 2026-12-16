using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Dispatch;

public interface IFixedLaneExemptionPendingPathInstaller
{
    bool TryInstall(
        string taskId,
        string robotId,
        IReadOnlyList<GridPosition> route,
        out string? reason);

    bool TryRollbackUnstarted(
        string taskId,
        string robotId,
        out string? reason);
}

public interface IFixedLaneExemptionPendingPathCommitPort
{
    bool TryCommit(
        string taskId,
        string robotId,
        IReadOnlyList<GridPosition> route,
        long grantToken,
        out string? reason);
}

/// <summary>
/// 把许可成功后的精确路线一次提交为Fleet目标和EXEC暂存路径；不执行运动、
/// 不写设备命令。真实TRAF仍在下一次调度/执行边界裁决。
/// </summary>
public sealed class FleetFixedLaneExemptionPendingPathCommitPort(
    FleetSimulation fleet,
    GridMap map)
    : IFixedLaneExemptionPendingPathCommitPort
{
    private readonly FleetSimulation _fleet =
        fleet ?? throw new ArgumentNullException(nameof(fleet));
    private readonly GridMap _map =
        map ?? throw new ArgumentNullException(nameof(map));

    public bool TryCommit(
        string taskId,
        string robotId,
        IReadOnlyList<GridPosition> route,
        long grantToken,
        out string? reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(route);
        if (route.Count < 2
            || route.Any(cell => !_map.IsWalkable(cell)))
        {
            reason = "pending-route-invalid";
            return false;
        }
        var path = new PreparedPathPlan(
            route[0],
            route[^1],
            _fleet.CurrentTrafficRevision,
            Array.AsReadOnly(route.ToArray()),
            RequireTrafficRevision: true,
            RequireClearPath: false,
            FixedLaneExemptionGrantToken: grantToken);
        return _fleet.TrySetGoalWithConfirmedPath(
            robotId,
            path,
            out reason);
    }
}

/// <summary>
/// 许可前保存精确路线租约，不修改Fleet目标、活动路径或设备状态。许可成功后由
/// Dispatcher Take并提交真实handoff；拒绝时只撤租约。
/// </summary>
public sealed class FixedLaneExemptionPendingInstallationLedger
    : IFixedLaneExemptionPendingPathInstaller
{
    private readonly Dictionary<string, IReadOnlyList<GridPosition>> _routes =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _robots =
        new(StringComparer.Ordinal);

    public int Count => _routes.Count;

    public bool TryInstall(
        string taskId,
        string robotId,
        IReadOnlyList<GridPosition> route,
        out string? reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(route);
        if (route.Count < 2)
        {
            reason = "route-too-short";
            return false;
        }
        if (_routes.ContainsKey(taskId)
            || _robots.Values.Contains(
                robotId,
                StringComparer.Ordinal))
        {
            reason = "task-or-robot-already-has-pending-route";
            return false;
        }
        _routes.Add(taskId, route.ToArray());
        _robots.Add(taskId, robotId);
        reason = null;
        return true;
    }

    public bool TryRollbackUnstarted(
        string taskId,
        string robotId,
        out string? reason)
    {
        if (!_routes.ContainsKey(taskId)
            || !_robots.TryGetValue(taskId, out string? owner)
            || !string.Equals(
                owner,
                robotId,
                StringComparison.Ordinal))
        {
            reason = "pending-route-lease-missing";
            return false;
        }
        _routes.Remove(taskId);
        _robots.Remove(taskId);
        reason = null;
        return true;
    }

    public bool TryTake(
        string taskId,
        string robotId,
        out IReadOnlyList<GridPosition>? route)
    {
        route = null;
        if (!_routes.TryGetValue(taskId, out IReadOnlyList<GridPosition>? stored)
            || !_robots.TryGetValue(taskId, out string? owner)
            || !string.Equals(
                owner,
                robotId,
                StringComparison.Ordinal))
        {
            return false;
        }
        _routes.Remove(taskId);
        _robots.Remove(taskId);
        route = stored;
        return true;
    }
}

/// <summary>
/// 真实固定豁免门禁与未启动路径安装的组合绑定事务。安装先于许可，但同一调用内
/// 不启动机器人；许可失败立即回滚路径，回滚失败则抛出而不能伪报未绑定。
/// TRAF空间owner仍由后续真实预约决定。
/// </summary>
public sealed class FixedLaneExemptionPendingBindingTransaction(
    FixedLaneExemptionGate gate,
    MapTrafficLayout layout,
    Func<string, GridPosition?> currentCell,
    Func<FixedLaneExemptionPendingDemand, string,
        IReadOnlyList<IReadOnlyList<GridPosition>>> resolveRoutes,
    Func<string, IReadOnlyCollection<string>> laneOccupants,
    IFixedLaneExemptionPendingPathInstaller installer,
    IFixedLaneExemptionPendingPathCommitPort? commitPort = null)
    : IFixedLaneExemptionPendingBindingTransaction
{
    private readonly FixedLaneExemptionGate _gate =
        gate ?? throw new ArgumentNullException(nameof(gate));
    private readonly MapTrafficLayout _layout =
        layout ?? throw new ArgumentNullException(nameof(layout));
    private readonly Func<string, GridPosition?> _currentCell =
        currentCell ?? throw new ArgumentNullException(nameof(currentCell));
    private readonly Func<
        FixedLaneExemptionPendingDemand,
        string,
        IReadOnlyList<IReadOnlyList<GridPosition>>> _resolveRoutes =
        resolveRoutes ?? throw new ArgumentNullException(nameof(resolveRoutes));
    private readonly Func<string, IReadOnlyCollection<string>> _laneOccupants =
        laneOccupants ?? throw new ArgumentNullException(nameof(laneOccupants));
    private readonly IFixedLaneExemptionPendingPathInstaller _installer =
        installer ?? throw new ArgumentNullException(nameof(installer));
    private readonly IFixedLaneExemptionPendingPathCommitPort? _commitPort =
        commitPort;

    public FixedLaneExemptionPendingBindingResult TryCommit(
        FixedLaneExemptionPendingDemand demand,
        string robotId,
        long tick)
    {
        ArgumentNullException.ThrowIfNull(demand);
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (tick < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(tick));
        }
        if (_currentCell(robotId) is not { } robotCell)
        {
            return FixedLaneExemptionPendingBindingResult.Deferred(
                "robot-position-unknown");
        }

        foreach (IReadOnlyList<GridPosition> route in
                 _resolveRoutes(demand, robotId))
        {
            if (route is not { Count: > 1 }
                || route[0] != robotCell)
            {
                continue;
            }
            FixedTrafficLane? lane = null;
            foreach (FixedTrafficLane candidate in _layout.Lanes)
            {
                if (_gate.EvaluateRouteEligibility(
                        new FixedLaneExemptionRequest(
                            robotId,
                            candidate.LaneId,
                            robotCell,
                            route))
                    == FixedLaneExemptionGrantStatus.Granted)
                {
                    lane = candidate;
                    break;
                }
            }
            if (lane is null)
            {
                continue;
            }
            if (!_installer.TryInstall(
                    demand.TaskId,
                    robotId,
                    route,
                    out string? installReason))
            {
                continue;
            }
            FixedLaneExemptionDecision decision = _gate.TryGrant(
                new FixedLaneExemptionRequest(
                    robotId,
                    lane.LaneId,
                    robotCell,
                    route),
                _laneOccupants(lane.LaneId),
                tick);
            if (decision.Status
                    == FixedLaneExemptionGrantStatus.Granted
                && decision.Grant is { } grant)
            {
                if (_commitPort is not null
                    && !_commitPort.TryCommit(
                        demand.TaskId,
                        robotId,
                        route,
                        grant.Token,
                        out string? commitReason))
                {
                    string? rollbackFailure = null;
                    bool licenseRevoked =
                        _gate.TryRevokeBeforeEntry(robotId, robotCell);
                    bool leaseRolledBack = licenseRevoked
                        && _installer.TryRollbackUnstarted(
                            demand.TaskId,
                            robotId,
                            out rollbackFailure);
                    if (!licenseRevoked || !leaseRolledBack)
                    {
                        throw new InvalidOperationException(
                            "Fleet提交失败后无法同时撤销许可与路线租约：" +
                            $"{commitReason}/" +
                            $"{rollbackFailure ?? "license-revoke-failed"}");
                    }
                    continue;
                }
                return new FixedLaneExemptionPendingBindingResult(
                    true,
                    robotId,
                    grant.Token,
                    null,
                    Array.AsReadOnly(route.ToArray()));
            }
            if (!_installer.TryRollbackUnstarted(
                    demand.TaskId,
                    robotId,
                    out string? rollbackReason))
            {
                throw new InvalidOperationException(
                    $"豁免许可被拒后无法回滚未启动路径：{rollbackReason}");
            }
        }
        return FixedLaneExemptionPendingBindingResult.Deferred(
            "no-executable-exemption-route");
    }
}
