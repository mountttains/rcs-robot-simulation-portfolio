using RobotSim.Core.Algorithms;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;

namespace RobotSim.Core.Tests;

public sealed class BlockedEventReplanningTests
{
    [Fact]
    public void DefaultBlockedMode_ReplansAndCompletesWithoutConflict()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        20261214));
        scenario.ConfigureAutoIssue(false);

        IReadOnlyList<Station> pickups =
            scenario.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            scenario.Stations.GetByKind(StationKind.Drop);
        var tasks = new List<SortingTask>(40);
        for (int index = 0; index < 40; index++)
        {
            tasks.Add(scenario.Dispatcher.CreateTask(
                pickups[index % pickups.Count].Id,
                drops[(index + 1) % drops.Count].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < 4000; tick++)
        {
            scenario.Step();
            conflicts += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        Assert.Equal(RobotDefaults.SimulationStepSeconds, scenario.Fleet.StepSeconds);
        Assert.All(tasks, task => Assert.Equal(TaskState.Completed, task.State));
        Assert.Equal(0, conflicts);
        Assert.True(metrics.EventReplanInstalledCount > 0);
    }
}
