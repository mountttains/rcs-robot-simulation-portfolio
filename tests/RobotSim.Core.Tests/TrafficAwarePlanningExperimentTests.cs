using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>
/// EXP-0009 的确定性 Core 探针。只改变 TrafficAwarePlanning，其余配置完全一致。
/// </summary>
public sealed class TrafficAwarePlanningExperimentTests(ITestOutputHelper output)
{
    [Fact]
    public void SameScenarios_CompareTrafficAwareAndBaseline()
    {
        ShowcaseVenue[] venues =
        {
            ShowcaseVenue.All.First(v => v.Id == "sorting-center"),
            ShowcaseVenue.All.First(v => v.Id == "gateway"),
            ShowcaseVenue.All.First(v => v.Id == "rack-aisle"),
            ShowcaseVenue.All.First(v => v.Id == "loop"),
        };

        var records = new List<ExperimentRun>();
        foreach (ShowcaseVenue venue in venues)
        {
            ExperimentRun baseline = Run(venue, trafficAware: false);
            ExperimentRun aware = Run(venue, trafficAware: true);
            ExperimentRun repeat = Run(venue, trafficAware: true);

            Assert.Equal(aware.Completed, repeat.Completed);
            Assert.Equal(aware.Failed, repeat.Failed);
            Assert.Equal(aware.Cancelled, repeat.Cancelled);
            Assert.Equal(aware.Distance, repeat.Distance, precision: 9);
            Assert.Equal(aware.WaitingTicks, repeat.WaitingTicks);
            Assert.Equal(aware.Rejections, repeat.Rejections);
            Assert.Equal(aware.Recoveries, repeat.Recoveries);
            Assert.True(
                aware.Conflicts == 0,
                aware.FirstConflict ??
                aware.FirstOwnershipGap ??
                $"{aware.Conflicts} 个不变量违反，但没有首项诊断。");
            records.Add(baseline);
            records.Add(aware);
        }

        foreach (ExperimentRun record in records)
        {
            output.WriteLine(
                $"{record.VenueId},{record.TrafficAware},{record.Completed},{record.Failed}," +
                $"{record.Cancelled},{record.Distance:0.###},{record.WaitingTicks}," +
                $"{record.Rejections},{record.Recoveries},{record.PlanMilliseconds:0.###}");
        }

        Assert.Equal(venues.Length * 2, records.Count);
    }

