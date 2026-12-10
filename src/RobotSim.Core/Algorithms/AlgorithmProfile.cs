using System.Security.Cryptography;
using System.Text;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Algorithms;

/// <summary>
/// 交通控制策略的稳定身份结构。
/// </summary>
public sealed record TrafficAlgorithmProfile
{
    public static TrafficAlgorithmProfile Default { get; } = new(
        nameof(TrafficController),
        nameof(SequentialTrafficScheduler));

    public TrafficAlgorithmProfile(string policyId)
        : this(
            policyId,
            nameof(SequentialTrafficScheduler))
    {
    }

    public TrafficAlgorithmProfile(
        string policyId,
        string schedulerPolicyId)
    {
        PolicyId = AlgorithmIdentity.Normalize(policyId, nameof(policyId));
        SchedulerPolicyId = AlgorithmIdentity.Normalize(
            schedulerPolicyId,
            nameof(schedulerPolicyId));
    }

    public string PolicyId { get; }

    public string SchedulerPolicyId { get; }
}

/// <summary>
/// 路径执行规划与路径准备前沿策略的稳定身份结构。
/// </summary>
public sealed record ExecutionAlgorithmProfile
{
    public static ExecutionAlgorithmProfile Default { get; } = new(
        nameof(DefaultPathExecutionPlanner),
        nameof(FirstAwaitingExecutionFrontierPolicy));

    public ExecutionAlgorithmProfile(string plannerId)
        : this(
            plannerId,
            nameof(FirstAwaitingExecutionFrontierPolicy))
    {
    }

    public ExecutionAlgorithmProfile(
        string plannerId,
        string frontierPolicyId)
    {
        PlannerId = AlgorithmIdentity.Normalize(plannerId, nameof(plannerId));
        FrontierPolicyId = AlgorithmIdentity.Normalize(
            frontierPolicyId,
            nameof(frontierPolicyId));
    }

    public string PlannerId { get; }

    public string FrontierPolicyId { get; }
}

/// <summary>
/// 死锁恢复策略的稳定身份结构。
/// </summary>
public sealed record DeadlockAlgorithmProfile
{
    public static DeadlockAlgorithmProfile Default { get; } = new(
        nameof(ConfiguredDeadlockVictimPolicy));

    public DeadlockAlgorithmProfile(string victimPolicyId)
    {
        VictimPolicyId = AlgorithmIdentity.Normalize(
            victimPolicyId,
            nameof(victimPolicyId));
    }

    public string VictimPolicyId { get; }
}

/// <summary>
/// TASK 五类策略的稳定身份结构。
/// 分配策略身份已用于场景装配创建实际策略；其余身份当前用于完整描述和恢复门禁。
/// </summary>
public sealed record TaskAlgorithmProfile
{
    public static TaskAlgorithmProfile Default { get; } = new(
        nameof(NearestIdleRobotAssignmentPolicy),
        nameof(DefaultTaskReturnPolicy),
        nameof(FifoTaskPriorityPolicy),
        nameof(NeverPreemptTaskPreemptionPolicy),
        nameof(PreserveTaskExecutionFailurePolicy));

    public TaskAlgorithmProfile(
        string assignmentPolicyId,
        string returnPolicyId,
        string priorityPolicyId,
        string preemptionPolicyId,
        string executionFailurePolicyId)
    {
        AssignmentPolicyId = AlgorithmIdentity.Normalize(
            assignmentPolicyId,
            nameof(assignmentPolicyId));
        ReturnPolicyId = AlgorithmIdentity.Normalize(
            returnPolicyId,
            nameof(returnPolicyId));
        PriorityPolicyId = AlgorithmIdentity.Normalize(
            priorityPolicyId,
            nameof(priorityPolicyId));
        PreemptionPolicyId = AlgorithmIdentity.Normalize(
            preemptionPolicyId,
            nameof(preemptionPolicyId));
        ExecutionFailurePolicyId = AlgorithmIdentity.Normalize(
            executionFailurePolicyId,
            nameof(executionFailurePolicyId));
    }

    public string AssignmentPolicyId { get; }

    public string ReturnPolicyId { get; }

    public string PriorityPolicyId { get; }

    public string PreemptionPolicyId { get; }

    public string ExecutionFailurePolicyId { get; }
}

/// <summary>
/// 一次仿真装配所使用的算法配置。ProfileId 是由全部组件稳定 ID 派生的
/// 组合身份，用于快照、实验记录、故障证据和运行恢复的一致性校验。
/// </summary>
public sealed record AlgorithmProfile
{
    public const string ProfileIdPrefix = "algorithm-profile-v1-";

