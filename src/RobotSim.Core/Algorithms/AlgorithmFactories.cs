using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Algorithms;

/// <summary>带稳定 ID 与成熟度声明的可选算法登记项。</summary>
public sealed record AlgorithmRegistration<T>
    where T : class
{
    public AlgorithmRegistration(
        string id,
        string displayName,
        AlgorithmMaturity maturity,
        Func<T> create)
    {
        Id = AlgorithmIdentity.Normalize(id, nameof(id));
        DisplayName = AlgorithmIdentity.Normalize(
            displayName,
            nameof(displayName));
        if (!Enum.IsDefined(maturity))
        {
            throw new ArgumentOutOfRangeException(
                nameof(maturity),
                maturity,
                "未定义的算法成熟度。");
        }

        Maturity = maturity;
        Create = create ?? throw new ArgumentNullException(nameof(create));
    }

    public string Id { get; }

    public string DisplayName { get; }

    public AlgorithmMaturity Maturity { get; }

    public Func<T> Create { get; }
}

/// <summary>交通策略需要场地路口信息，因此使用专用登记项。</summary>
public sealed record TrafficPolicyAlgorithmRegistration
{
    public TrafficPolicyAlgorithmRegistration(
        string id,
        string displayName,
        AlgorithmMaturity maturity,
        Func<IntersectionMap, ITrafficPolicy> create)
    {
        Id = AlgorithmIdentity.Normalize(id, nameof(id));
        DisplayName = AlgorithmIdentity.Normalize(
            displayName,
            nameof(displayName));
        if (!Enum.IsDefined(maturity))
        {
            throw new ArgumentOutOfRangeException(
                nameof(maturity),
                maturity,
                "未定义的算法成熟度。");
        }

        Maturity = maturity;
        Create = create ?? throw new ArgumentNullException(nameof(create));
    }

    public string Id { get; }

    public string DisplayName { get; }

    public AlgorithmMaturity Maturity { get; }

    public Func<IntersectionMap, ITrafficPolicy> Create { get; }
}

/// <summary>交通策略类别工厂；只登记具备稳定身份的实现。</summary>
public sealed class TrafficAlgorithmFactory
{
    public const string ControllerPolicyId = nameof(TrafficController);

    private readonly IReadOnlyDictionary<
        string,
        TrafficPolicyAlgorithmRegistration> _byId;

    public static TrafficAlgorithmFactory Default { get; } = new(new[]
    {
        new TrafficPolicyAlgorithmRegistration(
            ControllerPolicyId,
            "整段预约 TrafficController（当前默认）",
            AlgorithmMaturity.CurrentDefault,
            intersections => new TrafficController(intersections)),
    });

    public TrafficAlgorithmFactory(
        IEnumerable<TrafficPolicyAlgorithmRegistration> registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        TrafficPolicyAlgorithmRegistration[] ordered =
            AlgorithmFactoryValidation.OrderAndValidate(
                registrations,
                nameof(registrations),
                registration => registration.Id,
                registration => registration.Maturity);
        Registrations = Array.AsReadOnly(ordered);
        _byId = ordered.ToDictionary(
            registration => registration.Id,
            StringComparer.Ordinal);
        DefaultPolicyId = AlgorithmFactoryValidation
            .GetSingleDefault(
                ordered,
                registration => registration.Maturity,
                nameof(registrations))
            .Id;
    }

    public IReadOnlyList<TrafficPolicyAlgorithmRegistration> Registrations
    {
        get;
    }

    public string DefaultPolicyId { get; }

    public TrafficPolicyAlgorithmRegistration Get(string? id)
    {
        string stableId = AlgorithmIdentity.Normalize(id, nameof(id));
        return _byId.TryGetValue(
            stableId,
            out TrafficPolicyAlgorithmRegistration? registration)
            ? registration
            : throw new ArgumentException(
                $"未知的交通策略 ID：{stableId}。",
                nameof(id));
    }

    public ITrafficPolicy Create(
        string? id,
        IntersectionMap intersections)
    {
        ArgumentNullException.ThrowIfNull(intersections);
        TrafficPolicyAlgorithmRegistration registration = Get(id);
        ITrafficPolicy policy = registration.Create(intersections)
            ?? throw new InvalidOperationException(
                $"交通策略 {registration.Id} 的工厂返回 null。");
        AlgorithmFactoryValidation.ValidateCreatedIdentity(
            registration.Id,
            TrafficPolicyIdentity.Describe(policy),
            "交通策略");
        return policy;
    }

