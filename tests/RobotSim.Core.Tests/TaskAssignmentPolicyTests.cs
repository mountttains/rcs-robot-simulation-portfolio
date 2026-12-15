using RobotSim.Core.Algorithms;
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
    public void RoundRobinPolicy_SelectsNextRobotAndWrapsStably()
    {
        var policy = new RoundRobinIdleRobotAssignmentPolicy();
        var task = new SortingTask("T0001", "P1", "D1", 0.0);
        var request = new TaskAssignmentRequest(
            task,
            new WorldPosition(5.0, 5.0),
            new[]
            {
                CreateRobot("R03", 9.0, 9.0),
                CreateRobot("R01", 1.0, 1.0),
                CreateRobot("R02", 5.0, 5.0),
            });

        Assert.Equal(
            "R01",
            policy.SelectRobot(request));
        Assert.Equal(
            "R02",
            policy.SelectRobot(request with
            {
                LastAssignedRobotId = "R01",
            }));
        Assert.Equal(
            "R03",
            policy.SelectRobot(request with
            {
                LastAssignedRobotId = "R02",
            }));
        Assert.Equal(
            "R01",
            policy.SelectRobot(request with
            {
                LastAssignedRobotId = "R03",
            }));
    }

    [Fact]
    public void RoundRobinPolicy_SkipsBusyIdsAndUsesNextIdAfterWrappedCursor()
    {
        var policy = new RoundRobinIdleRobotAssignmentPolicy();
        var task = new SortingTask("T0001", "P1", "D1", 0.0);
        var request = new TaskAssignmentRequest(
            task,
            new WorldPosition(5.0, 5.0),
            new[]
            {
                CreateRobot("R01", 1.0, 1.0),
                CreateRobot("R04", 9.0, 9.0),
            })
        {
            LastAssignedRobotId = "R03",
        };

        Assert.Equal("R04", policy.SelectRobot(request));
        Assert.Equal(
            "R01",
            policy.SelectRobot(request with
            {
                LastAssignedRobotId = "R04",
            }));
    }

    [Fact]
    public void LeastAssignedPolicy_PrioritizesFairnessThenDistance()
    {
        var policy =
            new LeastAssignedNearestIdleRobotAssignmentPolicy();
        var task = new SortingTask("T0001", "P1", "D1", 0.0);
        var request = new TaskAssignmentRequest(
            task,
            new WorldPosition(5.0, 5.0),
            new[]
            {
                CreateRobot("R01", 5.0, 6.0),
                CreateRobot("R02", 30.0, 30.0),
                CreateRobot("R03", 20.0, 20.0),
            })
        {
            AssignmentCounts = new Dictionary<string, int>
            {
                ["R01"] = 2,
                ["R02"] = 1,
                ["R03"] = 1,
            },
        };

        Assert.Equal("R03", policy.SelectRobot(request));
        Assert.Equal(
            "R01",
            policy.SelectRobot(request with
            {
                AssignmentCounts = new Dictionary<string, int>
                {
                    ["R01"] = 1,
                    ["R02"] = 1,
                    ["R03"] = 1,
                },
            }));
    }

    [Fact]
    public void TrafficAwarePolicy_PrioritizesFairnessThenEstimatedTime()
    {
        var policy =
            new LeastAssignedTrafficAwareIdleRobotAssignmentPolicy();
        var task = new SortingTask("T0001", "P1", "D1", 0.0);
        var request = new TaskAssignmentRequest(
            task,
            new WorldPosition(5.0, 5.0),
            new[]
            {
                CreateRobot("R01", 5.0, 6.0),
                CreateRobot("R02", 10.0, 10.0),
                CreateRobot("R03", 20.0, 20.0),
            })
        {
            AssignmentCounts = new Dictionary<string, int>
            {
                ["R01"] = 1,
                ["R02"] = 1,
                ["R03"] = 2,
            },
            EstimatedTravelSecondsByRobot =
                new Dictionary<string, double>
                {
                    ["R01"] = 12.0,
                    ["R02"] = 4.0,
                    ["R03"] = 1.0,
                },
        };

        Assert.Equal("R02", policy.SelectRobot(request));
        Assert.Equal(
            "R03",
            policy.SelectRobot(request with
            {
                AssignmentCounts = new Dictionary<string, int>
                {
                    ["R01"] = 2,
                    ["R02"] = 2,
                    ["R03"] = 2,
                },
            }));
    }

    [Fact]
    public void FairnessBoundedPolicy_AllowsOnlySignificantBoundedEtaCatchUp()
    {
        var policy =
            new FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                new FairnessBoundedTrafficAwareAssignmentOptions(
                    MaxAssignmentCountLead: 1,
                    MinimumEtaSavingSeconds: 5.0));
        var task = new SortingTask("T0001", "P1", "D1", 0.0);
        var request = new TaskAssignmentRequest(
            task,
            new WorldPosition(5.0, 5.0),
            new[]
            {
                CreateRobot("R01", 5.0, 6.0),
                CreateRobot("R02", 20.0, 20.0),
            })
        {
            AssignmentCounts = new Dictionary<string, int>
            {
                ["R01"] = 1,
                ["R02"] = 2,
            },
            EstimatedTravelSecondsByRobot =
                new Dictionary<string, double>
                {
                    ["R01"] = 20.0,
                    ["R02"] = 4.0,
                },
        };

        Assert.Equal("R02", policy.SelectRobot(request));
        Assert.Equal(
            "R01",
            policy.SelectRobot(request with
            {
                AssignmentCounts = new Dictionary<string, int>
                {
                    ["R01"] = 1,
                    ["R02"] = 3,
                },
            }));
        Assert.Equal(
            "R01",
            new FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                new FairnessBoundedTrafficAwareAssignmentOptions(
                    MaxAssignmentCountLead: 1,
                    MinimumEtaSavingSeconds: 20.0))
                .SelectRobot(request));
        Assert.Equal(
            "R01",
            new FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                new FairnessBoundedTrafficAwareAssignmentOptions(
                    MaxAssignmentCountLead: 0,
                    MinimumEtaSavingSeconds: 5.0))
                .SelectRobot(request));
    }

    [Fact]
    public void FairnessBoundedPolicy_IsCreatableByStableId()
    {
        var options =
            new FairnessBoundedTrafficAwareAssignmentOptions(
                MaxAssignmentCountLead: 2,
                MinimumEtaSavingSeconds: 7.5);
        FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy policy =
            Assert.IsType<
                FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy>(
            TaskAssignmentPolicyFactory.CreateById(
                nameof(FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy),
                options));

        Assert.Equal(options, policy.Options);
    }

    [Fact]
    public void ScenarioComposition_PassesTuningToBoundedFairnessPolicy()
    {
        AlgorithmProfile profile =
            AlgorithmProfile.SortingApplicationDefault
                .WithTaskAssignmentPolicyId(
                    nameof(
                        FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy));
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 4,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                profile,
                scenarioTuning: new ScenarioTuningOptions(
                    AssignmentFairnessMaxAssignmentCountLead: 2,
                    AssignmentMinimumEtaSavingSeconds: 7.5));

        FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy policy =
            Assert.IsType<
                FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy>(
                scenario.Dispatcher.AssignmentPolicy);
        Assert.Equal(2, policy.Options.MaxAssignmentCountLead);
        Assert.Equal(7.5, policy.Options.MinimumEtaSavingSeconds);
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
    public void RoundRobinPolicy_ReachesLeftAndRightIdleRobots()
    {
        var map = new GridMap(30, 30, 0.55);
        var stations = new StationMap(new[]
        {
            Station.Create(
                "P1",
                StationKind.Pickup,
                new GridPosition(5, 5),
                2.0,
                1),
            Station.Create(
                "P2",
                StationKind.Pickup,
                new GridPosition(5, 20),
                2.0,
                1),
            Station.Create(
                "D1",
                StationKind.Drop,
                new GridPosition(24, 5)),
            Station.Create(
                "D2",
                StationKind.Drop,
                new GridPosition(24, 20)),
            Station.Create(
                "D3",
                StationKind.Drop,
                new GridPosition(24, 10)),
            Station.Create(
                "D4",
                StationKind.Drop,
                new GridPosition(24, 15)),
            Station.Create(
                "D5",
                StationKind.Drop,
                new GridPosition(24, 25)),
            Station.Create(
                "D6",
                StationKind.Drop,
                new GridPosition(24, 28)),
        });
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            0.05);
        AddRobot(fleet, map, "R01", new GridPosition(10, 5));
        AddRobot(fleet, map, "R02", new GridPosition(10, 8));
        AddRobot(fleet, map, "R03", new GridPosition(10, 12));
        AddRobot(fleet, map, "R04", new GridPosition(18, 20));
        AddRobot(fleet, map, "R05", new GridPosition(18, 23));
        AddRobot(fleet, map, "R06", new GridPosition(18, 26));
        var dispatcher = new SortingDispatcher(
            fleet,
            map,
            stations,
            assignmentPolicy:
                new RoundRobinIdleRobotAssignmentPolicy());
        SortingTask[] tasks =
        [
            dispatcher.CreateTask("P1", "D1", 0.0),
            dispatcher.CreateTask("P2", "D2", 0.0),
            dispatcher.CreateTask("P1", "D3", 0.0),
            dispatcher.CreateTask("P2", "D4", 0.0),
            dispatcher.CreateTask("P1", "D5", 0.0),
            dispatcher.CreateTask("P2", "D6", 0.0),
        ];

        var assigned = new HashSet<string>(StringComparer.Ordinal);
        for (int tick = 0; tick < 2_000 && assigned.Count < 6; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                0.05,
                snapshot.SimulatedSeconds);
            foreach (SortingTask task in tasks)
            {
                if (task.AssignedRobotId is { } robotId)
                {
                    assigned.Add(robotId);
                }
            }
        }

        Assert.Equal(
            new[] { "R01", "R02", "R03", "R04", "R05", "R06" },
            assigned.Order(StringComparer.Ordinal));
        TaskRepositoryState state =
            dispatcher.CaptureTaskRepositoryState();
        Assert.NotNull(state.LastAssignedRobotId);
        Assert.Equal(
            new[] { "R01", "R02", "R03", "R04", "R05", "R06" },
            state.RobotAssignmentCounts
                .OrderBy(count => count.RobotId, StringComparer.Ordinal)
                .Select(count => count.RobotId));
        Assert.All(
            state.RobotAssignmentCounts,
            count => Assert.Equal(1, count.Count));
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
