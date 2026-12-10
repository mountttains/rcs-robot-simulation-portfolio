using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>带交通版本路径准备/提交的有限多机对照实验。</summary>
public sealed class PathHandoffExperimentTests(ITestOutputHelper output)
{
    [Fact]
    public void FixedVenues_CompareDirectGoalAndPreparedPathHandoff()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var records = new List<PathHandoffRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        TaskPathPreparationMode.None,
                        "direct-goal"));
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        TaskPathPreparationMode.AllRobots,
                        "prepared-all"));
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        TaskPathPreparationMode.AllRobotsPointValidated,
                        "prepared-point"));
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        TaskPathPreparationMode.AllRobotsPointSafe,
                        "prepared-point-safe"));
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        TaskPathPreparationMode.LeadingRobotOnly,
                        "prepared-leading"));
                }
            }
        }

        foreach (PathHandoffRun record in records)
        {
            output.WriteLine(
                $"PATH-HANDOFF,{record.VenueId},{record.RobotCount},{record.TaskCount}," +
                $"{record.Seed},{record.Mode},{record.Completed},{record.Failed}," +
                $"{record.Cancelled},{record.PlanningCount},{record.Prepared}," +
                $"{record.Accepted},{record.Rejected},{record.DistanceMeters:0.###}," +
                $"{record.WaitingTicks},{record.PlanningMilliseconds:0.000},{record.Conflicts}");
        }

        var comparisons = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .Select(group => (
                Direct: group.Single(record => record.Mode == "direct-goal"),
                PreparedAll: group.Single(record => record.Mode == "prepared-all"),
                PreparedPoint: group.Single(record => record.Mode == "prepared-point"),
                PreparedPointSafe: group.Single(record => record.Mode == "prepared-point-safe"),
                PreparedLeading: group.Single(record => record.Mode == "prepared-leading")))
            .ToArray();
        int allImproved = comparisons.Count(pair =>
            pair.PreparedAll.Completed > pair.Direct.Completed);
        int allRegressed = comparisons.Count(pair =>
            pair.PreparedAll.Completed < pair.Direct.Completed);
        int allTied = comparisons.Length - allImproved - allRegressed;
        int pointImproved = comparisons.Count(pair =>
            pair.PreparedPoint.Completed > pair.Direct.Completed);
        int pointRegressed = comparisons.Count(pair =>
            pair.PreparedPoint.Completed < pair.Direct.Completed);
        int pointTied = comparisons.Length - pointImproved - pointRegressed;
        int safeImproved = comparisons.Count(pair =>
            pair.PreparedPointSafe.Completed > pair.Direct.Completed);
        int safeRegressed = comparisons.Count(pair =>
            pair.PreparedPointSafe.Completed < pair.Direct.Completed);
        int safeTied = comparisons.Length - safeImproved - safeRegressed;
        int leadingImproved = comparisons.Count(pair =>
            pair.PreparedLeading.Completed > pair.Direct.Completed);
        int leadingRegressed = comparisons.Count(pair =>
            pair.PreparedLeading.Completed < pair.Direct.Completed);
        int leadingTied = comparisons.Length - leadingImproved - leadingRegressed;
        int prepared = comparisons.Sum(pair => pair.PreparedAll.Prepared);
        int accepted = comparisons.Sum(pair => pair.PreparedAll.Accepted);
        int rejected = comparisons.Sum(pair => pair.PreparedAll.Rejected);
        int leadingPrepared = comparisons.Sum(pair => pair.PreparedLeading.Prepared);
        int leadingAccepted = comparisons.Sum(pair => pair.PreparedLeading.Accepted);
        int leadingRejected = comparisons.Sum(pair => pair.PreparedLeading.Rejected);
        int pointPrepared = comparisons.Sum(pair => pair.PreparedPoint.Prepared);
        int pointAccepted = comparisons.Sum(pair => pair.PreparedPoint.Accepted);
        int pointRejected = comparisons.Sum(pair => pair.PreparedPoint.Rejected);
        int safePrepared = comparisons.Sum(pair => pair.PreparedPointSafe.Prepared);
        int safeAccepted = comparisons.Sum(pair => pair.PreparedPointSafe.Accepted);
        int safeRejected = comparisons.Sum(pair => pair.PreparedPointSafe.Rejected);
        double[] directPlanningMs = comparisons
            .Select(pair => pair.Direct.PlanningMilliseconds)
            .ToArray();
        double[] preparedPlanningMs = comparisons
            .Select(pair => pair.PreparedAll.PlanningMilliseconds)
            .ToArray();
        double[] leadingPlanningMs = comparisons
            .Select(pair => pair.PreparedLeading.PlanningMilliseconds)
            .ToArray();
        double[] pointPlanningMs = comparisons
            .Select(pair => pair.PreparedPoint.PlanningMilliseconds)
            .ToArray();
        double[] safePlanningMs = comparisons
            .Select(pair => pair.PreparedPointSafe.PlanningMilliseconds)
            .ToArray();

        output.WriteLine(
            $"PATH-HANDOFF-SUMMARY,pairs={comparisons.Length}," +
            $"allImproved={allImproved},allRegressed={allRegressed},allTied={allTied}," +
            $"leadingImproved={leadingImproved},leadingRegressed={leadingRegressed}," +
            $"leadingTied={leadingTied},pointImproved={pointImproved}," +
            $"pointRegressed={pointRegressed},pointTied={pointTied},prepared={prepared}," +
            $"safeImproved={safeImproved},safeRegressed={safeRegressed}," +
            $"safeTied={safeTied}," +
            $"accepted={accepted},rejected={rejected}," +
            $"directPlanning={comparisons.Sum(pair => pair.Direct.PlanningCount)}," +
            $"preparedPlanning={comparisons.Sum(pair => pair.PreparedAll.PlanningCount)}," +
            $"leadingPrepared={leadingPrepared},leadingAccepted={leadingAccepted}," +
            $"leadingRejected={leadingRejected}," +
            $"leadingPlanning={comparisons.Sum(pair => pair.PreparedLeading.PlanningCount)}," +
            $"pointPrepared={pointPrepared},pointAccepted={pointAccepted}," +
            $"pointRejected={pointRejected}," +
            $"pointPlanning={comparisons.Sum(pair => pair.PreparedPoint.PlanningCount)}," +
            $"safePrepared={safePrepared},safeAccepted={safeAccepted}," +
            $"safeRejected={safeRejected}," +
            $"safePlanning={comparisons.Sum(pair => pair.PreparedPointSafe.PlanningCount)}," +
            $"directCompleted={comparisons.Average(pair => pair.Direct.Completed):0.###}," +
            $"preparedCompleted={comparisons.Average(pair => pair.PreparedAll.Completed):0.###}," +
            $"leadingCompleted={comparisons.Average(pair => pair.PreparedLeading.Completed):0.###}," +
            $"pointCompleted={comparisons.Average(pair => pair.PreparedPoint.Completed):0.###}," +
            $"safeCompleted={comparisons.Average(pair => pair.PreparedPointSafe.Completed):0.###}," +
            $"directAvgPlanningMs={directPlanningMs.Average():0.000}," +
            $"preparedAvgPlanningMs={preparedPlanningMs.Average():0.000}," +
            $"leadingAvgPlanningMs={leadingPlanningMs.Average():0.000}," +
            $"pointAvgPlanningMs={pointPlanningMs.Average():0.000}," +
            $"safeAvgPlanningMs={safePlanningMs.Average():0.000}," +
            $"directP50PlanningMs={Percentile(directPlanningMs, 0.50):0.000}," +
            $"preparedP50PlanningMs={Percentile(preparedPlanningMs, 0.50):0.000}," +
            $"leadingP50PlanningMs={Percentile(leadingPlanningMs, 0.50):0.000}," +
            $"pointP50PlanningMs={Percentile(pointPlanningMs, 0.50):0.000}," +
            $"safeP50PlanningMs={Percentile(safePlanningMs, 0.50):0.000}," +
            $"directP95PlanningMs={Percentile(directPlanningMs, 0.95):0.000}," +
            $"preparedP95PlanningMs={Percentile(preparedPlanningMs, 0.95):0.000}," +
            $"leadingP95PlanningMs={Percentile(leadingPlanningMs, 0.95):0.000}," +
            $"pointP95PlanningMs={Percentile(pointPlanningMs, 0.95):0.000}," +
            $"safeP95PlanningMs={Percentile(safePlanningMs, 0.95):0.000}");

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * 5,
            records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.True(record.PlanningMilliseconds >= 0.0);
            Assert.InRange(
                record.Completed + record.Failed + record.Cancelled,
                0,
                record.TaskCount);
            if (record.Mode == "direct-goal")
            {
                Assert.Equal(0, record.Prepared);
                Assert.Equal(0, record.Accepted);
                Assert.Equal(0, record.Rejected);
            }
            else
            {
                Assert.Equal(
                    record.Prepared,
                    record.Accepted + record.Rejected + record.Unconsumed);
            }
        });

        PathHandoffRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(8, robotCounts[0] * 2),
            seeds[0],
            TaskPathPreparationMode.AllRobotsPointSafe,
            "prepared-point-safe");
        PathHandoffRun original = records.Single(record =>
            record.VenueId == venues[0].Id &&
            record.RobotCount == robotCounts[0] &&
            record.Seed == seeds[0] &&
            record.Mode == "prepared-point-safe");
        Assert.Equal(
            original with { PlanningMilliseconds = 0.0 },
            repeated with { PlanningMilliseconds = 0.0 });
    }

    [Fact]
    public void FixedVenues_CompareTrafficAwarePreparationFrontiers()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (
            string Name,
            TaskPathPreparationMode Mode,
            IExecutionPreparationFrontierPolicy? FrontierPolicy)[]
        {
            ("direct-goal", TaskPathPreparationMode.None, null),
            ("prepared-all", TaskPathPreparationMode.AllRobots, null),
            (
                "prepared-first",
                TaskPathPreparationMode.LeadingRobotOnly,
                new FirstAwaitingExecutionFrontierPolicy()),
            (
                "prepared-longest-waiting",
                TaskPathPreparationMode.LeadingRobotOnly,
                new LongestWaitingExecutionFrontierPolicy()),
            (
                "prepared-highest-task-priority",
                TaskPathPreparationMode.LeadingRobotOnly,
                new HighestTaskPriorityExecutionFrontierPolicy()),
        };
        var records = new List<PathHandoffRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            PathHandoffRun record = Run(
                                venue,
                                robotCount,
                                taskCount,
                                seed,
                                variant.Mode,
                                variant.Name,
                                variant.FrontierPolicy);
                            records.Add(record with
                            {
                                Mode = $"{record.Mode}:{taskFlow}",
                            });
                        }
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskCount,
                record.Seed))
            .ToArray();
        foreach (string strategy in variants
                     .Where(variant =>
                         variant.Mode != TaskPathPreparationMode.None)
                     .Select(variant => variant.Name))
        {
            var comparisons = groups.Select(group => (
                Direct: group.Single(record =>
                    record.Mode.StartsWith(
                        "direct-goal:",
                        StringComparison.Ordinal)),
                Variant: group.Single(record =>
                    record.Mode.StartsWith(
                        $"{strategy}:",
                        StringComparison.Ordinal))))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Direct.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Direct.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"PATH-FRONTIER-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"directCompleted={comparisons.Average(pair => pair.Direct.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"prepared={comparisons.Sum(pair => pair.Variant.Prepared)}," +
                $"accepted={comparisons.Sum(pair => pair.Variant.Accepted)}," +
                $"rejected={comparisons.Sum(pair => pair.Variant.Rejected)}," +
                $"directPlanning={comparisons.Sum(pair => pair.Direct.PlanningCount)}," +
                $"variantPlanning={comparisons.Sum(pair => pair.Variant.PlanningCount)}," +
                $"directFrontierPlanning={comparisons.Sum(pair => pair.Direct.FrontierPlanning)}," +
                $"variantFrontierPlanning={comparisons.Sum(pair => pair.Variant.FrontierPlanning)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Direct.Completed)
                         .OrderBy(pair => pair.Direct.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Direct.RobotCount)
                         .ThenBy(pair => pair.Direct.TaskCount)
                         .ThenBy(pair => pair.Direct.Seed))
            {
                output.WriteLine(
                    $"PATH-FRONTIER-REGRESSION,{strategy}," +
                    $"{regression.Direct.VenueId}," +
                    $"{regression.Direct.RobotCount}," +
                    $"{regression.Direct.TaskCount}," +
                    $"{regression.Direct.Seed}," +
                    $"{regression.Direct.Completed}," +
                    $"{regression.Variant.Completed}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
        Assert.All(records, record => Assert.Equal(
            record.PlanningCount,
            record.Prepared + record.FrontierPlanning));
        Assert.All(records, record => Assert.InRange(
            record.FrontierAccepted,
            0,
            record.FrontierPlanning));
    }

    [Fact]
    public void FixedVenues_ComparePreparationFrontierAcrossTaskDensity()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (
            string Name,
            TaskPathPreparationMode Mode,
            bool UseConfirmedPathHandoff,
            bool UseBatchedPathHandoff)[]
        {
            ("direct-goal", TaskPathPreparationMode.None, false, false),
            ("prepared-all", TaskPathPreparationMode.AllRobots, false, false),
            ("prepared-leading", TaskPathPreparationMode.LeadingRobotOnly, false, false),
            ("confirmed-leading", TaskPathPreparationMode.LeadingRobotOnly, true, false),
            ("confirmed-all", TaskPathPreparationMode.AllRobots, true, false),
            ("batched-all", TaskPathPreparationMode.AllRobots, false, true),
        };
        var records = new List<PathHandoffRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            PathHandoffRun record = Run(
                                venue,
                                robotCount,
                                taskCount,
                                seed,
                                variant.Mode,
                                variant.Name,
                                useConfirmedPathHandoff: variant.UseConfirmedPathHandoff,
                                useBatchedPathHandoff: variant.UseBatchedPathHandoff);
                            records.Add(record with
                            {
                                Mode = $"{record.Mode}:{taskFlow}",
                            });
                        }
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskCount,
                record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "prepared-all",
                     "prepared-leading",
                     "confirmed-leading",
                     "confirmed-all",
                     "batched-all",
                 })
        {
            var comparisons = groups.Select(group => (
                Direct: group.Single(record =>
                    record.Mode.StartsWith(
                        "direct-goal:",
                        StringComparison.Ordinal)),
                Variant: group.Single(record =>
                    record.Mode.StartsWith(
                        $"{strategy}:",
                        StringComparison.Ordinal))))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Direct.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Direct.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"PATH-HANDOFF-FRONTIER-SUMMARY,{strategy}," +
                $"pairs={comparisons.Length},improved={improved}," +
                $"regressed={regressed},tied={tied}," +
                $"averageCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"prepared={comparisons.Sum(pair => pair.Variant.Prepared)}," +
                $"accepted={comparisons.Sum(pair => pair.Variant.Accepted)}," +
                $"rejected={comparisons.Sum(pair => pair.Variant.Rejected)}," +
                $"directPlanning={comparisons.Sum(pair => pair.Direct.PlanningCount)}," +
                $"variantPlanning={comparisons.Sum(pair => pair.Variant.PlanningCount)}," +
                $"directFrontierPlanning={comparisons.Sum(pair => pair.Direct.FrontierPlanning)}," +
                $"variantFrontierPlanning={comparisons.Sum(pair => pair.Variant.FrontierPlanning)}");
        }

        foreach (string strategy in new[]
                 {
                     "prepared-leading",
                     "confirmed-leading",
                 })
        {
            Assert.All(groups, group =>
            {
                PathHandoffRun direct = group.Single(record =>
                    record.Mode.StartsWith(
                        "direct-goal:",
                        StringComparison.Ordinal));
                PathHandoffRun variant = group.Single(record =>
                    record.Mode.StartsWith(
                        $"{strategy}:",
                        StringComparison.Ordinal));
                Assert.Equal(direct.Completed, variant.Completed);
                Assert.Equal(direct.Failed, variant.Failed);
                Assert.Equal(direct.Cancelled, variant.Cancelled);
            });
        }

        foreach (string strategy in new[]
                 {
                     "prepared-all",
                     "confirmed-all",
                 })
        {
            Assert.All(groups, group =>
            {
                PathHandoffRun direct = group.Single(record =>
                    record.Mode.StartsWith(
                        "direct-goal:",
                        StringComparison.Ordinal));
                PathHandoffRun variant = group.Single(record =>
                    record.Mode.StartsWith(
                        $"{strategy}:",
                        StringComparison.Ordinal));
                Assert.True(
                    variant.Completed >= direct.Completed,
                    $"{strategy} 在 {group.Key} 回退了完成任务数。");
                Assert.True(
                    variant.Completed - variant.Failed >=
                    direct.Completed - direct.Failed,
                    $"{strategy} 在 {group.Key} 用失败换取了完成数增长。");
                Assert.Equal(direct.Cancelled, variant.Cancelled);
            });
        }

        Assert.All(groups, group =>
        {
            PathHandoffRun leading = group.Single(record =>
                record.Mode.StartsWith(
                    "prepared-leading:",
                    StringComparison.Ordinal));
            PathHandoffRun confirmedLeading = group.Single(record =>
                record.Mode.StartsWith(
                    "confirmed-leading:",
                    StringComparison.Ordinal));
            Assert.Equal(
                (
                    leading.PlanningCount,
                    leading.Prepared,
                    leading.Accepted,
                    leading.Rejected,
                    leading.FrontierPlanning,
                    leading.FrontierAccepted),
                (
                    confirmedLeading.PlanningCount,
                    confirmedLeading.Prepared,
                    confirmedLeading.Accepted,
                    confirmedLeading.Rejected,
                    confirmedLeading.FrontierPlanning,
                    confirmedLeading.FrontierAccepted));

            PathHandoffRun preparedAll = group.Single(record =>
                record.Mode.StartsWith(
                    "prepared-all:",
                    StringComparison.Ordinal));
            PathHandoffRun confirmedAll = group.Single(record =>
                record.Mode.StartsWith(
                    "confirmed-all:",
                    StringComparison.Ordinal));
            Assert.Equal(
                (
                    preparedAll.PlanningCount,
                    preparedAll.Prepared,
                    preparedAll.Accepted,
                    preparedAll.Rejected,
                    preparedAll.FrontierPlanning,
                    preparedAll.FrontierAccepted),
                (
                    confirmedAll.PlanningCount,
                    confirmedAll.Prepared,
                    confirmedAll.Accepted,
                    confirmedAll.Rejected,
                    confirmedAll.FrontierPlanning,
                    confirmedAll.FrontierAccepted));
        });

        var batchedComparisons = groups.Select(group => (
            Direct: group.Single(record =>
                record.Mode.StartsWith(
                    "direct-goal:",
                    StringComparison.Ordinal)),
            Batched: group.Single(record =>
                record.Mode.StartsWith(
                    "batched-all:",
                    StringComparison.Ordinal)),
            ConfirmedAll: group.Single(record =>
                record.Mode.StartsWith(
                    "confirmed-all:",
                    StringComparison.Ordinal))))
            .ToArray();
        int batchedImproved = batchedComparisons.Count(pair =>
            pair.Batched.Completed > pair.Direct.Completed);
        foreach (var pair in batchedComparisons.Where(pair =>
                     pair.Batched.Completed != pair.Direct.Completed))
        {
            output.WriteLine(
                $"PATH-HANDOFF-BATCHED-DIFF,{pair.Direct.VenueId}," +
                $"{pair.Direct.RobotCount},{pair.Direct.TaskCount}," +
                $"{pair.Direct.Seed},{pair.Direct.Completed}," +
                $"{pair.Batched.Completed},{pair.Batched.Prepared}," +
                $"{pair.Batched.Accepted},{pair.Batched.Rejected}," +
                $"{pair.Batched.PlanningCount}");
        }

        Assert.True(batchedImproved > 0);
        Assert.True(
            batchedComparisons.Sum(pair => pair.Batched.Rejected) <
            batchedComparisons.Sum(pair => pair.ConfirmedAll.Rejected),
            "批量提交没有减少确认路径版本失配。");
        Assert.Equal(
            0,
            batchedComparisons.Sum(pair => pair.Batched.Conflicts));

        foreach (var pair in batchedComparisons.Where(pair =>
                     pair.Batched.Completed != pair.Direct.Completed))
        {
            var directTrace = new List<string>();
            var batchedTrace = new List<string>();
            _ = Run(
                venues.Single(venue => venue.Id == pair.Direct.VenueId),
                pair.Direct.RobotCount,
                pair.Direct.TaskCount,
                pair.Direct.Seed,
                TaskPathPreparationMode.None,
                "direct-trace",
                trace: directTrace);
            _ = Run(
                venues.Single(venue => venue.Id == pair.Direct.VenueId),
                pair.Direct.RobotCount,
                pair.Direct.TaskCount,
                pair.Direct.Seed,
                TaskPathPreparationMode.AllRobots,
                "batched-trace",
                useBatchedPathHandoff: true,
                trace: batchedTrace);

            int divergenceIndex = Enumerable.Range(
                    0,
                    Math.Min(directTrace.Count, batchedTrace.Count))
                .FirstOrDefault(index =>
                    !string.Equals(
                        directTrace[index],
                        batchedTrace[index],
                        StringComparison.Ordinal),
                    -1);
            output.WriteLine(
                $"PATH-HANDOFF-BATCHED-FIRST-DIFF,{pair.Direct.VenueId}," +
                $"{pair.Direct.RobotCount},{pair.Direct.TaskCount}," +
                $"{pair.Direct.Seed},{divergenceIndex}");
            if (divergenceIndex >= 0)
            {
                foreach ((string directRobot, string batchedRobot) in
                         DifferingRobotTraces(
                             directTrace[divergenceIndex],
                             batchedTrace[divergenceIndex]))
                {
                    output.WriteLine(
                        $"PATH-HANDOFF-BATCHED-ROBOT-DIFF," +
                        $"{pair.Direct.VenueId},{pair.Direct.RobotCount}," +
                        $"{pair.Direct.TaskCount},{pair.Direct.Seed}," +
                        $"{divergenceIndex},{directRobot},{batchedRobot}");
                }

                output.WriteLine(
                    $"PATH-HANDOFF-BATCHED-WAIT-DIFF," +
                    $"{pair.Direct.VenueId},{pair.Direct.RobotCount}," +
                    $"{pair.Direct.TaskCount},{pair.Direct.Seed}," +
                    $"{divergenceIndex}," +
                    $"{WaitForTrace(directTrace[divergenceIndex])}," +
                    $"{WaitForTrace(batchedTrace[divergenceIndex])}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    [Fact]
    public void FixedVenues_CompareStableBatchedConfirmedFrontiers()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (
            string Name,
            TaskPathPreparationMode Mode,
            IExecutionPreparationFrontierPolicy? FrontierPolicy,
            bool Batched,
            BatchPathPreparationScope BatchScope)[]
        {
            (
                "direct-goal",
                TaskPathPreparationMode.None,
                null,
                false,
                BatchPathPreparationScope.AllRobots),
            (
                "confirmed-leading",
                TaskPathPreparationMode.LeadingRobotOnly,
                null,
                false,
                BatchPathPreparationScope.AllRobots),
            (
                "dynamic-longest-waiting",
                TaskPathPreparationMode.LeadingRobotOnly,
                new LongestWaitingExecutionFrontierPolicy(),
                false,
                BatchPathPreparationScope.AllRobots),
            (
                "batched-stable-first",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                true,
                BatchPathPreparationScope.SelectedFrontier),
            (
                "batched-stable-longest-waiting",
                TaskPathPreparationMode.None,
                new LongestWaitingExecutionFrontierPolicy(),
                true,
                BatchPathPreparationScope.SelectedFrontier),
            (
                "batched-stable-highest-priority",
                TaskPathPreparationMode.None,
                new HighestTaskPriorityExecutionFrontierPolicy(),
                true,
                BatchPathPreparationScope.SelectedFrontier),
            (
                "batched-all",
                TaskPathPreparationMode.None,
                null,
                true,
                BatchPathPreparationScope.AllRobots),
        };
        var records = new List<PathHandoffRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            PathHandoffRun record = Run(
                                venue,
                                robotCount,
                                taskCount,
                                seed,
                                variant.Mode,
                                variant.Name,
                                variant.FrontierPolicy,
                                useBatchedPathHandoff: variant.Batched,
                                batchPreparationScope: variant.BatchScope);
                            records.Add(record with
                            {
                                Mode = $"{record.Mode}:{taskFlow}",
                            });
                        }
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskCount,
                record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "dynamic-longest-waiting",
                     "batched-stable-first",
                     "batched-stable-longest-waiting",
                     "batched-stable-highest-priority",
                     "batched-all",
                 })
        {
            var comparisons = groups.Select(group => (
                Leading: group.Single(record =>
                    record.Mode.StartsWith(
                        "confirmed-leading:",
                        StringComparison.Ordinal)),
                Variant: group.Single(record =>
                    record.Mode.StartsWith(
                        $"{strategy}:",
                        StringComparison.Ordinal))))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Leading.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Leading.Completed);
            output.WriteLine(
                $"STABLE-FRONTIER,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed}," +
                $"tied={comparisons.Length - improved - regressed}," +
                $"leadingCompleted={comparisons.Average(pair => pair.Leading.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"leadingPrepared={comparisons.Sum(pair => pair.Leading.Prepared)}," +
                $"leadingAccepted={comparisons.Sum(pair => pair.Leading.Accepted)}," +
                $"leadingRejected={comparisons.Sum(pair => pair.Leading.Rejected)}," +
                $"leadingFrontierPlanning={comparisons.Sum(pair => pair.Leading.FrontierPlanning)}," +
                $"leadingPlanning={comparisons.Sum(pair => pair.Leading.PlanningCount)}," +
                $"prepared={comparisons.Sum(pair => pair.Variant.Prepared)}," +
                $"accepted={comparisons.Sum(pair => pair.Variant.Accepted)}," +
                $"rejected={comparisons.Sum(pair => pair.Variant.Rejected)}," +
                $"frontierPlanning={comparisons.Sum(pair => pair.Variant.FrontierPlanning)}," +
                $"frontierAccepted={comparisons.Sum(pair => pair.Variant.FrontierAccepted)}," +
                $"planning={comparisons.Sum(pair => pair.Variant.PlanningCount)}");
            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Leading.Completed)
                         .OrderBy(pair => pair.Leading.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Leading.RobotCount)
                         .ThenBy(pair => pair.Leading.TaskCount)
                         .ThenBy(pair => pair.Leading.Seed))
            {
                output.WriteLine(
                    $"STABLE-FRONTIER-REGRESSION,{strategy}," +
                    $"{regression.Leading.VenueId}," +
                    $"{regression.Leading.RobotCount}," +
                    $"{regression.Leading.TaskCount}," +
                    $"{regression.Leading.Seed}," +
                    $"{regression.Leading.Completed}," +
                    $"{regression.Variant.Completed}," +
                    $"{regression.Leading.Prepared}," +
                    $"{regression.Variant.Prepared}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
        Assert.All(
            records.Where(record =>
                record.Mode.StartsWith(
                    "batched-stable-",
                    StringComparison.Ordinal)),
            record =>
            {
                Assert.Equal(0, record.Rejected);
                Assert.Equal(
                    record.FrontierPlanning,
                    record.FrontierAccepted);
            });
    }

    [Fact]
    public void StableFrontierRegressions_TraceFirstDivergence()
    {
        var scenarios = new[]
        {
            ("generated-20261201", 20, 40, 20261203),
            ("generated-20261202", 20, 40, 20261202),
        };
        foreach (var scenario in scenarios)
        {
            ShowcaseVenue venue = ShowcaseVenue.All.Single(candidate =>
                string.Equals(
                    candidate.Id,
                    scenario.Item1,
                    StringComparison.Ordinal));
            var leadingTrace = new List<string>();
            var stableTrace = new List<string>();
            PathHandoffRun leading = Run(
                venue,
                scenario.Item2,
                scenario.Item3,
                scenario.Item4,
                TaskPathPreparationMode.LeadingRobotOnly,
                "leading-trace",
                trace: leadingTrace);
            PathHandoffRun stable = Run(
                venue,
                scenario.Item2,
                scenario.Item3,
                scenario.Item4,
                TaskPathPreparationMode.None,
                "stable-trace",
                new FirstAwaitingExecutionFrontierPolicy(),
                useBatchedPathHandoff: true,
                batchPreparationScope:
                    BatchPathPreparationScope.SelectedFrontier,
                trace: stableTrace);
            int divergenceIndex = Enumerable.Range(
                    0,
                    Math.Min(leadingTrace.Count, stableTrace.Count))
                .FirstOrDefault(index =>
                    !string.Equals(
                        leadingTrace[index],
                        stableTrace[index],
                        StringComparison.Ordinal),
                    -1);
            output.WriteLine(
                $"STABLE-FRONTIER-FIRST-DIFF,{scenario.Item1}," +
                $"{scenario.Item2},{scenario.Item3},{scenario.Item4}," +
                $"{divergenceIndex},{leading.Completed},{stable.Completed}");
            if (divergenceIndex < 0)
            {
                Assert.Equal(leading.Completed, stable.Completed);
                continue;
            }

            foreach ((string leadingRobot, string stableRobot) in
                     DifferingRobotTraces(
                         leadingTrace[divergenceIndex],
                         stableTrace[divergenceIndex]))
            {
                output.WriteLine(
                    $"STABLE-FRONTIER-ROBOT-DIFF,{scenario.Item1}," +
                    $"{scenario.Item2},{scenario.Item3},{scenario.Item4}," +
                    $"{divergenceIndex},{leadingRobot},{stableRobot}");
            }

            output.WriteLine(
                $"STABLE-FRONTIER-WAIT-DIFF,{scenario.Item1}," +
                $"{scenario.Item2},{scenario.Item3},{scenario.Item4}," +
                $"{divergenceIndex}," +
                $"{WaitForTrace(leadingTrace[divergenceIndex])}," +
                $"{WaitForTrace(stableTrace[divergenceIndex])}");
        }
    }

    [Fact]
    public void FixedVenues_CompareOrderedStableConfirmedFrontier()
    {
        ShowcaseVenue[] venues = ShowcaseVenue.All.ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (
            string Name,
            TaskPathPreparationMode Mode,
            IExecutionPreparationFrontierPolicy? FrontierPolicy,
            bool Batched,
            bool OrderedConfirmed,
            bool RebindOrdered,
            int PrefixClearCells)[]
        {
            (
                "direct-goal",
                TaskPathPreparationMode.None,
                null,
                false,
                false,
                false,
                0),
            (
                "confirmed-leading",
                TaskPathPreparationMode.LeadingRobotOnly,
                null,
                false,
                false,
                false,
                0),
            (
                "dynamic-longest-waiting",
                TaskPathPreparationMode.LeadingRobotOnly,
                new LongestWaitingExecutionFrontierPolicy(),
                false,
                false,
                false,
                0),
            (
                "ordered-stable-first",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                false,
                true,
                false,
                0),
            (
                "ordered-stable-first-rebind",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                false,
                true,
                true,
                0),
            (
                "ordered-stable-first-prefix1",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                false,
                true,
                false,
                1),
            (
                "ordered-stable-first-prefix4",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                false,
                true,
                false,
                4),
            (
                "ordered-stable-first-prefix8",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                false,
                true,
                false,
                8),
            (
                "ordered-stable-longest-waiting",
                TaskPathPreparationMode.None,
                new LongestWaitingExecutionFrontierPolicy(),
                false,
                true,
                false,
                0),
            (
                "batched-stable-first",
                TaskPathPreparationMode.None,
                new FirstAwaitingExecutionFrontierPolicy(),
                true,
                false,
                false,
                0),
        };
        var records = new List<PathHandoffRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                foreach ((int taskCount, string taskFlow) in new[]
                         {
                             (Math.Min(8, robotCount * 2), "light"),
                             (Math.Max(8, robotCount * 2), "dense"),
                         })
                {
                    foreach (int seed in seeds)
                    {
                        foreach (var variant in variants)
                        {
                            PathHandoffRun record = Run(
                                venue,
                                robotCount,
                                taskCount,
                                seed,
                                variant.Mode,
                                variant.Name,
                                variant.FrontierPolicy,
                                useBatchedPathHandoff: variant.Batched,
                                useOrderedConfirmedFrontierHandoff:
                                    variant.OrderedConfirmed,
                                rebindOrderedConfirmedHandoffs:
                                    variant.RebindOrdered,
                                orderedRebindPrefixCells:
                                    variant.PrefixClearCells,
                                batchPreparationScope:
                                    BatchPathPreparationScope.SelectedFrontier);
                            records.Add(record with
                            {
                                Mode = $"{record.Mode}:{taskFlow}",
                            });
                        }
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (
                record.VenueId,
                record.RobotCount,
                record.TaskCount,
                record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "dynamic-longest-waiting",
                     "ordered-stable-first",
                     "ordered-stable-first-rebind",
                     "ordered-stable-first-prefix1",
                     "ordered-stable-first-prefix4",
                     "ordered-stable-first-prefix8",
                     "ordered-stable-longest-waiting",
                     "batched-stable-first",
                 })
        {
            var comparisons = groups.Select(group => (
                Leading: group.Single(record =>
                    record.Mode.StartsWith(
                        "confirmed-leading:",
                        StringComparison.Ordinal)),
                Variant: group.Single(record =>
                    record.Mode.StartsWith(
                        $"{strategy}:",
                        StringComparison.Ordinal))))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Leading.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Leading.Completed);
            output.WriteLine(
                $"ORDERED-FRONTIER,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed}," +
                $"tied={comparisons.Length - improved - regressed}," +
                $"leadingCompleted={comparisons.Average(pair => pair.Leading.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"prepared={comparisons.Sum(pair => pair.Variant.Prepared)}," +
                $"accepted={comparisons.Sum(pair => pair.Variant.Accepted)}," +
                $"rejected={comparisons.Sum(pair => pair.Variant.Rejected)}," +
                $"planning={comparisons.Sum(pair => pair.Variant.PlanningCount)}");
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * 2 * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
        Assert.All(groups, group =>
        {
            PathHandoffRun leading = group.Single(record =>
                record.Mode.StartsWith(
                    "confirmed-leading:",
                    StringComparison.Ordinal));
            PathHandoffRun ordered = group.Single(record =>
                record.Mode.StartsWith(
                    "ordered-stable-first:",
                    StringComparison.Ordinal));
            Assert.True(
                ordered.Completed >= leading.Completed,
                $"ordered-stable-first 在 {group.Key} 回退了完成任务数。");
            Assert.True(
                ordered.Completed - ordered.Failed >=
                leading.Completed - leading.Failed,
                $"ordered-stable-first 在 {group.Key} 用失败换取了完成数增长。");
            Assert.Equal(leading.Cancelled, ordered.Cancelled);
        });
    }

    private static PathHandoffRun Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        TaskPathPreparationMode preparationMode,
        string mode,
        IExecutionPreparationFrontierPolicy? frontierPolicy = null,
        bool useConfirmedPathHandoff = false,
        bool useBatchedPathHandoff = false,
        bool useOrderedConfirmedFrontierHandoff = false,
        bool rebindOrderedConfirmedHandoffs = false,
        int orderedRebindPrefixCells = 0,
        BatchPathPreparationScope batchPreparationScope =
            BatchPathPreparationScope.AllRobots,
        List<string>? trace = null)
    {
        const double stepSeconds = 0.05;
        SortingDispatcher? priorityDispatcher = null;
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            FleetTuningOptions.EfficiencyFirst,
            executionPreparationFrontierPolicy: frontierPolicy,
            robotTaskPriority: robotId =>
                priorityDispatcher?.GetAssignedTaskPriority(robotId) ?? 0);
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

        ITaskExecutionCommandPort executionPort;
        if (useOrderedConfirmedFrontierHandoff)
        {
            executionPort = new OrderedConfirmedPathTaskExecutionPort(
                fleet,
                deferSelectedHandoffToEnd: true,
                confirmedPathAdmissionMode:
                    orderedRebindPrefixCells > 0
                        ? ConfirmedPathAdmissionMode.RebindIfPrefixClear
                        : rebindOrderedConfirmedHandoffs
                            ? ConfirmedPathAdmissionMode.RebindIfClear
                            : ConfirmedPathAdmissionMode.StrictRevision,
                confirmedPathRebindClearCells:
                    orderedRebindPrefixCells > 0
                        ? orderedRebindPrefixCells
                        : 8);
        }
        else if (useBatchedPathHandoff)
        {
            executionPort = new BatchedConfirmedPathTaskExecutionPort(
                fleet,
                batchPreparationScope);
        }
        else
        {
            executionPort = new FleetTaskExecutionPort(
                fleet,
                useConfirmedPathHandoff
                    ? TaskPathPreparationMode.None
                    : preparationMode);
            if (useConfirmedPathHandoff)
            {
                executionPort = new ConfirmedPathTaskExecutionPort(
                    executionPort,
                    new FleetTaskExecutionPathPreparationPort(
                        fleet,
                        preparationMode));
            }
        }

        var dispatcher = new SortingDispatcher(
            fleet,
            venue.Map,
            venue.Stations,
            new DispatchOptions(
                MaxTasksPerRobot: 1,
                NoProgressTimeoutSeconds: 120.0,
                StandbyCells: venue.StandbyCells,
                RelayAfterDrop: false),
            executionPort: executionPort);
        priorityDispatcher = dispatcher;
        IReadOnlyList<Station> pickups = venue.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops = venue.Stations.GetByKind(StationKind.Drop);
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
        for (int tick = 0; tick < 4000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            dispatcher.Step(snapshot.Robots, stepSeconds, snapshot.SimulatedSeconds);
            if (trace is not null)
            {
                trace.Add(BuildTrace(
                    tick,
                    fleet.GetSnapshot(),
                    tasks,
                    fleet.Traffic));
            }

            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        int prepared = metrics.PreparedPathCount;
        int accepted = metrics.PreparedPathAcceptedCount;
        int rejected = metrics.PreparedPathRejectedCount;
        return new PathHandoffRun(
            venue.Id,
            robotCount,
            taskCount,
            seed,
            mode,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            metrics.PathPlanningCount,
            prepared,
            accepted,
            rejected,
            Math.Max(0, prepared - accepted - rejected),
            metrics.FrontierPathPlanningCount,
            metrics.FrontierPathAcceptedCount,
            metrics.TotalDrivingDistanceMeters,
            metrics.WaitingRobotTicks,
            metrics.TotalPathPlanningMilliseconds,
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

    private static string BuildTrace(
        int tick,
        FleetSnapshot snapshot,
        IReadOnlyList<SortingTask> tasks,
        ITrafficPolicy traffic)
    {
        string robots = string.Join(
            ";",
            snapshot.Robots.Select(robot =>
            {
                IReadOnlyList<GridPosition> path =
                    robot.RemainingPath ?? Array.Empty<GridPosition>();
                return $"{robot.RobotId}@{robot.Cell}:{robot.State}:" +
                       $"{robot.GoalCell?.ToString() ?? "-"}:" +
                       $"path={path.Count}:" +
                       $"first={path.FirstOrDefault()}:last={path.LastOrDefault()}:" +
                       $"hash={PathHash(path):X8}";
            }));
        string taskStates = string.Join(
            ";",
            tasks.Select(task =>
                $"{task.TaskId}:{task.State}:{task.AssignedRobotId ?? "-"}"));
        string waitFor = string.Join(
            ";",
            traffic.GetWaitForEdgesCopy()
                .OrderBy(pair => pair.Key, StringComparer.Ordinal)
                .Select(pair =>
                    $"{pair.Key}->{string.Join("|", pair.Value)}"));
        return
            $"tick={tick};robots={robots};tasks={taskStates};waitFor={waitFor}";
    }

    private static uint PathHash(IReadOnlyList<GridPosition> path)
    {
        uint hash = 2166136261;
        foreach (GridPosition cell in path)
        {
            hash = (hash ^ (uint)cell.Row) * 16777619;
            hash = (hash ^ (uint)cell.Column) * 16777619;
        }

        return hash;
    }

    private static IEnumerable<(string Direct, string Candidate)>
        DifferingRobotTraces(string directTrace, string candidateTrace)
    {
        string[] directRobots = RobotTraceParts(directTrace);
        string[] candidateRobots = RobotTraceParts(candidateTrace);
        int count = Math.Min(directRobots.Length, candidateRobots.Length);
        for (int index = 0; index < count; index++)
        {
            if (!string.Equals(
                    directRobots[index],
                    candidateRobots[index],
                    StringComparison.Ordinal))
            {
                yield return (directRobots[index], candidateRobots[index]);
            }
        }
    }

    private static string[] RobotTraceParts(string trace)
    {
        int robotsStart = trace.IndexOf("robots=", StringComparison.Ordinal) +
                          "robots=".Length;
        int tasksStart = trace.IndexOf(";tasks=", StringComparison.Ordinal);
        return trace[robotsStart..tasksStart]
            .Split(';', StringSplitOptions.RemoveEmptyEntries);
    }

    private static string WaitForTrace(string trace)
    {
        const string marker = ";waitFor=";
        int start = trace.IndexOf(marker, StringComparison.Ordinal);
        return start < 0
            ? "-"
            : trace[(start + marker.Length)..];
    }

    private static double Percentile(double[] values, double percentile)
    {
        double[] ordered = values.OrderBy(value => value).ToArray();
        int index = (int)Math.Ceiling(percentile * ordered.Length) - 1;
        return ordered[Math.Clamp(index, 0, ordered.Length - 1)];
    }

    private sealed record PathHandoffRun(
        string VenueId,
        int RobotCount,
        int TaskCount,
        int Seed,
        string Mode,
        int Completed,
        int Failed,
        int Cancelled,
        int PlanningCount,
        int Prepared,
        int Accepted,
        int Rejected,
        int Unconsumed,
        int FrontierPlanning,
        int FrontierAccepted,
        double DistanceMeters,
        long WaitingTicks,
        double PlanningMilliseconds,
        int Conflicts);
}
