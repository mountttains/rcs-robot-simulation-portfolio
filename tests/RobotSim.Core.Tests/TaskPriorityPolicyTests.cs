using RobotSim.Core.Dispatch;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public class TaskPriorityPolicyTests
{
    [Fact]
    public void DefaultPolicy_RemainsFifoEvenWhenLaterTaskHasHigherPriority()
    {
        ITaskPriorityPolicy policy =
            TaskPriorityPolicyFactory.CreateDefault();
        var first = new SortingTask("T0001", "P1", "D1", 0.0, priority: 1);
        var second = new SortingTask("T0002", "P1", "D1", 1.0, priority: 100);

        SortingTask? selected = policy.SelectNextTask(
            new TaskPriorityRequest(new[] { second, first }, NowSeconds: 2.0));

        Assert.Same(first, selected);
    }

    [Fact]
    public void HighestPriorityPolicy_PrefersPriorityThenFifo()
    {
        var policy = new HighestPriorityThenFifoTaskPriorityPolicy();
        var firstLow = new SortingTask("T0001", "P1", "D1", 0.0, priority: 1);
        var secondHigh = new SortingTask("T0002", "P1", "D1", 1.0, priority: 50);
        var thirdHigh = new SortingTask("T0003", "P1", "D1", 2.0, priority: 50);

        SortingTask? selected = policy.SelectNextTask(
            new TaskPriorityRequest(new[] { thirdHigh, firstLow, secondHigh }, NowSeconds: 3.0));

        Assert.Same(secondHigh, selected);
    }

    [Fact]
    public void AgingPriorityPolicy_AllowsOldLowPriorityTaskToOvertakeNewHighPriorityTask()
    {
        var policy = new AgingPriorityTaskPriorityPolicy(
            priorityPointsPerSecond: 1.0);
        var oldLow = new SortingTask(
            "T0001",
            "P1",
            "D1",
            createdSeconds: 0.0,
            priority: 10);
        var newHigh = new SortingTask(
            "T0002",
            "P1",
            "D1",
            createdSeconds: 119.0,
            priority: 100);

        SortingTask? selected = policy.SelectNextTask(
            new TaskPriorityRequest(
                new[] { newHigh, oldLow },
                NowSeconds: 120.0));

        Assert.Same(oldLow, selected);
    }
}
