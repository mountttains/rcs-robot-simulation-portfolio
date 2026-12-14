using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class ApplicationDeadlockRegressionTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingApplication_TwentyIdleRobots_OneTaskStillCompletes()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                SortingScenario.DefaultRobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    InitialRobotPlacementOptions.StratifiedByWorkArea,
                assignmentPolicy:
                    new LeastAssignedNearestIdleRobotAssignmentPolicy());
        scenario.ConfigureAutoIssue(false);
        Station pickup = scenario.Stations.GetByKind(StationKind.Pickup)
            .First();
        Station drop = scenario.Stations.GetByKind(StationKind.Drop)
            .Last();
        SortingTask task = scenario.Dispatcher.CreateTask(
            pickup.Id,
            drop.Id,
            0.0);

        for (int tick = 0; tick < 6000 && !task.IsTerminal; tick++)
        {
            scenario.Step();
            if (tick % 500 != 0)
            {
                continue;
            }

            string robotState = task.AssignedRobotId is { } robotId
                ? scenario.Fleet.GetSnapshot().Robots
                    .Where(robot => robot.RobotId == robotId)
                    .Select(robot =>
                        $"{robot.RobotId}@{robot.Cell}:{robot.State}:" +
                        $"wait={robot.WaitingForRobotId ?? "-"}:" +
                        $"blocked={robot.BlockedCell}:path=" +
                        $"{string.Join(",", robot.RemainingPath)}")
                    .SingleOrDefault() ?? $"{robotId}:missing"
                : "unassigned";
            output.WriteLine(
                $"tick={tick} task={task.State} robot={robotState} " +
                $"deadlock={string.Join(",", scenario.Fleet.GetSnapshot().DeadlockCycle)}");
        }

        Assert.True(
            task.IsTerminal,
            $"单任务未在 6000 tick 内完成：state={task.State}, " +
            $"robot={task.AssignedRobotId}, failure={task.LastFailureCode}");
        Assert.Equal(TaskState.Completed, task.State);
    }
}
