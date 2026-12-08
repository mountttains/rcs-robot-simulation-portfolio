using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0040：阻塞关系持续超过阈值后的事件重规划。</summary>
public sealed class PersistentBlockReplanExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;

    [Fact]
    public void AllVenues_ComparePersistentBlockThresholds()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "all-wait-cleared",
                EventDriven: true,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "persistent-block-60",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 60),
            new(
                "persistent-block-120",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 120),
            new(
                "persistent-block-240",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 240),
            new(
                "persistent-block-120-skip-unchanged",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 120,
                ReplacementPolicy:
                    EventReplanReplacementPolicy.SkipUnchanged),
        };
        List<RunResult> runs = RunAllVenues(
            robotCounts,
            seeds,
            variants);

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        foreach (Variant variant in variants.Skip(2))
        {
            WriteComparison(
                runs,
                "first-only",
                variant.Id,
                "PERSISTENT-REPLAN");
        }
    }

    [Fact]
    public void AllVenues_CompareCombinedWaitAndPersistentEvents()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "all-wait-cleared",
                EventDriven: true,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "persistent-block-60",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 60),
            new(
                "combined-60",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 60),
            new(
                "combined-120",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120),
        };
        List<RunResult> runs = RunAllVenues(
            robotCounts,
            seeds,
            variants);

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        WriteComparison(
            runs,
            "first-only",
            "combined-60",
            "COMBINED-EVENT");
        WriteComparison(
            runs,
            "first-only",
            "combined-120",
            "COMBINED-EVENT");
        WriteComparison(
            runs,
            "all-wait-cleared",
            "combined-60",
            "COMBINED-EVENT");
        WriteComparison(
            runs,
            "all-wait-cleared",
            "combined-120",
            "COMBINED-EVENT");
        WriteComparison(
            runs,
            "persistent-block-60",
            "combined-60",
            "COMBINED-EVENT");
    }

    [Fact]
    public void AllVenues_CompareLowerCostQualityGate()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "all-wait-cleared",
                EventDriven: true,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "all-wait-quality",
                EventDriven: true,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost),
            new(
                "persistent-block-60",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 60),
            new(
                "persistent-block-60-quality",
                EventDriven: true,
                EventReplanTrigger.PersistentBlock,
                BlockedTicks: 60,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost),
            new(
                "combined-120",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120),
            new(
                "combined-120-quality",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost),
        };
        List<RunResult> runs = RunAllVenues(
            robotCounts,
            seeds,
            variants);

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        WriteComparison(
            runs,
            "all-wait-cleared",
            "all-wait-quality",
            "QUALITY-GATE");
        WriteComparison(
            runs,
            "persistent-block-60",
            "persistent-block-60-quality",
            "QUALITY-GATE");
        WriteComparison(
            runs,
            "combined-120",
            "combined-120-quality",
            "QUALITY-GATE");
        WriteComparison(
            runs,
            "first-only",
            "all-wait-quality",
            "QUALITY-GATE");
        WriteComparison(
            runs,
            "first-only",
            "persistent-block-60-quality",
            "QUALITY-GATE");
        WriteComparison(
            runs,
            "first-only",
            "combined-120-quality",
            "QUALITY-GATE");
    }

    [Fact]
    public void AllVenues_CompareQualityGateReplanBudgets()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "quality-unlimited",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost),
            new(
                "quality-budget-1",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost,
                MaxReplansPerGoal: 1),
            new(
                "quality-budget-2",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost,
                MaxReplansPerGoal: 2),
            new(
                "quality-budget-4",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost,
                MaxReplansPerGoal: 4),
        };
        List<RunResult> runs = RunAllVenues(
            robotCounts,
            seeds,
            variants);

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        WriteComparison(
            runs,
            "first-only",
            "quality-unlimited",
            "QUALITY-BUDGET");
        foreach (string budget in new[]
                 {
                     "quality-budget-1",
                     "quality-budget-2",
                     "quality-budget-4",
                 })
        {
            WriteComparison(
                runs,
                "quality-unlimited",
                budget,
                "QUALITY-BUDGET");
            WriteComparison(
                runs,
                "first-only",
                budget,
                "QUALITY-BUDGET");
        }
    }

    [Fact]
    public void AllVenues_ComparePeerPressureQualitySignals()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                EventReplanTrigger.AnyWaitCleared,
                BlockedTicks: 120),
            new(
                "combined-120-accept-any",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120),
            new(
                "combined-120-objective-quality",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerObjectiveCost),
            new(
                "combined-120-peer-quality",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy.RequireLowerPeerPathPressure),
            new(
                "combined-120-objective-or-peer-quality",
                EventDriven: true,
                EventReplanTrigger.WaitClearedOrPersistentBlock,
                BlockedTicks: 120,
                QualityPolicy:
                    EventReplanQualityPolicy
                        .RequireLowerObjectiveCostOrPeerPathPressure),
        };
        List<RunResult> runs = RunAllVenues(
            robotCounts,
            seeds,
            variants);

        Assert.Equal(
            ShowcaseVenue.All.Count * robotCounts.Length * 2 *
            seeds.Length * variants.Length,
            runs.Count);
        Assert.All(runs, run => Assert.Equal(0, run.Conflicts));

        foreach (string candidate in new[]
                 {
                     "combined-120-accept-any",
                     "combined-120-objective-quality",
                     "combined-120-peer-quality",
                     "combined-120-objective-or-peer-quality",
                 })
        {
            WriteComparison(
                runs,
                "first-only",
                candidate,
                "PEER-QUALITY");
        }

        WriteComparison(
            runs,
            "combined-120-accept-any",
            "combined-120-peer-quality",
            "PEER-QUALITY");
        WriteComparison(
            runs,
            "combined-120-accept-any",
            "combined-120-objective-or-peer-quality",
            "PEER-QUALITY");
        WriteComparison(
            runs,
            "combined-120-objective-quality",
            "combined-120-objective-or-peer-quality",
            "PEER-QUALITY");
    }

    private void WriteComparison(
        IReadOnlyList<RunResult> runs,
        string baselineId,
        string candidateId,
        string outputPrefix)
    {
        var pairs = runs
            .GroupBy(run => (
                run.VenueId,
                run.RobotCount,
                run.TaskFlow,
                run.Seed))
            .Select(group => (
                Baseline: group.Single(run =>
                    run.VariantId == baselineId),
                AllWait: group.SingleOrDefault(run =>
                    run.VariantId == "all-wait-cleared"),
                Candidate: group.Single(run =>
                    run.VariantId == candidateId)))
            .ToArray();
        int improved = pairs.Count(pair =>
            pair.Candidate.Completed > pair.Baseline.Completed);
        int regressed = pairs.Count(pair =>
            pair.Candidate.Completed < pair.Baseline.Completed);
        string versusAllWaitCompletedDelta = pairs.Any(pair =>
                pair.AllWait is null)
            ? "n/a"
            : $"{pairs.Average(pair => pair.Candidate.Completed - pair.AllWait!.Completed):0.###}";
        output.WriteLine(
            $"{outputPrefix},{baselineId}->{candidateId}," +
            $"pairs={pairs.Length}," +
            $"improved={improved},regressed={regressed}," +
            $"tied={pairs.Length - improved - regressed}," +
            $"completedDelta={pairs.Average(pair => pair.Candidate.Completed - pair.Baseline.Completed):0.###}," +
            $"waitingDelta={pairs.Average(pair => pair.Candidate.WaitingTicks - pair.Baseline.WaitingTicks):0.###}," +
            $"distanceDelta={pairs.Average(pair => pair.Candidate.Distance - pair.Baseline.Distance):0.###}," +
            $"planMsDelta={pairs.Average(pair => pair.Candidate.PlanMilliseconds - pair.Baseline.PlanMilliseconds):0.###}," +
            $"planCountDelta={pairs.Average(pair => pair.Candidate.PlanningCount - pair.Baseline.PlanningCount):0.###}," +
            $"eventReplanDelta={pairs.Average(pair => pair.Candidate.EventReplans - pair.Baseline.EventReplans):0.###}," +
            $"installedDelta={pairs.Average(pair => pair.Candidate.InstalledReplans - pair.Baseline.InstalledReplans):0.###}," +
            $"skippedNoOpDelta={pairs.Average(pair => pair.Candidate.SkippedUnchanged - pair.Baseline.SkippedUnchanged):0.###}," +
            $"qualityRejectedDelta={pairs.Average(pair => pair.Candidate.QualityRejected - pair.Baseline.QualityRejected):0.###}," +
            $"recoveryDelta={pairs.Average(pair => pair.Candidate.Recoveries - pair.Baseline.Recoveries):0.###}," +
            $"versusAllWaitCompletedDelta=" +
            $"{versusAllWaitCompletedDelta}");

        foreach (var regression in pairs
                     .Where(pair =>
                         pair.Candidate.Completed <
                         pair.Baseline.Completed)
                     .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Baseline.RobotCount)
                     .ThenBy(pair => pair.Baseline.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Baseline.Seed))
        {
            output.WriteLine(
                $"{outputPrefix}-REGRESSION," +
                $"{baselineId}->{candidateId}," +
                $"{regression.Baseline.VenueId}," +
                $"{regression.Baseline.RobotCount}," +
                $"{regression.Baseline.TaskFlow}," +
                $"{regression.Baseline.Seed}," +
                $"{regression.Baseline.Completed}," +
                $"{regression.Candidate.Completed}," +
                $"{regression.Candidate.EventReplans}," +
                $"{regression.Candidate.InstalledReplans}," +
                $"{regression.Candidate.SkippedUnchanged}," +
                $"{regression.Candidate.QualityRejected}");
        }
    }

    private static List<RunResult> RunAllVenues(
        int[] robotCounts,
        int[] seeds,
        Variant[] variants)
    {
        var runs = new List<RunResult>();
        foreach (ShowcaseVenue venue in ShowcaseVenue.All)
        {
            foreach (int robotCount in robotCounts)
            {
                int lightTaskCount = Math.Min(8, robotCount * 2);
                int denseTaskCount = Math.Max(8, robotCount * 2);
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (lightTaskCount, "light"),
                             (denseTaskCount, "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (Variant variant in variants)
                        {
                            runs.Add(Run(
                                venue,
                                robotCount,
                                taskCount,
                                taskFlow,
                                seed,
                                variant));
                        }
                    }
                }
            }
        }

        return runs;
    }

    private static RunResult Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        string taskFlow,
        int seed,
        Variant variant)
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 0,
                EventDrivenReplanning = variant.EventDriven,
                EventReplanCooldownTicks = 60,
                EventReplanTrigger = variant.Trigger,
                EventReplanReplacementPolicy =
                    variant.ReplacementPolicy,
                EventReplanBlockedTicks = variant.BlockedTicks,
                EventReplanQualityPolicy = variant.QualityPolicy,
                MaxEventReplansPerGoal = variant.MaxReplansPerGoal,
            };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            StepSeconds,
            tuning);
        var occupied = new HashSet<GridPosition>();
        for (int i = 0; i < robotCount; i++)
        {
            GridPosition cell = i < venue.StandbyCells.Count
                ? venue.StandbyCells[i]
                : FindNextFree(venue.Map, occupied);
            occupied.Add(cell);
            WorldPosition center = venue.Map.GetCellCenter(cell);
            fleet.AddRobot(new AgvRobot(
                $"R{i + 1:00}",
                new Pose2D(center.XMeters, center.YMeters, 0.0),
                RobotDefaults.MaxSpeedMps,
                2.0,
                90.0));
        }

        var dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false));
        IReadOnlyList<Station> pickups =
            venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            venue.Stations.GetByKind(StationKind.Drop);
        var random = new Random(seed);
        var tasks = new List<SortingTask>(taskCount);
        for (int i = 0; i < taskCount; i++)
        {
            tasks.Add(dispatcher.CreateTask(
                pickups[random.Next(pickups.Count)].Id,
                drops[random.Next(drops.Count)].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(
                snapshot.Robots,
                StepSeconds,
                snapshot.SimulatedSeconds);
            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        return new RunResult(
            venue.Id,
            robotCount,
            taskFlow,
            seed,
            variant.Id,
            tasks.Count(task => task.State == TaskState.Completed),
            metrics.WaitingRobotTicks,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalPathPlanningMilliseconds,
            metrics.PathPlanningCount,
            metrics.EventReplanAttemptCount,
            metrics.EventReplanInstalledCount,
            metrics.EventReplanSkippedUnchangedCount,
            metrics.EventReplanQualityRejectedCount,
            metrics.DeadlockRecoveryCount,
            conflicts);
    }

    private static GridPosition FindNextFree(
        GridMap map,
        HashSet<GridPosition> occupied)
    {
        for (int row = 0; row < map.Rows; row++)
        {
            for (int column = 0; column < map.Columns; column++)
            {
                var cell = new GridPosition(row, column);
                if (map.IsWalkable(cell) && !occupied.Contains(cell))
                {
                    return cell;
                }
            }
        }

        throw new InvalidOperationException("地图没有足够空闲格。");
    }

    private sealed record Variant(
        string Id,
        bool EventDriven,
        EventReplanTrigger Trigger,
        int BlockedTicks,
        EventReplanReplacementPolicy ReplacementPolicy =
            EventReplanReplacementPolicy.AlwaysReplace,
        EventReplanQualityPolicy QualityPolicy =
            EventReplanQualityPolicy.AcceptAny,
        int MaxReplansPerGoal = int.MaxValue);

    private sealed record RunResult(
        string VenueId,
        int RobotCount,
        string TaskFlow,
        int Seed,
        string VariantId,
        int Completed,
        long WaitingTicks,
        double Distance,
        double PlanMilliseconds,
        int PlanningCount,
        int EventReplans,
        int InstalledReplans,
        int SkippedUnchanged,
        int QualityRejected,
        int Recoveries,
        int Conflicts);
}
