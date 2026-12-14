using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0038：目标站入口阻塞解除事件与任意等待解除事件对照。</summary>
public sealed class TargetGoalCellReplanExperimentTests(
    ITestOutputHelper output)
{
    private const double StepSeconds = 0.05;
    private const int TickLimit = 4000;
    private static readonly (string VenueId, int RobotCount, int TaskCount, int Seed)[]
        TargetGoalCellRegressions =
        [
            ("generated-20261201", 20, 40, 20261203),
            ("generated-20261202", 20, 40, 20261203),
            ("loop", 20, 40, 20261201),
            ("loop", 20, 40, 20261202),
            ("rack-aisle", 20, 40, 20261202),
            ("sorting-center", 8, 16, 20261201),
        ];

    [Fact]
    public void AllVenues_CompareFirstOnlyAllWaitAndTargetGoalCellEvents()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                Trigger: EventReplanTrigger.AnyWaitCleared),
            new(
                "all-wait-cleared",
                EventDriven: true,
                Trigger: EventReplanTrigger.AnyWaitCleared),
            new(
                "target-goal-cell-cleared",
                EventDriven: true,
                Trigger: EventReplanTrigger.TargetGoalCellCleared),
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
            "all-wait-cleared",
            "EVENT-REPLAN-TARGET");
        WriteComparison(
            runs,
            "first-only",
            "target-goal-cell-cleared",
            "EVENT-REPLAN-TARGET");
        WriteComparison(
            runs,
            "all-wait-cleared",
            "target-goal-cell-cleared",
            "EVENT-REPLAN-TARGET-VS-ALL");
    }

    [Fact]
    public void NoOpSuppression_CompareAllAndTargetReplanPolicies()
    {
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        Variant[] variants =
        {
            new(
                "first-only",
                EventDriven: false,
                Trigger: EventReplanTrigger.AnyWaitCleared),
            new(
                "all-wait-cleared",
                EventDriven: true,
                Trigger: EventReplanTrigger.AnyWaitCleared),
            new(
                "target-goal-cell-cleared",
                EventDriven: true,
                Trigger: EventReplanTrigger.TargetGoalCellCleared),
            new(
                "all-wait-skip-unchanged",
                EventDriven: true,
                Trigger: EventReplanTrigger.AnyWaitCleared,
                ReplacementPolicy:
                    EventReplanReplacementPolicy.SkipUnchanged),
            new(
                "target-goal-skip-unchanged",
                EventDriven: true,
                Trigger: EventReplanTrigger.TargetGoalCellCleared,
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

        foreach (string candidateId in variants
                     .Select(variant => variant.Id)
                     .Where(id => id != "first-only"))
        {
            WriteComparison(
                runs,
                "first-only",
                candidateId,
                "NOOP-REPLAN");
        }

        WriteComparison(
            runs,
            "all-wait-cleared",
            "all-wait-skip-unchanged",
            "NOOP-REPLAN");
        WriteComparison(
            runs,
            "target-goal-cell-cleared",
            "target-goal-skip-unchanged",
            "NOOP-REPLAN");
    }

    [Fact]
    public void TargetGoalCellRegressions_TraceFirstDivergenceFromFirstOnly()
    {
        var baselineVariant = new Variant(
            "first-only",
            EventDriven: false,
            Trigger: EventReplanTrigger.AnyWaitCleared);
        var candidateVariant = new Variant(
            "target-goal-cell-cleared",
            EventDriven: true,
            Trigger: EventReplanTrigger.TargetGoalCellCleared);

        foreach (var scenario in TargetGoalCellRegressions)
        {
            ShowcaseVenue venue = ShowcaseVenue.All.Single(candidate =>
                string.Equals(
                    candidate.Id,
                    scenario.VenueId,
                    StringComparison.Ordinal));
            RunContext baseline = CreateRun(
                venue,
                scenario.RobotCount,
                scenario.TaskCount,
                scenario.Seed,
                baselineVariant);
            RunContext candidate = CreateRun(
                venue,
                scenario.RobotCount,
                scenario.TaskCount,
                scenario.Seed,
                candidateVariant);
            FleetSnapshot previous = baseline.Fleet.GetSnapshot();
            bool divergenceFound = false;
            int? firstTargetEventTick = null;
            int conflicts = 0;

            for (int tick = 0; tick < TickLimit; tick++)
            {
                previous = baseline.Fleet.GetSnapshot();
                FleetRuntimeMetrics baselineBefore =
                    baseline.Fleet.GetRuntimeMetrics();
                FleetRuntimeMetrics candidateBefore =
                    candidate.Fleet.GetRuntimeMetrics();
                (FleetSnapshot baselineSnapshot, int baselineConflicts) =
                    Advance(baseline);
                (FleetSnapshot candidateSnapshot, int candidateConflicts) =
                    Advance(candidate);
                FleetRuntimeMetrics baselineAfter =
                    baseline.Fleet.GetRuntimeMetrics();
                FleetRuntimeMetrics candidateAfter =
                    candidate.Fleet.GetRuntimeMetrics();
                conflicts += baselineConflicts + candidateConflicts;

                if (firstTargetEventTick is null &&
                    candidateAfter.EventReplanAttemptCount >
                    candidateBefore.EventReplanAttemptCount)
                {
                    firstTargetEventTick = tick;
                    output.WriteLine(
                        $"TARGET-GOAL-FIRST-EVENT," +
                        $"{scenario.VenueId}," +
                        $"{scenario.RobotCount}," +
                        $"{scenario.TaskCount}," +
                        $"{scenario.Seed}," +
                        $"{tick}," +
                        $"planDelta=" +
                        $"{candidateAfter.PathPlanningCount - candidateBefore.PathPlanningCount}," +
                        $"targetWaits=" +
                        $"{DescribeTargetWaits(previous.Robots)}," +
                        $"after=" +
                        $"{DescribeReplanEffect(previous.Robots, baselineSnapshot.Robots, candidateSnapshot.Robots)}");
                }

                if (!divergenceFound)
                {
                    (AgvSnapshot Baseline, AgvSnapshot Candidate)?
                        differingRobots = FirstDifferingRobot(
                            baselineSnapshot.Robots,
                            candidateSnapshot.Robots);
                    if (differingRobots is { } difference)
                    {
                        AgvSnapshot previousRobot = previous.Robots.Single(robot =>
                            string.Equals(
                                robot.RobotId,
                                difference.Baseline.RobotId,
                                StringComparison.Ordinal));
                        output.WriteLine(
                            $"TARGET-GOAL-FIRST-DIVERGENCE," +
                            $"{scenario.VenueId}," +
                            $"{scenario.RobotCount}," +
                            $"{scenario.TaskCount}," +
                            $"{scenario.Seed}," +
                            $"{tick}," +
                            $"{difference.Baseline.RobotId}," +
                            $"baselinePlanDelta=" +
                            $"{baselineAfter.PathPlanningCount - baselineBefore.PathPlanningCount}," +
                            $"targetPlanDelta=" +
                            $"{candidateAfter.PathPlanningCount - candidateBefore.PathPlanningCount}," +
                            $"targetEventDelta=" +
                            $"{candidateAfter.EventReplanAttemptCount - candidateBefore.EventReplanAttemptCount}," +
                            $"cumulativeTargetEvents=" +
                            $"{candidateAfter.EventReplanAttemptCount}," +
                            $"previous={DescribeRobot(previousRobot)}," +
                            $"baseline={DescribeRobot(difference.Baseline)}," +
                            $"target={DescribeRobot(difference.Candidate)}");
                        divergenceFound = true;
                    }
                }

                if (baseline.Tasks.All(task => task.IsTerminal) &&
                    candidate.Tasks.All(task => task.IsTerminal))
                {
                    break;
                }
            }

            RunResult baselineResult = ToResult(
                baseline,
                "dense",
                conflicts: conflicts);
            RunResult candidateResult = ToResult(
                candidate,
                "dense",
                conflicts: conflicts);
            output.WriteLine(
                $"TARGET-GOAL-REGRESSION-FINAL," +
                $"{scenario.VenueId}," +
                $"{scenario.RobotCount}," +
                $"{scenario.TaskCount}," +
                $"{scenario.Seed}," +
                $"{baselineResult.Completed}," +
                $"{candidateResult.Completed}," +
                $"firstTargetEventTick={firstTargetEventTick?.ToString() ?? "-"}," +
                $"divergenceFound={divergenceFound}");
            if (!divergenceFound)
            {
                Assert.Equal(
                    baselineResult.Completed,
                    candidateResult.Completed);
            }
            Assert.Equal(0, conflicts);
        }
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
                Candidate: group.Single(run =>
                    run.VariantId == candidateId)))
            .ToArray();
        int improved = pairs.Count(pair =>
            pair.Candidate.Completed > pair.Baseline.Completed);
        int regressed = pairs.Count(pair =>
            pair.Candidate.Completed < pair.Baseline.Completed);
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
            $"skippedNoOpDelta={pairs.Average(pair => pair.Candidate.SkippedUnchanged - pair.Baseline.SkippedUnchanged):0.###}," +
            $"recoveryDelta={pairs.Average(pair => pair.Candidate.Recoveries - pair.Baseline.Recoveries):0.###}");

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
                $"{regression.Baseline.WaitingTicks}," +
                $"{regression.Candidate.WaitingTicks}," +
                $"{regression.Baseline.PlanningCount}," +
                $"{regression.Candidate.PlanningCount}," +
                $"{regression.Baseline.EventReplans}," +
                $"{regression.Candidate.EventReplans}," +
                $"{regression.Baseline.SkippedUnchanged}," +
                $"{regression.Candidate.SkippedUnchanged}");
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
        RunContext context = CreateRun(
            venue,
            robotCount,
            taskCount,
            seed,
            variant);
        int conflicts = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            (_, int stepConflicts) = Advance(context);
            conflicts += stepConflicts;
            if (context.Tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        return ToResult(context, taskFlow, conflicts);
    }

    private static RunContext CreateRun(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        Variant variant)
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                PostRetreatBarrierTicks = 0,
                EventDrivenReplanning = variant.EventDriven,
                EventReplanCooldownTicks = 60,
                MaxEventReplansPerGoal = int.MaxValue,
                EventReplanTrigger = variant.Trigger,
                EventReplanReplacementPolicy =
                    variant.ReplacementPolicy,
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
        return new RunContext(
            venue.Id,
            robotCount,
            seed,
            variant.Id,
            fleet,
            dispatcher,
            tasks,
            supervisor);
    }

    private static (FleetSnapshot Snapshot, int Conflicts) Advance(
        RunContext context)
    {
        context.Fleet.Step();
        FleetSnapshot snapshot = context.Fleet.GetSnapshot();
        context.Dispatcher.Step(
            snapshot.Robots,
            StepSeconds,
            snapshot.SimulatedSeconds);
        return (snapshot, context.Supervisor.Check(snapshot).Count);
    }

    private static RunResult ToResult(
        RunContext context,
        string taskFlow,
        int conflicts)
    {
        FleetRuntimeMetrics metrics = context.Fleet.GetRuntimeMetrics();
        return new RunResult(
            context.VenueId,
            context.RobotCount,
            taskFlow,
            context.Seed,
            context.VariantId,
            context.Tasks.Count(task =>
                task.State == TaskState.Completed),
            metrics.WaitingRobotTicks,
            metrics.TotalDrivingDistanceMeters,
            metrics.TotalPathPlanningMilliseconds,
            metrics.PathPlanningCount,
            metrics.EventReplanAttemptCount,
            metrics.EventReplanSkippedUnchangedCount,
            metrics.DeadlockRecoveryCount,
            conflicts);
    }

    private static (AgvSnapshot Baseline, AgvSnapshot Candidate)?
        FirstDifferingRobot(
            IReadOnlyList<AgvSnapshot> baseline,
            IReadOnlyList<AgvSnapshot> candidate)
    {
        foreach (AgvSnapshot baselineRobot in baseline)
        {
            AgvSnapshot candidateRobot = candidate.Single(robot =>
                string.Equals(
                    robot.RobotId,
                    baselineRobot.RobotId,
                    StringComparison.Ordinal));
            if (!RobotSnapshotsMatch(baselineRobot, candidateRobot))
            {
                return (baselineRobot, candidateRobot);
            }
        }

        return null;
    }

    private static bool RobotSnapshotsMatch(
        AgvSnapshot baseline,
        AgvSnapshot candidate) =>
        baseline.Pose == candidate.Pose &&
        baseline.SpeedMps == candidate.SpeedMps &&
        baseline.State == candidate.State &&
        baseline.Cell == candidate.Cell &&
        baseline.ValidCell == candidate.ValidCell &&
        baseline.GoalCell == candidate.GoalCell &&
        baseline.HasValidCell == candidate.HasValidCell &&
        string.Equals(
            baseline.WaitingForRobotId,
            candidate.WaitingForRobotId,
            StringComparison.Ordinal) &&
        baseline.WaitingSinceTick == candidate.WaitingSinceTick &&
        baseline.BlockedCell == candidate.BlockedCell &&
        baseline.BlockedSinceTick == candidate.BlockedSinceTick &&
        baseline.ExecutionRetryCount == candidate.ExecutionRetryCount &&
        baseline.ExecutionRetryExhausted ==
            candidate.ExecutionRetryExhausted &&
        baseline.HasManualForwardLookahead ==
            candidate.HasManualForwardLookahead &&
        baseline.ManualDirectTarget == candidate.ManualDirectTarget &&
        baseline.RecoveryAttempts == candidate.RecoveryAttempts &&
        baseline.DeadlockRetreatTarget ==
            candidate.DeadlockRetreatTarget &&
        baseline.DeadlockRetreatStep == candidate.DeadlockRetreatStep &&
        baseline.DeadlockRetreatRequiresReplan ==
            candidate.DeadlockRetreatRequiresReplan &&
        string.Equals(
            baseline.DeadlockVictimReason,
            candidate.DeadlockVictimReason,
            StringComparison.Ordinal) &&
        baseline.RemainingPath.SequenceEqual(candidate.RemainingPath) &&
        (baseline.ReservedPath ?? Array.Empty<GridPosition>())
            .SequenceEqual(
                candidate.ReservedPath ?? Array.Empty<GridPosition>());

    private static string DescribeRobot(AgvSnapshot robot) =>
        $"{robot.State}@r{robot.Pose.XMeters:0.###}," +
        $"c{robot.Pose.YMeters:0.###}," +
        $"th={robot.Pose.ThetaRadians:0.###}," +
        $"v={robot.SpeedMps:0.###}," +
        $"cell=r{robot.Cell.Row}c{robot.Cell.Column}" +
        $",goal={DescribeCell(robot.GoalCell)}" +
        $",blocked={DescribeCell(robot.BlockedCell)}" +
        $",waiting={robot.WaitingForRobotId ?? "-"}" +
        $",remaining={robot.RemainingPath.Count}" +
        $"[{DescribePath(robot.RemainingPath)}]" +
        $",reserved={(robot.ReservedPath ?? Array.Empty<GridPosition>()).Count}" +
        $"[{DescribePath(robot.ReservedPath ?? Array.Empty<GridPosition>())}]" +
        $",recovery={robot.RecoveryAttempts}" +
        $",retreat={DescribeCell(robot.DeadlockRetreatTarget)}" +
        $"/{DescribeCell(robot.DeadlockRetreatStep)}" +
        $"/{robot.DeadlockRetreatRequiresReplan}";

    private static string DescribeCell(GridPosition? cell) =>
        cell is { } value
            ? $"r{value.Row}c{value.Column}"
            : "-";

    private static string DescribePath(IReadOnlyList<GridPosition> path) =>
        string.Join(
            ">",
            path.Take(6).Select(cell => DescribeCell(cell)));

    private static string DescribeTargetWaits(
        IReadOnlyList<AgvSnapshot> robots) =>
        string.Join(
            ";",
            robots
                .Where(robot =>
                    robot.State == DispatchState.Waiting &&
                    robot.BlockedCell == robot.GoalCell)
                .Select(DescribeRobot));

    private static string DescribeReplanEffect(
        IReadOnlyList<AgvSnapshot> previous,
        IReadOnlyList<AgvSnapshot> baseline,
        IReadOnlyList<AgvSnapshot> candidate) =>
        string.Join(
            ";",
            previous
                .Where(robot =>
                    robot.State == DispatchState.Waiting &&
                    robot.BlockedCell == robot.GoalCell)
                .Select(robot =>
                {
                    AgvSnapshot baselineRobot = baseline.Single(candidate =>
                        string.Equals(
                            candidate.RobotId,
                            robot.RobotId,
                            StringComparison.Ordinal));
                    AgvSnapshot candidateRobot = candidate.Single(candidate =>
                        string.Equals(
                            candidate.RobotId,
                            robot.RobotId,
                            StringComparison.Ordinal));
                    return $"{robot.RobotId}:baseline=" +
                        $"{DescribeRobot(baselineRobot)};target=" +
                        $"{DescribeRobot(candidateRobot)}";
                }));

    private sealed record RunContext(
        string VenueId,
        int RobotCount,
        int Seed,
        string VariantId,
        FleetSimulation Fleet,
        SortingDispatcher Dispatcher,
        IReadOnlyList<SortingTask> Tasks,
        InvariantSupervisor Supervisor);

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
        EventReplanReplacementPolicy ReplacementPolicy =
            EventReplanReplacementPolicy.AlwaysReplace);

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
        int SkippedUnchanged,
        int Recoveries,
        int Conflicts);
}
