using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public sealed class FixedLaneExemptionPendingDispatchQueueTests
{
    [Fact]
    public void FailedBinding_KeepsDemandIndependentAndCanTryAnotherRobotLater()
    {
        var queue = new FixedLaneExemptionPendingDispatchQueue();
        var demand = new FixedLaneExemptionPendingDemand(
            "T1",
            new GridPosition(3, 2),
            EnqueuedTick: 5);
        queue.Enqueue(demand);
        var transaction = new ScriptedTransaction(
            ("R1", false, null, "lane-occupied"),
            ("R2", true, 41, null));

        bool committed = queue.TryDispatch(
            "T1",
            new[] { "R1", "R2" },
            tick: 6,
            transaction,
            out FixedLaneExemptionPendingDispatchReceipt? receipt);

        Assert.True(committed);
        Assert.NotNull(receipt);
        Assert.Equal("R2", receipt.RobotId);
        Assert.Equal(41, receipt.GrantToken);
        Assert.Equal(0, queue.Count);
        Assert.Equal(2, queue.CommitAttemptCount);
        Assert.Equal(1, queue.DeferredAttemptCount);
        Assert.Equal(1, queue.CommittedCount);
        Assert.Equal(
            new[] { ("T1", "R1"), ("T1", "R2") },
            transaction.Attempts);
    }

    [Fact]
    public void AllCandidatesUnavailable_DemandRemainsWithoutRobotBinding()
    {
        var queue = new FixedLaneExemptionPendingDispatchQueue();
        queue.Enqueue(new FixedLaneExemptionPendingDemand(
            "T1",
            new GridPosition(3, 2),
            EnqueuedTick: 1));
        var transaction = new ScriptedTransaction(
            ("R1", false, null, "exit-blocked"),
            ("R2", false, null, "path-install-rejected"));

        bool committed = queue.TryDispatch(
            "T1",
            new[] { "R1", "R2" },
            tick: 2,
            transaction,
            out FixedLaneExemptionPendingDispatchReceipt? receipt);

        Assert.False(committed);
        Assert.Null(receipt);
        Assert.Single(queue.CaptureDemands());
        Assert.Equal("T1", queue.CaptureDemands()[0].TaskId);
        Assert.Equal(2, queue.DeferredAttemptCount);
        Assert.Equal(0, queue.CommittedCount);
    }

    [Fact]
    public void SuccessfulBinding_RemovesOnlyMatchingTaskAndRejectsInconsistentProof()
    {
        var queue = new FixedLaneExemptionPendingDispatchQueue();
        queue.Enqueue(new FixedLaneExemptionPendingDemand(
            "T1",
            new GridPosition(3, 2),
            EnqueuedTick: 1));
        queue.Enqueue(new FixedLaneExemptionPendingDemand(
            "T2",
            new GridPosition(4, 2),
            EnqueuedTick: 2));
        var inconsistent = new ScriptedTransaction(
            ("R1", true, null, null));

        Assert.Throws<InvalidOperationException>(() =>
            queue.TryDispatch(
                "T1",
                new[] { "R1" },
                tick: 3,
                inconsistent,
                out _));
        Assert.Equal(2, queue.Count);

        queue.Cancel("T2");
        var valid = new ScriptedTransaction(
            ("R1", true, 7, null));
        Assert.True(queue.TryDispatch(
            "T1",
            new[] { "R1" },
            tick: 4,
            valid,
            out _));
        Assert.Equal(0, queue.Count);
    }

    [Fact]
    public void BindingTransaction_GrantsOnlyWhileUnstartedPathIsInstalled()
    {
        MapTrafficLayout layout = CreateLayout();
        GridPosition[] route =
        {
            new(3, 1),
            new(3, 2),
            new(2, 2),
            new(1, 2),
            new(1, 1),
        };
        var gate = new FixedLaneExemptionGate(layout);
        var installer = new RecordingInstaller();
        var transaction = new FixedLaneExemptionPendingBindingTransaction(
            gate,
            layout,
            _ => new GridPosition(3, 1),
            (_, _) => new[] { route },
            _ => Array.Empty<string>(),
            installer);

        FixedLaneExemptionPendingBindingResult result =
            transaction.TryCommit(
                new FixedLaneExemptionPendingDemand(
                    "T1",
                    new GridPosition(3, 2),
                    EnqueuedTick: 1),
                "R1",
                tick: 2);

        Assert.True(result.Committed);
        Assert.Equal("R1", result.RobotId);
        Assert.NotNull(result.GrantToken);
        Assert.True(installer.Installed);
        Assert.Equal(0, installer.RollbackCount);
        Assert.Equal(1, gate.ActiveGrantCount);
    }

    [Fact]
    public void BindingTransaction_LicenseRejectionRollsBackUnstartedPath()
    {
        MapTrafficLayout layout = CreateLayout();
        GridPosition[] route =
        {
            new(3, 1),
            new(3, 2),
            new(2, 2),
            new(1, 2),
            new(1, 1),
        };
        var gate = new FixedLaneExemptionGate(layout);
        var installer = new RecordingInstaller();
        var transaction = new FixedLaneExemptionPendingBindingTransaction(
            gate,
            layout,
            _ => new GridPosition(3, 1),
            (_, _) => new[] { route },
            _ => new[] { "BLOCK" },
            installer);

        FixedLaneExemptionPendingBindingResult result =
            transaction.TryCommit(
                new FixedLaneExemptionPendingDemand(
                    "T1",
                    new GridPosition(3, 2),
                    EnqueuedTick: 1),
                "R1",
                tick: 2);

        Assert.False(result.Committed);
        Assert.False(installer.Installed);
        Assert.Equal(1, installer.RollbackCount);
        Assert.Equal(0, gate.ActiveGrantCount);
    }

    [Fact]
    public void InstallationLedger_KeepsExactRouteIsolatedUntilDispatcherTakesIt()
    {
        GridPosition[] route =
        {
            new(3, 1),
            new(3, 2),
            new(2, 2),
            new(1, 2),
            new(1, 1),
        };
        var ledger = new FixedLaneExemptionPendingInstallationLedger();

        Assert.True(ledger.TryInstall(
            "T1",
            "R1",
            route,
            out _));
        Assert.False(ledger.TryInstall(
            "T2",
            "R1",
            route,
            out string? duplicateReason));
        Assert.Equal(
            "task-or-robot-already-has-pending-route",
            duplicateReason);
        Assert.Equal(1, ledger.Count);

        Assert.True(ledger.TryTake(
            "T1",
            "R1",
            out IReadOnlyList<GridPosition>? installed));
        Assert.Equal(route, installed);
        Assert.Equal(0, ledger.Count);
        Assert.False(ledger.TryTake("T1", "R1", out _));
    }

    [Fact]
    public void BindingTransaction_CommitsPreparedFleetGoalAfterRealGateGrant()
    {
        MapTrafficLayout layout = CreateLayout();
        GridPosition[] route =
        {
            new(3, 1),
            new(3, 2),
            new(2, 2),
            new(1, 2),
            new(1, 1),
        };
        GridMap map = layout.Map;
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05);
        WorldPosition start = map.GetCellCenter(route[0]);
        fleet.AddRobot(new AgvRobot(
            "R1",
            new Pose2D(
                start.XMeters,
                start.YMeters,
                0.0),
            3.0,
            6.0,
            360.0));
        var gate = new FixedLaneExemptionGate(layout);
        var ledger = new FixedLaneExemptionPendingInstallationLedger();
        var transaction = new FixedLaneExemptionPendingBindingTransaction(
            gate,
            layout,
            robotId => fleet.GetSnapshot().Robots
                .Single(robot => robot.RobotId == robotId)
                .ValidCell,
            (_, _) => new[] { route },
            _ => Array.Empty<string>(),
            ledger,
            new FleetFixedLaneExemptionPendingPathCommitPort(
                fleet,
                map));

        FixedLaneExemptionPendingBindingResult result =
            transaction.TryCommit(
                new FixedLaneExemptionPendingDemand(
                    "T1",
                    route[^1],
                    EnqueuedTick: 1),
                "R1",
                tick: 2);

        Assert.True(result.Committed);
        Assert.Equal(route[^1], result.Route![^1]);
        Assert.Equal(route[^1], fleet.GetSnapshot().Robots
            .Single().GoalCell);
        Assert.Equal(1, gate.ActiveGrantCount);
        Assert.True(ledger.TryTake("T1", "R1", out var taken));
        Assert.Equal(route, taken);
        fleet.Dispose();
    }

    [Fact]
    public void ProductionRouteResolver_ProducesGateEligibleExactRoute()
    {
        MapTrafficLayout layout = CreateLayout();
        GridPosition[] expected =
        {
            new(3, 1),
            new(3, 2),
            new(2, 2),
            new(1, 2),
            new(1, 1),
        };
        var resolver = new FixedLaneExemptionPendingRouteResolver(
            layout,
            new AStarPathPlanner(),
            maxConsecutiveReverseCells: 2);

        IReadOnlyList<IReadOnlyList<GridPosition>> routes =
            resolver.Resolve(
                new FixedLaneExemptionPendingDemand(
                    "T1",
                    expected[^1],
                    EnqueuedTick: 1),
                "R1",
                expected[0]);

        Assert.Contains(routes, candidate =>
            candidate.SequenceEqual(expected));
        IReadOnlyList<GridPosition> route = routes.First(candidate =>
            candidate.SequenceEqual(expected));
        Assert.Equal(expected[0], route[0]);
        Assert.Equal(expected[^1], route[^1]);
        var gate = new FixedLaneExemptionGate(layout);
        Assert.Equal(
            FixedLaneExemptionGrantStatus.Granted,
            gate.EvaluateRouteEligibility(
                new FixedLaneExemptionRequest(
                    "R1",
                    "main",
                    expected[0],
                    route)));
    }

    private static MapTrafficLayout CreateLayout() =>
        new(
            new GridMap(10, 6, 1.0),
            new[]
            {
                new FixedTrafficLane(
                    "main",
                    FixedTrafficLaneAxis.Column,
                    coordinate: 2,
                    minimum: 1,
                    maximum: 8,
                    direction: 1),
            },
            Array.Empty<TrafficCrossingResource>());

    private sealed class ScriptedTransaction(
        params (string RobotId, bool Committed, long? Token, string? Reason)[]
            outcomes)
        : IFixedLaneExemptionPendingBindingTransaction
    {
        private readonly Queue<(
            string RobotId,
            bool Committed,
            long? Token,
            string? Reason)> _outcomes = new(outcomes);

        public List<(string TaskId, string RobotId)> Attempts { get; } =
            new();

        public FixedLaneExemptionPendingBindingResult TryCommit(
            FixedLaneExemptionPendingDemand demand,
            string robotId,
            long tick)
        {
            Attempts.Add((demand.TaskId, robotId));
            (string expectedRobot, bool committed, long? token, string? reason) =
                _outcomes.Dequeue();
            if (!string.Equals(
                    expectedRobot,
                    robotId,
                    StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "测试事务候选顺序不一致。");
            }
            return committed
                ? new FixedLaneExemptionPendingBindingResult(
                    true,
                    robotId,
                    token,
                    null)
                : FixedLaneExemptionPendingBindingResult.Deferred(
                    reason ?? "deferred");
        }
    }

    private sealed class RecordingInstaller
        : IFixedLaneExemptionPendingPathInstaller
    {
        public bool Installed { get; private set; }
        public int RollbackCount { get; private set; }

        public bool TryInstall(
            string taskId,
            string robotId,
            IReadOnlyList<GridPosition> route,
            out string? reason)
        {
            Installed = true;
            reason = null;
            return true;
        }

        public bool TryRollbackUnstarted(
            string taskId,
            string robotId,
            out string? reason)
        {
            Installed = false;
            RollbackCount++;
            reason = null;
            return true;
        }
    }
}
