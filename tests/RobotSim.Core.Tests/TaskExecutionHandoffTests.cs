using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class TaskExecutionHandoffTests
{
    [Fact]
    public void Assignment_HandsOffImmutableTaskPhaseToExecutionPort()
    {
        Scenario scenario = CreateScenario();
        var recording = new RecordingExecutionPort(scenario.Fleet);
        var dispatcher = new SortingDispatcher(
            scenario.Fleet,
            scenario.Map,
            scenario.Stations,
            executionPort: recording);
        recording.TaskLookup = taskId => dispatcher.Tasks.Single(task => task.TaskId == taskId);
        var task = dispatcher.CreateTask("P1", "D1", 0.0);

        Advance(dispatcher, scenario.Fleet);

        TaskExecutionHandoff handoff = Assert.Single(recording.Handoffs);
        Assert.Equal(task.TaskId, handoff.TaskId);
        Assert.Equal("R01", handoff.RobotId);
        Assert.Equal(new GridPosition(5, 5), handoff.GoalCell);
        Assert.Equal(TaskExecutionPhase.ToPickup, handoff.Phase);
        Assert.Null(handoff.ConfirmedPath);
    }

    [Fact]
    public void PortForwarding_PreservesFleetMovementSequence()
    {
        Scenario baseline = CreateScenario();
        Scenario recorded = CreateScenario();
        var baselineDispatcher = new SortingDispatcher(
            baseline.Fleet,
            baseline.Map,
            baseline.Stations);
        var recording = new RecordingExecutionPort(recorded.Fleet);
        var recordedDispatcher = new SortingDispatcher(
            recorded.Fleet,
            recorded.Map,
            recorded.Stations,
            executionPort: recording);
        baselineDispatcher.CreateTask("P1", "D1", 0.0);
        recordedDispatcher.CreateTask("P1", "D1", 0.0);

        for (int i = 0; i < 300; i++)
        {
            Step(baselineDispatcher, baseline.Fleet);
            Step(recordedDispatcher, recorded.Fleet);
        }

        AgvSnapshot expected = Assert.Single(baseline.Fleet.GetSnapshot().Robots);
        AgvSnapshot actual = Assert.Single(recorded.Fleet.GetSnapshot().Robots);
        Assert.Equal(expected.Cell, actual.Cell);
        Assert.Equal(expected.State, actual.State);
        Assert.Equal(expected.GoalCell, actual.GoalCell);
        Assert.Equal(expected.RemainingPath, actual.RemainingPath);
        Assert.NotEmpty(recording.Handoffs);
    }

    [Fact]
    public void CancelHandsOffParkTargetBeforeTaskBecomesTerminal()
    {
        Scenario scenario = CreateScenario();
        var recording = new RecordingExecutionPort(scenario.Fleet);
        var dispatcher = new SortingDispatcher(
            scenario.Fleet,
            scenario.Map,
            scenario.Stations,
            executionPort: recording);
        recording.TaskLookup = taskId => dispatcher.Tasks.Single(task => task.TaskId == taskId);
        var task = dispatcher.CreateTask("P1", "D1", 0.0);
        Advance(dispatcher, scenario.Fleet);
        AgvSnapshot robot = Assert.Single(scenario.Fleet.GetSnapshot().Robots);

        Assert.True(dispatcher.CancelTask(task.TaskId, 1.0, new[] { robot }));

        TaskExecutionHandoff handoff = recording.Handoffs[^1];
        Assert.Equal(TaskExecutionPhase.Park, handoff.Phase);
        Assert.Equal(robot.Cell, handoff.GoalCell);
        Assert.Equal(task.TaskId, handoff.TaskId);
        Assert.NotEqual(TaskState.Cancelled, recording.LastStateDuringHandoff);
        Assert.NotEqual(TaskState.Completed, recording.LastStateDuringHandoff);
        Assert.NotEqual(TaskState.Failed, recording.LastStateDuringHandoff);
    }

    [Fact]
    public void RejectedAssignmentHandoff_FailsTaskAndReleasesRobot()
    {
        Scenario scenario = CreateScenario();
        var execution = new ScriptedExecutionPort(
            scenario.Fleet,
            TaskExecutionHandoffResult.Rejected("EXEC_REJECTED", "注入拒绝"));
        var dispatcher = new SortingDispatcher(
            scenario.Fleet,
            scenario.Map,
            scenario.Stations,
            executionPort: execution);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);

        Advance(dispatcher, scenario.Fleet);

        Assert.Equal(TaskState.Failed, task.State);
        Assert.Equal("EXEC_REJECTED", task.LastFailureCode);
        Assert.Equal(1, dispatcher.Metrics.FailedTasks);
    }

    [Fact]
    public void RejectedCancelHandoff_KeepsTaskNonTerminal()
    {
        Scenario scenario = CreateScenario();
        var execution = new ScriptedExecutionPort(
            scenario.Fleet,
            TaskExecutionHandoffResult.Accepted,
            TaskExecutionHandoffResult.Rejected("EXEC_REJECTED", "注入拒绝"));
        var dispatcher = new SortingDispatcher(
            scenario.Fleet,
            scenario.Map,
            scenario.Stations,
            executionPort: execution);
        SortingTask task = dispatcher.CreateTask("P1", "D1", 0.0);
        Advance(dispatcher, scenario.Fleet);
        AgvSnapshot robot = Assert.Single(scenario.Fleet.GetSnapshot().Robots);

        bool cancelled = dispatcher.CancelTask(task.TaskId, 1.0, new[] { robot });

        Assert.False(cancelled);
        Assert.Equal(TaskState.ToPickup, task.State);
        Assert.Equal(0, dispatcher.Metrics.CancelledTasks);
    }

    [Fact]
    public void FleetExecutionPort_MissingRobot_ReturnsRejectedResult()
    {
        Scenario scenario = CreateScenario();
        var port = new FleetTaskExecutionPort(scenario.Fleet);

        TaskExecutionHandoffResult result = port.Handoff(
            new TaskExecutionHandoff(
                "T9999",
                "R99",
                new GridPosition(5, 5),
                TaskExecutionPhase.ToPickup));

        Assert.False(result.IsAccepted);
        Assert.Equal("ROBOT_NOT_FOUND", result.Code);
        Assert.Contains("R99", result.Detail);
    }

    [Fact]
    public void FleetExecutionPort_PreparedPath_IsUsedWithoutReplanning()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var port = new FleetTaskExecutionPort(fleet);

        TaskExecutionHandoffResult result = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(5, 5),
                TaskExecutionPhase.ToPickup));
        Assert.True(result.PathPrepared);
        Assert.Equal(1, planner.PlanCount);

        fleet.Step();

        Assert.Equal(1, planner.PlanCount);
        Assert.Equal(1, fleet.PreparedPathCount);
        Assert.Equal(1, fleet.PreparedPathAcceptedCount);
        Assert.Equal(0, fleet.PreparedPathRejectedCount);
        Assert.NotEmpty(fleet.GetSnapshot().Robots[0].RemainingPath);
    }

    [Fact]
    public void FleetExecutionPort_StalePreparedPath_FallsBackToFleetPlanning()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var port = new FleetTaskExecutionPort(fleet);
        Assert.True(port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(5, 5),
                TaskExecutionPhase.ToPickup)).PathPrepared);

        fleet.Traffic.TryReserve(
            "R99",
            new[] { new GridPosition(0, 0) });
        fleet.Step();

        Assert.Equal(2, planner.PlanCount);
        Assert.Equal(1, fleet.PreparedPathCount);
        Assert.Equal(0, fleet.PreparedPathAcceptedCount);
        Assert.Equal(1, fleet.PreparedPathRejectedCount);
    }

    [Fact]
    public void FleetExecutionPort_ConfirmedPath_IsInstalledWithoutPlanning()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var path = new PreparedPathPlan(
            new GridPosition(10, 10),
            new GridPosition(10, 12),
            fleet.Traffic.Revision,
            new[]
            {
                new GridPosition(10, 10),
                new GridPosition(10, 11),
                new GridPosition(10, 12),
            });
        var port = new FleetTaskExecutionPort(
            fleet,
            TaskPathPreparationMode.None);

        TaskExecutionHandoffResult result = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                path.GoalCell,
                TaskExecutionPhase.ToPickup,
                path));

        Assert.True(result.IsAccepted);
        Assert.True(result.PathPrepared);
        Assert.Equal(0, planner.PlanCount);
        Assert.Equal(1, fleet.PreparedPathCount);

        fleet.Step();

        Assert.Equal(0, planner.PlanCount);
        Assert.Equal(1, fleet.PreparedPathAcceptedCount);
        Assert.Equal(0, fleet.PreparedPathRejectedCount);
        Assert.NotEmpty(fleet.GetSnapshot().Robots[0].RemainingPath);
    }

    [Fact]
    public void FleetExecutionPort_ConfirmedPathWithWrongGoal_IsRejectedAtomically()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var path = new PreparedPathPlan(
            new GridPosition(10, 10),
            new GridPosition(10, 11),
            fleet.Traffic.Revision,
            new[]
            {
                new GridPosition(10, 10),
                new GridPosition(10, 11),
            });
        var port = new FleetTaskExecutionPort(fleet);

        TaskExecutionHandoffResult result = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(10, 12),
                TaskExecutionPhase.ToPickup,
                path));

        Assert.False(result.IsAccepted);
        Assert.Equal("EXEC_PATH_GOAL_MISMATCH", result.Code);
        Assert.Equal(0, planner.PlanCount);
        Assert.Null(fleet.GetSnapshot().Robots[0].GoalCell);
        Assert.Empty(fleet.GetSnapshot().Robots[0].RemainingPath);
    }

    [Fact]
    public void FleetExecutionPort_ConfirmedPathAtCurrentCell_RequiresSingleCellPath()
    {
        GridMap map = new(30, 30, 0.55);
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        var current = new GridPosition(10, 10);
        WorldPosition center = map.GetCellCenter(current);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var port = new FleetTaskExecutionPort(fleet);

        TaskExecutionHandoffResult empty = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                current,
                TaskExecutionPhase.Park,
                new PreparedPathPlan(
                    current,
                    current,
                    fleet.Traffic.Revision,
                    Array.Empty<GridPosition>())));
        Assert.False(empty.IsAccepted);
        Assert.Equal("EXEC_PATH_INVALID", empty.Code);

        TaskExecutionHandoffResult singleCell = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                current,
                TaskExecutionPhase.Park,
                new PreparedPathPlan(
                    current,
                    current,
                    fleet.Traffic.Revision,
                    new[] { current })));
        Assert.True(singleCell.IsAccepted);
        Assert.True(singleCell.PathPrepared);
        Assert.Equal(1, fleet.PreparedPathCount);
    }

    [Fact]
    public void FleetExecutionPort_ConfirmedPath_RejectsInvalidGeometryAtomically()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        var current = new GridPosition(10, 10);
        WorldPosition center = map.GetCellCenter(current);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var port = new FleetTaskExecutionPort(fleet);

        TaskExecutionHandoffResult wrongStart = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(10, 12),
                TaskExecutionPhase.ToPickup,
                new PreparedPathPlan(
                    new GridPosition(10, 11),
                    new GridPosition(10, 12),
                    fleet.Traffic.Revision,
                    new[]
                    {
                        new GridPosition(10, 11),
                        new GridPosition(10, 12),
                    })));
        TaskExecutionHandoffResult discontinuous = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(10, 12),
                TaskExecutionPhase.ToPickup,
                new PreparedPathPlan(
                    current,
                    new GridPosition(10, 12),
                    fleet.Traffic.Revision,
                    new[]
                    {
                        current,
                        new GridPosition(10, 12),
                    })));
        TaskExecutionHandoffResult unwalkable = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(-1, 10),
                TaskExecutionPhase.ToPickup,
                new PreparedPathPlan(
                    current,
                    new GridPosition(-1, 10),
                    fleet.Traffic.Revision,
                    new[]
                    {
                        current,
                        new GridPosition(9, 10),
                        new GridPosition(8, 10),
                        new GridPosition(7, 10),
                        new GridPosition(6, 10),
                        new GridPosition(5, 10),
                        new GridPosition(4, 10),
                        new GridPosition(3, 10),
                        new GridPosition(2, 10),
                        new GridPosition(1, 10),
                        new GridPosition(0, 10),
                        new GridPosition(-1, 10),
                    })));
        TaskExecutionHandoffResult endpointMismatch = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(10, 12),
                TaskExecutionPhase.ToPickup,
                new PreparedPathPlan(
                    current,
                    new GridPosition(10, 12),
                    fleet.Traffic.Revision,
                    new[]
                    {
                        new GridPosition(10, 9),
                        new GridPosition(10, 10),
                        new GridPosition(10, 11),
                        new GridPosition(10, 12),
                    })));

        foreach (TaskExecutionHandoffResult result in new[]
                 {
                     wrongStart,
                     discontinuous,
                     unwalkable,
                     endpointMismatch,
                 })
        {
            Assert.False(result.IsAccepted);
            Assert.Equal("EXEC_PATH_INVALID", result.Code);
        }

        AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
        Assert.Equal(0, planner.PlanCount);
        Assert.Null(robot.GoalCell);
        Assert.Empty(robot.RemainingPath);
    }

    [Fact]
    public void FleetExecutionPort_ConfirmedPath_CannotDisableTrafficRevisionGate()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var path = new PreparedPathPlan(
            new GridPosition(10, 10),
            new GridPosition(10, 12),
            fleet.Traffic.Revision,
            new[]
            {
                new GridPosition(10, 10),
                new GridPosition(10, 11),
                new GridPosition(10, 12),
            },
            RequireTrafficRevision: false);
        var port = new FleetTaskExecutionPort(
            fleet,
            TaskPathPreparationMode.None);

        TaskExecutionHandoffResult result = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                path.GoalCell,
                TaskExecutionPhase.ToPickup,
                path));
        Assert.True(result.IsAccepted);

        fleet.Traffic.TryReserve(
            "R99",
            new[] { new GridPosition(0, 0) });
        fleet.Step();

        Assert.Equal(1, planner.PlanCount);
        Assert.Equal(0, fleet.PreparedPathAcceptedCount);
        Assert.Equal(1, fleet.PreparedPathRejectedCount);
        Assert.NotEmpty(fleet.GetSnapshot().Robots[0].RemainingPath);
    }

    [Fact]
    public void ConfirmedPathPort_PreparesPathBeforePassingTargetHandoff()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        var inner = new RecordingExecutionPort(
            fleet,
            TaskPathPreparationMode.None);
        var port = new ConfirmedPathTaskExecutionPort(
            inner,
            new FleetTaskExecutionPathPreparationPort(
                fleet,
                TaskPathPreparationMode.LeadingRobotOnly));

        TaskExecutionHandoffResult result = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(10, 12),
                TaskExecutionPhase.ToPickup));

        Assert.True(result.IsAccepted);
        Assert.True(result.PathPrepared);
        TaskExecutionHandoff forwarded = Assert.Single(inner.Handoffs);
        Assert.NotNull(forwarded.ConfirmedPath);
        Assert.Equal(new GridPosition(10, 10), forwarded.ConfirmedPath!.StartCell);
        Assert.Equal(new GridPosition(10, 12), forwarded.ConfirmedPath.GoalCell);
        Assert.Equal(1, planner.PlanCount);

        fleet.Step();

        Assert.Equal(1, planner.PlanCount);
        Assert.Equal(1, fleet.PreparedPathAcceptedCount);
        Assert.Equal(0, fleet.PreparedPathRejectedCount);
        Assert.NotEmpty(fleet.GetSnapshot().Robots[0].RemainingPath);
    }

    [Fact]
    public void BatchedConfirmedPathPort_AppliesAllGoalsBeforeInstallingPaths()
    {
        GridMap map = new(30, 30, 0.55);
        var planner = new CountingPathPlanner();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05,
            pathPlanner: planner);
        foreach ((string id, GridPosition cell) in new[]
                 {
                     ("R01", new GridPosition(10, 10)),
                     ("R02", new GridPosition(10, 11)),
                 })
        {
            WorldPosition center = map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                1.5,
                2.0,
                90.0));
        }

        var port = new BatchedConfirmedPathTaskExecutionPort(fleet);
        port.BeginBatch();
        TaskExecutionHandoffResult first = port.Handoff(
            new TaskExecutionHandoff(
                "T1",
                "R01",
                new GridPosition(5, 5),
                TaskExecutionPhase.ToPickup));
        TaskExecutionHandoffResult second = port.Handoff(
            new TaskExecutionHandoff(
                "T2",
                "R02",
                new GridPosition(5, 15),
                TaskExecutionPhase.ToPickup));

        Assert.True(first.IsAccepted);
        Assert.True(second.IsAccepted);
        Assert.All(
            fleet.GetSnapshot().Robots,
            robot => Assert.Null(robot.GoalCell));

        port.CommitBatch();

        Assert.Equal(0, planner.PlanCount);
        Assert.Equal(0, fleet.PreparedPathCount);
        Assert.All(
            fleet.GetSnapshot().Robots,
            robot => Assert.NotNull(robot.GoalCell));

        fleet.Step();

        Assert.Equal(2, planner.PlanCount);
        Assert.Equal(2, fleet.PreparedPathCount);
        Assert.Equal(2, fleet.PreparedPathAcceptedCount);
        Assert.Equal(0, fleet.PreparedPathRejectedCount);
        Assert.All(
            fleet.GetSnapshot().Robots,
            robot => Assert.NotEmpty(robot.RemainingPath));
    }

    private static Scenario CreateScenario()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create("P1", StationKind.Pickup, new GridPosition(5, 5)),
            Station.Create("D1", StationKind.Drop, new GridPosition(5, 10)),
        });
        var fleet = new FleetSimulation(map, new IntersectionMap(map), 0.05);
        WorldPosition center = map.GetCellCenter(new GridPosition(10, 10));
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        return new Scenario(map, stations, fleet);
    }

    private static void Advance(SortingDispatcher dispatcher, FleetSimulation fleet)
    {
        fleet.Step();
        FleetSnapshot snapshot = fleet.GetSnapshot();
        dispatcher.Step(snapshot.Robots, 0.05, snapshot.SimulatedSeconds);
    }

    private static void Step(SortingDispatcher dispatcher, FleetSimulation fleet) =>
        Advance(dispatcher, fleet);

    private sealed record Scenario(
        GridMap Map,
        StationMap Stations,
        FleetSimulation Fleet);

    private sealed class RecordingExecutionPort(
        FleetSimulation fleet,
        TaskPathPreparationMode pathPreparationMode =
            TaskPathPreparationMode.LeadingRobotOnly)
        : ITaskExecutionCommandPort
    {
        private readonly FleetTaskExecutionPort _inner =
            new(fleet, pathPreparationMode);

        public List<TaskExecutionHandoff> Handoffs { get; } = new();

        public Func<string, SortingTask?>? TaskLookup { get; set; }

        public TaskState? LastStateDuringHandoff { get; private set; }

        public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff)
        {
            Handoffs.Add(handoff);
            LastStateDuringHandoff = TaskLookup?.Invoke(handoff.TaskId)?.State;
            return _inner.Handoff(handoff);
        }
    }

    private sealed class ScriptedExecutionPort(
        FleetSimulation fleet,
        params TaskExecutionHandoffResult[] results) : ITaskExecutionCommandPort
    {
        private readonly FleetTaskExecutionPort _inner = new(fleet);
        private readonly Queue<TaskExecutionHandoffResult> _results = new(results);

        public TaskExecutionHandoffResult Handoff(TaskExecutionHandoff handoff)
        {
            TaskExecutionHandoffResult result = _results.Count > 0
                ? _results.Dequeue()
                : TaskExecutionHandoffResult.Accepted;
            if (result.IsAccepted)
            {
                _inner.Handoff(handoff);
            }

            return result;
        }
    }

    private sealed class CountingPathPlanner : IPathPlanner
    {
        private readonly PathfinderPlanner _inner = new();

        public string AlgorithmId => _inner.AlgorithmId;

        public int PlanCount { get; private set; }

        public PathResult Plan(PathPlanningRequest request)
        {
            PlanCount++;
            return _inner.Plan(request);
        }
    }
}
