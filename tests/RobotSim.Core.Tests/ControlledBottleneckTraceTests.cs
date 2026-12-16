using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class ControlledBottleneckTraceTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter20_CollectsNaturalBottleneckEntriesAndWaitCells()
    {
        GridPosition[] control = Enumerable.Range(2, 27)
            .Select(row => new GridPosition(row, 3))
            .ToArray();
        var scheduler = new CorridorAdmissionTrafficScheduler(
            control,
            maxVehiclesInside: 4);
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        20261290),
                fleetTuning: FleetTuningOptions.IntersectionAwareFallback,
                trafficScheduler: scheduler);
        scenario.ConfigureAutoIssue(true);
        var previousCells =
            new Dictionary<string, GridPosition>(
                StringComparer.Ordinal);
        var entries =
            new Dictionary<(GridPosition From, GridPosition To), int>();
        var waitCells = new Dictionary<GridPosition, int>();
        for (int tick = 0; tick < 1000; tick++)
        {
            scenario.Step();
            foreach (AgvSnapshot robot in
                     scenario.Fleet.GetSnapshot().Robots)
            {
                if (previousCells.TryGetValue(
                        robot.RobotId,
                        out GridPosition previous)
                    && previous != robot.Cell)
                {
                    if (previous.Column != 3
                        && robot.Cell.Column == 3
                        && robot.Cell.Row >= 2
                        && robot.Cell.Row <= 28)
                    {
                        entries[(previous, robot.Cell)] =
                            entries.GetValueOrDefault(
                                (previous, robot.Cell)) + 1;
                    }
                }
                previousCells[robot.RobotId] = robot.Cell;
                if (robot.Cell.Column != 3
                    && robot.State is
                        DispatchState.Waiting
                        or DispatchState.AwaitingReservation)
                {
                    waitCells[robot.Cell] =
                        waitCells.GetValueOrDefault(robot.Cell) + 1;
                }
            }
        }
        output.WriteLine(
            "ENTRIES=" +
            string.Join(
                "|",
                entries.OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key.From.Row)
                    .ThenBy(pair => pair.Key.From.Column)
                    .Select(pair =>
                        $"{pair.Key.From}>{pair.Key.To}:{pair.Value}")));
        output.WriteLine(
            "WAIT=" +
            string.Join(
                "|",
                waitCells.OrderByDescending(pair => pair.Value)
                    .ThenBy(pair => pair.Key.Row)
                    .ThenBy(pair => pair.Key.Column)
                    .Select(pair => $"{pair.Key}:{pair.Value}")));
        Assert.NotEmpty(entries);
    }
}
