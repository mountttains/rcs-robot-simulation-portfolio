using RobotSim.Core.Map;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FleetPlanContentGateTests
{
    [Fact]
    public void SuffixContinuation_IsAccepted()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            Robot("R01", new(0, 0), new(0, 1), new(0, 2)));
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            Robot("R01", new(0, 1), new(0, 2)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void UndeclaredRobotExit_IsRejected()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            Robot("R01", new(0, 0), new(0, 1)));
        FleetPlanContentSnapshot next = Snapshot(revision: 2);

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "undeclared-robot-exit");
    }

    [Fact]
    public void DeclaredExit_IsAccepted()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            Robot("R01", new(0, 0), new(0, 1)));
        FleetPlanContentSnapshot next = Snapshot(revision: 2);

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, ["R01"]);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void TeleportingPath_IsRejected()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            Robot("R01", new(0, 0), new(0, 1)));
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            RobotWithSource(
                "R01",
                FleetPathInstallSource.AutomaticPlanning,
                new GridPosition(5, 5),
                new GridPosition(5, 6)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "path-continuity-broken");
    }

    [Fact]
    public void ExplicitSchedulerReplacement_MayRestartFromActualCurrentCell()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            Robot("R01", new(0, 0), new(0, 1)));
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            RobotWithSource(
                "R01",
                FleetPathInstallSource.Scheduler,
                new GridPosition(5, 5),
                new GridPosition(5, 6)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void AutomaticPlanning_MayExtendFromCommittedCurrentCell()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            Robot("R01", new GridPosition(0, 0)));
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            RobotWithSource(
                "R01",
                FleetPathInstallSource.AutomaticPlanning,
                new GridPosition(0, 0),
                new GridPosition(0, 1)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.True(result.IsValid);
    }

    [Fact]
    public void NonSequentialOrRegressingVersions_AreRejected()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 3,
            trafficRevision: 7,
            tick: 10,
            Robot("R01", new GridPosition(0, 0)));
        FleetPlanContentSnapshot next = Snapshot(
            revision: 5,
            trafficRevision: 6,
            tick: 9,
            Robot("R01", new GridPosition(0, 0)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "plan-revision-not-sequential");
        Assert.Contains(
            result.Issues,
            issue => issue.Code == "traffic-revision-regressed");
        Assert.Contains(
            result.Issues,
            issue => issue.Code == "tick-regressed");
    }

    [Fact]
    public void WaitCycleInNextPlan_IsRejected()
    {
        FleetPlanContentSnapshot previous = Snapshot(revision: 1);
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            RobotWithWait(
                "R01",
                "R02",
                new GridPosition(0, 0)),
            RobotWithWait(
                "R02",
                "R01",
                new GridPosition(1, 0)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "wait-cycle");
    }

    [Fact]
    public void UnknownWaitTarget_IsRejected()
    {
        FleetPlanContentSnapshot previous = Snapshot(revision: 1);
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            RobotWithWait(
                "R01",
                "R99",
                new GridPosition(0, 0)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "unknown-wait-target");
    }

    [Fact]
    public void BlockedRobotCannotExitWithoutClearingWaitEdge()
    {
        FleetPlanContentSnapshot previous = Snapshot(
            revision: 1,
            RobotWithWait(
                "R01",
                "R02",
                new GridPosition(0, 0)),
            Robot("R02", new GridPosition(1, 0)));
        FleetPlanContentSnapshot next = Snapshot(revision: 2);

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, ["R01", "R02"]);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "unsafe-blocked-exit");
    }

    [Fact]
    public void OverlappingActivePaths_AreRejected()
    {
        FleetPlanContentSnapshot previous = Snapshot(revision: 1);
        FleetPlanContentSnapshot next = Snapshot(
            revision: 2,
            Robot(
                "R01",
                new GridPosition(0, 0),
                new GridPosition(0, 1)),
            Robot(
                "R02",
                new GridPosition(1, 0),
                new GridPosition(0, 1)));

        FleetPlanContentValidation result =
            FleetPlanContentGate.Validate(previous, next, []);

        Assert.Contains(
            result.Issues,
            issue => issue.Code == "active-path-overlap");
    }

    private static FleetPlanContentSnapshot Snapshot(
        long revision,
        params FleetPlanRobotContent[] robots) =>
        Snapshot(
            revision,
            trafficRevision: 4,
            tick: 10,
            robots);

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

    private static FleetPlanRobotContent Robot(
        string robotId,
        params GridPosition[] cells) =>
        RobotWithSource(robotId, FleetPathInstallSource.EventReplan, cells);

    private static FleetPlanRobotContent RobotWithSource(
        string robotId,
        FleetPathInstallSource source,
        params GridPosition[] cells) =>
        new(
            robotId,
            source,
            cells);

    private static FleetPlanRobotContent RobotWithWait(
        string robotId,
        string blockerId,
        params GridPosition[] cells) =>
        new(
            robotId,
            FleetPathInstallSource.EventReplan,
            cells,
            blockerId);
}
