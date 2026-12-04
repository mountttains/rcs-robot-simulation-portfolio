using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Dispatch;

/// <summary>应用命令被拒绝的稳定分类。</summary>
public enum SortingCommandFailure
{
    None,
    MissingStations,
    TaskNotFound,
    TaskTerminal,
    InvalidParameter,
    Rejected,
}

/// <summary>应用命令的受理结果。</summary>
public readonly record struct SortingCommandResult
{
    private const int MaxReasonCharacters = 4_096;

    public SortingCommandResult(
        bool isAccepted,
        SortingCommandFailure failure,
        string? reason)
    {
        if (!Enum.IsDefined(failure) ||
            isAccepted &&
                (failure != SortingCommandFailure.None ||
                 reason is not null) ||
            !isAccepted &&
                (failure == SortingCommandFailure.None ||
                 string.IsNullOrWhiteSpace(reason)) ||
            reason is { } text &&
                (text.Length > MaxReasonCharacters ||
                 text.Any(char.IsControl)))
        {
            throw new ArgumentException(
                "任务命令结果必须具有一致的受理状态、失败分类和原因。",
                nameof(reason));
        }

        IsAccepted = isAccepted;
        Failure = failure;
        Reason = reason;
    }

    public bool IsAccepted { get; }

    public SortingCommandFailure Failure { get; }

    public string? Reason { get; }

    public static SortingCommandResult Accepted { get; } =
        new(true, SortingCommandFailure.None, null);

    public static SortingCommandResult Reject(
        SortingCommandFailure failure,
        string reason) =>
        new(false, failure, reason);
}

/// <summary>
/// 分拣场景的任务与参数应用命令服务。
/// </summary>
/// <remarks>当前由场景所有者线程调用，不提供跨线程同步。</remarks>
public sealed class SortingCommandService
{
    private readonly FleetSimulation _fleet;
    private readonly StationMap _stations;
    private readonly SortingDispatcher _dispatcher;
    private long _issueSequence;

    public SortingCommandService(
        FleetSimulation fleet,
        StationMap stations,
        SortingDispatcher dispatcher)
    {
        ArgumentNullException.ThrowIfNull(fleet);
        ArgumentNullException.ThrowIfNull(stations);
        ArgumentNullException.ThrowIfNull(dispatcher);

        _fleet = fleet;
        _stations = stations;
        _dispatcher = dispatcher;
    }

