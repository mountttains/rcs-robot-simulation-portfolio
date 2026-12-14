using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class ManualTakeoverPolicyTests
{
    private const double StepSeconds = 0.05;

    [Fact]
    public void Evaluate_NoTasks_AllowsTakeover()
    {
        ManualTakeoverDecision decision =
            ManualTakeoverPolicy.Evaluate("R01", Array.Empty<SortingTask>());

        Assert.True(decision.IsAllowed);
        Assert.Null(decision.BlockingTaskId);
    }

    [Fact]
    public void Evaluate_UnassignedOrOtherRobotTask_AllowsTargetRobot()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(robotCount: 2);
        SortingTask first = dispatcher.CreateTask("P1", "D1", 0.0);

        Assert.True(ManualTakeoverPolicy.Evaluate("R01", dispatcher.Tasks).IsAllowed);

        AdvancedTick(dispatcher, fleet);
        Assert.NotNull(first.AssignedRobotId);

        string otherRobot = first.AssignedRobotId == "R01" ? "R02" : "R01";
        Assert.True(ManualTakeoverPolicy.Evaluate(otherRobot, dispatcher.Tasks).IsAllowed);
    }

    [Fact]
    public void Evaluate_ActiveAssignedTask_BlocksOnlyBoundRobot()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario(robotCount: 2);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);

        string robotId = Assert.IsType<string>(task.AssignedRobotId);
        ManualTakeoverDecision decision =
            ManualTakeoverPolicy.Evaluate(robotId, dispatcher.Tasks);

        Assert.False(decision.IsAllowed);
        Assert.Equal(robotId, decision.BlockingRobotId);
        Assert.Equal(task.TaskId, decision.BlockingTaskId);
        Assert.Equal(task.State, decision.BlockingTaskState);
    }

    [Fact]
    public void Evaluate_TerminalTask_AllowsTakeover()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);
        string robotId = Assert.IsType<string>(task.AssignedRobotId);

        Assert.True(dispatcher.CancelTask(task.TaskId, 1.0));
        Assert.True(task.IsTerminal);
        Assert.True(ManualTakeoverPolicy.Evaluate(robotId, dispatcher.Tasks).IsAllowed);
    }

    [Fact]
    public void EvaluateAny_ReportsActiveTaskForGlobalManualCommand()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);

        ManualTakeoverDecision decision =
            ManualTakeoverPolicy.EvaluateAny(dispatcher.Tasks);

        Assert.False(decision.IsAllowed);
        Assert.Equal(task.TaskId, decision.BlockingTaskId);
        Assert.Equal(task.AssignedRobotId, decision.BlockingRobotId);
    }

    [Fact]
    public void ManualGoalCommand_WithActiveTask_DoesNotChangeFleetGoal()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);

        GridPosition before = Assert.NotNull(fleet.GetSnapshot().Robots[0].GoalCell);
        var service = new ManualControlCommandService(fleet, () => dispatcher.Tasks);

        bool accepted = service.TrySetManualGoal(
            "R01",
            new GridPosition(20, 20),
            out ManualTakeoverDecision takeover);

        Assert.False(accepted);
        Assert.False(takeover.IsAllowed);
        Assert.Equal(task.TaskId, takeover.BlockingTaskId);
        Assert.Equal(before, fleet.GetSnapshot().Robots[0].GoalCell);
    }

    [Fact]
    public void ManualDirectCommand_WithActiveTask_DoesNotStartDirectMotion()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);

        AgvSnapshot before = fleet.GetSnapshot().Robots[0];
        var service = new ManualControlCommandService(fleet, () => dispatcher.Tasks);
        SetManualDestinationCommand command =
            ManualControlCommandAdapter.CreateDestination(
                "R01",
                ManualDestinationMode.Direct,
                new GridPosition(20, 20));

        ManualDestinationCommandResult result = service.TryApply(command);
        AgvSnapshot after = fleet.GetSnapshot().Robots[0];

        Assert.False(result.IsAccepted);
        Assert.False(result.Takeover.IsAllowed);
        Assert.Equal(task.TaskId, result.Takeover.BlockingTaskId);
        Assert.NotEqual(DispatchState.ManualDirect, after.State);
        Assert.Equal(before.Pose.XMeters, after.Pose.XMeters);
        Assert.Equal(before.Pose.YMeters, after.Pose.YMeters);
    }

    [Fact]
    public void StopAllCommand_WithActiveTask_LeavesGoalUntouched()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        dispatcher.CreateTask("P1", "D1", 0.0);
        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);

        GridPosition before = Assert.NotNull(fleet.GetSnapshot().Robots[0].GoalCell);
        var service = new ManualControlCommandService(fleet, () => dispatcher.Tasks);

        Assert.False(service.TryStopAll(out ManualTakeoverDecision takeover));
        Assert.False(takeover.IsAllowed);
        Assert.Equal(before, fleet.GetSnapshot().Robots[0].GoalCell);
    }

    [Fact]
    public void ManualCommands_AfterTaskCancellation_ReachFleet()
    {
        (SortingDispatcher dispatcher, FleetSimulation fleet) = CreateScenario();
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        AdvancedTick(dispatcher, fleet);
        AdvancedTick(dispatcher, fleet);
        Assert.True(dispatcher.CancelTask(task.TaskId, 1.0));

        var service = new ManualControlCommandService(fleet, () => dispatcher.Tasks);
        var manualGoal = new GridPosition(20, 20);

        Assert.True(service.TrySetManualGoal("R01", manualGoal, out ManualTakeoverDecision takeover));
        Assert.True(takeover.IsAllowed);
        Assert.Equal(manualGoal, fleet.GetSnapshot().Robots[0].GoalCell);
    }

    private static (SortingDispatcher Dispatcher, FleetSimulation Fleet) CreateScenario(
        int robotCount = 1)
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 15)),
        });

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds);
        for (int i = 1; i <= robotCount; i++)
        {
            GridPosition cell = new(10, 8 + i);
            WorldPosition center = map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{i:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                3.0,
                6.0,
                360.0));
        }

        return (new SortingDispatcher(fleet, map, stations), fleet);
    }

    private static void AdvancedTick(SortingDispatcher dispatcher, FleetSimulation fleet)
    {
        fleet.Step();
        FleetSnapshot snapshot = fleet.GetSnapshot();
        dispatcher.Step(snapshot.Robots, StepSeconds, snapshot.SimulatedSeconds);
    }
}
