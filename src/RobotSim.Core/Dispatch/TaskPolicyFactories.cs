namespace RobotSim.Core.Dispatch;

/// <summary>任务分配策略的类别专用创建入口。</summary>
public static class TaskAssignmentPolicyFactory
{
    public static ITaskAssignmentPolicy Create(
        ITaskAssignmentPolicy? policy = null)
    {
        policy ??= new NearestIdleRobotAssignmentPolicy();
        _ = TaskPolicyIdentity.Describe(policy);
        return policy;
    }

    public static ITaskAssignmentPolicy CreateDefault() => Create();
}

/// <summary>任务回流选址策略的类别专用创建入口。</summary>
public static class TaskReturnPolicyFactory
{
    public static ITaskReturnPolicy Create(
        ITaskReturnPolicy? policy = null)
    {
        policy ??= new DefaultTaskReturnPolicy();
        _ = TaskPolicyIdentity.Describe(policy);
        return policy;
    }

    public static ITaskReturnPolicy CreateDefault() => Create();
}

/// <summary>任务优先级策略的类别专用创建入口。</summary>
public static class TaskPriorityPolicyFactory
{
    public static ITaskPriorityPolicy Create(
        ITaskPriorityPolicy? policy = null)
    {
        policy ??= new FifoTaskPriorityPolicy();
        _ = TaskPolicyIdentity.Describe(policy);
        return policy;
    }

    public static ITaskPriorityPolicy CreateDefault() => Create();
}

/// <summary>任务抢占策略的类别专用创建入口。</summary>
public static class TaskPreemptionPolicyFactory
{
    public static ITaskPreemptionPolicy Create(
        ITaskPreemptionPolicy? policy = null)
    {
        policy ??= new NeverPreemptTaskPreemptionPolicy();
        _ = TaskPolicyIdentity.Describe(policy);
        return policy;
    }

    public static ITaskPreemptionPolicy CreateDefault() => Create();
}

/// <summary>任务执行失败处置策略的类别专用创建入口。</summary>
public static class TaskExecutionFailurePolicyFactory
{
    public static ITaskExecutionFailurePolicy Create(
        ITaskExecutionFailurePolicy? policy = null)
    {
        policy ??= new PreserveTaskExecutionFailurePolicy();
        _ = TaskPolicyIdentity.Describe(policy);
        return policy;
    }

    public static ITaskExecutionFailurePolicy CreateDefault() => Create();
}
