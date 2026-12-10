using RobotSim.Core.Dispatch;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public class TaskPolicyIdentityTests
{
    [Fact]
    public void DefaultPolicyFactories_CreateTraceableLegacyEquivalentPolicies()
    {
        ITaskAssignmentPolicy assignment =
            TaskAssignmentPolicyFactory.CreateDefault();
        ITaskReturnPolicy returnPolicy =
            TaskReturnPolicyFactory.CreateDefault();
        ITaskPriorityPolicy priority =
            TaskPriorityPolicyFactory.CreateDefault();
        ITaskPreemptionPolicy preemption =
            TaskPreemptionPolicyFactory.CreateDefault();
        ITaskExecutionFailurePolicy executionFailure =
            TaskExecutionFailurePolicyFactory.CreateDefault();

        Assert.IsType<NearestIdleRobotAssignmentPolicy>(assignment);
        Assert.IsType<DefaultTaskReturnPolicy>(returnPolicy);
        Assert.IsType<FifoTaskPriorityPolicy>(priority);
        Assert.IsType<NeverPreemptTaskPreemptionPolicy>(preemption);
        Assert.IsType<PreserveTaskExecutionFailurePolicy>(
            executionFailure);
        Assert.Equal(
            nameof(NearestIdleRobotAssignmentPolicy),
            TaskPolicyIdentity.Describe(assignment));
        Assert.Equal(
            nameof(DefaultTaskReturnPolicy),
            TaskPolicyIdentity.Describe(returnPolicy));
        Assert.Equal(
            nameof(FifoTaskPriorityPolicy),
            TaskPolicyIdentity.Describe(priority));
        Assert.Equal(
            nameof(NeverPreemptTaskPreemptionPolicy),
            TaskPolicyIdentity.Describe(preemption));
        Assert.Equal(
            nameof(PreserveTaskExecutionFailurePolicy),
            TaskPolicyIdentity.Describe(executionFailure));
    }

    [Fact]
    public void DefaultPolicies_HaveStableIdentities()
    {
        Assert.Equal(
            nameof(NearestIdleRobotAssignmentPolicy),
            TaskPolicyIdentity.Describe(new NearestIdleRobotAssignmentPolicy()));
        Assert.Equal(
            nameof(RoundRobinIdleRobotAssignmentPolicy),
            TaskPolicyIdentity.Describe(
                new RoundRobinIdleRobotAssignmentPolicy()));
        Assert.Equal(
            nameof(LeastAssignedNearestIdleRobotAssignmentPolicy),
            TaskPolicyIdentity.Describe(
                new LeastAssignedNearestIdleRobotAssignmentPolicy()));
        Assert.Equal(
            nameof(DefaultTaskReturnPolicy),
            TaskPolicyIdentity.Describe(new DefaultTaskReturnPolicy()));
        Assert.Equal(
            nameof(FifoTaskPriorityPolicy),
            TaskPolicyIdentity.Describe(new FifoTaskPriorityPolicy()));
        Assert.Equal(
            nameof(NeverPreemptTaskPreemptionPolicy),
            TaskPolicyIdentity.Describe(new NeverPreemptTaskPreemptionPolicy()));
        Assert.Equal(
            nameof(PreserveTaskExecutionFailurePolicy),
            TaskPolicyIdentity.Describe(new PreserveTaskExecutionFailurePolicy()));
    }

    [Fact]
    public void AssignmentFactory_CreatesNamedFairCandidates()
    {
        Assert.IsType<RoundRobinIdleRobotAssignmentPolicy>(
            TaskAssignmentPolicyFactory.CreateById(
                nameof(RoundRobinIdleRobotAssignmentPolicy)));
        Assert.IsType<LeastAssignedNearestIdleRobotAssignmentPolicy>(
            TaskAssignmentPolicyFactory.CreateById(
                nameof(LeastAssignedNearestIdleRobotAssignmentPolicy)));
        Assert.Throws<ArgumentException>(() =>
            TaskAssignmentPolicyFactory.CreateById("Unknown"));
    }

    [Fact]
    public void ParameterizedAndCustomPolicies_ExposeComparableIdentities()
    {
        Assert.Equal(
            "AgingPriorityTaskPriorityPolicy(priorityPointsPerSecond=2.5)",
            TaskPolicyIdentity.Describe(new AgingPriorityTaskPriorityPolicy(2.5)));
        Assert.Equal(
            "BoundedBeforePickupHigherPriorityTaskPreemptionPolicy" +
            "(maximumPreemptionsPerRobot=3,cooldownSeconds=30," +
            "minimumActiveSeconds=10,minimumPriorityGap=2)",
            TaskPolicyIdentity.Describe(
                new BoundedBeforePickupHigherPriorityTaskPreemptionPolicy(
                    maximumPreemptionsPerRobot: 3,
                    cooldownSeconds: 30,
                    minimumActiveSeconds: 10,
                    minimumPriorityGap: 2)));
        Assert.Equal(
            nameof(CustomPriorityPolicy),
            TaskPolicyIdentity.Describe(new CustomPriorityPolicy()));
    }

    [Fact]
    public void TaskPolicyProfile_RejectsMissingIdentitiesAndTrimsValues()
    {
        Assert.Throws<ArgumentException>(() =>
            new TaskPolicyProfile(
                assignmentPolicy: " ",
                returnPolicy: nameof(DefaultTaskReturnPolicy),
                priorityPolicy: nameof(FifoTaskPriorityPolicy),
                preemptionPolicy: nameof(NeverPreemptTaskPreemptionPolicy),
                executionFailurePolicy: nameof(PreserveTaskExecutionFailurePolicy)));

        TaskPolicyProfile profile = new(
            assignmentPolicy: $" {nameof(NearestIdleRobotAssignmentPolicy)} ",
            returnPolicy: nameof(DefaultTaskReturnPolicy),
            priorityPolicy: nameof(FifoTaskPriorityPolicy),
            preemptionPolicy: nameof(NeverPreemptTaskPreemptionPolicy),
            executionFailurePolicy: nameof(PreserveTaskExecutionFailurePolicy));
        Assert.Equal(
            nameof(NearestIdleRobotAssignmentPolicy),
            profile.AssignmentPolicy);
    }

    [Fact]
    public void CategoryFactory_RejectsInjectedPolicyWithMissingIdentity()
    {
        Assert.Throws<ArgumentException>(() =>
            TaskPriorityPolicyFactory.Create(
                new MissingIdentityPriorityPolicy()));
    }

    private sealed class CustomPriorityPolicy : ITaskPriorityPolicy
    {
        public SortingTask? SelectNextTask(TaskPriorityRequest request) => null;
    }

    private sealed class MissingIdentityPriorityPolicy
        : ITaskPriorityPolicy,
          ITaskPolicyIdentity
    {
        public string PolicyId => " ";

        public SortingTask? SelectNextTask(
            TaskPriorityRequest request) => null;
    }
}
