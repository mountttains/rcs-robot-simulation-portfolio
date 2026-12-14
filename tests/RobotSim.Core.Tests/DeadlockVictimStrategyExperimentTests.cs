using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0014 的有限受害者策略对照实验。</summary>
public sealed class DeadlockVictimStrategyExperimentTests(
    ITestOutputHelper output)
{
    [Fact]
    public void FixedScenarios_CompareLongestWaitingAndShortestRemaining()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var records = new List<VictimStrategyRun>();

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
                        DeadlockVictimRule.LongestWaiting,
                        "longest-waiting"));
                    records.Add(Run(
                        venue,
                        robotCount,
                        taskCount,
                        seed,
                        DeadlockVictimRule.ShortestRemaining,
                        "shortest-remaining"));
                }
            }
        }

        foreach (VictimStrategyRun record in records)
        {
            output.WriteLine(
                $"VICTIM,{record.VenueId},{record.RobotCount},{record.TaskCount}," +
                $"{record.Seed},{record.Strategy},{record.Completed},{record.Failed}," +
                $"{record.Cancelled},{record.Pending},{record.P95CompletionSeconds?.ToString("0.###") ?? "NA"}," +
                $"{record.WaitingTicks},{record.Recoveries},{record.AutoRetries}," +
                $"{record.DistanceMeters:0.###},{record.PolicyRequests}," +
                $"{record.CandidatesObserved},{record.Conflicts}");
        }

        var comparisons = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .Select(group => (
                Longest: group.Single(record => record.Strategy == "longest-waiting"),
                Shortest: group.Single(record => record.Strategy == "shortest-remaining")))
            .ToArray();

        int improved = comparisons.Count(pair =>
            pair.Shortest.Completed > pair.Longest.Completed);
        int regressed = comparisons.Count(pair =>
            pair.Shortest.Completed < pair.Longest.Completed);
        int tied = comparisons.Length - improved - regressed;

        output.WriteLine(
            $"VICTIM-SUMMARY,pairs={comparisons.Length},improved={improved}," +
            $"regressed={regressed},tied={tied}," +
            $"longestCompleted={comparisons.Average(pair => pair.Longest.Completed):0.###}," +
            $"shortestCompleted={comparisons.Average(pair => pair.Shortest.Completed):0.###}," +
            $"longestWaiting={comparisons.Sum(pair => pair.Longest.WaitingTicks)}," +
            $"shortestWaiting={comparisons.Sum(pair => pair.Shortest.WaitingTicks)}," +
            $"longestRecoveries={comparisons.Sum(pair => pair.Longest.Recoveries)}," +
            $"shortestRecoveries={comparisons.Sum(pair => pair.Shortest.Recoveries)}," +
            $"longestDistance={comparisons.Average(pair => pair.Longest.DistanceMeters):0.###}," +
            $"shortestDistance={comparisons.Average(pair => pair.Shortest.DistanceMeters):0.###}," +
            $"longestFailures={comparisons.Sum(pair => pair.Longest.Failed)}," +
            $"shortestFailures={comparisons.Sum(pair => pair.Shortest.Failed)}," +
            $"longestPending={comparisons.Sum(pair => pair.Longest.Pending)}," +
            $"shortestPending={comparisons.Sum(pair => pair.Shortest.Pending)}," +
            $"longestAutoRetries={comparisons.Sum(pair => pair.Longest.AutoRetries)}," +
            $"shortestAutoRetries={comparisons.Sum(pair => pair.Shortest.AutoRetries)}," +
            $"longestRequests={comparisons.Sum(pair => pair.Longest.PolicyRequests)}," +
            $"shortestRequests={comparisons.Sum(pair => pair.Shortest.PolicyRequests)}," +
            $"longestCandidates={comparisons.Sum(pair => pair.Longest.CandidatesObserved)}," +
            $"shortestCandidates={comparisons.Sum(pair => pair.Shortest.CandidatesObserved)}");

        foreach (var regression in comparisons
                     .Where(pair => pair.Shortest.Completed < pair.Longest.Completed)
                     .OrderBy(pair => pair.Longest.VenueId, StringComparer.Ordinal)
                     .ThenBy(pair => pair.Longest.RobotCount)
                     .ThenBy(pair => pair.Longest.Seed))
        {
            output.WriteLine(
                $"VICTIM-REGRESSION,{regression.Longest.VenueId}," +
                $"{regression.Longest.RobotCount},{regression.Longest.Seed}," +
                $"{regression.Longest.Completed},{regression.Shortest.Completed}," +
                $"{regression.Longest.WaitingTicks},{regression.Shortest.WaitingTicks}," +
                $"{regression.Longest.Recoveries},{regression.Shortest.Recoveries}");
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * 2,
            records.Count);
        Assert.All(records, record =>
        {
            Assert.Equal(0, record.Conflicts);
            Assert.InRange(
                record.Completed + record.Failed + record.Cancelled + record.Pending,
                0,
                record.TaskCount);
        });

        VictimStrategyRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(8, robotCounts[0] * 2),
            seeds[0],
            DeadlockVictimRule.LongestWaiting,
            "longest-waiting");
        VictimStrategyRun original = records.Single(record =>
            record.VenueId == venues[0].Id &&
            record.RobotCount == robotCounts[0] &&
            record.Seed == seeds[0] &&
            record.Strategy == "longest-waiting");
        AssertRunEquivalent(original, repeated);
    }

    [Fact]
    public void RegressionScenarios_ExposeFirstDivergentVictimDecision()
    {
        var regressions = new[]
        {
            (VenueId: "gateway", RobotCount: 20, Seed: 20261202),
            (VenueId: "gateway", RobotCount: 20, Seed: 20261203),
            (VenueId: "loop", RobotCount: 8, Seed: 20261201),
            (VenueId: "loop", RobotCount: 8, Seed: 20261202),
            (VenueId: "loop", RobotCount: 20, Seed: 20261201),
            (VenueId: "sorting-center", RobotCount: 20, Seed: 20261201),
            (VenueId: "sorting-center", RobotCount: 20, Seed: 20261202),
        };

        int divergentScenarioCount = 0;
        foreach (var scenario in regressions)
        {
            ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(scenario.VenueId);
            int taskCount = Math.Max(8, scenario.RobotCount * 2);
            VictimStrategyRun longest = Run(
                venue,
                scenario.RobotCount,
                taskCount,
                scenario.Seed,
                DeadlockVictimRule.LongestWaiting,
                "longest-waiting");
            VictimStrategyRun shortest = Run(
                venue,
                scenario.RobotCount,
                taskCount,
                scenario.Seed,
                DeadlockVictimRule.ShortestRemaining,
                "shortest-remaining");

            (DeadlockVictimDecision Longest, DeadlockVictimDecision Shortest)? divergence =
                FirstDivergence(longest.Decisions, shortest.Decisions);
            if (divergence is null)
            {
                // 路径代价变化会让某个历史种子不再产生两种策略分歧。保留原候选集用于
                // 回归搜索，但要求至少仍有场景能证明策略差异可被观测，避免把偶然的
                // 路径 tie-break 当成策略端口永久有效的唯一证据。
                output.WriteLine(
                    $"VICTIM-REGRESSION-NO-DIVERGENCE,{scenario.VenueId}," +
                    $"{scenario.RobotCount},{scenario.Seed}");
                continue;
            }

            divergentScenarioCount++;

            output.WriteLine(
                $"VICTIM-REGRESSION-TRACE,{scenario.VenueId},{scenario.RobotCount}," +
                $"{scenario.Seed},{longest.Completed},{shortest.Completed}," +
                $"{longest.PolicyRequests},{shortest.PolicyRequests}," +
                $"{DescribeDecision(divergence!.Value.Longest)}," +
                $"{DescribeDecision(divergence.Value.Shortest)}," +
                $"{SelectedHistogram(longest.Decisions)}," +
                $"{SelectedHistogram(shortest.Decisions)}");
        }

        Assert.True(
            divergentScenarioCount > 0,
            "历史回归候选集中未找到任何两种受害者策略分歧，诊断已失去区分力。");
    }

    [Fact]
    public void FixedScenarios_CompareWaitGuardHybridCandidates()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var guards = new (string Name, long Ticks)[]
        {
            ("guard-15", 15),
            ("guard-30", 30),
            ("guard-60", 60),
        };
        var records = new List<VictimStrategyRun>();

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
                        DeadlockVictimRule.LongestWaiting,
                        "longest-waiting"));
                    foreach (var guard in guards)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            DeadlockVictimRule.LongestWaiting,
                            guard.Name,
                            new WaitGuardVictimPolicy(guard.Ticks)));
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variants: group
                    .Where(record => record.Strategy != "longest-waiting")
                    .ToArray()))
            .ToArray();

        foreach (var guard in guards)
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Baseline,
                Variant: group.Variants.Single(record => record.Strategy == guard.Name)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;

            output.WriteLine(
                $"VICTIM-HYBRID-SUMMARY,{guard.Name},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"VICTIM-HYBRID-REGRESSION,{guard.Name}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * (1 + guards.Length),
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    [Fact]
    public void FixedScenarios_ComparePeerOverlapVictimPolicies()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, IDeadlockVictimPolicy? Policy)[]
        {
            ("longest-waiting", null),
            ("minimum-overlap", new MinimumPeerOverlapVictimPolicy()),
            ("no-reentry", new NoPeerReentryVictimPolicy()),
        };
        var records = new List<VictimStrategyRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            DeadlockVictimRule.LongestWaiting,
                            variant.Name,
                            variant.Policy));
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .ToArray();
        foreach (string strategy in new[] { "minimum-overlap", "no-reentry" })
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variant: group.Single(record => record.Strategy == strategy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"VICTIM-OVERLAP-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}," +
                $"baselinePending={comparisons.Sum(pair => pair.Baseline.Pending)}," +
                $"variantPending={comparisons.Sum(pair => pair.Variant.Pending)}," +
                $"baselineAutoRetries={comparisons.Sum(pair => pair.Baseline.AutoRetries)}," +
                $"variantAutoRetries={comparisons.Sum(pair => pair.Variant.AutoRetries)}," +
                $"baselineRequests={comparisons.Sum(pair => pair.Baseline.PolicyRequests)}," +
                $"variantRequests={comparisons.Sum(pair => pair.Variant.PolicyRequests)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"VICTIM-OVERLAP-REGRESSION,{strategy}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));

        VictimStrategyRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(8, robotCounts[0] * 2),
            seeds[0],
            DeadlockVictimRule.LongestWaiting,
            "minimum-overlap",
            new MinimumPeerOverlapVictimPolicy());
        VictimStrategyRun original = records.Single(record =>
            record.VenueId == venues[0].Id &&
            record.RobotCount == robotCounts[0] &&
            record.Seed == seeds[0] &&
            record.Strategy == "minimum-overlap");
        AssertRunEquivalent(original, repeated);
    }

    [Fact]
    public void FixedScenarios_CompareFullPathReentryRiskPolicies()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, IDeadlockVictimPolicy? Policy)[]
        {
            ("longest-waiting", null),
            ("minimum-path-overlap", new MinimumRetreatPathOverlapPolicy()),
            ("minimum-reentry-pressure", new MinimumReentryPressurePolicy()),
        };
        var records = new List<VictimStrategyRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            DeadlockVictimRule.LongestWaiting,
                            variant.Name,
                            variant.Policy));
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "minimum-path-overlap",
                     "minimum-reentry-pressure",
                 })
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variant: group.Single(record => record.Strategy == strategy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"VICTIM-REENTRY-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}," +
                $"baselinePending={comparisons.Sum(pair => pair.Baseline.Pending)}," +
                $"variantPending={comparisons.Sum(pair => pair.Variant.Pending)}," +
                $"baselineAutoRetries={comparisons.Sum(pair => pair.Baseline.AutoRetries)}," +
                $"variantAutoRetries={comparisons.Sum(pair => pair.Variant.AutoRetries)}," +
                $"baselineRequests={comparisons.Sum(pair => pair.Baseline.PolicyRequests)}," +
                $"variantRequests={comparisons.Sum(pair => pair.Variant.PolicyRequests)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"VICTIM-REENTRY-REGRESSION,{strategy}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));

        VictimStrategyRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(8, robotCounts[0] * 2),
            seeds[0],
            DeadlockVictimRule.LongestWaiting,
            "minimum-path-overlap",
            new MinimumRetreatPathOverlapPolicy());
        VictimStrategyRun original = records.Single(record =>
            record.VenueId == venues[0].Id &&
            record.RobotCount == robotCounts[0] &&
            record.Seed == seeds[0] &&
            record.Strategy == "minimum-path-overlap");
        AssertRunEquivalent(original, repeated);
    }

    [Fact]
    public void FullPathRegressionScenarios_ExposeFirstDivergentDecision()
    {
        var regressions = new[]
        {
            (VenueId: "rack-aisle", RobotCount: 8, Seed: 20261201),
            (VenueId: "rack-aisle", RobotCount: 8, Seed: 20261203),
        };

        int divergentScenarioCount = 0;
        foreach (var scenario in regressions)
        {
            ShowcaseVenue venue = ShowcaseVenue.FindByIdOrFirst(scenario.VenueId);
            int taskCount = Math.Max(8, scenario.RobotCount * 2);
            VictimStrategyRun baseline = Run(
                venue,
                scenario.RobotCount,
                taskCount,
                scenario.Seed,
                DeadlockVictimRule.LongestWaiting,
                "longest-waiting");
            VictimStrategyRun candidate = Run(
                venue,
                scenario.RobotCount,
                taskCount,
                scenario.Seed,
                DeadlockVictimRule.LongestWaiting,
                "minimum-path-overlap",
                new MinimumRetreatPathOverlapPolicy());

            (DeadlockVictimDecision Longest, DeadlockVictimDecision Shortest)? divergence =
                FirstDivergence(baseline.Decisions, candidate.Decisions);
            if (divergence is null)
            {
                output.WriteLine(
                    $"VICTIM-REENTRY-NO-DIVERGENCE,{scenario.VenueId}," +
                    $"{scenario.RobotCount},{scenario.Seed}," +
                    $"{baseline.Completed},{candidate.Completed}," +
                    $"{baseline.PolicyRequests},{candidate.PolicyRequests}");
                continue;
            }

            divergentScenarioCount++;

            output.WriteLine(
                $"VICTIM-REENTRY-TRACE,{scenario.VenueId}," +
                $"{scenario.RobotCount},{scenario.Seed}," +
                $"{baseline.Completed},{candidate.Completed}," +
                $"{baseline.PolicyRequests},{candidate.PolicyRequests}," +
                $"{DescribeDecision(divergence.Value.Longest)}," +
                $"{DescribeDecision(divergence.Value.Shortest)}," +
                $"{SelectedHistogram(baseline.Decisions)}," +
                $"{SelectedHistogram(candidate.Decisions)}");
        }

        Assert.True(
            divergentScenarioCount > 0,
            "历史完整路径回退候选集中未找到任何两种受害者策略分歧，诊断已失去区分力。");
    }

    [Fact]
    public void FixedScenarios_ComparePostRetreatRiskPolicies()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, IDeadlockVictimPolicy? Policy)[]
        {
            ("longest-waiting", null),
            ("minimum-post-retreat-risk", new MinimumPostRetreatRiskPolicy()),
            ("minimum-post-retreat-cost", new MinimumPostRetreatCostPolicy()),
        };
        var records = new List<VictimStrategyRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            DeadlockVictimRule.LongestWaiting,
                            variant.Name,
                            variant.Policy));
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "minimum-post-retreat-risk",
                     "minimum-post-retreat-cost",
                 })
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variant: group.Single(record => record.Strategy == strategy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"VICTIM-POST-RETREAT-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}," +
                $"baselinePending={comparisons.Sum(pair => pair.Baseline.Pending)}," +
                $"variantPending={comparisons.Sum(pair => pair.Variant.Pending)}," +
                $"baselineAutoRetries={comparisons.Sum(pair => pair.Baseline.AutoRetries)}," +
                $"variantAutoRetries={comparisons.Sum(pair => pair.Variant.AutoRetries)}," +
                $"baselineRequests={comparisons.Sum(pair => pair.Baseline.PolicyRequests)}," +
                $"variantRequests={comparisons.Sum(pair => pair.Variant.PolicyRequests)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"VICTIM-POST-RETREAT-REGRESSION,{strategy}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));

        VictimCandidateSnapshot[] postRetreatCandidates = records
            .Where(record => record.Strategy != "longest-waiting")
            .SelectMany(record => record.Decisions)
            .SelectMany(decision => decision.Candidates)
            .ToArray();
        int costedCandidates = postRetreatCandidates.Count(candidate =>
            candidate.PostRetreatPathCost > 0);
        int failedCandidates = postRetreatCandidates.Count(candidate =>
            candidate.PostRetreatPlanningFailed);
        output.WriteLine(
            $"VICTIM-POST-RETREAT-METRICS,candidates={postRetreatCandidates.Length}," +
            $"costed={costedCandidates},failed={failedCandidates}," +
            $"pathOverlap={postRetreatCandidates.Count(candidate => candidate.PostRetreatPathOverlapCells > 0)}," +
            $"pressure={postRetreatCandidates.Count(candidate => candidate.PostRetreatReentryPressure > 0)}");
        Assert.Contains(
            postRetreatCandidates,
            candidate =>
                candidate.PostRetreatPathCost > 0 ||
                candidate.PostRetreatPathOverlapCells > 0 ||
                candidate.PostRetreatReentryPressure > 0 ||
                candidate.PostRetreatPlanningFailed);

        VictimStrategyRun repeated = Run(
            venues[0],
            robotCounts[0],
            Math.Max(8, robotCounts[0] * 2),
            seeds[0],
            DeadlockVictimRule.LongestWaiting,
            "minimum-post-retreat-risk",
            new MinimumPostRetreatRiskPolicy());
        VictimStrategyRun original = records.Single(record =>
            record.VenueId == venues[0].Id &&
            record.RobotCount == robotCounts[0] &&
            record.Seed == seeds[0] &&
            record.Strategy == "minimum-post-retreat-risk");
        AssertRunEquivalent(original, repeated);
    }

    [Fact]
    public void FixedScenarios_CompareDispatchAndReservationContextPolicies()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, IDeadlockVictimPolicy? Policy)[]
        {
            ("longest-waiting", null),
            ("later-dispatch-first", new LaterDispatchVictimPolicy()),
            ("smallest-reservation-first", new SmallestReservationVictimPolicy()),
        };
        var records = new List<VictimStrategyRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            DeadlockVictimRule.LongestWaiting,
                            variant.Name,
                            variant.Policy));
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .ToArray();
        foreach (string strategy in new[]
                 {
                     "later-dispatch-first",
                     "smallest-reservation-first",
                 })
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variant: group.Single(record => record.Strategy == strategy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"VICTIM-CONTEXT-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}," +
                $"baselineRequests={comparisons.Sum(pair => pair.Baseline.PolicyRequests)}," +
                $"variantRequests={comparisons.Sum(pair => pair.Variant.PolicyRequests)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"VICTIM-CONTEXT-REGRESSION,{strategy}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    [Fact]
    public void FixedScenarios_CompareReservationWaitGuardPolicies()
    {
        string[] venueIds = { "sorting-center", "gateway", "rack-aisle", "loop" };
        ShowcaseVenue[] venues = venueIds
            .Select(ShowcaseVenue.FindByIdOrFirst)
            .ToArray();
        int[] robotCounts = { 2, 5, 8, 20 };
        int[] seeds = { 20261201, 20261202, 20261203 };
        var variants = new (string Name, IDeadlockVictimPolicy? Policy)[]
        {
            ("longest-waiting", null),
            ("smallest-reservation-first", new SmallestReservationVictimPolicy()),
            ("reservation-guard-15", new ReservationWaitGuardVictimPolicy(15)),
            ("reservation-guard-30", new ReservationWaitGuardVictimPolicy(30)),
            ("reservation-guard-60", new ReservationWaitGuardVictimPolicy(60)),
        };
        var records = new List<VictimStrategyRun>();

        foreach (ShowcaseVenue venue in venues)
        {
            foreach (int robotCount in robotCounts)
            {
                int taskCount = Math.Max(8, robotCount * 2);
                foreach (int seed in seeds)
                {
                    foreach (var variant in variants)
                    {
                        records.Add(Run(
                            venue,
                            robotCount,
                            taskCount,
                            seed,
                            DeadlockVictimRule.LongestWaiting,
                            variant.Name,
                            variant.Policy));
                    }
                }
            }
        }

        var groups = records
            .GroupBy(record => (record.VenueId, record.RobotCount, record.Seed))
            .ToArray();
        foreach (string strategy in variants
                     .Skip(1)
                     .Select(variant => variant.Name))
        {
            var comparisons = groups.Select(group => (
                Baseline: group.Single(record => record.Strategy == "longest-waiting"),
                Variant: group.Single(record => record.Strategy == strategy)))
                .ToArray();
            int improved = comparisons.Count(pair =>
                pair.Variant.Completed > pair.Baseline.Completed);
            int regressed = comparisons.Count(pair =>
                pair.Variant.Completed < pair.Baseline.Completed);
            int tied = comparisons.Length - improved - regressed;
            output.WriteLine(
                $"VICTIM-GUARD-SUMMARY,{strategy},pairs={comparisons.Length}," +
                $"improved={improved},regressed={regressed},tied={tied}," +
                $"baselineCompleted={comparisons.Average(pair => pair.Baseline.Completed):0.###}," +
                $"variantCompleted={comparisons.Average(pair => pair.Variant.Completed):0.###}," +
                $"baselineWaiting={comparisons.Sum(pair => pair.Baseline.WaitingTicks)}," +
                $"variantWaiting={comparisons.Sum(pair => pair.Variant.WaitingTicks)}," +
                $"baselineRecoveries={comparisons.Sum(pair => pair.Baseline.Recoveries)}," +
                $"variantRecoveries={comparisons.Sum(pair => pair.Variant.Recoveries)}," +
                $"baselineDistance={comparisons.Average(pair => pair.Baseline.DistanceMeters):0.###}," +
                $"variantDistance={comparisons.Average(pair => pair.Variant.DistanceMeters):0.###}," +
                $"baselineFailures={comparisons.Sum(pair => pair.Baseline.Failed)}," +
                $"variantFailures={comparisons.Sum(pair => pair.Variant.Failed)}," +
                $"baselineRequests={comparisons.Sum(pair => pair.Baseline.PolicyRequests)}," +
                $"variantRequests={comparisons.Sum(pair => pair.Variant.PolicyRequests)}");

            foreach (var regression in comparisons
                         .Where(pair =>
                             pair.Variant.Completed < pair.Baseline.Completed)
                         .OrderBy(pair => pair.Baseline.VenueId, StringComparer.Ordinal)
                         .ThenBy(pair => pair.Baseline.RobotCount)
                         .ThenBy(pair => pair.Baseline.Seed))
            {
                output.WriteLine(
                    $"VICTIM-GUARD-REGRESSION,{strategy}," +
                    $"{regression.Baseline.VenueId}," +
                    $"{regression.Baseline.RobotCount},{regression.Baseline.Seed}," +
                    $"{regression.Baseline.Completed},{regression.Variant.Completed}," +
                    $"{regression.Baseline.WaitingTicks}," +
                    $"{regression.Variant.WaitingTicks}");
            }
        }

        Assert.Equal(
            venues.Length * robotCounts.Length * seeds.Length * variants.Length,
            records.Count);
        Assert.All(records, record => Assert.Equal(0, record.Conflicts));
    }

    private static VictimStrategyRun Run(
        ShowcaseVenue venue,
        int robotCount,
        int taskCount,
        int seed,
        DeadlockVictimRule rule,
        string strategy,
        IDeadlockVictimPolicy? candidatePolicy = null)
    {
        const double stepSeconds = 0.05;
        CountingVictimPolicy policy =
            candidatePolicy is IPostRetreatRiskAwareDeadlockVictimPolicy
                ? new PostRetreatRiskCountingVictimPolicy(candidatePolicy)
                : new CountingVictimPolicy(candidatePolicy);
        var fleet = new FleetSimulation(
            venue.Map,
            new IntersectionMap(venue.Map),
            stepSeconds,
            FleetTuningOptions.EfficiencyFirst,
            deadlockVictimPolicy: policy);
        fleet.VictimRule = rule;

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
            conflicts += supervisor.Check(snapshot).Count;
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics = fleet.GetRuntimeMetrics();
        double[] cycles = tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => task.CycleSeconds!.Value)
            .ToArray();
        return new VictimStrategyRun(
            venue.Id,
            robotCount,
            taskCount,
            seed,
            strategy,
            tasks.Count(task => task.State == TaskState.Completed),
            tasks.Count(task => task.State == TaskState.Failed),
            tasks.Count(task => task.State == TaskState.Cancelled),
            tasks.Count(task => !task.IsTerminal),
            Percentile(cycles, 0.95),
            metrics.WaitingRobotTicks,
            fleet.DeadlockRecoveryCount,
            fleet.DeadlockAutoRetryCount,
            metrics.TotalDrivingDistanceMeters,
            policy.RequestCount,
            policy.CandidatesObserved,
            conflicts,
            policy.Decisions);
    }

    private static (DeadlockVictimDecision Longest, DeadlockVictimDecision Shortest)?
        FirstDivergence(
        IReadOnlyList<DeadlockVictimDecision> longest,
        IReadOnlyList<DeadlockVictimDecision> shortest)
    {
        int count = Math.Min(longest.Count, shortest.Count);
        for (int i = 0; i < count; i++)
        {
            if (longest[i].Tick != shortest[i].Tick ||
                longest[i].SelectedRobotId != shortest[i].SelectedRobotId ||
                !longest[i].Candidates.SequenceEqual(
                    shortest[i].Candidates))
            {
                return (longest[i], shortest[i]);
            }
        }

        return null;
    }

    private static string DescribeDecision(DeadlockVictimDecision decision) =>
        $"tick={decision.Tick};selected={DescribeCandidate(decision, decision.SelectedRobotId)};" +
        $"candidates={string.Join("|", decision.Candidates.Select(DescribeCandidate))}";

    private static string DescribeCandidate(
        DeadlockVictimDecision decision,
        string? robotId) =>
        decision.Candidates
            .Where(candidate => candidate.RobotId == robotId)
            .Select(DescribeCandidate)
            .FirstOrDefault() ?? "-";

    private static string DescribeCandidate(VictimCandidateSnapshot candidate) =>
        $"{candidate.RobotId}(w={candidate.WaitingSinceTick}," +
        $"r={candidate.RemainingPathCells},o={candidate.PeerRouteOverlapCells}," +
        $"p={candidate.PeerRoutePathOverlapCells}," +
        $"x={candidate.PeerRouteReentryPressure}," +
        $"c={(candidate.PostRetreatPlanningFailed ? "FAIL" : candidate.PostRetreatPathCost.ToString())}," +
        $"po={candidate.PostRetreatPathOverlapCells}," +
        $"px={candidate.PostRetreatReentryPressure}," +
        $"q={candidate.TaskPriority},d={candidate.DispatchOrder}," +
        $"h={candidate.HeldReservationCells})";

    private static string SelectedHistogram(
        IReadOnlyList<DeadlockVictimDecision> decisions) =>
        string.Join(
            ";",
            decisions
                .GroupBy(decision => decision.SelectedRobotId)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .Select(group => $"{group.Key}:{group.Count()}"));

    private static void AssertRunEquivalent(
        VictimStrategyRun expected,
        VictimStrategyRun actual)
    {
        Assert.Equal(expected with { Decisions = Array.Empty<DeadlockVictimDecision>() },
            actual with { Decisions = Array.Empty<DeadlockVictimDecision>() });
        Assert.Equal(expected.Decisions.Count, actual.Decisions.Count);
        for (int i = 0; i < expected.Decisions.Count; i++)
        {
            Assert.Equal(expected.Decisions[i].Tick, actual.Decisions[i].Tick);
            Assert.Equal(
                expected.Decisions[i].SelectedRobotId,
                actual.Decisions[i].SelectedRobotId);
            Assert.Equal(
                expected.Decisions[i].Candidates,
                actual.Decisions[i].Candidates);
        }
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

    private sealed class WaitGuardVictimPolicy(long guardTicks)
        : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request)
        {
            if (request.Candidates.Count == 0)
            {
                return null;
            }

            RecoveryCandidate oldest = request.Candidates
                .OrderBy(candidate => candidate.WaitingSinceTick)
                .ThenBy(candidate => candidate.RemainingPathCells)
                .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                .First();
            RecoveryCandidate shortest = request.Candidates
                .OrderBy(candidate => candidate.RemainingPathCells)
                .ThenBy(candidate => candidate.WaitingSinceTick)
                .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                .First();
            long waitGap = shortest.WaitingSinceTick - oldest.WaitingSinceTick;
            return waitGap >= guardTicks ? oldest : shortest;
        }
    }

    private sealed class MinimumPeerOverlapVictimPolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.PeerRouteOverlapCells)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class NoPeerReentryVictimPolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request)
        {
            if (request.Candidates.Count == 0)
            {
                return null;
            }

            IReadOnlyList<RecoveryCandidate> eligible =
                request.Candidates.Any(candidate =>
                    candidate.PeerRouteOverlapCells == 0)
                    ? request.Candidates
                        .Where(candidate => candidate.PeerRouteOverlapCells == 0)
                        .ToArray()
                    : request.Candidates;
            return eligible
                .OrderBy(candidate => candidate.WaitingSinceTick)
                .ThenBy(candidate => candidate.RemainingPathCells)
                .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                .First();
        }
    }

    private sealed class MinimumRetreatPathOverlapPolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.PeerRoutePathOverlapCells)
                    .ThenBy(candidate => candidate.PeerRouteOverlapCells)
                    .ThenBy(candidate => candidate.PeerRouteReentryPressure)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class MinimumReentryPressurePolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.PeerRouteReentryPressure)
                    .ThenBy(candidate => candidate.PeerRoutePathOverlapCells)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class MinimumPostRetreatRiskPolicy
        : IPostRetreatRiskAwareDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.PostRetreatPlanningFailed)
                    .ThenBy(candidate => candidate.PostRetreatPathOverlapCells)
                    .ThenBy(candidate => candidate.PostRetreatReentryPressure)
                    .ThenBy(candidate => candidate.PostRetreatPathCost)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class MinimumPostRetreatCostPolicy
        : IPostRetreatRiskAwareDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.PostRetreatPlanningFailed)
                    .ThenBy(candidate => candidate.PostRetreatPathCost)
                    .ThenBy(candidate => candidate.PostRetreatPathOverlapCells)
                    .ThenBy(candidate => candidate.PostRetreatReentryPressure)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class LaterDispatchVictimPolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderByDescending(candidate => candidate.DispatchOrder)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class SmallestReservationVictimPolicy : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request) =>
            request.Candidates.Count == 0
                ? null
                : request.Candidates
                    .OrderBy(candidate => candidate.HeldReservationCells)
                    .ThenBy(candidate => candidate.WaitingSinceTick)
                    .ThenBy(candidate => candidate.RemainingPathCells)
                    .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                    .First();
    }

    private sealed class ReservationWaitGuardVictimPolicy(
        long maxAdditionalWaitTicks)
        : IDeadlockVictimPolicy
    {
        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request)
        {
            if (request.Candidates.Count == 0)
            {
                return null;
            }

            RecoveryCandidate longest = request.Candidates
                .OrderBy(candidate => candidate.WaitingSinceTick)
                .ThenBy(candidate => candidate.RemainingPathCells)
                .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                .First();
            RecoveryCandidate smallest = request.Candidates
                .OrderBy(candidate => candidate.HeldReservationCells)
                .ThenBy(candidate => candidate.WaitingSinceTick)
                .ThenBy(candidate => candidate.RemainingPathCells)
                .ThenBy(candidate => candidate.RobotId, StringComparer.Ordinal)
                .First();
            bool usesStrictlySmallerReservation =
                smallest.HeldReservationCells <
                longest.HeldReservationCells;
            long additionalWait =
                smallest.WaitingSinceTick - longest.WaitingSinceTick;
            return usesStrictlySmallerReservation &&
                   additionalWait <= maxAdditionalWaitTicks
                ? smallest
                : longest;
        }
    }

    private class CountingVictimPolicy(
        IDeadlockVictimPolicy? candidatePolicy = null)
        : IDeadlockVictimPolicy
    {
        private readonly List<DeadlockVictimDecision> _decisions = new();

        public int RequestCount { get; private set; }

        public long CandidatesObserved { get; private set; }

        public IReadOnlyList<DeadlockVictimDecision> Decisions => _decisions;

        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request)
        {
            RequestCount++;
            CandidatesObserved += request.Candidates.Count;
            RecoveryCandidate? selected = candidatePolicy is null
                ? DeadlockRecoveryPolicy.SelectVictim(
                    request.Candidates,
                    request.Rule,
                    request.Random)
                : candidatePolicy.SelectVictim(request);
            _decisions.Add(new DeadlockVictimDecision(
                request.Tick,
                request.Candidates
                    .Select(candidate => new VictimCandidateSnapshot(
                        candidate.RobotId,
                        candidate.WaitingSinceTick,
                        candidate.RemainingPathCells,
                        candidate.PeerRouteOverlapCells,
                        candidate.PeerRoutePathOverlapCells,
                        candidate.PeerRouteReentryPressure,
                        candidate.PostRetreatPathCost,
                        candidate.PostRetreatPathOverlapCells,
                        candidate.PostRetreatReentryPressure,
                        candidate.PostRetreatPlanningFailed,
                        candidate.TaskPriority,
                        candidate.DispatchOrder,
                        candidate.HeldReservationCells))
                    .ToArray(),
                selected?.RobotId));
            return selected;
        }
    }

    private sealed class PostRetreatRiskCountingVictimPolicy(
        IDeadlockVictimPolicy candidatePolicy)
        : CountingVictimPolicy(candidatePolicy),
          IPostRetreatRiskAwareDeadlockVictimPolicy
    {
    }

    private readonly record struct DeadlockVictimDecision(
        long Tick,
        IReadOnlyList<VictimCandidateSnapshot> Candidates,
        string? SelectedRobotId);

    private readonly record struct VictimCandidateSnapshot(
        string RobotId,
        long WaitingSinceTick,
        int RemainingPathCells,
        int PeerRouteOverlapCells,
        int PeerRoutePathOverlapCells,
        int PeerRouteReentryPressure,
        int PostRetreatPathCost,
        int PostRetreatPathOverlapCells,
        int PostRetreatReentryPressure,
        bool PostRetreatPlanningFailed,
        int TaskPriority,
        int DispatchOrder,
        int HeldReservationCells);

    private sealed record VictimStrategyRun(
        string VenueId,
        int RobotCount,
        int TaskCount,
        int Seed,
        string Strategy,
        int Completed,
        int Failed,
        int Cancelled,
        int Pending,
        double? P95CompletionSeconds,
        long WaitingTicks,
        int Recoveries,
        int AutoRetries,
        double DistanceMeters,
        int PolicyRequests,
        long CandidatesObserved,
        int Conflicts,
        IReadOnlyList<DeadlockVictimDecision> Decisions);
}