    public ITrafficPolicy Create(
        TrafficAlgorithmProfile? profile,
        IntersectionMap intersections)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Create(profile.PolicyId, intersections);
    }
}

/// <summary>全局交通调度策略类别工厂。</summary>
public sealed class TrafficSchedulerAlgorithmFactory
{
    public const string BottleneckAwarePolicyId =
        nameof(BottleneckAwareTrafficScheduler);
    public const string SequentialPolicyId =
        nameof(SequentialTrafficScheduler);
    public const string PriorityOrderPolicyId =
        nameof(PriorityOrderTrafficScheduler);
    public const string LoadBalancedPolicyId =
        nameof(LoadBalancedTrafficScheduler);
    public const string TemporalWindowPolicyId =
        nameof(TemporalWindowTrafficScheduler);
    public const string JointRouteSelectionPolicyId =
        nameof(JointRouteSelectionTrafficScheduler);
    public const string AcyclicPolicyId =
        nameof(AcyclicTrafficScheduler);
    public const string PersistentTimeWindowLeasePolicyId =
        nameof(PersistentTimeWindowTrafficScheduler);

    private readonly IReadOnlyDictionary<
        string,
        AlgorithmRegistration<ITrafficScheduler>> _byId;

    public static TrafficSchedulerAlgorithmFactory Default { get; } = new(new[]
    {
        new AlgorithmRegistration<ITrafficScheduler>(
            SequentialPolicyId,
            "逐车顺序全局调度（对照基线）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new SequentialTrafficScheduler()),
        new AlgorithmRegistration<ITrafficScheduler>(
            AcyclicPolicyId,
            "等待图无环联合交通规划（当前默认）",
            AlgorithmMaturity.CurrentDefault,
            () => new AcyclicTrafficScheduler(int.MaxValue)),
        new AlgorithmRegistration<ITrafficScheduler>(
            PersistentTimeWindowLeasePolicyId,
            "跨拍时间窗租约准入（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new PersistentTimeWindowTrafficScheduler(
                new AcyclicTrafficScheduler(int.MaxValue),
                TimeWindowLeaseOptions.Recommended)),
        new AlgorithmRegistration<ITrafficScheduler>(
            LoadBalancedPolicyId,
            "阻塞后全局负载均衡选路（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new LoadBalancedTrafficScheduler()),
        new AlgorithmRegistration<ITrafficScheduler>(
            BottleneckAwarePolicyId,
            "冲突组全局调度（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new BottleneckAwareTrafficScheduler()),
        new AlgorithmRegistration<ITrafficScheduler>(
            PriorityOrderPolicyId,
            "全局优先级排序（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new PriorityOrderTrafficScheduler()),
        new AlgorithmRegistration<ITrafficScheduler>(
            TemporalWindowPolicyId,
            "局部短时窗交通准入（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new TemporalWindowTrafficScheduler()),
        new AlgorithmRegistration<ITrafficScheduler>(
            JointRouteSelectionPolicyId,
            "短时窗联合路线选择（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new JointRouteSelectionTrafficScheduler()),
    });

    public TrafficSchedulerAlgorithmFactory(
        IEnumerable<AlgorithmRegistration<ITrafficScheduler>>
            registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        AlgorithmRegistration<ITrafficScheduler>[] ordered =
            AlgorithmFactoryValidation.OrderAndValidate(
                registrations,
                nameof(registrations),
                registration => registration.Id,
                registration => registration.Maturity);
        Registrations = Array.AsReadOnly(ordered);
        _byId = ordered.ToDictionary(
            registration => registration.Id,
            StringComparer.Ordinal);
        DefaultPolicyId = AlgorithmFactoryValidation
            .GetSingleDefault(
                ordered,
                registration => registration.Maturity,
                nameof(registrations))
            .Id;
    }

    public IReadOnlyList<AlgorithmRegistration<ITrafficScheduler>>
        Registrations
    {
        get;
    }

    public string DefaultPolicyId { get; }

    public AlgorithmRegistration<ITrafficScheduler> Get(string? id)
    {
        string stableId = AlgorithmIdentity.Normalize(id, nameof(id));
        return _byId.TryGetValue(
            stableId,
            out AlgorithmRegistration<ITrafficScheduler>? registration)
            ? registration
            : throw new ArgumentException(
                $"未知的全局交通调度策略 ID：{stableId}。",
                nameof(id));
    }

    public ITrafficScheduler Create(string? id)
    {
        AlgorithmRegistration<ITrafficScheduler> registration = Get(id);
        ITrafficScheduler scheduler = registration.Create()
            ?? throw new InvalidOperationException(
                $"全局交通调度策略 {registration.Id} 的工厂返回 null。");
        AlgorithmFactoryValidation.ValidateCreatedIdentity(
            registration.Id,
            PolicyIdentityText.Describe(scheduler),
            "全局交通调度策略");
        return scheduler;
    }

    public ITrafficScheduler Create(TrafficAlgorithmProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Create(profile.SchedulerPolicyId);
    }
}

/// <summary>死锁受害者策略类别工厂。</summary>
public sealed class DeadlockAlgorithmFactory
{
    public const string ConfiguredPolicyId =
        nameof(ConfiguredDeadlockVictimPolicy);

    private readonly IReadOnlyDictionary<
        string,
        AlgorithmRegistration<IDeadlockVictimPolicy>> _byId;

    public static DeadlockAlgorithmFactory Default { get; } = new(new[]
    {
        new AlgorithmRegistration<IDeadlockVictimPolicy>(
            ConfiguredPolicyId,
            "配置化受害者规则（当前默认）",
            AlgorithmMaturity.CurrentDefault,
            () => new ConfiguredDeadlockVictimPolicy()),
    });

    public DeadlockAlgorithmFactory(
        IEnumerable<AlgorithmRegistration<IDeadlockVictimPolicy>>
            registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        AlgorithmRegistration<IDeadlockVictimPolicy>[] ordered =
            AlgorithmFactoryValidation.OrderAndValidate(
                registrations,
                nameof(registrations),
                registration => registration.Id,
                registration => registration.Maturity);
        Registrations = Array.AsReadOnly(ordered);
        _byId = ordered.ToDictionary(
            registration => registration.Id,
            StringComparer.Ordinal);
        DefaultPolicyId = AlgorithmFactoryValidation
            .GetSingleDefault(
                ordered,
                registration => registration.Maturity,
                nameof(registrations))
            .Id;
    }

    public IReadOnlyList<
        AlgorithmRegistration<IDeadlockVictimPolicy>> Registrations
    {
        get;
    }

    public string DefaultPolicyId { get; }

    public AlgorithmRegistration<IDeadlockVictimPolicy> Get(string? id)
    {
        string stableId = AlgorithmIdentity.Normalize(id, nameof(id));
        return _byId.TryGetValue(
            stableId,
            out AlgorithmRegistration<IDeadlockVictimPolicy>? registration)
            ? registration
            : throw new ArgumentException(
                $"未知的死锁受害者策略 ID：{stableId}。",
                nameof(id));
    }

    public IDeadlockVictimPolicy Create(string? id)
    {
        AlgorithmRegistration<IDeadlockVictimPolicy> registration = Get(id);
        IDeadlockVictimPolicy policy = registration.Create()
            ?? throw new InvalidOperationException(
                $"死锁受害者策略 {registration.Id} 的工厂返回 null。");
        AlgorithmFactoryValidation.ValidateCreatedIdentity(
            registration.Id,
            PolicyIdentityText.Describe(policy),
            "死锁受害者策略");
        return policy;
    }

    public IDeadlockVictimPolicy Create(DeadlockAlgorithmProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Create(profile.VictimPolicyId);
    }
}

/// <summary>路径执行规划策略类别工厂。</summary>
public sealed class ExecutionAlgorithmFactory
{
    public const string DefaultPathExecutionPlannerId =
        nameof(DefaultPathExecutionPlanner);

    private readonly IReadOnlyDictionary<
        string,
        AlgorithmRegistration<IPathExecutionPlanner>> _byId;

    public static ExecutionAlgorithmFactory Default { get; } = new(new[]
    {
        new AlgorithmRegistration<IPathExecutionPlanner>(
            DefaultPathExecutionPlannerId,
            "同向段执行规划（当前默认）",
            AlgorithmMaturity.CurrentDefault,
            () => new DefaultPathExecutionPlanner()),
    });

    public ExecutionAlgorithmFactory(
        IEnumerable<AlgorithmRegistration<IPathExecutionPlanner>>
            registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        AlgorithmRegistration<IPathExecutionPlanner>[] ordered =
            AlgorithmFactoryValidation.OrderAndValidate(
                registrations,
                nameof(registrations),
                registration => registration.Id,
                registration => registration.Maturity);
        Registrations = Array.AsReadOnly(ordered);
        _byId = ordered.ToDictionary(
            registration => registration.Id,
            StringComparer.Ordinal);
        DefaultPlannerId = AlgorithmFactoryValidation
            .GetSingleDefault(
                ordered,
                registration => registration.Maturity,
                nameof(registrations))
            .Id;
    }

    public IReadOnlyList<
        AlgorithmRegistration<IPathExecutionPlanner>> Registrations
    {
        get;
    }

    public string DefaultPlannerId { get; }

    public AlgorithmRegistration<IPathExecutionPlanner> Get(string? id)
    {
        string stableId = AlgorithmIdentity.Normalize(id, nameof(id));
        return _byId.TryGetValue(
            stableId,
            out AlgorithmRegistration<IPathExecutionPlanner>? registration)
            ? registration
            : throw new ArgumentException(
                $"未知的路径执行规划策略 ID：{stableId}。",
                nameof(id));
    }

    public IPathExecutionPlanner Create(string? id)
    {
        AlgorithmRegistration<IPathExecutionPlanner> registration = Get(id);
        IPathExecutionPlanner planner = registration.Create()
            ?? throw new InvalidOperationException(
                $"路径执行规划策略 {registration.Id} 的工厂返回 null。");
        AlgorithmFactoryValidation.ValidateCreatedIdentity(
            registration.Id,
            PolicyIdentityText.Describe(planner),
            "路径执行规划策略");
        return planner;
    }

    public IPathExecutionPlanner Create(ExecutionAlgorithmProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Create(profile.PlannerId);
    }
}

/// <summary>路径准备前沿策略类别工厂。</summary>
public sealed class ExecutionPreparationFrontierAlgorithmFactory
{
    public const string FirstAwaitingPolicyId =
        nameof(FirstAwaitingExecutionFrontierPolicy);
    public const string LongestWaitingPolicyId =
        nameof(LongestWaitingExecutionFrontierPolicy);
    public const string HighestTaskPriorityPolicyId =
        nameof(HighestTaskPriorityExecutionFrontierPolicy);

    private readonly IReadOnlyDictionary<
        string,
        AlgorithmRegistration<IExecutionPreparationFrontierPolicy>> _byId;

    public static ExecutionPreparationFrontierAlgorithmFactory Default
    {
        get;
    } = new(new[]
    {
        new AlgorithmRegistration<IExecutionPreparationFrontierPolicy>(
            FirstAwaitingPolicyId,
            "固定第一调度位（当前默认）",
            AlgorithmMaturity.CurrentDefault,
            () => new FirstAwaitingExecutionFrontierPolicy()),
        new AlgorithmRegistration<IExecutionPreparationFrontierPolicy>(
            LongestWaitingPolicyId,
            "最长等待优先（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new LongestWaitingExecutionFrontierPolicy()),
        new AlgorithmRegistration<IExecutionPreparationFrontierPolicy>(
            HighestTaskPriorityPolicyId,
            "最高任务优先级优先（实验候选）",
            AlgorithmMaturity.ExperimentalCandidate,
            () => new HighestTaskPriorityExecutionFrontierPolicy()),
    });

    public ExecutionPreparationFrontierAlgorithmFactory(
        IEnumerable<
            AlgorithmRegistration<IExecutionPreparationFrontierPolicy>>
            registrations)
    {
        ArgumentNullException.ThrowIfNull(registrations);
        AlgorithmRegistration<IExecutionPreparationFrontierPolicy>[] ordered =
            AlgorithmFactoryValidation.OrderAndValidate(
                registrations,
                nameof(registrations),
                registration => registration.Id,
                registration => registration.Maturity);
        Registrations = Array.AsReadOnly(ordered);
        _byId = ordered.ToDictionary(
            registration => registration.Id,
            StringComparer.Ordinal);
        DefaultPolicyId = AlgorithmFactoryValidation
            .GetSingleDefault(
                ordered,
                registration => registration.Maturity,
                nameof(registrations))
            .Id;
    }

    public IReadOnlyList<
        AlgorithmRegistration<IExecutionPreparationFrontierPolicy>>
        Registrations
    {
        get;
    }

    public string DefaultPolicyId { get; }

    public AlgorithmRegistration<IExecutionPreparationFrontierPolicy> Get(
        string? id)
    {
        string stableId = AlgorithmIdentity.Normalize(id, nameof(id));
        return _byId.TryGetValue(
            stableId,
            out AlgorithmRegistration<
                IExecutionPreparationFrontierPolicy>? registration)
            ? registration
            : throw new ArgumentException(
                $"未知的路径准备前沿策略 ID：{stableId}。",
                nameof(id));
    }

    public IExecutionPreparationFrontierPolicy Create(string? id)
    {
        AlgorithmRegistration<IExecutionPreparationFrontierPolicy>
            registration = Get(id);
        IExecutionPreparationFrontierPolicy policy = registration.Create()
            ?? throw new InvalidOperationException(
                $"路径准备前沿策略 {registration.Id} 的工厂返回 null。");
        AlgorithmFactoryValidation.ValidateCreatedIdentity(
            registration.Id,
            PolicyIdentityText.Describe(policy),
            "路径准备前沿策略");
        return policy;
    }

    public IExecutionPreparationFrontierPolicy Create(
        ExecutionAlgorithmProfile? profile)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return Create(profile.FrontierPolicyId);
    }
}

internal static class AlgorithmFactoryValidation
{
    public static TRegistration[] OrderAndValidate<TRegistration>(
        IEnumerable<TRegistration> registrations,
        string parameterName,
        Func<TRegistration, string> idSelector,
        Func<TRegistration, AlgorithmMaturity> maturitySelector)
        where TRegistration : class
    {
        TRegistration[] snapshot = registrations.ToArray();
        if (snapshot.Length == 0)
        {
            throw new ArgumentException(
                "算法类别目录至少需要一个实现。",
                parameterName);
        }

        if (snapshot.Any(registration => registration is null))
        {
            throw new ArgumentException(
                "算法类别目录不能包含 null 登记项。",
                parameterName);
        }

        TRegistration? duplicate = snapshot
            .GroupBy(idSelector, StringComparer.Ordinal)
            .FirstOrDefault(group => group.Count() > 1)
            ?.First();
        if (duplicate is not null)
        {
            throw new ArgumentException(
                $"算法类别目录包含重复 ID：{idSelector(duplicate)}。",
                parameterName);
        }

        foreach (TRegistration registration in snapshot)
        {
            if (!Enum.IsDefined(maturitySelector(registration)))
            {
                throw new ArgumentException(
                    "算法类别目录包含未定义的成熟度。",
                    parameterName);
            }
        }

        return snapshot
            .OrderBy(registration =>
                maturitySelector(registration) ==
                AlgorithmMaturity.CurrentDefault
                    ? 0
                    : 1)
            .ThenBy(idSelector, StringComparer.Ordinal)
            .ToArray();
    }

    public static TRegistration GetSingleDefault<TRegistration>(
        IReadOnlyList<TRegistration> registrations,
        Func<TRegistration, AlgorithmMaturity> maturitySelector,
        string parameterName)
    {
        TRegistration[] defaults = registrations
            .Where(registration =>
                maturitySelector(registration) ==
                AlgorithmMaturity.CurrentDefault)
            .ToArray();
        return defaults.Length == 1
            ? defaults[0]
            : throw new ArgumentException(
                "算法类别目录必须恰好包含一个当前默认实现。",
                parameterName);
    }

    public static void ValidateCreatedIdentity(
        string registeredId,
        string actualId,
        string category)
    {
        string normalizedActual = AlgorithmIdentity.Normalize(
            actualId,
            nameof(actualId));
        if (!string.Equals(
                registeredId,
                normalizedActual,
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"{category} {registeredId} 创建后的稳定 ID 为 " +
                $"{normalizedActual}，与目录登记不一致。");
        }
    }
}
