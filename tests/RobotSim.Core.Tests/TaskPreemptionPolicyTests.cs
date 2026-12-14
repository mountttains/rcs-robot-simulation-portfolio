using RobotSim.Core.Dispatch;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public class TaskPreemptionPolicyTests
{
    [Fact]
    public void NeverPreemptPolicy_RejectsEveryRequest()
    {
        ITaskPreemptionPolicy policy =
            TaskPreemptionPolicyFactory.CreateDefault();
        var low = new SortingTask(
            "T0001",
            "P1",
            "D1",
            createdSeconds: 0.0,
            priority: 10);
        var high = new SortingTask(
            "T0002",
            "P1",
            "D1",
            createdSeconds: 1.0,
            priority: 100);

        TaskPreemptionDecision decision = policy.Evaluate(
            new TaskPreemptionRequest(low, high, NowSeconds: 2.0));

        Assert.False(decision.Allowed);
        Assert.Equal("PREEMPTION_DISABLED", decision.Code);
    }

    [Fact]
    public void HigherPriorityPolicy_OnlyAllowsActiveTaskBeforePickup()
    {
        var policy = new BeforePickupHigherPriorityTaskPreemptionPolicy();
        var low = new SortingTask(
            "T0001",
            "P1",
            "D1",
            createdSeconds: 0.0,
            priority: 10);
        TaskTransition toPickup = TaskStateMachine.TryTransition(
            low,
            TaskState.Assigned,
            nowSeconds: 1.0);
        Assert.True(toPickup.Accepted);
        Assert.True(TaskStateMachine.TryTransition(
            low,
            TaskState.ToPickup,
            nowSeconds: 1.0).Accepted);
        var high = new SortingTask(
            "T0002",
            "P1",
            "D1",
            createdSeconds: 2.0,
            priority: 100);

        Assert.True(policy.Evaluate(
            new TaskPreemptionRequest(low, high, NowSeconds: 3.0)).Allowed);

        Assert.True(TaskStateMachine.TryTransition(
            low,
            TaskState.Picking,
            nowSeconds: 3.0).Accepted);
        TaskPreemptionDecision afterPickup = policy.Evaluate(
            new TaskPreemptionRequest(low, high, NowSeconds: 4.0));
        Assert.False(afterPickup.Allowed);
        Assert.Equal("ACTIVE_NOT_BEFORE_PICKUP", afterPickup.Code);
    }

    [Fact]
    public void BoundedPolicy_EnforcesBudgetCooldownAndMinimumActiveTime()
    {
        var policy = new BoundedBeforePickupHigherPriorityTaskPreemptionPolicy(
            maximumPreemptionsPerRobot: 2,
            cooldownSeconds: 30.0,
            minimumActiveSeconds: 10.0);
        (SortingTask active, SortingTask high) = CreateEligibleTasks(
            activeStartedSeconds: 50.0);

        Assert.True(policy.Evaluate(new TaskPreemptionRequest(
            active,
            high,
            NowSeconds: 100.0,
            RobotPreemptionCount: 0)).Allowed);
        Assert.Equal(
            "PREEMPTION_BUDGET_EXHAUSTED",
            policy.Evaluate(new TaskPreemptionRequest(
                active,
                high,
                NowSeconds: 100.0,
                RobotPreemptionCount: 2)).Code);
        Assert.Equal(
            "PREEMPTION_COOLDOWN",
            policy.Evaluate(new TaskPreemptionRequest(
                active,
                high,
                NowSeconds: 100.0,
                RobotPreemptionCount: 1,
                RobotLastPreemptionSeconds: 80.0)).Code);
    }

    [Fact]
    public void BoundedPolicy_RejectsTaskWithoutMinimumActiveTime()
    {
        var policy = new BoundedBeforePickupHigherPriorityTaskPreemptionPolicy(
            maximumPreemptionsPerRobot: 2,
            cooldownSeconds: 30.0,
            minimumActiveSeconds: 10.0);
        (SortingTask active, SortingTask high) = CreateEligibleTasks(
            activeStartedSeconds: 95.0);

        TaskPreemptionDecision decision = policy.Evaluate(
            new TaskPreemptionRequest(
                active,
                high,
                NowSeconds: 100.0));

        Assert.False(decision.Allowed);
        Assert.Equal("ACTIVE_TASK_TOO_RECENT", decision.Code);
    }

    private static (SortingTask Active, SortingTask High) CreateEligibleTasks(
        double activeStartedSeconds)
    {
        var active = new SortingTask(
            "T0001",
            "P1",
            "D1",
            createdSeconds: activeStartedSeconds,
            priority: 10);
        Assert.True(TaskStateMachine.TryTransition(
            active,
            TaskState.Assigned,
            nowSeconds: activeStartedSeconds).Accepted);
        Assert.True(TaskStateMachine.TryTransition(
            active,
            TaskState.ToPickup,
            nowSeconds: activeStartedSeconds).Accepted);
        var high = new SortingTask(
            "T0002",
            "P1",
            "D1",
            createdSeconds: activeStartedSeconds,
            priority: 100);
        return (active, high);
    }
}