    public AlgorithmProfile(string pathPlannerId)
        : this(
            pathPlannerId,
            TrafficAlgorithmProfile.Default,
            ExecutionAlgorithmProfile.Default,
            DeadlockAlgorithmProfile.Default,
            TaskAlgorithmProfile.Default)
    {
    }

    public AlgorithmProfile(
        string pathPlannerId,
        TrafficAlgorithmProfile traffic,
        ExecutionAlgorithmProfile execution,
        DeadlockAlgorithmProfile deadlock,
        TaskAlgorithmProfile task)
    {
        ArgumentNullException.ThrowIfNull(traffic);
        ArgumentNullException.ThrowIfNull(execution);
        ArgumentNullException.ThrowIfNull(deadlock);
        ArgumentNullException.ThrowIfNull(task);

        PathPlannerId = AlgorithmIdentity.Normalize(
            pathPlannerId,
            nameof(pathPlannerId));
        Traffic = traffic;
        Execution = execution;
        Deadlock = deadlock;
        Task = task;
        ProfileId = CreateProfileId(
            PathPlannerId,
            Traffic.PolicyId,
            Traffic.SchedulerPolicyId,
            Execution.PlannerId,
            Execution.FrontierPolicyId,
            Deadlock.VictimPolicyId,
            Task.AssignmentPolicyId,
            Task.ReturnPolicyId,
            Task.PriorityPolicyId,
            Task.PreemptionPolicyId,
            Task.ExecutionFailurePolicyId);
    }

    /// <summary>
    /// 当前生产默认 Profile。A* 是当前默认实现，不是 ADR-0002 已选定的最终算法。
    /// </summary>
    public static AlgorithmProfile Default { get; } = new(
        AlgorithmCatalog.AStarPathPlannerId);

    /// <summary>排序仿真应用当前采用的 TASK 策略组合。</summary>
    public static AlgorithmProfile SortingApplicationDefault { get; } =
        Default
            .WithTrafficSchedulerPolicyId(
                nameof(BottleneckAwareTrafficScheduler))
            .WithTaskAssignmentPolicyId(
                nameof(LeastAssignedTrafficAwareIdleRobotAssignmentPolicy))
            .WithTaskReturnPolicyId(
                nameof(NoReturnTaskReturnPolicy))
            .WithTaskExecutionFailurePolicyId(
                nameof(ReassignBeforePickupExecutionFailurePolicy));

    public string PathPlannerId { get; }

    public string ProfileId { get; }

    public TrafficAlgorithmProfile Traffic { get; }

    public ExecutionAlgorithmProfile Execution { get; }

    public DeadlockAlgorithmProfile Deadlock { get; }

    public TaskAlgorithmProfile Task { get; }

    public AlgorithmProfile WithPathPlannerId(string pathPlannerId) =>
        new(
            pathPlannerId,
            Traffic,
            Execution,
            Deadlock,
            Task);

    public AlgorithmProfile WithTrafficPolicyId(string policyId) =>
        new(
            PathPlannerId,
            new TrafficAlgorithmProfile(
                policyId,
                Traffic.SchedulerPolicyId),
            Execution,
            Deadlock,
            Task);

    public AlgorithmProfile WithTrafficSchedulerPolicyId(
        string schedulerPolicyId) =>
        new(
            PathPlannerId,
            new TrafficAlgorithmProfile(
                Traffic.PolicyId,
                schedulerPolicyId),
            Execution,
            Deadlock,
            Task);

    public AlgorithmProfile WithExecutionPlannerId(string plannerId) =>
        new(
            PathPlannerId,
            Traffic,
            new ExecutionAlgorithmProfile(
                plannerId,
                Execution.FrontierPolicyId),
            Deadlock,
            Task);

    public AlgorithmProfile WithExecutionPreparationFrontierPolicyId(
        string frontierPolicyId) =>
        new(
            PathPlannerId,
            Traffic,
            new ExecutionAlgorithmProfile(
                Execution.PlannerId,
                frontierPolicyId),
            Deadlock,
            Task);

    public AlgorithmProfile WithDeadlockVictimPolicyId(string victimPolicyId) =>
        new(
            PathPlannerId,
            Traffic,
            Execution,
            new DeadlockAlgorithmProfile(victimPolicyId),
            Task);

    public AlgorithmProfile WithTaskAssignmentPolicyId(
        string assignmentPolicyId) =>
        new(
            PathPlannerId,
            Traffic,
            Execution,
            Deadlock,
            new TaskAlgorithmProfile(
                assignmentPolicyId,
                Task.ReturnPolicyId,
                Task.PriorityPolicyId,
                Task.PreemptionPolicyId,
                Task.ExecutionFailurePolicyId));