    /// <summary>创建下一张分拣任务；站点缺失时返回稳定拒绝。</summary>
    public SortingCommandResult TryIssueTask(
        double nowSeconds,
        out string? taskId)
    {
        taskId = null;
        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.InvalidParameter,
                $"任务创建时刻必须是非负有限数，当前值为 {nowSeconds}。");
        }

        IReadOnlyList<Station> pickups = _stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops = _stations.GetByKind(StationKind.Drop);
        if (pickups.Count == 0 || drops.Count == 0)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.MissingStations,
                "场地没有可用的上料站或格口。");
        }

        if (_issueSequence == long.MaxValue)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.Rejected,
                "任务创建站点轮换序号已达到可表示上限。");
        }

        long sequence = _issueSequence;
        int pickupIndex = (int)(sequence % pickups.Count);
        int dropIndex = (int)(sequence % drops.Count);
        dropIndex = dropIndex == drops.Count - 1
            ? 0
            : dropIndex + 1;
        Station pickup = pickups[pickupIndex];
        Station drop = drops[dropIndex];
        try
        {
            taskId = _dispatcher.CreateTask(
                pickup.Id,
                drop.Id,
                nowSeconds).TaskId;
            _issueSequence = sequence + 1;
            return SortingCommandResult.Accepted;
        }
        catch (Exception ex) when (
            ex is ArgumentException or InvalidOperationException)
        {
            taskId = null;
            return SortingCommandResult.Reject(
                SortingCommandFailure.Rejected,
                $"任务创建失败：{ex.Message}");
        }
    }

    /// <summary>取消未终结任务；不存在与已终态分别返回稳定原因。</summary>
    public SortingCommandResult TryCancelTask(
        string taskId,
        double nowSeconds,
        IReadOnlyList<AgvSnapshot>? snapshots = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(taskId);
        if (!double.IsFinite(nowSeconds) || nowSeconds < 0.0)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.InvalidParameter,
                $"取消时刻必须是非负有限数，当前值为 {nowSeconds}。");
        }

        SortingTask? task = _dispatcher.Tasks.FirstOrDefault(
            candidate => string.Equals(candidate.TaskId, taskId, StringComparison.Ordinal));
        if (task is null)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.TaskNotFound,
                $"任务 {taskId} 不存在。");
        }

        if (task.IsTerminal)
        {
            return SortingCommandResult.Reject(
                SortingCommandFailure.TaskTerminal,
                $"任务 {taskId} 已处于终态，不能取消。");
        }

        return _dispatcher.CancelTask(taskId, nowSeconds, snapshots)
            ? SortingCommandResult.Accepted
            : SortingCommandResult.Reject(
                SortingCommandFailure.Rejected,
                $"任务 {taskId} 当前不允许取消。");
    }

    /// <summary>修改全部机器人的速度与加速度上限。</summary>
    public SortingCommandResult TryConfigureMotion(
        double maxSpeedMps,
        double accelerationMps2)
    {
        SortingCommandResult validation = ValidateMotion(
            maxSpeedMps,
            accelerationMps2,
            angularSpeedDegPerSec: null);
        if (!validation.IsAccepted)
        {
            return validation;
        }

        foreach (AgvRobot robot in _fleet.Robots)
        {
            robot.ReconfigureMotion(maxSpeedMps, accelerationMps2);
        }

        return SortingCommandResult.Accepted;
    }

    /// <summary>修改全部机器人的角速度。</summary>
    public SortingCommandResult TryConfigureRotation(double angularSpeedDegPerSec)
    {
        SortingCommandResult validation = ValidateMotion(
            maxSpeedMps: null,
            accelerationMps2: null,
            angularSpeedDegPerSec);
        if (!validation.IsAccepted)
        {
            return validation;
        }

        foreach (AgvRobot robot in _fleet.Robots)
        {
            robot.ReconfigureRotation(angularSpeedDegPerSec);
        }

        return SortingCommandResult.Accepted;
    }

    /// <summary>一次校验并应用速度、加速度与角速度，避免部分成功。</summary>
    public SortingCommandResult TryConfigureMotion(
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        SortingCommandResult validation = ValidateMotion(
            maxSpeedMps,
            accelerationMps2,
            angularSpeedDegPerSec);
        if (!validation.IsAccepted)
        {
            return validation;
        }

        foreach (AgvRobot robot in _fleet.Robots)
        {
            robot.ReconfigureMotion(maxSpeedMps, accelerationMps2);
            robot.ReconfigureRotation(angularSpeedDegPerSec);
        }

        return SortingCommandResult.Accepted;
    }

    private static SortingCommandResult ValidateMotion(
        double? maxSpeedMps,
        double? accelerationMps2,
        double? angularSpeedDegPerSec)
    {
        if (maxSpeedMps is { } speed &&
            (!double.IsFinite(speed) || speed <= 0.0))
        {
            return InvalidPositiveParameter(nameof(maxSpeedMps), speed);
        }

        if (accelerationMps2 is { } acceleration &&
            (!double.IsFinite(acceleration) || acceleration <= 0.0))
        {
            return InvalidPositiveParameter(nameof(accelerationMps2), acceleration);
        }

        if (angularSpeedDegPerSec is { } angular &&
            (!double.IsFinite(angular) || angular <= 0.0))
        {
            return InvalidPositiveParameter(
                nameof(angularSpeedDegPerSec),
                angular);
        }

        return SortingCommandResult.Accepted;
    }

    private static SortingCommandResult InvalidPositiveParameter(
        string parameterName,
        double value) =>
        SortingCommandResult.Reject(
            SortingCommandFailure.InvalidParameter,
            $"{parameterName} 必须是有限正数，当前值为 {value}。");
}
