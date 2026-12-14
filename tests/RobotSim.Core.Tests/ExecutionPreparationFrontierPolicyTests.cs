using RobotSim.Core.Simulation;

namespace RobotSim.Core.Tests;

public class ExecutionPreparationFrontierPolicyTests
{
    private static readonly ExecutionPreparationCandidate[] Candidates =
    {
        new("R01", DispatchOrder: 0, WaitingSinceTick: 100, TaskPriority: 10),
        new("R02", DispatchOrder: 1, WaitingSinceTick: 20, TaskPriority: 100),
        new("R03", DispatchOrder: 2, WaitingSinceTick: 50, TaskPriority: 50),
    };

    [Fact]
    public void DefaultPolicy_SelectsStableDispatchOrder()
    {
        Assert.Equal(
            "R01",
            new FirstAwaitingExecutionFrontierPolicy()
                .SelectFrontier(Candidates)
                .RobotId);
    }

    [Fact]
    public void LongestWaitingPolicy_SelectsSmallestWaitingSinceTick()
    {
        ExecutionPreparationCandidate selected =
            new LongestWaitingExecutionFrontierPolicy()
                .SelectFrontier(Candidates);

        Assert.Equal("R02", selected.RobotId);
        Assert.Equal(20, selected.WaitingSinceTick);
    }

    [Fact]
    public void HighestTaskPriorityPolicy_SelectsHighestPriorityThenOrder()
    {
        Assert.Equal(
            "R02",
            new HighestTaskPriorityExecutionFrontierPolicy()
                .SelectFrontier(Candidates)
                .RobotId);
    }
}
