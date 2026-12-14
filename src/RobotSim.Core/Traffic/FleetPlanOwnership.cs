using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

public enum FleetPathInstallSource
{
    Scheduler = 1,
    PreparedPath = 2,
    AutomaticPlanning = 3,
    EventReplan = 4,
    BatchPlanning = 5,
}

/// <summary>调度器要求 Fleet 对跨拍计划内容执行全局所有权门禁。</summary>
public interface IFleetPlanContentOwnershipPolicy
{
    bool RequiresDisjointActivePaths => true;
}

/// <summary>调度器对车队计划内容提供额外的领域约束。</summary>
public interface IFleetPlanContentConstraintPolicy
{
    FleetPlanContentValidation Validate(
        FleetPlanContentSnapshot candidate);
}

public sealed record FleetPathInstallGrant(
    string PlanId,
    long PlanRevision,
    string RobotId,
    FleetPathInstallSource Source,
    IReadOnlyList<GridPosition> Cells);

public sealed record FleetPlanRobotContent(
    string RobotId,
    FleetPathInstallSource Source,
    IReadOnlyList<GridPosition> Cells,
    string? WaitForRobotId = null);

public sealed record FleetPlanContentSnapshot(
    string PlanId,
    long PlanRevision,
    long TrafficRevision,
    long Tick,
    IReadOnlyList<FleetPlanRobotContent> Robots);

/// <summary>
/// 车队活动路径安装的唯一计划版本授权器。
/// </summary>
/// <remarks>
/// 调度拍开始时建立新的计划版本；所有路径成功安装必须携带当前交通版本并取得授权。
/// 该切片先统一入口和拒绝过期版本，尚未实现跨拍计划内容一致性校验。
/// </remarks>
public sealed class FleetPlanOwnership
{
    private readonly Dictionary<string, FleetPathInstallGrant> _grants =
        new(StringComparer.Ordinal);
    private readonly Dictionary<string, FleetPlanRobotContent> _paths =
        new(StringComparer.Ordinal);
    private FleetPlanContentSnapshot? _committedSnapshot;
    private string? _planId;
    private long _planRevision;
    private long _trafficRevision = -1;
    private long _planTick = -1;
    private readonly bool _requiresDisjointActivePaths;

    public FleetPlanOwnership(
        bool requiresDisjointActivePaths = true)
    {
        _requiresDisjointActivePaths =
            requiresDisjointActivePaths;
    }

    public long PlanRevision => _planRevision;

    public string? PlanId => _planId;

    public FleetPlanContentSnapshot? CommittedSnapshot =>
        _committedSnapshot;

    public bool RequiresDisjointActivePaths =>
        _requiresDisjointActivePaths;

    public void BeginScheduling(
        string planId,
        long trafficRevision,
        long tick)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(planId);
        if (trafficRevision < 0 || tick < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(tick),
                "计划交通版本和 tick 必须非负。");
        }
        long nextRevision =
            (_committedSnapshot?.PlanRevision ?? 0) + 1;
        if (nextRevision <= 0)
        {
            throw new InvalidOperationException(
                "车队计划版本已达到可表示上限。");
        }

        _planId = planId;
        _planRevision = nextRevision;
        _trafficRevision = trafficRevision;
        _planTick = tick;
        _grants.Clear();
        _paths.Clear();
    }

    public bool TryAuthorizeInstall(
        string robotId,
        FleetPathInstallSource source,
        long trafficRevision,
        IReadOnlyList<GridPosition> cells,
        out FleetPathInstallGrant? grant)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        ArgumentNullException.ThrowIfNull(cells);
        if (!Enum.IsDefined(source))
        {
            throw new ArgumentOutOfRangeException(
                nameof(source),
                "未定义的路径安装来源。");
        }

        grant = null;
        if (_planId is null
            || trafficRevision < _trafficRevision
            || trafficRevision < 0)
        {
            return false;
        }

        grant = new FleetPathInstallGrant(
            _planId,
            _planRevision,
            robotId,
            source,
            Array.AsReadOnly(cells.ToArray()));
        _grants[robotId] = grant;
        _paths[robotId] = new FleetPlanRobotContent(
            robotId,
            source,
            grant.Cells);
        return true;
    }

    public FleetPathInstallGrant? GetGrant(string robotId) =>
        _grants.TryGetValue(robotId, out FleetPathInstallGrant? grant)
            ? grant
            : null;

    public void ClearRobot(string robotId)
    {
        _grants.Remove(robotId);
        _paths.Remove(robotId);
    }

    public FleetPlanContentSnapshot? CaptureSnapshot()
    {
        if (_planId is null)
        {
            return null;
        }

        return new FleetPlanContentSnapshot(
            _planId,
            _planRevision,
            _trafficRevision,
            _planTick,
            Array.AsReadOnly(_paths.Values
                .OrderBy(path => path.RobotId, StringComparer.Ordinal)
                .ToArray()));
    }

    public void CommitCurrentSnapshot()
    {
        _committedSnapshot = CaptureSnapshot();
    }

    public bool TryReplaceSnapshot(
        FleetPlanContentSnapshot next,
        IReadOnlyCollection<string> exitedRobotIds,
        out FleetPlanContentValidation validation)
    {
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(exitedRobotIds);
        if (_committedSnapshot is null)
        {
            validation = new FleetPlanContentValidation(
                Array.Empty<FleetPlanContentIssue>());
        }
        else
        {
            validation = FleetPlanContentGate.Validate(
                _committedSnapshot,
                next,
                exitedRobotIds,
                _requiresDisjointActivePaths);
            if (!validation.IsValid)
            {
                return false;
            }
        }

        _planId = next.PlanId;
        _planRevision = next.PlanRevision;
        _trafficRevision = next.TrafficRevision;
        _planTick = next.Tick;
        _grants.Clear();
        _paths.Clear();
        foreach (FleetPlanRobotContent robot in next.Robots)
        {
            _paths[robot.RobotId] = robot;
            _grants[robot.RobotId] = new FleetPathInstallGrant(
                next.PlanId,
                next.PlanRevision,
                robot.RobotId,
                robot.Source,
                robot.Cells);
        }

        _committedSnapshot = next;
        return true;
    }

    public void Reset()
    {
        _grants.Clear();
        _paths.Clear();
        _committedSnapshot = null;
        _planId = null;
        _planRevision = 0;
        _trafficRevision = -1;
        _planTick = -1;
    }

    public long PlanTick => _planTick;
}
