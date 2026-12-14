using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FleetPlanOwnershipTests
{
    [Fact]
    public void CurrentTrafficRevision_GrantsPlanInstall()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);

        bool granted = ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.Scheduler,
            trafficRevision: 4,
            TestPath(),
            out FleetPathInstallGrant? grant);

        Assert.True(granted);
        Assert.NotNull(grant);
        Assert.Equal("PLAN-1", grant!.PlanId);
        Assert.Equal(1, grant.PlanRevision);
    }

    [Fact]
    public void StaleTrafficRevision_IsRejected()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);

        bool granted = ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.AutomaticPlanning,
            trafficRevision: 3,
            TestPath(),
            out FleetPathInstallGrant? grant);

        Assert.False(granted);
        Assert.Null(grant);
    }

    [Fact]
    public void ManualTakeover_ClearsRobotGrant()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);
        Assert.True(ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.Scheduler,
            trafficRevision: 4,
            TestPath(),
            out _));

        ownership.ClearRobot("R01");

        Assert.Null(ownership.GetGrant("R01"));
    }

    [Fact]
    public void FleetHasSingleGuardedExecutablePathInstall()
    {
        string source = File.ReadAllText(SourcePath(
            "Simulation",
            "FleetSimulation.cs"));

        Assert.Single(
            Regex.Matches(
                    source,
                    @"plan\.Execution\.InstallExecutablePath\(")
                .Cast<Match>());
        Assert.Contains(
            "InstallFleetExecutablePath(",
            source,
            StringComparison.Ordinal);
        Assert.Contains(
            "_planOwnership.BeginScheduling(",
            source,
            StringComparison.Ordinal);
    }

    [Fact]
    public void AuthorizedInstalls_AreCapturedInPlanSnapshot()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);
        Assert.True(ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.EventReplan,
            trafficRevision: 4,
            TestPath(),
            out _));

        FleetPlanContentSnapshot snapshot =
            Assert.IsType<FleetPlanContentSnapshot>(
                ownership.CaptureSnapshot());

        FleetPlanRobotContent robot = Assert.Single(snapshot.Robots);
        Assert.Equal("R01", robot.RobotId);
        Assert.Equal(TestPath(), robot.Cells);
    }

    [Fact]
    public void ValidNextSnapshot_ReplacesCommittedPlanAtomically()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);
        Assert.True(ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.Scheduler,
            trafficRevision: 4,
            TestPath(),
            out _));
        ownership.CommitCurrentSnapshot();
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            trafficRevision: 5,
            tick: 11,
            new FleetPlanRobotContent(
                "R01",
                FleetPathInstallSource.EventReplan,
                new[]
                {
                    new GridPosition(0, 1),
                }));

        bool replaced = ownership.TryReplaceSnapshot(
            next,
            [],
            out FleetPlanContentValidation validation);

        Assert.True(replaced);
        Assert.True(validation.IsValid);
        FleetPlanContentSnapshot captured =
            Assert.IsType<FleetPlanContentSnapshot>(
                ownership.CaptureSnapshot());
        Assert.Equal(2, captured.PlanRevision);
        Assert.Equal(new GridPosition(0, 1), Assert.Single(
            Assert.Single(captured.Robots).Cells));
    }

    [Fact]
    public void InvalidNextSnapshot_LeavesCommittedPlanUnchanged()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);
        Assert.True(ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.Scheduler,
            trafficRevision: 4,
            TestPath(),
            out _));
        ownership.CommitCurrentSnapshot();
        FleetPlanContentSnapshot invalid = Snapshot(
            revision: 2,
            trafficRevision: 5,
            tick: 11,
            new FleetPlanRobotContent(
                "R01",
                FleetPathInstallSource.EventReplan,
                new[]
                {
                    new GridPosition(9, 9),
                }));

        bool replaced = ownership.TryReplaceSnapshot(
            invalid,
            [],
            out FleetPlanContentValidation validation);

        Assert.False(replaced);
        Assert.False(validation.IsValid);
        FleetPlanContentSnapshot captured =
            Assert.IsType<FleetPlanContentSnapshot>(
                ownership.CaptureSnapshot());
        Assert.Equal(1, captured.PlanRevision);
        Assert.Equal(TestPath(), Assert.Single(captured.Robots).Cells);
    }

    [Fact]
    public void RejectedSnapshot_NextSchedulingReusesNextCommittedRevision()
    {
        var ownership = new FleetPlanOwnership();
        ownership.BeginScheduling("PLAN-1", trafficRevision: 4, tick: 10);
        Assert.True(ownership.TryAuthorizeInstall(
            "R01",
            FleetPathInstallSource.Scheduler,
            trafficRevision: 4,
            TestPath(),
            out _));
        ownership.CommitCurrentSnapshot();
        FleetPlanContentSnapshot invalid = Snapshot(
            revision: 2,
            trafficRevision: 5,
            tick: 11,
            new FleetPlanRobotContent(
                "R01",
                FleetPathInstallSource.EventReplan,
                new[]
                {
                    new GridPosition(9, 9),
                }));
        Assert.False(ownership.TryReplaceSnapshot(
            invalid,
            [],
            out _));

        ownership.BeginScheduling("PLAN-1", trafficRevision: 5, tick: 11);

        Assert.Equal(2, ownership.PlanRevision);
        FleetPlanContentSnapshot captured =
            Assert.IsType<FleetPlanContentSnapshot>(
                ownership.CaptureSnapshot());
        Assert.Empty(captured.Robots);
    }

    private static GridPosition[] TestPath() =>
    [
        new GridPosition(0, 0),
        new GridPosition(0, 1),
    ];

    private static FleetPlanContentSnapshot Snapshot(
        long revision,
        long trafficRevision,
        long tick,
        params FleetPlanRobotContent[] robots) =>
        new(
            "PLAN-1",
            revision,
            trafficRevision,
            tick,
            robots);

    private static string SourcePath(params string[] relativeSegments)
    {
        string testDirectory = Path.GetDirectoryName(ThisFile())!;
        return Path.GetFullPath(Path.Combine(
            new[] { testDirectory, "..", "..", "src", "RobotSim.Core" }
                .Concat(relativeSegments)
                .ToArray()));
    }

    private static string ThisFile([CallerFilePath] string path = "") =>
        path;
}
