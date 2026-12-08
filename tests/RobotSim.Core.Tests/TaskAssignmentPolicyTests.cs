using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class TaskAssignmentPolicyTests
{
    [Fact]
    public void NearestPolicy_ChoosesNearestAndBreaksTieByRobotId()
    {
        ITaskAssignmentPolicy policy =
            TaskAssignmentPolicyFactory.CreateDefault();
        var task = new SortingTask("T0001", "P1", "D1", 0.0);
        WorldPosition pickup = new(5.0, 5.0);
        var request = new TaskAssignmentRequest(
            task,
            pickup,
            new[]
            {
                CreateRobot("R03", 5.0, 8.0),
                CreateRobot("R02", 5.0, 7.0),
                CreateRobot("R01", 5.0, 7.0),
            });

        Assert.Equal("R01", policy.SelectRobot(request));
    }

    [Fact]
    public void SortingDispatcher_UsesInjectedAssignmentPolicy()
    {
        var map = new GridMap(20, 20, 0.5);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(3, 3)),
            Station.Create("D1", StationKind.Drop, new GridPosition(10, 10)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        AddRobot(fleet, map, "R01", new GridPosition(5, 5));
        AddRobot(fleet, map, "R02", new GridPosition(8, 8));
        var policy = new FixedPolicy("R02");
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            assignmentPolicy: policy);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        dispatcher.Step(fleet.GetSnapshot().Robots, 0.05, 0.0);

        Assert.Equal("R02", task.AssignedRobotId);
        Assert.NotNull(policy.LastRequest);
        Assert.Equal(task.TaskId, policy.LastRequest!.Task.TaskId);
        Assert.Same(policy, dispatcher.AssignmentPolicy);
    }

    [Fact]
    public void SortingDispatcher_RejectsRobotOutsidePolicyRequest()
    {
        var map = new GridMap(20, 20, 0.5);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(3, 3)),
            Station.Create("D1", StationKind.Drop, new GridPosition(10, 10)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        AddRobot(fleet, map, "R01", new GridPosition(5, 5));
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            assignmentPolicy: new FixedPolicy("R99"));
        dispatcher.CreateTask("P1", "D1", 0.0);

        Assert.Throws<InvalidOperationException>(
            () => dispatcher.Step(fleet.GetSnapshot().Robots, 0.05, 0.0));
    }

    private static AgvSnapshot CreateRobot(string id, double x, double y) =>
        new(
            id,
            new Pose2D(x, y, 0.0),
            DispatchState.Idle,
            new GridPosition((int)(y / 0.55), (int)(x / 0.55)),
            SpeedMps: 0.0,
            GoalCell: null,
            WaitingForRobotId: null,
            RemainingPath: Array.Empty<GridPosition>());

    private static void AddRobot(
        FleetSimulation fleet,
        GridMap map,
        string id,
        GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        fleet.AddRobot(new AgvRobot(
            id,
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
    }

    private sealed class FixedPolicy(string robotId) : ITaskAssignmentPolicy
    {
        public TaskAssignmentRequest? LastRequest { get; private set; }

        public string? SelectRobot(TaskAssignmentRequest request)
        {
            LastRequest = request;
            return robotId;
        }
    }
}
