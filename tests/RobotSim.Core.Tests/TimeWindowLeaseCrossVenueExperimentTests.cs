using RobotSim.Core.Algorithms;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0105：四场地比较跨拍时间窗租约准入。</summary>
public sealed class TimeWindowLeaseCrossVenueExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;

    [Fact]
    public void SelectableVenues_ComparePersistentLeaseAdmission()
    {
        int[] seeds = { 20261214, 20261215, 20261216 };
        var results = new List<RunResult>();
        foreach (ShowcaseVenue venue in ShowcaseVenue.Selectable)
        {
            foreach (int seed in seeds)
            {
                foreach (bool enabled in new[] { false, true })
                {
                    RunResult result = Run(
                        venue,
                        seed,
                        enabled);
                    results.Add(result);
                    output.WriteLine(
                        $"TIME-WINDOW-LEASE,{venue.Id},{seed}," +
                        $"{(enabled ? "on" : "off")}," +
                        $"{result.Completed},{result.Failed}," +
                        $"{result.Throughput:0.###}," +
                        $"{result.WaitingRobotTicks},{result.Recoveries}," +
                        $"{result.PathPlans},{result.LeaseIssued}," +
                        $"{result.LeaseRenewed},{result.LeaseDeferred}," +
                        $"{result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                }
            }
        }

        foreach (IGrouping<(string Venue, bool Enabled), RunResult> group in
                 results.GroupBy(result =>
                     (result.Venue, result.Enabled)))
        {
            output.WriteLine(
                $"TIME-WINDOW-LEASE-SUMMARY,{group.Key.Venue}," +
                $"{(group.Key.Enabled ? "on" : "off")}," +
                $"completed={group.Average(item => item.Completed):0.###}," +
                $"failed={group.Average(item => item.Failed):0.###}," +
                $"throughput={group.Average(item => item.Throughput):0.###}," +
                $"wait={group.Average(item => item.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(item => item.Recoveries):0.###}," +
                $"plans={group.Average(item => item.PathPlans):0.###}," +
                $"leaseIssued={group.Average(item => item.LeaseIssued):0.###}," +
                $"leaseRenewed={group.Average(item => item.LeaseRenewed):0.###}," +
                $"leaseDeferred={group.Average(item => item.LeaseDeferred):0.###}");
        }
    }

    [Fact]
    public void SmallSample_ComparesDynamicAndFixedEtaWindows()
    {
        RunResult fixedWindow = Run(
            ShowcaseVenue.Default,
            seed: 20261215,
            enabled: true,
            useDynamicEta: false);
        RunResult dynamicWindow = Run(
            ShowcaseVenue.Default,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true);

        output.WriteLine(
            $"TIME-WINDOW-ETA,{fixedWindow.Completed}," +
            $"{fixedWindow.Throughput:0.###}," +
            $"{fixedWindow.WaitingRobotTicks},{fixedWindow.Recoveries}," +
            $"{fixedWindow.LeaseIssued},{fixedWindow.LeaseRenewed}," +
            $"{fixedWindow.LeaseDeferred},{fixedWindow.Conflicts}");
        output.WriteLine(
            $"TIME-WINDOW-ETA,{dynamicWindow.Completed}," +
            $"{dynamicWindow.Throughput:0.###}," +
            $"{dynamicWindow.WaitingRobotTicks}," +
            $"{dynamicWindow.Recoveries}," +
            $"{dynamicWindow.LeaseIssued}," +
            $"{dynamicWindow.LeaseRenewed}," +
            $"{dynamicWindow.LeaseDeferred},{dynamicWindow.Conflicts}");
        Assert.Equal(0, fixedWindow.Conflicts);
        Assert.Equal(0, dynamicWindow.Conflicts);
    }

    [Fact]
    public void WarehouseA_TracesDynamicEtaRecoveryDeltas()
    {
        ShowcaseVenue venue =
            ShowcaseVenue.FindByIdOrFirst("warehouse-a");
        RunResult fixedWindow = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: false);
        RunResult dynamicWindow = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true);

        output.WriteLine(
            $"WAREHOUSE-A-ETA,fixed,{fixedWindow.Completed}," +
            $"{fixedWindow.Throughput:0.###}," +
            $"{fixedWindow.WaitingRobotTicks},{fixedWindow.Recoveries}," +
            $"events={string.Join('|', fixedWindow.RecoveryEvents)}");
        output.WriteLine(
            $"WAREHOUSE-A-ETA,dynamic,{dynamicWindow.Completed}," +
            $"{dynamicWindow.Throughput:0.###}," +
            $"{dynamicWindow.WaitingRobotTicks}," +
            $"{dynamicWindow.Recoveries}," +
            $"events={string.Join('|', dynamicWindow.RecoveryEvents)}");
        Assert.Equal(0, fixedWindow.Conflicts);
        Assert.Equal(0, dynamicWindow.Conflicts);
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int seed,
        bool enabled,
        bool useDynamicEta = true)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount: 20,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: enabled,
                    TimeWindowLease: new TimeWindowLeaseOptions(
                        HorizonCells: 4,
                        SafetyBufferTicks: 2,
                        ValidityTicks: 5,
                        UseDynamicEta: useDynamicEta)));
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
                0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        var recoveryEvents = new List<string>();
        for (int tick = 0; tick < TickLimit; tick++)
        {
            int recoveryCountBefore =
                scenario.Fleet.DeadlockRecoveryCount;
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            conflicts += supervisor.Check(snapshot).Count;
            if (scenario.Fleet.DeadlockRecoveryCount >
                recoveryCountBefore)
            {
                recoveryEvents.Add(
                    $"{tick}:{string.Join(
                        '>',
                        snapshot.DeadlockCycle)}");
            }
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        int completed = tasks.Count(task =>
            task.State == TaskState.Completed);
        TimeWindowLeaseDiagnostics lease =
            scenario.TimeWindowLeaseScheduler?.LeaseTable
                .CaptureDiagnostics() ??
            new TimeWindowLeaseDiagnostics(0, 0, 0, 0, 0, 0);
        return new RunResult(
            venue.Id,
            enabled,
            completed,
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.SimulatedSeconds > 0.0
                ? completed / (metrics.SimulatedSeconds / 60.0)
                : 0.0,
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.PathPlanningCount,
            lease.IssuedCount,
            lease.RenewedCount,
            scenario.TimeWindowLeaseScheduler?.DeferredConflictCount ?? 0,
            Array.AsReadOnly(recoveryEvents.ToArray()),
            conflicts);
    }

    private sealed record RunResult(
        string Venue,
        bool Enabled,
        int Completed,
        int Failed,
        double Throughput,
        long WaitingRobotTicks,
        int Recoveries,
        int PathPlans,
        int LeaseIssued,
        int LeaseRenewed,
        int LeaseDeferred,
        IReadOnlyList<string> RecoveryEvents,
        int Conflicts);
}