    [Fact]
    public void RobotCountAndTaskFlowSensitivity_ProducesBoundedComparisonData()
    {
        ShowcaseVenue[] venues =
        {
            ShowcaseVenue.All.First(v => v.Id == "sorting-center"),
            ShowcaseVenue.All.First(v => v.Id == "gateway"),
            ShowcaseVenue.All.First(v => v.Id == "rack-aisle"),
            ShowcaseVenue.All.First(v => v.Id == "loop"),
        };
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var records = new List<ExperimentRun>();
        var conflictRecords = new List<ExperimentRun>();
        var ownershipGapRecords = new List<ExperimentRun>();

        foreach (ShowcaseVenue venue in venues)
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
                        foreach (bool trafficAware in new[] { false, true })
                        {
                            ExperimentRun record = Run(
                                venue,
                                trafficAware,
                                robotCount,
                                taskCount,
                                tickLimit: 4000,
                                taskFlow: taskFlow,
                                seed: seed);
                            Assert.InRange(
                                record.Completed + record.Failed + record.Cancelled,
                                0,
                                taskCount);
                            records.Add(record);
                            if (record.Conflicts > 0)
                            {
                                conflictRecords.Add(record);
                            }
                            if (record.FirstOwnershipGap is not null)
                            {
                                ownershipGapRecords.Add(record);
                            }
                        }
                    }
                }
            }
        }

        foreach (ExperimentRun record in records)
        {
            output.WriteLine(
                $"SENS,{record.VenueId},{record.RobotCount},{record.TaskCount},{record.TaskFlow}," +
                $"{record.Seed},{record.P95CompletionSeconds:0.###}," +
                $"{record.TrafficAware},{record.Completed},{record.Failed},{record.Cancelled}," +
                $"{record.Distance:0.###},{record.WaitingTicks},{record.Rejections}," +
                $"{record.Recoveries},{record.PlanMilliseconds:0.###}," +
                $"{record.TrafficAwareFallbacks},{record.Conflicts}," +
                $"{record.FirstOwnershipGap},{record.FirstConflict}");
        }

        var comparisons = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskFlow,
                record.Seed))
            .Select(group => (
                Baseline: group.Single(record => !record.TrafficAware),
                Aware: group.Single(record => record.TrafficAware)))
            .ToArray();
        int improved = comparisons.Count(pair => pair.Aware.Completed > pair.Baseline.Completed);
        int regressed = comparisons.Count(pair => pair.Aware.Completed < pair.Baseline.Completed);
        int tied = comparisons.Count(pair => pair.Aware.Completed == pair.Baseline.Completed);
        double averageWaitingDelta = comparisons.Average(
            pair => pair.Aware.WaitingTicks - pair.Baseline.WaitingTicks);
        output.WriteLine(
            $"SENS-SUMMARY,pairs={comparisons.Length},improved={improved}," +
            $"regressed={regressed},tied={tied}," +
            $"averageWaitingDelta={averageWaitingDelta:0.###}," +
            $"baselineP95={AverageP95(comparisons.Select(pair => pair.Baseline)):0.###}," +
            $"awareP95={AverageP95(comparisons.Select(pair => pair.Aware)):0.###}");
        foreach (var regression in comparisons
                     .Where(pair => pair.Aware.Completed < pair.Baseline.Completed)
                     .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Baseline.RobotCount)
                     .ThenBy(pair => pair.Baseline.TaskFlow, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Baseline.Seed))
        {
            output.WriteLine(
                $"SENS-REGRESSION,{regression.Baseline.VenueId}," +
                $"{regression.Baseline.RobotCount},{regression.Baseline.TaskFlow}," +
                $"{regression.Baseline.Seed},{regression.Baseline.Completed}," +
                $"{regression.Aware.Completed},{regression.Baseline.WaitingTicks}," +
                $"{regression.Aware.WaitingTicks}");
        }
        foreach (var group in comparisons
                     .GroupBy(pair => (
                         pair.Baseline.VenueId,
                         pair.Baseline.RobotCount,
                         pair.Baseline.TaskFlow))
                     .OrderBy(group => group.Key.VenueId, StringComparer.Ordinal)
                     .ThenBy(group => group.Key.RobotCount)
                     .ThenBy(group => group.Key.TaskFlow, StringComparer.Ordinal))
        {
            ExperimentRun[] baselines = group
                .Select(pair => pair.Baseline)
                .ToArray();
            ExperimentRun[] awares = group
                .Select(pair => pair.Aware)
                .ToArray();
            output.WriteLine(
                $"SENS-GROUP,{group.Key.VenueId},{group.Key.RobotCount},{group.Key.TaskFlow}," +
                $"baselineCompleted={baselines.Average(run => run.Completed):0.###}," +
                $"awareCompleted={awares.Average(run => run.Completed):0.###}," +
                $"baselineWait={baselines.Average(run => run.WaitingTicks):0.###}," +
                $"awareWait={awares.Average(run => run.WaitingTicks):0.###}," +
                $"baselineP95={AverageP95(baselines):0.###}," +
                $"awareP95={AverageP95(awares):0.###}," +
                $"baselinePlanMs={baselines.Average(run => run.PlanMilliseconds):0.###}," +
                $"awarePlanMs={awares.Average(run => run.PlanMilliseconds):0.###}," +
                $"awareFallbacks={awares.Sum(run => run.TrafficAwareFallbacks)}");
        }

        Assert.Equal(venues.Length * robotCounts.Length * 2 * seeds.Length * 2, records.Count);
        Assert.Equal(venues.Length * robotCounts.Length * 2 * seeds.Length, comparisons.Length);
        Assert.True(
            conflictRecords.Count == 0,
            "以下运行出现同格冲突：" + string.Join(
                "; ",
                conflictRecords.Select(record =>
                    $"{record.VenueId}/{record.RobotCount}车/{record.TaskFlow}/" +
                    $"seed={record.Seed}/aware={record.TrafficAware}/{record.Conflicts}次")));
        Assert.True(
            ownershipGapRecords.Count == 0,
            "以下运行出现机器人所在格未被自己持有：" + string.Join(
                "; ",
                ownershipGapRecords.Select(record =>
                    $"{record.VenueId}/{record.RobotCount}车/{record.TaskFlow}/" +
                    $"seed={record.Seed}/aware={record.TrafficAware}:" +
                    $"{record.FirstOwnershipGap}")));
    }

    private static ExperimentRun Run(
        ShowcaseVenue venue,
        bool trafficAware,
        int robotCount = 4,
        int taskCount = 16,
        int tickLimit = 5000,
        string taskFlow = "standard",
        int? seed = null)
    {
        const double stepSeconds = 0.05;
        FleetTuningOptions tuning = FleetTuningOptions.EfficiencyFirst with
        {
            TrafficAwarePlanning = trafficAware,
        };
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            tuning);
        var occupied = new HashSet<GridPosition>();
        foreach (GridPosition cell in venue.StandbyCells.Take(robotCount))
        {
            occupied.Add(cell);
        }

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
        IReadOnlyList<Station> pickups = venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops = venue.Stations.GetByKind(StationKind.Drop);
        var tasks = new List<SortingTask>(taskCount);
        var random = seed is { } value ? new Random(value) : null;
        for (int i = 0; i < taskCount; i++)
        {
            int pickupIndex = random is null
                ? i % pickups.Count
                : random.Next(pickups.Count);
            int dropIndex = random is null
                ? (i * 3 + 1) % drops.Count
                : random.Next(drops.Count);
            tasks.Add(dispatcher.CreateTask(
                pickups[pickupIndex].Id,
                drops[dropIndex].Id,
                nowSeconds: 0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        string? firstConflict = null;
        string? firstOwnershipGap = null;
        FleetSnapshot? previousSnapshot = null;
        for (int tick = 0; tick < tickLimit; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            if (firstOwnershipGap is null)
            {
                AgvSnapshot? uncovered = snapshot.Robots
                    .Where(robot => fleet.Traffic.Table.GetOwner(robot.Cell) != robot.RobotId)
                    .Select(robot => (AgvSnapshot?)robot)
                    .FirstOrDefault();
                if (uncovered is { } gap)
                {
                    string owner = fleet.Traffic.Table.GetOwner(gap.Cell) ?? "-";
                    firstOwnershipGap =
                        $"tick={snapshot.TickCount},{gap.RobotId}:cell={gap.Cell.Row},{gap.Cell.Column}," +
                        $"owner={owner},state={gap.State},held={FormatCells(fleet.Traffic.GetHeldCells(gap.RobotId))}," +
                        $"goal={gap.GoalCell?.Row},{gap.GoalCell?.Column}," +
                        $"plan={PlanDiagnostics(fleet, gap.RobotId)}," +
                        $"previous={PreviousRobot(previousSnapshot, gap.RobotId)}";
                }
            }

            dispatcher.Step(snapshot.Robots, stepSeconds, snapshot.SimulatedSeconds);
            IReadOnlyList<InvariantViolation> violations = supervisor.Check(snapshot);
            conflicts += violations.Count;
            if (firstConflict is null && violations.Count > 0)
            {
                InvariantViolation violation = violations[0];
                string robots = string.Join(
                    "; ",
                    snapshot.Robots
                        .Where(robot => violation.RobotIds.Contains(robot.RobotId))
                        .Select(robot =>
                            $"{robot.RobotId}:cell={robot.Cell.Row},{robot.Cell.Column}," +
                            $"state={robot.State},goal={robot.GoalCell?.Row},{robot.GoalCell?.Column}," +
                            $"remaining={robot.RemainingPath?.Count ?? 0}," +
                            $"reserved={robot.ReservedPath?.Count ?? 0}," +
                            $"held={FormatCells(fleet.Traffic.GetHeldCells(robot.RobotId))}," +
                            $"cellOwner={fleet.Traffic.Table.GetOwner(robot.Cell) ?? "-"}," +
                            $"waitingFor={robot.WaitingForRobotId ?? "-"}," +
                            $"previous={PreviousRobot(previousSnapshot, robot.RobotId)}"));
                firstConflict =
                    $"tick={violation.TickCount},sim={violation.SimulatedSeconds:0.00}," +
                    $"{violation.Message}[{robots}]";
            }

            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }

            previousSnapshot = snapshot;
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        double[] completionSeconds = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();
        return new ExperimentRun(
            venue.Id,
            trafficAware,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            metrics.TotalDrivingDistanceMeters,
            metrics.WaitingRobotTicks,
            metrics.ReservationRejectionCount,
            metrics.DeadlockRecoveryCount,
            metrics.TotalPathPlanningMilliseconds,
            conflicts,
            robotCount,
            taskCount,
            taskFlow,
            seed,
            Percentile(completionSeconds, 0.95),
            metrics.TrafficAwarePlanningFallbackCount,
            firstOwnershipGap,
            firstConflict);
    }

    private static double? Percentile(double[] values, double percentile)
    {
        if (values.Length == 0)
        {
            return null;
        }

        double[] ordered = values.OrderBy(value => value).ToArray();
        int index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return ordered[Math.Clamp(index, 0, ordered.Length - 1)];
    }

    private static double AverageP95(IEnumerable<ExperimentRun> runs)
    {
        double[] values = runs
            .Where(run => run.P95CompletionSeconds is not null)
            .Select(run => run.P95CompletionSeconds!.Value)
            .ToArray();
        return values.Length == 0 ? 0.0 : values.Average();
    }

    private static GridPosition FindNextFree(GridMap map, HashSet<GridPosition> occupied)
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

    private sealed record ExperimentRun(
        string VenueId,
        bool TrafficAware,
        int Completed,
        int Failed,
        int Cancelled,
        double Distance,
        long WaitingTicks,
        int Rejections,
        int Recoveries,
        double PlanMilliseconds,
        int Conflicts,
        int RobotCount = 4,
        int TaskCount = 16,
        string TaskFlow = "standard",
        int? Seed = null,
        double? P95CompletionSeconds = null,
        int TrafficAwareFallbacks = 0,
        string? FirstOwnershipGap = null,
        string? FirstConflict = null);

    private static string PreviousRobot(FleetSnapshot? snapshot, string robotId)
    {
        if (snapshot is null)
        {
            return "-";
        }

        AgvSnapshot? robot = snapshot.Robots
            .Where(candidate => candidate.RobotId == robotId)
            .Select(candidate => (AgvSnapshot?)candidate)
            .FirstOrDefault();
        return robot is not { } value
            ? "-"
            : $"{value.Cell.Row},{value.Cell.Column}/{value.State}";
    }

    private static string FormatCells(IReadOnlyList<GridPosition> cells) =>
        cells.Count == 0
            ? "-"
            : string.Join(">", cells.Select(cell => $"{cell.Row},{cell.Column}"));

    private static string PlanDiagnostics(FleetSimulation fleet, string robotId)
    {
        var plans = (System.Collections.IDictionary?)typeof(FleetSimulation)
            .GetField(
                "_plans",
                System.Reflection.BindingFlags.Instance |
                System.Reflection.BindingFlags.NonPublic)
            ?.GetValue(fleet);
        object? plan = plans?[robotId];
        if (plan is null)
        {
            return "-";
        }

        object? Read(string name) =>
            plan.GetType().GetProperty(name)?.GetValue(plan);
        object? execution = Read("Execution");
        if (execution is null)
        {
            return "-";
        }

        object? ReadExecution(string name) =>
            execution.GetType().GetProperty(name)?.GetValue(execution);
        object? deadlock = Read("Deadlock");
        object? ReadDeadlock(string name) =>
            deadlock?.GetType().GetProperty(name)?.GetValue(deadlock);
        var route = ReadExecution("ActivePath") as IReadOnlyList<GridPosition>;
        object? retreatValue = ReadExecution("DeadlockRetreat");
        string retreatDiagnostics = retreatValue is DeadlockRetreatState retreat
            ? $"retreat={retreat.Target},step={retreat.Step},replan={retreat.RequiresReplan}"
            : "retreat=-,step=-,replan=False";
        return
            $"state={Read("State")},recovery={ReadDeadlock("RecoveryAttempts")}," +
            $"{retreatDiagnostics}," +
            $"index={ReadExecution("PathIndex")},segmentEnd={ReadExecution("SegmentEndIndex")}," +
            $"moving={ReadExecution("SegmentMoving")},turning={ReadExecution("NeedsTurn")}," +
            $"route={FormatCells(route ?? Array.Empty<GridPosition>())}";
    }
}
