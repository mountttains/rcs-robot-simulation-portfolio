using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class TrafficBatchProgressionShadowExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void SortingCenter20_Design_WritesReadOnlyShadowComparison()
    {
        foreach (int seed in new[] { 20261290, 20261291, 20261292 })
        {
            output.WriteLine(Run(seed));
        }
    }

    [Fact]
    public void SortingCenter20_Independent_WritesReadOnlyShadowComparison()
    {
        foreach (int seed in new[] { 20261293, 20261294, 20261295 })
        {
            output.WriteLine(Run(seed));
        }
    }

    private static string Run(int seed)
    {
        (int StartRow, int Count)[] definitions =
        {
            (3, 3),
            (14, 3),
            (19, 4),
            (25, 2),
        };
        GridPosition[][] controls = definitions
            .Select(item => Enumerable.Range(item.StartRow, item.Count)
                .Select(row => new GridPosition(row, 3))
                .ToArray())
            .ToArray();
        GridMap map = ShowcaseVenue.Default.Map;
        var shadowDefinitions =
            new List<TrafficBatchShadowDefinition>();
        for (int index = 0; index < controls.Length; index++)
        {
            GridPosition[] cells = controls[index];
            var exits = new Dictionary<
                GridPosition,
                IReadOnlySet<GridPosition>>();
            foreach (GridPosition cell in cells)
            {
                GridPosition[] adjacent =
                {
                    new(cell.Row - 1, cell.Column),
                    new(cell.Row + 1, cell.Column),
                    new(cell.Row, cell.Column - 1),
                    new(cell.Row, cell.Column + 1),
                };
                exits[cell] = adjacent
                    .Where(target =>
                        map.IsWalkable(target)
                        && !cells.Contains(target))
                    .ToHashSet();
            }
            shadowDefinitions.Add(new TrafficBatchShadowDefinition(
                $"cluster-{index}",
                cells,
                cells.ToHashSet(),
                exits));
        }
        var observer = new TrafficBatchProgressionShadowObserver(
            shadowDefinitions);
        ITrafficScheduler scheduler =
            new CompositeTrafficScheduler(controls
                .Select(control =>
                    (ITrafficScheduler)
                    new CorridorAdmissionTrafficScheduler(
                        control,
                        maxVehiclesInside: 4))
                .ToArray());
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
                        seed),
                fleetTuning: FleetTuningOptions.IntersectionAwareFallback,
                trafficScheduler: scheduler,
                trafficBatchShadowObserver: observer);
        scenario.ConfigureAutoIssue(true);
        var supervisor = new InvariantSupervisor();
        int invariantViolations = 0;
        for (int tick = 0; tick < 1000; tick++)
        {
            scenario.Step();
            invariantViolations += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
        }

        TrafficBatchShadowSnapshot shadow =
            observer.CaptureSnapshot();
        return
            $"EXP0115,{seed}," +
            $"observed={shadow.ObservedTicks}," +
            $"joined={shadow.JoinedCount}," +
            $"proposed={shadow.ProposedCount}," +
            $"committed={shadow.CommittedCount}," +
            $"exited={shadow.ExitedCount}," +
            $"divergences={shadow.DivergenceCount}," +
            $"ownerMismatch={shadow.OwnerMismatchCount}," +
            $"observerFailures={scenario.Fleet.TrafficBatchShadowObserverFailureCount}," +
            $"invariantViolations={invariantViolations}," +
            $"first={shadow.FirstDivergence ?? "none"}," +
            $"last={shadow.LastDivergence ?? "none"}";
    }
}
