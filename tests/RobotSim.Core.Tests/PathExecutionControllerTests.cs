using RobotSim.Core.Adapters.Devices;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

public class PathExecutionControllerTests
{
    [Fact]
    public void PrefixEndedBeforeGoal_ReportsPrefixWithoutPublishingArrival()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] prefix =
        {
            new(5, 5),
            new(5, 6),
        };
        var goal = new GridPosition(5, 7);
        var traffic = new TrafficController(new IntersectionMap(map));
        controller.State.AssignGoal(goal);
        controller.State.Accept(prefix);
        Assert.True(traffic.TryReserve(
            "R01",
            prefix).IsGranted);
        controller.State.BeginSegment(1);
        controller.State.MarkMoving();
        Assert.True(controller.CompleteMovingSegment(prefix[1]));

        WorldPosition end = map.GetCellCenter(prefix[1]);
        ExecutionPathStepResult result = controller.AdvanceReservedPath(
            new Pose2D(end.XMeters, end.YMeters, 0.0),
            isRobotIdle: true,
            robotId: "R01",
            traffic,
            reservationWindowCells: 0,
            tick: 10);

        Assert.Equal(
            ExecutionPathStepStatus.PrefixReached,
            result.Status);
        Assert.Equal(goal, controller.State.GoalCell);
        Assert.False(controller.State.HasActivePath);
        Assert.Null(controller.State.LastOutcome);
    }

    [Fact]
    public void AcceptedMove_AdvancesExecutionStateToMoving()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        WorldPosition center = map.GetCellCenter(route[0]);
        controller.State.Accept(route);
        controller.State.BeginSegment(2);

        ExecutionCommandPlan command = controller.PlanNextCommand(
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            route,
            startIndex: 0,
            endIndex: 2);
        controller.ApplyAcceptedCommand(command);

        Assert.IsType<RobotCommand.Move>(command.Command);
        Assert.Equal(
            PathExecutionSegmentPhase.Moving,
            controller.State.SegmentPhase);
    }

    [Fact]
    public void AcceptedTurn_AdvancesExecutionStateToTurning()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(6, 5),
        };
        WorldPosition center = map.GetCellCenter(route[0]);
        controller.State.Accept(route);
        controller.State.BeginSegment(1);

        ExecutionCommandPlan command = controller.PlanNextCommand(
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            route,
            startIndex: 0,
            endIndex: 1);
        controller.ApplyAcceptedCommand(command);

        Assert.IsType<RobotCommand.Turn>(command.Command);
        Assert.Equal(
            PathExecutionSegmentPhase.Turning,
            controller.State.SegmentPhase);
    }

    [Fact]
    public void StagedPath_IsImmutableAndOnlyTakenWhenContextMatches()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var cells = new List<GridPosition>
        {
            new(5, 5),
            new(5, 6),
        };
        controller.StagePath(new PreparedPathPlan(
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            TrafficRevision: 12,
            cells));
        cells.Add(new GridPosition(5, 7));

        PreparedPathPlan? prepared = controller.TakeStagedPath(
            new GridPosition(5, 6),
            new GridPosition(5, 5),
            trafficRevision: 12);
        Assert.NotNull(prepared);
        Assert.Equal(2, prepared!.Cells.Count);

        controller.StagePath(new PreparedPathPlan(
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            TrafficRevision: 12,
            cells.Take(2).ToArray()));
        Assert.Null(controller.TakeStagedPath(
            new GridPosition(5, 6),
            new GridPosition(5, 5),
            trafficRevision: 13));
    }

    [Fact]
    public void PointValidatedPath_AcceptsChangedRevisionButStillChecksEndpoints()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        PreparedPathPlan plan = new(
            new GridPosition(5, 5),
            new GridPosition(5, 6),
            TrafficRevision: 12,
            new[] { new GridPosition(5, 5), new GridPosition(5, 6) },
            RequireTrafficRevision: false);
        controller.StagePath(plan);

        PreparedPathPlan? accepted = controller.TakeStagedPath(
            new GridPosition(5, 6),
            new GridPosition(5, 5),
            trafficRevision: 99);
        Assert.NotNull(accepted);

        controller.StagePath(plan);
        Assert.Null(controller.TakeStagedPath(
            new GridPosition(5, 7),
            new GridPosition(5, 5),
            trafficRevision: 99));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            controller.StagePath(plan with { TrafficRevision = -1 }));
    }

    [Fact]
    public void PointSafePath_RejectsPathWithNewlyOccupiedForwardCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        PreparedPathPlan plan = new(
            new GridPosition(5, 5),
            new GridPosition(5, 7),
            TrafficRevision: 10,
            new[]
            {
                new GridPosition(5, 5),
                new GridPosition(5, 6),
                new GridPosition(5, 7),
            },
            RequireTrafficRevision: false,
            RequireClearPath: true);
        controller.StagePath(plan);

        PreparedPathTakeResult result = controller.ConsumeStagedPath(
            new GridPosition(5, 7),
            new GridPosition(5, 5),
            trafficRevision: 99,
            cell => cell != new GridPosition(5, 6));

        Assert.Equal(PreparedPathTakeStatus.Rejected, result.Status);
        Assert.Null(result.Path);
    }

    [Fact]
    public void TryReserveNextSegment_GrantsWholeSegmentAndBeginsExecution()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 10);

        Assert.True(attempt.IsGranted);
        Assert.Equal(2, attempt.Segment.EndIndex);
        Assert.Equal(2, controller.State.SegmentEndIndex);
        Assert.Equal(
            PathExecutionSegmentPhase.Granted,
            controller.State.SegmentPhase);
        Assert.Equal(
            route,
            traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void TryReserveNextSegment_HonorsMaximumReservationCells()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route = Enumerable.Range(5, 8)
            .Select(column => new GridPosition(5, column))
            .ToArray();
        controller.State.Accept(route);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 10,
                maxReservationCells: 3);

        Assert.True(attempt.IsGranted);
        Assert.Equal(2, attempt.Segment.EndIndex);
        Assert.Equal(route[..3], attempt.Segment.Cells);
        Assert.Equal(route[..3], traffic.GetHeldCells("R01"));
    }

    [Fact]
    public void CompleteManualDirectArrival_ReleasesCorridorReservesLandingCellAndPublishesResult()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] corridor =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        Assert.True(traffic.TryReserve("R01", corridor).IsGranted);
        controller.State.SetManualDirectTarget(
            map.GetCellCenter(new GridPosition(5, 7)));
        long revisionBefore = traffic.Revision;

        bool arrived = controller.CompleteManualDirectArrival(
            "R01",
            traffic,
            landedCell: new GridPosition(5, 7));

        Assert.True(arrived);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Equal(
            new[] { new GridPosition(5, 7) },
            traffic.GetHeldCells("R01").ToArray());
        Assert.Equal(revisionBefore + 1, traffic.Revision);
        Assert.Equal(
            PathExecutionOutcomeKind.Arrived,
            controller.State.LastOutcome?.Kind);
        Assert.Equal(
            new GridPosition(5, 7),
            controller.State.LastOutcome?.Cell);

        Assert.True(traffic.TryReserve("R01", corridor).IsGranted);
        controller.State.SetManualDirectTarget(
            map.GetCellCenter(new GridPosition(5, 5)));
        PathExecutionOutcome? previousOutcome = controller.State.LastOutcome;

        bool arrivedWithoutCell = controller.CompleteManualDirectArrival(
            "R01",
            traffic,
            landedCell: null);

        Assert.False(arrivedWithoutCell);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Empty(traffic.GetHeldCells("R01"));
        Assert.Same(previousOutcome, controller.State.LastOutcome);
    }

    [Fact]
    public void TryReserveManualStep_ReservesLookaheadAndKeepsCurrentCellWhenBlocked()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        var current = new GridPosition(5, 5);
        var next = new GridPosition(5, 6);
        WorldPosition center = map.GetCellCenter(current);
        var pose = new Pose2D(center.XMeters, center.YMeters, 0.0);
        Assert.True(traffic.TryReserve("R01", new[] { current }).IsGranted);

        bool accepted = controller.TryReserveManualStep(
            "R01",
            pose,
            current,
            distanceMeters: map.CellSizeMeters,
            traffic,
            out string? acceptedBlocker);

        Assert.True(accepted);
        Assert.Null(acceptedBlocker);
        Assert.Equal(
            new[] { current, next },
            traffic.GetHeldCells("R01").ToArray());

        traffic.Release("R01");
        Assert.True(traffic.TryReserve("R02", new[] { next }).IsGranted);
        Assert.True(traffic.TryReserve("R01", new[] { current }).IsGranted);

        bool blocked = controller.TryReserveManualStep(
            "R01",
            pose,
            current,
            distanceMeters: map.CellSizeMeters,
            traffic,
            out string? blockingRobotId);

        Assert.False(blocked);
        Assert.Equal("R02", blockingRobotId);
        Assert.Equal(
            new[] { current },
            traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void TryReserveManualDirect_ScansCorridorAndRejectsBlockedLine()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        var current = new GridPosition(5, 5);
        var targetCell = new GridPosition(5, 8);
        WorldPosition currentCenter = map.GetCellCenter(current);
        var pose = new Pose2D(
            currentCenter.XMeters,
            currentCenter.YMeters,
            0.0);
        Assert.True(traffic.TryReserve("R01", new[] { current }).IsGranted);

        bool accepted = controller.TryReserveManualDirectMove(
            "R01",
            pose,
            targetCell,
            traffic,
            out WorldPosition target,
            out string? reason);

        Assert.True(accepted, reason);
        Assert.Equal(map.GetCellCenter(targetCell), target);
        Assert.Equal(
            new[]
            {
                new GridPosition(5, 5),
                new GridPosition(5, 6),
                new GridPosition(5, 7),
                new GridPosition(5, 8),
            },
            traffic.GetHeldCells("R01").ToArray());

        traffic.Release("R01");
        Assert.True(traffic.TryReserve(
            "R02",
            new[] { new GridPosition(5, 6) }).IsGranted);
        Assert.True(traffic.TryReserve("R01", new[] { current }).IsGranted);

        bool blocked = controller.TryReserveManualDirectMove(
            "R01",
            pose,
            targetCell,
            traffic,
            out _,
            out string? blockedReason);

        Assert.False(blocked);
        Assert.Contains("R02", blockedReason);
        Assert.Equal(
            new[] { current },
            traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void InstallPlannedPath_InstallsSuccessAndClearsGoalOnFailure()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        controller.State.AssignGoal(new GridPosition(5, 7));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        PathResult success = Pathfinder.FindPath(
            map,
            route[0],
            route[^1]);

        controller.State.MarkReservationShrunk();
        Assert.True(controller.InstallPlannedPath(success));
        Assert.Equal(route, controller.State.ActivePath);
        Assert.Equal(new GridPosition(5, 7), controller.State.GoalCell);
        Assert.False(controller.State.ReservationShrunk);
        Assert.Throws<InvalidOperationException>(
            () => controller.InstallPlannedPath(success));

        var failedController = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        failedController.State.AssignGoal(new GridPosition(99, 99));
        PathResult failure = Pathfinder.FindPath(
            map,
            route[0],
            new GridPosition(99, 99));

        Assert.False(failedController.InstallPlannedPath(failure));
        Assert.Null(failedController.State.GoalCell);
        Assert.False(failedController.State.HasActivePath);
        Assert.Equal(
            PathFailureReason.OutOfBounds,
            failedController.State.LastFailure);
    }

    [Fact]
    public void InstallExecutablePath_ReplacesPathAndClearsOldOutcomeAndShrink()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] oldRoute =
        {
            new(5, 5),
            new(5, 6),
        };
        GridPosition[] newRoute =
        {
            new(8, 8),
            new(8, 9),
            new(8, 10),
        };
        controller.State.Accept(oldRoute);
        controller.State.AdvanceTo(1);
        controller.State.MarkReservationShrunk();
        controller.State.PublishArrival(oldRoute[1]);

        controller.InstallExecutablePath(newRoute);

        Assert.Equal(newRoute, controller.State.ActivePath);
        Assert.Equal(0, controller.State.PathIndex);
        Assert.Null(controller.State.LastOutcome);
        Assert.False(controller.State.ReservationShrunk);
    }

    [Fact]
    public void MarkExecutionTickStarted_ResetsOnlyRetryCount()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        controller.State.IncrementExecutionRetryCount();
        controller.State.IncrementExecutionRetryCount();
        controller.State.RecordFailureReason(PathFailureReason.EndpointBlocked);
        controller.State.DeferExecutionRetryUntil(90);

        controller.MarkExecutionTickStarted();

        Assert.Equal(0, controller.State.ExecutionRetryCount);
        Assert.Equal(
            PathFailureReason.EndpointBlocked,
            controller.State.LastFailure);
        Assert.Equal(90, controller.State.ExecutionRetryNotBeforeTick);
    }

    [Fact]
    public void ObserveWaitForBlockedCell_StartsPreservesResetsAndClears()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var firstCell = new GridPosition(5, 6);
        var secondCell = new GridPosition(5, 7);
        controller.State.BeginWaiting(10);
        controller.State.RecordWaitingFor("R02");
        controller.State.ObserveBlockedCell(firstCell, 10);

        BlockedCellObservation started =
            controller.ObserveWaitForBlockedCell(isWaiting: true, tick: 12);
        BlockedCellObservation unchanged =
            controller.ObserveWaitForBlockedCell(isWaiting: true, tick: 20);
        controller.State.ObserveBlockedCell(secondCell, 20);
        BlockedCellObservation changed =
            controller.ObserveWaitForBlockedCell(isWaiting: true, tick: 25);
        BlockedCellObservation cleared =
            controller.ObserveWaitForBlockedCell(isWaiting: false, tick: 30);

        Assert.Equal(
            new BlockedCellObservation(true, firstCell, 10),
            started);
        Assert.Equal(
            new BlockedCellObservation(true, firstCell, 10),
            unchanged);
        Assert.Equal(
            new BlockedCellObservation(true, secondCell, 20),
            changed);
        Assert.False(cleared.HasBlockedCell);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Null(controller.State.BlockedCell);
        Assert.Equal(-1, controller.State.BlockedSinceTick);
    }

    [Fact]
    public void BeginAutomaticExecutionRetry_ClearsOldOutcomeAndBlockedCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        controller.State.IncrementExecutionRetryCount();
        controller.State.PublishFailure(
            "DEVICE_REJECTED",
            "注入拒绝",
            new GridPosition(5, 5));
        controller.State.BeginWaiting(10);
        controller.State.RecordWaitingFor("R02");
        controller.State.ObserveBlockedCell(new GridPosition(5, 6), 10);
        controller.State.DeferExecutionRetryUntil(90);

        controller.BeginAutomaticExecutionRetry();

        Assert.Null(controller.State.LastOutcome);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Null(controller.State.BlockedCell);
        Assert.Equal(-1, controller.State.BlockedSinceTick);
        Assert.Equal(2, controller.State.ExecutionRetryCount);
        Assert.Equal(90, controller.State.ExecutionRetryNotBeforeTick);
    }

    [Fact]
    public void BeginAutomaticDeadlockRetry_ClearsFailureWithoutConsumingExecutionRetry()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        controller.State.PublishFailure(
            "DEADLOCK_RECOVERY_FAILED",
            "死锁恢复失败",
            new GridPosition(5, 5));
        controller.State.BeginWaiting(10);
        controller.State.RecordWaitingFor("R02");
        controller.State.ObserveBlockedCell(new GridPosition(5, 6), 10);

        controller.BeginAutomaticDeadlockRetry();

        Assert.Null(controller.State.LastOutcome);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Null(controller.State.BlockedCell);
        Assert.Equal(-1, controller.State.BlockedSinceTick);
        Assert.Equal(0, controller.State.ExecutionRetryCount);
    }

    [Fact]
    public void RecordFailureReason_ChangesOnlyFailureClassification()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        controller.State.PublishArrival(route[0]);
        controller.State.IncrementExecutionRetryCount();
        controller.State.DeferExecutionRetryUntil(90);
        controller.State.ObserveBlockedCell(route[1], 10);

        controller.RecordFailureReason(PathFailureReason.Unreachable);

        Assert.Equal(
            PathFailureReason.Unreachable,
            controller.State.LastFailure);
        Assert.Equal(route, controller.State.ActivePath);
        Assert.Equal(
            PathExecutionOutcomeKind.Arrived,
            controller.State.LastOutcome?.Kind);
        Assert.Equal(1, controller.State.ExecutionRetryCount);
        Assert.Equal(90, controller.State.ExecutionRetryNotBeforeTick);
        Assert.Equal(route[1], controller.State.BlockedCell);
    }

    [Fact]
    public void CompleteManualForwardRenewal_UpdatesEndCellAndClearsReservationShrink()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var original = new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: new GridPosition(5, 7),
            LookaheadMeters: 2.0);
        ManualForwardRunState renewed = original with
        {
            EndCell = new GridPosition(5, 9),
        };
        controller.State.BeginManualForwardRun(original);
        controller.State.MarkReservationShrunk();
        controller.RecordManualForwardBlocked("R02");
        controller.State.BeginWaiting(10);

        controller.CompleteManualForwardRenewal(renewed);

        Assert.Equal<ManualForwardRunState?>(
            renewed,
            controller.State.ManualForwardRun);
        Assert.False(controller.State.ReservationShrunk);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Equal(original.StepRow, controller.State.ManualForwardRun!.Value.StepRow);
        Assert.Equal(original.StepColumn, controller.State.ManualForwardRun!.Value.StepColumn);
        Assert.Equal(original.Direction, controller.State.ManualForwardRun!.Value.Direction);
        Assert.Equal(original.LookaheadMeters, controller.State.ManualForwardRun!.Value.LookaheadMeters);
    }

    [Fact]
    public void RecordManualForwardBlocked_ReplacesBlockerWithoutStartingWaitTimer()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var run = new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: new GridPosition(5, 8),
            LookaheadMeters: 2.0);
        controller.State.BeginManualForwardRun(run);

        controller.RecordManualForwardBlocked("R02");
        controller.RecordManualForwardBlocked("R03");

        Assert.Equal("R03", controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Equal<ManualForwardRunState?>(run, controller.State.ManualForwardRun);
    }

    [Fact]
    public void TryPublishArrivalAtGoal_RequiresIdleNoPathAndMatchingGoal()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var goal = new GridPosition(5, 8);
        controller.State.AssignGoal(goal);

        Assert.False(controller.TryPublishArrivalAtGoal(goal, robotIsIdle: false));
        Assert.Null(controller.State.LastOutcome);
        Assert.False(controller.TryPublishArrivalAtGoal(
            new GridPosition(5, 7),
            robotIsIdle: true));
        Assert.Null(controller.State.LastOutcome);

        controller.State.Accept(new[]
        {
            new GridPosition(5, 7),
            goal,
        });
        Assert.False(controller.TryPublishArrivalAtGoal(goal, robotIsIdle: true));
        Assert.Null(controller.State.LastOutcome);

        controller.State.Clear();
        Assert.True(controller.TryPublishArrivalAtGoal(goal, robotIsIdle: true));
        Assert.Equal(
            PathExecutionOutcomeKind.Arrived,
            controller.State.LastOutcome?.Kind);
        Assert.Equal(goal, controller.State.LastOutcome?.Cell);
    }

    [Fact]
    public void ManualForwardQueries_ExposePresenceAndPositiveLookaheadSemantics()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var run = new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: new GridPosition(5, 8),
            LookaheadMeters: 2.0);

        Assert.False(controller.HasManualForwardRun);
        Assert.False(controller.HasManualForwardLookahead);
        Assert.False(controller.TryGetManualForwardRun(out _));

        controller.State.BeginManualForwardRun(run);
        Assert.True(controller.HasManualForwardRun);
        Assert.True(controller.HasManualForwardLookahead);
        Assert.True(controller.TryGetManualForwardRun(out ManualForwardRunState found));
        Assert.Equal(run, found);

        Assert.True(controller.ReleaseManualForwardLookahead());
        Assert.True(controller.HasManualForwardRun);
        Assert.False(controller.HasManualForwardLookahead);

        controller.State.ClearManualForwardRun();
        Assert.False(controller.HasManualForwardRun);
    }

    [Fact]
    public void RetreatAndReservationQueries_ReflectExecutionState()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var retreat = new DeadlockRetreatState(
            new GridPosition(4, 5),
            null,
            RequiresReplan: false);

        Assert.False(controller.HasDeadlockRetreat);
        Assert.False(controller.TryGetDeadlockRetreat(out _));
        Assert.False(controller.IsReservationShrunk);

        Assert.True(controller.TryBeginDeadlockRetreat(retreat));
        controller.State.MarkReservationShrunk();
        Assert.True(controller.HasDeadlockRetreat);
        Assert.True(controller.TryGetDeadlockRetreat(out DeadlockRetreatState found));
        Assert.Equal(retreat, found);
        Assert.True(controller.IsReservationShrunk);

        controller.AbortDeadlockRetreat();
        controller.State.ResetReservationShrink();
        Assert.False(controller.HasDeadlockRetreat);
        Assert.False(controller.IsReservationShrunk);
    }

    [Fact]
    public void GoalAndActivePathQueries_ExposeCursorAndImmutableRemainingPath()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var goal = new GridPosition(5, 8);
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
            goal,
        };

        Assert.False(controller.HasGoal);
        Assert.False(controller.TryGetGoal(out _));
        Assert.False(controller.HasActivePath);
        Assert.False(controller.TryGetActivePath(out IReadOnlyList<GridPosition> missingPath, out int missingIndex));
        Assert.Empty(missingPath);
        Assert.Equal(-1, missingIndex);
        Assert.Equal(0, controller.RemainingPathCellCount);
        Assert.Empty(controller.GetRemainingPathCopy());

        controller.ResetForAutomaticGoal(goal);
        controller.InstallExecutablePath(route);
        Assert.True(controller.HasGoal);
        Assert.True(controller.TryGetGoal(out GridPosition foundGoal));
        Assert.Equal(goal, foundGoal);
        Assert.True(controller.HasActivePath);
        Assert.True(controller.TryGetActivePath(out IReadOnlyList<GridPosition> foundPath, out int pathIndex));
        Assert.Equal(route, foundPath);
        Assert.Equal(0, pathIndex);
        Assert.Equal(3, controller.RemainingPathCellCount);
        Assert.Equal(route, controller.GetRemainingPathCopy());

        controller.State.AdvanceTo(2);
        Assert.True(controller.TryGetActivePath(out _, out pathIndex));
        Assert.Equal(2, pathIndex);
        Assert.Equal(1, controller.RemainingPathCellCount);
        Assert.Equal(
            new[] { route[2], route[3] },
            controller.GetRemainingPathCopy());

        IReadOnlyList<GridPosition> remaining = controller.GetRemainingPathCopy();
        Assert.IsAssignableFrom<IList<GridPosition>>(remaining);
        Assert.Throws<NotSupportedException>(() =>
            ((IList<GridPosition>)remaining)[0] = new GridPosition(0, 0));

        controller.State.Clear();
        Assert.False(controller.HasActivePath);
        Assert.False(controller.TryGetActivePath(out _, out _));
        Assert.Equal(0, controller.RemainingPathCellCount);
        Assert.Empty(controller.GetRemainingPathCopy());
        Assert.True(controller.HasGoal);

        controller.ResetForManualTakeover();
        Assert.False(controller.HasGoal);
        Assert.False(controller.TryGetGoal(out _));
    }

    [Fact]
    public void WaitAndBlockedQueries_ExposeAttributionTimersAndClearState()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var blockedCell = new GridPosition(5, 6);

        Assert.False(controller.TryGetWaiting(out _));
        Assert.False(controller.TryGetBlockedCell(out _));

        controller.State.RecordWaitingFor("R02");
        Assert.True(controller.TryGetWaiting(out ExecutionWaitObservation untimed));
        Assert.Equal("R02", untimed.BlockingRobotId);
        Assert.Equal(-1, untimed.SinceTick);

        controller.State.BeginWaiting(42);
        controller.State.ObserveBlockedCell(blockedCell, 45);

        Assert.True(controller.TryGetWaiting(out ExecutionWaitObservation waiting));
        Assert.Equal("R02", waiting.BlockingRobotId);
        Assert.Equal(42, waiting.SinceTick);
        Assert.True(controller.TryGetBlockedCell(out BlockedCellObservation blocked));
        Assert.True(blocked.HasBlockedCell);
        Assert.Equal(blockedCell, blocked.Cell);
        Assert.Equal(45, blocked.SinceTick);

        controller.State.ClearWaiting();
        controller.State.ClearBlockedCell();
        Assert.False(controller.TryGetWaiting(out _));
        Assert.False(controller.TryGetBlockedCell(out _));
    }

    [Fact]
    public void ManualRetryAndOutcomeQueries_ExposeExecutionObservations()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        WorldPosition target = map.GetCellCenter(new GridPosition(5, 8));

        Assert.False(controller.TryGetManualDirectTarget(out _));
        Assert.Equal(0, controller.RetryObservation.Count);
        Assert.Equal(0, controller.RetryObservation.NotBeforeTick);
        Assert.False(controller.TryGetExecutionOutcome(out _));

        controller.State.SetManualDirectTarget(target);
        controller.State.IncrementExecutionRetryCount();
        controller.State.IncrementExecutionRetryCount();
        controller.State.DeferExecutionRetryUntil(90);
        controller.State.PublishFailure(
            "DEVICE_REJECTED",
            "注入拒绝",
            new GridPosition(5, 7));

        Assert.True(controller.TryGetManualDirectTarget(out WorldPosition foundTarget));
        Assert.Equal(target, foundTarget);
        Assert.Equal(2, controller.RetryObservation.Count);
        Assert.Equal(90, controller.RetryObservation.NotBeforeTick);
        Assert.True(controller.TryGetExecutionOutcome(out PathExecutionOutcome? outcome));
        Assert.NotNull(outcome);
        Assert.Equal(PathExecutionOutcomeKind.Failed, outcome!.Kind);
        Assert.Equal("DEVICE_REJECTED", outcome.Code);
        Assert.Equal("注入拒绝", outcome.Reason);
        Assert.Equal(new GridPosition(5, 7), outcome.Cell);

        controller.State.ClearManualDirectTarget();
        controller.State.ClearOutcome();
        Assert.False(controller.TryGetManualDirectTarget(out _));
        Assert.False(controller.TryGetExecutionOutcome(out _));
    }

    [Fact]
    public void ManualChannelCommands_UpdateDirectTargetForwardRunAndClearState()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        WorldPosition target = map.GetCellCenter(new GridPosition(5, 8));
        var run = new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: new GridPosition(5, 7),
            LookaheadMeters: 2.0);
        var rebasedCell = new GridPosition(5, 6);

        controller.BeginManualDirect(target);
        controller.BeginManualForwardRun(run);
        Assert.True(controller.TryGetManualDirectTarget(out WorldPosition foundTarget));
        Assert.Equal(target, foundTarget);
        Assert.True(controller.TryGetManualForwardRun(out ManualForwardRunState foundRun));
        Assert.Equal(run, foundRun);

        Assert.True(controller.RebaseManualForwardRun(rebasedCell));
        Assert.True(controller.TryGetManualForwardRun(out foundRun));
        Assert.Equal(rebasedCell, foundRun.EndCell);
        Assert.Equal(run.Direction, foundRun.Direction);
        Assert.Equal(run.LookaheadMeters, foundRun.LookaheadMeters);

        Assert.True(controller.ClearManualForwardRun());
        Assert.False(controller.ClearManualForwardRun());
        Assert.False(controller.HasManualForwardRun);
        Assert.True(controller.TryGetManualDirectTarget(out _));
    }

    [Fact]
    public void SetManualForwardLookahead_UpdatesOnlyWindowAndRequiresActiveRun()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var original = new ManualForwardRunState(
            StepRow: 1,
            StepColumn: -1,
            Direction: (0.5, -0.5),
            EndCell: new GridPosition(7, 4),
            LookaheadMeters: 1.0);
        controller.State.BeginManualForwardRun(original);

        Assert.True(controller.SetManualForwardLookahead(2.5));
        ManualForwardRunState updated =
            controller.State.ManualForwardRun!.Value;
        Assert.Equal(2.5, updated.LookaheadMeters);
        Assert.Equal(original.StepRow, updated.StepRow);
        Assert.Equal(original.StepColumn, updated.StepColumn);
        Assert.Equal(original.Direction, updated.Direction);
        Assert.Equal(original.EndCell, updated.EndCell);

        controller.State.ClearManualForwardRun();
        Assert.False(controller.SetManualForwardLookahead(1.0));
    }

    [Fact]
    public void ReleaseAndClearManualForwardLookahead_HaveDistinctZeroWindowSemantics()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        controller.State.BeginManualForwardRun(new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: new GridPosition(5, 8),
            LookaheadMeters: 2.0));

        Assert.True(controller.ReleaseManualForwardLookahead());
        Assert.Equal(0.0, controller.State.ManualForwardRun?.LookaheadMeters);
        Assert.False(controller.ReleaseManualForwardLookahead());
        Assert.True(controller.ClearManualForwardLookahead());
        Assert.Equal(new GridPosition(5, 8), controller.State.ManualForwardRun?.EndCell);
    }

    [Fact]
    public void TryReserveNextSegment_BlockedRecordsWaitingAndDoesNotBeginSegment()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        Assert.True(traffic.TryReserve(
            "R02",
            new[] { new GridPosition(5, 6) }).IsGranted);

        SegmentReservationAttempt attempt =
            controller.TryReserveNextSegment(
                "R01",
                traffic,
                reservationWindowCells: 0,
                tick: 42);

        Assert.False(attempt.IsGranted);
        Assert.Equal("R02", attempt.Result.BlockingRobotId);
        Assert.Equal(new GridPosition(5, 6), attempt.Result.BlockingCell);
        Assert.Equal("R02", controller.State.WaitingForRobotId);
        Assert.Equal(42, controller.State.WaitingSinceTick);
        Assert.Equal(new GridPosition(5, 6), controller.State.BlockedCell);
        Assert.Equal(42, controller.State.BlockedSinceTick);
        Assert.Equal(
            PathExecutionSegmentPhase.Unrequested,
            controller.State.SegmentPhase);
        Assert.Empty(traffic.GetHeldCells("R01"));
    }

    [Fact]
    public void TryShrinkReservationToCurrentCell_ReleasesPathAndIsIdempotent()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        Assert.True(traffic.TryReserve("R01", route).IsGranted);

        bool first = controller.TryShrinkReservationToCurrentCell(
            "R01",
            traffic,
            route[^1]);
        bool second = controller.TryShrinkReservationToCurrentCell(
            "R01",
            traffic,
            route[^1]);

        Assert.True(first);
        Assert.False(second);
        Assert.True(controller.State.ReservationShrunk);
        Assert.Equal(
            new[] { route[^1] },
            traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void SubmitPlannedCommand_AcceptedAdvancesSegmentPhase()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var devicePort = new RecordingDevicePort(
            DeviceCommandAcceptance.Accepted);
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            devicePort);
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        WorldPosition center = map.GetCellCenter(route[0]);
        controller.State.Accept(route);
        controller.State.BeginSegment(2);
        ExecutionCommandPlan command = controller.PlanNextCommand(
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            route,
            startIndex: 0,
            endIndex: 2);

        DeviceCommandResult result = controller.SubmitCommand(command);

        Assert.True(result.IsAccepted);
        Assert.IsType<RobotCommand.Move>(Assert.Single(devicePort.Submitted));
        Assert.Equal(
            PathExecutionSegmentPhase.Moving,
            controller.State.SegmentPhase);
    }

    [Fact]
    public void SubmitPlannedCommand_RejectedLeavesSegmentPhaseGranted()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var devicePort = new RecordingDevicePort(
            DeviceCommandAcceptance.TimedOut);
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            devicePort);
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        WorldPosition center = map.GetCellCenter(route[0]);
        controller.State.Accept(route);
        controller.State.BeginSegment(1);
        ExecutionCommandPlan command = controller.PlanNextCommand(
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            route,
            startIndex: 0,
            endIndex: 1);

        DeviceCommandResult result = controller.SubmitCommand(command);

        Assert.False(result.IsAccepted);
        Assert.Equal(DeviceCommandAcceptance.TimedOut, result.Acceptance);
        Assert.Single(devicePort.Submitted);
        Assert.Equal(
            PathExecutionSegmentPhase.Granted,
            controller.State.SegmentPhase);
    }

    [Fact]
    public void CompleteMovingSegment_SynchronizesCursorAndResetsSegment()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        controller.State.BeginSegment(2);
        controller.State.MarkTurning();
        controller.State.CompleteTurn();
        controller.State.MarkMoving();

        bool completed =
            controller.CompleteMovingSegment(route[^1]);

        Assert.True(completed);
        Assert.Equal(2, controller.State.PathIndex);
        Assert.Equal(
            PathExecutionSegmentPhase.Unrequested,
            controller.State.SegmentPhase);
        Assert.False(controller.CompleteMovingSegment(route[^1]));
    }

    [Fact]
    public void CompleteTurnIfNeeded_OnlyCompletesTurningPhase()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        controller.State.BeginSegment(1);
        controller.State.MarkTurning();

        Assert.True(controller.CompleteTurnIfNeeded());
        Assert.Equal(
            PathExecutionSegmentPhase.Granted,
            controller.State.SegmentPhase);
        Assert.False(controller.CompleteTurnIfNeeded());
    }

    [Fact]
    public void AdvanceReservedPath_ReservesAndSubmitsAcceptedCommand()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var traffic = new TrafficController(new IntersectionMap(map));
        var devicePort = new RecordingDevicePort(
            DeviceCommandAcceptance.Accepted);
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner(),
            devicePort);
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        WorldPosition center = map.GetCellCenter(route[0]);

        ExecutionPathStepResult result = controller.AdvanceReservedPath(
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            isRobotIdle: true,
            robotId: "R01",
            traffic,
            reservationWindowCells: 0,
            tick: 10);

        Assert.Equal(ExecutionPathStepStatus.Executing, result.Status);
        Assert.IsType<RobotCommand.Move>(Assert.Single(devicePort.Submitted));
        Assert.Equal(
            PathExecutionSegmentPhase.Moving,
            controller.State.SegmentPhase);
        Assert.Equal(route, traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void AdvanceReservedPath_PublishesArrivalAndShrinksReservation()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var traffic = new TrafficController(new IntersectionMap(map));
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        controller.State.AdvanceTo(route.Length - 1);
        Assert.True(traffic.TryReserve("R01", route).IsGranted);
        WorldPosition center = map.GetCellCenter(route[^1]);

        ExecutionPathStepResult result = controller.AdvanceReservedPath(
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            isRobotIdle: true,
            robotId: "R01",
            traffic,
            reservationWindowCells: 0,
            tick: 20);

        Assert.Equal(ExecutionPathStepStatus.Arrived, result.Status);
        Assert.Equal(
            PathExecutionOutcomeKind.Arrived,
            controller.State.LastOutcome?.Kind);
        Assert.Equal(
            new[] { route[^1] },
            traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void FailExecution_ReleasesPathKeepsCurrentCellAndPublishesStableFailure()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        controller.State.BeginWaiting(10);
        controller.State.RecordWaitingFor("R02");
        controller.State.ObserveBlockedCell(route[1], 10);
        controller.State.BeginDeadlockRetreat(
            new DeadlockRetreatState(route[0], null, RequiresReplan: true));
        Assert.True(traffic.TryReserve("R01", route).IsGranted);

        controller.FailExecution(
            "R01",
            traffic,
            route[^1],
            code: "DEVICE_REJECTED",
            detail: "注入拒绝",
            retryNotBeforeTick: 123);

        Assert.False(controller.State.HasActivePath);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Null(controller.State.BlockedCell);
        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Equal(123, controller.State.ExecutionRetryNotBeforeTick);
        Assert.Equal(
            new[] { route[^1] },
            traffic.GetHeldCells("R01").ToArray());
        Assert.NotNull(controller.State.LastOutcome);
        Assert.Equal(
            PathExecutionOutcomeKind.Failed,
            controller.State.LastOutcome.Kind);
        Assert.Equal("DEVICE_REJECTED", controller.State.LastOutcome.Code);
        Assert.Equal("注入拒绝", controller.State.LastOutcome.Reason);
        Assert.Equal(route[^1], controller.State.LastOutcome.Cell);
    }

    [Fact]
    public void ResetForManualTakeover_ClearsExecutionIntentAndResult()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.StagePath(new PreparedPathPlan(
            route[0],
            route[^1],
            TrafficRevision: 3,
            route));
        Assert.True(traffic.TryReserve("R01", route).IsGranted);
        controller.State.AssignGoal(route[^1]);
        controller.State.Accept(route);
        controller.State.MarkReservationShrunk();
        controller.State.SetManualDirectTarget(map.GetCellCenter(route[^1]));
        controller.State.TrackManualTurnStart(0.25);
        controller.State.BeginManualForwardRun(new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: route[^1],
            LookaheadMeters: 1.0));
        controller.State.BeginDeadlockRetreat(
            new DeadlockRetreatState(route[0], null, RequiresReplan: false));
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.ObserveBlockedCell(route[1], 10);
        controller.State.IncrementExecutionRetryCount();
        controller.State.DeferExecutionRetryUntil(90);
        controller.State.PublishArrival(route[0]);

        controller.ResetForManualTakeover();

        Assert.Equal(route, traffic.GetHeldCells("R01").ToArray());
        Assert.Null(controller.PeekStagedPath());
        Assert.Null(controller.State.GoalCell);
        Assert.False(controller.State.HasActivePath);
        Assert.Null(controller.State.LastOutcome);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Null(controller.State.BlockedCell);
        Assert.Equal(-1, controller.State.BlockedSinceTick);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Null(controller.State.ManualTurnStartRadians);
        Assert.Null(controller.State.ManualForwardRun);
        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Equal(0, controller.State.ExecutionRetryCount);
        Assert.Equal(0, controller.State.ExecutionRetryNotBeforeTick);
        Assert.False(controller.State.ReservationShrunk);
    }

    [Fact]
    public void CancelForRobotStop_ClearsIntentAndBlockedCellAndPublishesCancellation()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        Assert.True(traffic.TryReserve("R01", route).IsGranted);
        controller.State.AssignGoal(route[^1]);
        controller.State.Accept(route);
        controller.State.SetManualDirectTarget(map.GetCellCenter(route[^1]));
        controller.State.BeginManualForwardRun(new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: route[^1],
            LookaheadMeters: 1.0));
        controller.State.BeginDeadlockRetreat(
            new DeadlockRetreatState(route[0], null, RequiresReplan: false));
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.ObserveBlockedCell(route[1], 10);
        controller.State.IncrementExecutionRetryCount();
        controller.State.DeferExecutionRetryUntil(90);
        controller.State.MarkReservationShrunk();

        controller.CancelForRobotStop(
            "R01",
            traffic,
            "robot-stop",
            route[0]);

        Assert.Equal(
            new[] { route[0] },
            traffic.GetHeldCells("R01").ToArray());
        Assert.Null(controller.State.GoalCell);
        Assert.False(controller.State.HasActivePath);
        Assert.Equal(
            PathExecutionOutcomeKind.Cancelled,
            controller.State.LastOutcome?.Kind);
        Assert.Equal("robot-stop", controller.State.LastOutcome?.Reason);
        Assert.Equal(route[0], controller.State.LastOutcome?.Cell);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Null(controller.State.BlockedCell);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Null(controller.State.ManualForwardRun);
        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Equal(0, controller.State.ExecutionRetryCount);
        Assert.Equal(0, controller.State.ExecutionRetryNotBeforeTick);
        Assert.False(controller.State.ReservationShrunk);
    }

    [Fact]
    public void CancelForFleetStop_PreservesBlockedCellTimerSemantics()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var traffic = new TrafficController(new IntersectionMap(map));
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        Assert.True(traffic.TryReserve("R01", route).IsGranted);
        controller.State.AssignGoal(route[^1]);
        controller.State.Accept(route);
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.ObserveBlockedCell(route[1], 10);

        controller.CancelForFleetStop(
            "R01",
            traffic,
            "stop-all",
            route[0]);

        Assert.Equal(
            new[] { route[0] },
            traffic.GetHeldCells("R01").ToArray());
        Assert.Null(controller.State.GoalCell);
        Assert.False(controller.State.HasActivePath);
        Assert.Equal(
            PathExecutionOutcomeKind.Cancelled,
            controller.State.LastOutcome?.Kind);
        Assert.Equal("stop-all", controller.State.LastOutcome?.Reason);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(route[1], controller.State.BlockedCell);
        Assert.Equal(10, controller.State.BlockedSinceTick);
    }

    [Fact]
    public void ResetForAutomaticGoal_ClearsOldIntentAndPreservesBlockedTimer()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] oldRoute =
        {
            new(5, 5),
            new(5, 6),
        };
        var newGoal = new GridPosition(8, 8);
        controller.StagePath(new PreparedPathPlan(
            oldRoute[0],
            oldRoute[^1],
            TrafficRevision: 3,
            oldRoute));
        controller.State.AssignGoal(oldRoute[^1]);
        controller.State.Accept(oldRoute);
        controller.State.MarkReservationShrunk();
        controller.State.SetManualDirectTarget(map.GetCellCenter(oldRoute[^1]));
        controller.State.BeginManualForwardRun(new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: oldRoute[^1],
            LookaheadMeters: 1.0));
        controller.State.BeginDeadlockRetreat(
            new DeadlockRetreatState(oldRoute[0], null, RequiresReplan: false));
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.ObserveBlockedCell(oldRoute[1], 10);
        controller.State.IncrementExecutionRetryCount();
        controller.State.DeferExecutionRetryUntil(90);
        controller.State.PublishArrival(oldRoute[0]);

        controller.ResetForAutomaticGoal(newGoal);

        Assert.Equal(newGoal, controller.State.GoalCell);
        Assert.Null(controller.PeekStagedPath());
        Assert.False(controller.State.HasActivePath);
        Assert.Null(controller.State.LastOutcome);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Equal(oldRoute[1], controller.State.BlockedCell);
        Assert.Equal(10, controller.State.BlockedSinceTick);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Null(controller.State.ManualForwardRun);
        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Equal(0, controller.State.ExecutionRetryCount);
        Assert.Equal(0, controller.State.ExecutionRetryNotBeforeTick);
        Assert.False(controller.State.ReservationShrunk);
    }

    [Fact]
    public void RejectManualCommand_ClearsManualIntentAndPublishesStableRejection()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        controller.State.SetManualDirectTarget(map.GetCellCenter(route[^1]));
        controller.State.BeginManualForwardRun(new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: route[^1],
            LookaheadMeters: 1.0));
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.ObserveBlockedCell(route[1], 10);
        controller.State.BeginDeadlockRetreat(
            new DeadlockRetreatState(route[0], null, RequiresReplan: true));
        controller.State.MarkReservationShrunk();

        controller.RejectManualCommand(
            "DEVICE_REJECTED",
            "注入拒绝",
            route[0]);

        Assert.False(controller.State.HasActivePath);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Null(controller.State.ManualForwardRun);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.Null(controller.State.BlockedCell);
        Assert.Null(controller.State.DeadlockRetreat);
        Assert.False(controller.State.ReservationShrunk);
        Assert.Equal(
            PathExecutionOutcomeKind.Rejected,
            controller.State.LastOutcome?.Kind);
        Assert.Equal("DEVICE_REJECTED", controller.State.LastOutcome?.Code);
        Assert.Equal("注入拒绝", controller.State.LastOutcome?.Reason);
        Assert.Equal(route[0], controller.State.LastOutcome?.Cell);
    }

    [Fact]
    public void FailDeadlockRecovery_ClearsRetreatAndPublishesFailure()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        controller.State.BeginDeadlockRetreat(
            new DeadlockRetreatState(route[0], null, RequiresReplan: true));
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.ObserveBlockedCell(route[1], 10);
        controller.State.SetManualDirectTarget(map.GetCellCenter(route[^1]));
        controller.State.BeginManualForwardRun(new ManualForwardRunState(
            StepRow: 0,
            StepColumn: 1,
            Direction: (0.0, 1.0),
            EndCell: route[^1],
            LookaheadMeters: 1.0));
        controller.State.MarkReservationShrunk();

        controller.FailDeadlockRecovery(
            "DEADLOCK_RECOVERY_FAILED",
            "deadlock-recovery-failed",
            route[0]);

        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.False(controller.State.HasActivePath);
        Assert.Equal(route[1], controller.State.BlockedCell);
        Assert.Equal(10, controller.State.BlockedSinceTick);
        Assert.Null(controller.State.ManualDirectTarget);
        Assert.Null(controller.State.ManualForwardRun);
        Assert.False(controller.State.ReservationShrunk);
        Assert.Equal(
            PathExecutionOutcomeKind.Failed,
            controller.State.LastOutcome?.Kind);
        Assert.Equal(
            "DEADLOCK_RECOVERY_FAILED",
            controller.State.LastOutcome?.Code);
        Assert.Equal(
            "deadlock-recovery-failed",
            controller.State.LastOutcome?.Reason);
        Assert.Equal(route[0], controller.State.LastOutcome?.Cell);
    }

    [Fact]
    public void CompleteDeadlockRetreat_InPathRewindsCursorAndClearsRetreatState()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        controller.State.AdvanceTo(2);
        controller.State.BeginSegment(2);
        controller.State.MarkMoving();
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.MarkReservationShrunk();
        var retreat = new DeadlockRetreatState(
            route[1],
            null,
            RequiresReplan: false);
        controller.State.BeginDeadlockRetreat(retreat);

        controller.CompleteDeadlockRetreat(retreat);

        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
        Assert.True(controller.State.HasActivePath);
        Assert.Equal(1, controller.State.PathIndex);
        Assert.Equal(
            PathExecutionSegmentPhase.Unrequested,
            controller.State.SegmentPhase);
        Assert.True(controller.State.ReservationShrunk);
    }

    [Fact]
    public void CompleteDeadlockRetreat_RequiresReplanClearsActivePath()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.MarkReservationShrunk();
        var retreat = new DeadlockRetreatState(
            new GridPosition(4, 5),
            null,
            RequiresReplan: true);
        controller.StagePath(new PreparedPathPlan(
            route[0],
            route[^1],
            TrafficRevision: 3,
            route));
        controller.State.BeginDeadlockRetreat(retreat);

        controller.CompleteDeadlockRetreat(retreat);

        Assert.Null(controller.State.DeadlockRetreat);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Null(controller.PeekStagedPath());
        Assert.False(controller.State.HasActivePath);
        Assert.False(controller.State.ReservationShrunk);
    }

    [Fact]
    public void AbortDeadlockRetreat_PreservesPathWaitingAndOutcome()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
        };
        controller.State.Accept(route);
        controller.State.AdvanceTo(1);
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.MarkReservationShrunk();
        controller.State.PublishArrival(route[0]);
        controller.State.BeginDeadlockRetreat(new DeadlockRetreatState(
            route[0],
            null,
            RequiresReplan: false));

        controller.AbortDeadlockRetreat();

        Assert.Null(controller.State.DeadlockRetreat);
        Assert.True(controller.State.HasActivePath);
        Assert.Equal(1, controller.State.PathIndex);
        Assert.Equal("R02", controller.State.WaitingForRobotId);
        Assert.Equal(10, controller.State.WaitingSinceTick);
        Assert.True(controller.State.ReservationShrunk);
        Assert.Equal(
            PathExecutionOutcomeKind.Arrived,
            controller.State.LastOutcome?.Kind);
    }

    [Fact]
    public void AbortDeadlockRetreat_RealignsPathToPartialRetreatCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        controller.State.Accept(route);
        controller.State.AdvanceTo(2);
        controller.State.RecordWaitingFor("R02");
        controller.State.BeginWaiting(10);
        controller.State.BeginDeadlockRetreat(new DeadlockRetreatState(
            route[0],
            route[1],
            RequiresReplan: false));

        controller.AbortDeadlockRetreat(route[1]);

        Assert.Null(controller.State.DeadlockRetreat);
        Assert.True(controller.State.HasActivePath);
        Assert.Equal(1, controller.State.PathIndex);
        Assert.Null(controller.State.WaitingForRobotId);
        Assert.Equal(-1, controller.State.WaitingSinceTick);
    }

    [Fact]
    public void TryBeginDeadlockRetreat_RejectsDuplicateAndPreservesOriginal()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        var original = new DeadlockRetreatState(
            new GridPosition(4, 5),
            new GridPosition(4, 6),
            RequiresReplan: false);
        var replacement = new DeadlockRetreatState(
            new GridPosition(3, 5),
            new GridPosition(4, 5),
            RequiresReplan: true);

        Assert.True(controller.TryBeginDeadlockRetreat(original));
        Assert.False(controller.TryBeginDeadlockRetreat(replacement));
        Assert.Equal<DeadlockRetreatState?>(
            original,
            controller.State.DeadlockRetreat);
    }

    [Fact]
    public void TryResolveDeadlockRetreatStep_PrefersExplicitStep()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        var explicitStep = new GridPosition(4, 7);
        var retreat = new DeadlockRetreatState(
            new GridPosition(4, 5),
            explicitStep,
            RequiresReplan: true);
        controller.State.Accept(route);
        Assert.True(controller.TryBeginDeadlockRetreat(retreat));

        bool resolved = controller.TryResolveDeadlockRetreatStep(
            route[2],
            out DeadlockRetreatState resolvedRetreat,
            out GridPosition step);

        Assert.True(resolved);
        Assert.Equal<DeadlockRetreatState>(retreat, resolvedRetreat);
        Assert.Equal(explicitStep, step);
    }

    [Fact]
    public void TryResolveDeadlockRetreatStep_AdvancesPastExplicitFirstStep()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        var retreat = new DeadlockRetreatState(
            route[0],
            route[1],
            RequiresReplan: false);
        controller.State.Accept(route);
        Assert.True(controller.TryBeginDeadlockRetreat(retreat));

        Assert.True(controller.TryResolveDeadlockRetreatStep(
            route[2],
            out _,
            out GridPosition firstStep));
        Assert.Equal(route[1], firstStep);

        Assert.True(controller.TryResolveDeadlockRetreatStep(
            route[1],
            out _,
            out GridPosition secondStep));
        Assert.Equal(route[0], secondStep);
    }

    [Fact]
    public void TryResolveDeadlockRetreatStep_InfersPreviousCellAndRequiresActivePath()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        var controller = new PathExecutionController(
            map,
            new DefaultPathExecutionPlanner());
        GridPosition[] route =
        {
            new(5, 5),
            new(5, 6),
            new(5, 7),
        };
        var retreat = new DeadlockRetreatState(
            route[0],
            null,
            RequiresReplan: false);
        controller.State.Accept(route);
        Assert.True(controller.TryBeginDeadlockRetreat(retreat));

        bool resolved = controller.TryResolveDeadlockRetreatStep(
            route[2],
            out DeadlockRetreatState resolvedRetreat,
            out GridPosition step);

        Assert.True(resolved);
        Assert.Equal<DeadlockRetreatState>(retreat, resolvedRetreat);
        Assert.Equal(route[1], step);

        controller.State.Clear();
        Assert.False(controller.TryResolveDeadlockRetreatStep(
            route[2],
            out _,
            out _));
    }

    private sealed class RecordingDevicePort(
        DeviceCommandAcceptance acceptance)
        : IRobotDevicePort
    {
        public string RobotId => "R01";

        public List<RobotCommand> Submitted { get; } = new();

        public DeviceCommandResult TrySubmit(RobotCommand command)
        {
            Submitted.Add(command);
            return new DeviceCommandResult(
                acceptance,
                acceptance == DeviceCommandAcceptance.Accepted
                    ? null
                    : "注入设备结果");
        }

        public DeviceRobotState CaptureState() =>
            new(
                RobotId,
                new Pose2D(0.0, 0.0, 0.0),
                speedMps: 0.0,
                isIdle: true,
                acceptance);
    }
}