    public AlgorithmProfile WithTaskReturnPolicyId(string returnPolicyId) =>
        new(
            PathPlannerId,
            Traffic,
            Execution,
            Deadlock,
            new TaskAlgorithmProfile(
                Task.AssignmentPolicyId,
                returnPolicyId,
                Task.PriorityPolicyId,
                Task.PreemptionPolicyId,
                Task.ExecutionFailurePolicyId));

    public AlgorithmProfile WithTaskExecutionFailurePolicyId(
        string executionFailurePolicyId) =>
        new(
            PathPlannerId,
            Traffic,
            Execution,
            Deadlock,
            new TaskAlgorithmProfile(
                Task.AssignmentPolicyId,
                Task.ReturnPolicyId,
                Task.PriorityPolicyId,
                Task.PreemptionPolicyId,
                executionFailurePolicyId));

    private static string CreateProfileId(
        params string[] componentIds)
    {
        string canonical = string.Join(
            '|',
            componentIds.Select(id => $"{id.Length}:{id}"));
        byte[] hash = SHA256.HashData(
            Encoding.UTF8.GetBytes(canonical));
        return ProfileIdPrefix +
            Convert.ToHexString(hash).ToLowerInvariant();
    }
}

/// <summary>可选目录中算法实现的成熟度声明。</summary>
public enum AlgorithmMaturity
{
    CurrentDefault = 1,
    ExperimentalCandidate = 2,
}

/// <summary>路径规划候选的成熟度。CurrentDefault 只表示当前运行默认。</summary>
public enum PathPlannerCandidateStatus
{
    CurrentDefault = 1,
    ExperimentalCandidate = 2,
}

/// <summary>路径规划实现登记项。</summary>
public sealed record PathPlannerRegistration
{
    public PathPlannerRegistration(
        string id,
        string displayName,
        PathPlannerCandidateStatus status,
        Func<IPathPlanner> create)
    {
        Id = AlgorithmIdentity.Normalize(id, nameof(id));
        DisplayName = AlgorithmIdentity.Normalize(
            displayName,
            nameof(displayName));
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "未定义的路径规划候选状态。");
        }

        Status = status;
        Create = create ?? throw new ArgumentNullException(nameof(create));
    }

    public string Id { get; }

    public string DisplayName { get; }

    public PathPlannerCandidateStatus Status { get; }

    public Func<IPathPlanner> Create { get; }
}

/// <summary>
/// 最小算法目录。当前登记 A* 与 Dijkstra；目录构造时拒绝 null、空白和重复 ID。
/// </summary>
public sealed class AlgorithmCatalog
{
    public const string AStarPathPlannerId = "AStar";
    public const string DijkstraPathPlannerId = "Dijkstra";

    private readonly IReadOnlyDictionary<string, PathPlannerRegistration>
        _pathPlannersById;

    public static AlgorithmCatalog Default { get; } = new(new[]
    {
        new PathPlannerRegistration(
            AStarPathPlannerId,
            "A*（当前默认）",
            PathPlannerCandidateStatus.CurrentDefault,
            () => new AStarPathPlanner()),
        new PathPlannerRegistration(
            DijkstraPathPlannerId,
            "Dijkstra（实验候选）",
            PathPlannerCandidateStatus.ExperimentalCandidate,
            () => new DijkstraPathPlanner()),
    });

    public AlgorithmCatalog(
        IEnumerable<PathPlannerRegistration> pathPlanners)
        : this(
            pathPlanners,
            TrafficAlgorithmFactory.Default,
            DeadlockAlgorithmFactory.Default,
            ExecutionAlgorithmFactory.Default,
            ExecutionPreparationFrontierAlgorithmFactory.Default,
            TrafficSchedulerAlgorithmFactory.Default)
    {
    }

