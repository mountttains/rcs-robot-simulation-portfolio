using RobotSim.Core.Metrics;
using RobotSim.Core.Sites;

namespace RobotSim.Core.Tests;

public class QuickAlgorithmComparisonRunnerTests
{
    [Fact]
    public void PathFamily_ProducesComparableCandidateReports()
    {
        var options = new QuickAlgorithmComparisonOptions(
            ShowcaseVenue.Default,
            QuickAlgorithmFamily.PathPlanning,
            RobotCount: 2,
            TaskCount: 4,
            Seed: 20261201,
            TickLimit: 500);

        QuickAlgorithmComparisonResult result =
            QuickAlgorithmComparisonRunner.Run(options);

        Assert.Equal(4, result.Records.Count);
        Assert.Equal(3, result.Reports.Count);
        Assert.All(
            result.Reports,
            report => Assert.Equal(
                ExperimentComparisonStatus.Comparable,
                report.Status));
        Assert.All(
            result.Reports,
            report => Assert.Equal(
                QuickAlgorithmComparisonRunner.PreviewExperimentId,
                report.ExperimentId));
        Assert.All(
            result.Reports,
            report => Assert.Contains("ADR-0002", report.LinkedAdrIds));
        Assert.Contains(
            result.Reports,
            report => report.VariantComparison?.CandidateId ==
                "dijkstra-default");

        string overview =
            ExperimentComparisonOverviewFormatter.Format(result.Reports);
        Assert.Contains("current-a-star → step-a-star", overview);
        Assert.Contains("current-a-star → turn-a-star", overview);
        Assert.Contains("current-a-star → dijkstra-default", overview);
        Assert.Contains("Δ规划耗时(ms)", overview);
        Assert.Contains("不自动判定算法优越", overview);
    }

    [Fact]
    public void DefaultPathPreviewSettings_ProduceCompleteComparableSet()
    {
        var options = new QuickAlgorithmComparisonOptions(
            ShowcaseVenue.Default,
            QuickAlgorithmFamily.PathPlanning,
            RobotCount: 4,
            TaskCount: 20,
            Seed: 20261201,
            TickLimit: 4000);

        QuickAlgorithmComparisonResult result =
            QuickAlgorithmComparisonRunner.Run(options);

        Assert.Equal(4, result.Records.Count);
        Assert.Equal(3, result.Reports.Count);
        Assert.All(
            result.Reports,
            report => Assert.Equal(
                ExperimentComparisonStatus.Comparable,
                report.Status));
    }

    [Fact]
    public void Run_HonorsPreCanceledToken()
    {
        var options = new QuickAlgorithmComparisonOptions(
            ShowcaseVenue.Default,
            QuickAlgorithmFamily.EventReplanning,
            RobotCount: 1,
            TaskCount: 1,
            Seed: 1,
            TickLimit: 1);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        Assert.Throws<OperationCanceledException>(() =>
            QuickAlgorithmComparisonRunner.Run(
                options,
                cancellation.Token));
    }

    [Theory]
    [InlineData(QuickAlgorithmFamily.TrafficControl, "ADR-0008", 3)]
    [InlineData(QuickAlgorithmFamily.EventReplanning, "ADR-0020", 4)]
    public void NonPathFamilies_ProduceComparableCandidateReports(
        QuickAlgorithmFamily family,
        string expectedAdr,
        int expectedReportCount)
    {
        var options = new QuickAlgorithmComparisonOptions(
            ShowcaseVenue.Default,
            family,
            RobotCount: 1,
            TaskCount: 1,
            Seed: 7,
            TickLimit: 50);

        QuickAlgorithmComparisonResult result =
            QuickAlgorithmComparisonRunner.Run(options);

        Assert.Equal(expectedReportCount, result.Reports.Count);
        Assert.All(
            result.Reports,
            report => Assert.Equal(
                ExperimentComparisonStatus.Comparable,
                report.Status));
        Assert.All(
            result.Reports,
            report => Assert.Contains(expectedAdr, report.LinkedAdrIds));
        if (family == QuickAlgorithmFamily.EventReplanning)
        {
            Assert.Contains(
                result.Reports,
                report => report.VariantComparison?.CandidateId ==
                    "target-goal-cell-cleared");
        }
    }

    [Fact]
    public void Options_RejectInvalidLimits()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new QuickAlgorithmComparisonOptions(
                ShowcaseVenue.Default,
                QuickAlgorithmFamily.PathPlanning,
                RobotCount: 0,
                TaskCount: 1,
                Seed: 1).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new QuickAlgorithmComparisonOptions(
                ShowcaseVenue.Default,
                QuickAlgorithmFamily.PathPlanning,
                RobotCount: 1,
                TaskCount: 501,
                Seed: 1).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new QuickAlgorithmComparisonOptions(
                ShowcaseVenue.Default,
                QuickAlgorithmFamily.PathPlanning,
                RobotCount: 1,
                TaskCount: 1,
                Seed: 1,
                TickLimit: 0).Validate());
    }
}