    public AlgorithmCatalog(
        IEnumerable<PathPlannerRegistration> pathPlanners,
        TrafficAlgorithmFactory trafficPolicies,
        DeadlockAlgorithmFactory deadlockPolicies,
        ExecutionAlgorithmFactory executionPlanners,
        ExecutionPreparationFrontierAlgorithmFactory preparationFrontiers,
        TrafficSchedulerAlgorithmFactory? trafficSchedulers = null)
    {
        ArgumentNullException.ThrowIfNull(pathPlanners);
        ArgumentNullException.ThrowIfNull(trafficPolicies);
        ArgumentNullException.ThrowIfNull(deadlockPolicies);
        ArgumentNullException.ThrowIfNull(executionPlanners);
        ArgumentNullException.ThrowIfNull(preparationFrontiers);

        PathPlannerRegistration[] registrations = pathPlanners.ToArray();
        if (registrations.Length == 0)
        {
            throw new ArgumentException(
                "算法目录至少需要登记一个路径规划实现。",
                nameof(pathPlanners));
        }

        if (registrations.Any(registration => registration is null))
        {
            throw new ArgumentException(
                "算法目录不能包含 null 登记项。",
                nameof(pathPlanners));
        }

        PathPlannerRegistration? duplicate = registrations
            .GroupBy(registration => registration.Id, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1)
            ?.First();
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"算法目录包含重复 ID：{duplicate.Id}。",
                nameof(pathPlanners));
        }

        PathPlannerRegistration[] defaults = registrations
            .Where(registration =>
                registration.Status ==
                PathPlannerCandidateStatus.CurrentDefault)
            .ToArray();
        if (defaults.Length != 1)
        {
            throw new ArgumentException(
                "算法目录必须恰好包含一个当前默认路径规划实现。",
                nameof(pathPlanners));
        }

        PathPlanners = Array.AsReadOnly(
            registrations
                .OrderBy(registration =>
                    registration.Status ==
                    PathPlannerCandidateStatus.CurrentDefault
                        ? 0
                        : 1)
                .ThenBy(
                    registration => registration.Id,
                    StringComparer.Ordinal)
                .ToArray());
        _pathPlannersById = PathPlanners.ToDictionary(
            registration => registration.Id,
            StringComparer.Ordinal);
        DefaultPathPlannerId = defaults[0].Id;
        TrafficPolicies = trafficPolicies;
        DeadlockPolicies = deadlockPolicies;
        ExecutionPlanners = executionPlanners;
        PreparationFrontiers = preparationFrontiers;
        TrafficSchedulers =
            trafficSchedulers ?? TrafficSchedulerAlgorithmFactory.Default;
    }

    public IReadOnlyList<PathPlannerRegistration> PathPlanners { get; }

    public string DefaultPathPlannerId { get; }

    public TrafficAlgorithmFactory TrafficPolicies { get; }

    public TrafficSchedulerAlgorithmFactory TrafficSchedulers { get; }

    public DeadlockAlgorithmFactory DeadlockPolicies { get; }

    public ExecutionAlgorithmFactory ExecutionPlanners { get; }

    public ExecutionPreparationFrontierAlgorithmFactory PreparationFrontiers
    {
        get;
    }

    public PathPlannerRegistration GetPathPlanner(string? id)
    {
        string stableId = AlgorithmIdentity.Normalize(
            id,
            nameof(id));
        return _pathPlannersById.TryGetValue(
            stableId,
            out PathPlannerRegistration? registration)
            ? registration
            : throw new ArgumentException(
                $"未知的路径规划算法 ID：{stableId}。",
                nameof(id));
    }

    public IPathPlanner CreatePathPlanner(string? id)
    {
        PathPlannerRegistration registration = GetPathPlanner(id);
        IPathPlanner planner = registration.Create()
            ?? throw new InvalidOperationException(
                $"路径规划算法 {registration.Id} 的工厂返回 null。");
        string actualId = AlgorithmIdentity.Normalize(
            planner.AlgorithmId,
            nameof(registration));
        if (!string.Equals(
                actualId,
                registration.Id,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"路径规划算法 {registration.Id} 创建后的稳定 ID 为 " +
                $"{actualId}，与目录登记不一致。");
        }

        return planner;
    }

    public IPathPlanner CreatePathPlanner(AlgorithmProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return CreatePathPlanner(profile.PathPlannerId);
    }

    public ITrafficPolicy CreateTrafficPolicy(
        TrafficAlgorithmProfile? profile,
        IntersectionMap intersections) =>
        TrafficPolicies.Create(profile, intersections);

    public ITrafficScheduler CreateTrafficScheduler(
        TrafficAlgorithmProfile? profile) =>
        TrafficSchedulers.Create(profile);

    public IDeadlockVictimPolicy CreateDeadlockVictimPolicy(
        DeadlockAlgorithmProfile? profile) =>
        DeadlockPolicies.Create(profile);

    public IPathExecutionPlanner CreateExecutionPlanner(
        ExecutionAlgorithmProfile? profile) =>
        ExecutionPlanners.Create(profile);

    public IExecutionPreparationFrontierPolicy
        CreateExecutionPreparationFrontierPolicy(
            ExecutionAlgorithmProfile? profile) =>
        PreparationFrontiers.Create(profile);
}

internal static class AlgorithmIdentity
{
    public static string Normalize(string? value, string parameterName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(value, parameterName);
        if (value.Length > PolicyIdentityText.MaxPolicyIdLength ||
            value.Any(char.IsControl) ||
            !string.Equals(
                value,
                value.Trim(),
                StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"算法标识必须非空、不超过 " +
                $"{PolicyIdentityText.MaxPolicyIdLength} 个字符、不含控制字符，" +
                "且不得包含首尾空白。",
                parameterName);
        }

        return value;
    }
}
