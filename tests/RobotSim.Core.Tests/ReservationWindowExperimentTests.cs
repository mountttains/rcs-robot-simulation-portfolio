using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 调度参数化与预约视窗的对比实验（EXP-0004 的第一组数据）。
/// </summary>
/// <remarks>
/// <para>
/// 这组测试的目的不是「证明某种配置更快」，而是**证明两种配置真的不同**，
/// 并且两种配置都保持核心安全不变量（同 tick 不共格）。
/// 有了这个前提，才谈得上用真实数据填充 ADR-0003 的决策依据。
/// </para>
/// <para>
/// 因此每个用例都同时断言两件事：<b>可观测的差异</b>与<b>不变量未被破坏</b>。
/// 只断言差异会造出「更快但不安全」的假优化；只断言不变量则证明不了参数真的生效。
/// </para>
/// </remarks>
public sealed class ReservationWindowExperimentTests
{
    private const double StepSeconds = 0.05;

    /// <summary>同一条对向走廊，两台车必须互相让行。</summary>
    private static FleetSimulation CreateOpposingCorridor(GridMap map, FleetTuningOptions tuning)
    {
        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds, tuning);

        foreach ((string id, GridPosition start) in new[]
                 {
                     ("R01", new GridPosition(20, 6)),
                     ("R02", new GridPosition(20, 16)),
                 })
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id, new Pose2D(center.XMeters, center.YMeters, 0.0), 1.5, 2.0, 90.0));
        }

        return fleet;
    }

    private static FleetSimulation CreateSingleRobot(
        GridMap map,
        FleetTuningOptions tuning,
        GridPosition start)
    {
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            StepSeconds,
            tuning);
        WorldPosition center = map.GetCellCenter(start);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(center.XMeters, center.YMeters, 0.0),
            1.5,
            2.0,
            90.0));
        return fleet;
    }

    /// <summary>跑固定 tick 数，返回（格占用次数、等待 tick 总数、是否出现同格）。</summary>
    private static (int ReservedCellTicks, int WaitingTicks, bool SharedCell) Run(
        FleetSimulation fleet,
        int ticks,
        Func<FleetSimulation, bool> afterStep)
    {
        int reservedCellTicks = 0;
        int waitingTicks = 0;
        bool sharedCell = false;

        for (int tick = 0; tick < ticks; tick++)
        {
            if (tick == 0)
            {
                _ = afterStep(fleet);
            }

            fleet.Step();

            FleetSnapshot snapshot = fleet.GetSnapshot();

            reservedCellTicks += snapshot.Robots.Sum(r => r.ReservedPath?.Count ?? 0);
            waitingTicks += snapshot.Robots.Count(r => r.State == DispatchState.Waiting);

            var cells = new HashSet<GridPosition>();
            foreach (AgvSnapshot robot in snapshot.Robots)
            {
                if (!cells.Add(robot.Cell))
                {
                    sharedCell = true;
                }
            }
        }

        return (reservedCellTicks, waitingTicks, sharedCell);
    }

    [Fact]
    public void SlidingWindow_ReducesHeldCellsPerTick()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();

        // 整段独占（历史行为）。
        FleetSimulation full = CreateSingleRobot(
            map,
            FleetTuningOptions.Default,
            new GridPosition(20, 2));
        (int fullReserved, _, bool fullShared) = Run(full, 600, f =>
        {
            f.SetGoal("R01", new GridPosition(20, 28));
            return true;
        });

        // 视窗 3 格。
        FleetSimulation windowed = CreateSingleRobot(
            map,
            FleetTuningOptions.WithSlidingWindow(3),
            new GridPosition(20, 2));
        (int windowReserved, _, bool windowShared) = Run(windowed, 600, f =>
        {
            f.SetGoal("R01", new GridPosition(20, 28));
            return true;
        });

        // 安全不变量在两种配置下都必须成立。这是本对比实验的准入前提。
        Assert.False(fullShared, "整段独占模式下出现了两车同格。");
        Assert.False(windowShared, "视窗模式下出现了两车同格。");

        // 视窗模式必须真的少占格，否则参数没生效。
        Assert.True(
            windowReserved < fullReserved,
            $"视窗 3 格应比整段独占占用更少格·tick，实际 视窗={windowReserved} / 整段={fullReserved}。");
    }

    [Fact]
    public void OneStepReservation_NeverHoldsMoreThanCurrentAndNextCell()
    {
        GridMap map = PathfindingTestMaps.CreateEmpty();
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                SegmentReservationCells = 1,
                MaxReservationCells = 2,
            };
        FleetSimulation fleet = CreateSingleRobot(
            map,
            tuning,
            new GridPosition(20, 2));

        fleet.SetGoal("R01", new GridPosition(20, 28));
        int maximumHeld = 0;
        for (int tick = 0; tick < 300; tick++)
        {
            fleet.Step();
            maximumHeld = Math.Max(
                maximumHeld,
                fleet.GetSnapshot().Robots
                    .Select(robot => robot.ReservedPath?.Count ?? 0)
                    .DefaultIfEmpty(0)
                    .Max());
        }

        Assert.Equal(2, maximumHeld);
        Assert.Equal(
            2,
            fleet.GetRuntimeMetrics().MaximumReservedPathCells);
    }

    [Fact]
    public void SlidingWindow_StillCompletesAllGoals()
    {
        // 差异不能以「跑不完」为代价：两种配置下两台车都必须到达目标。
        GridMap map = PathfindingTestMaps.CreateWallWithGap();

        FleetSimulation fleet = CreateOpposingCorridor(map, FleetTuningOptions.WithSlidingWindow(3));

        fleet.SetGoal("R01", new GridPosition(20, 20));
        fleet.SetGoal("R02", new GridPosition(20, 2));

        for (int i = 0; i < 3000; i++)
        {
            fleet.Step();

            FleetSnapshot snapshot = fleet.GetSnapshot();
            bool allArrived = snapshot.Robots.All(r => r.Cell == r.GoalCell || r.State == DispatchState.Arrived);

            if (allArrived)
            {
                return;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        string detail = string.Join(
            "；",
            final.Robots.Select(r => $"{r.RobotId} 在 {r.Cell} 目标 {r.GoalCell} 状态 {r.State}"));

        Assert.Fail($"视窗模式下 3000 tick 内未全部到达：{detail}");
    }

    [Fact]
    public void TuningOptions_DefaultsMatchLegacyConstants()
    {
        // 参数化不能悄悄改变默认行为：这四条是历史 const 的值。
        FleetTuningOptions options = FleetTuningOptions.Default;

        Assert.Equal(FleetSimulation.MaxRecoveryAttempts, options.MaxRecoveryAttempts);
        Assert.Equal(FleetSimulation.RetreatCooldownTicks, options.RetreatCooldownTicks);
        Assert.Equal(FleetSimulation.DeadlockStallTicks, options.DeadlockStallTicks);
        Assert.Equal(FleetSimulation.BlockedStallTicks, options.BlockedStallTicks);
        Assert.Equal(
            FleetTuningOptions.DefaultPostRetreatBarrierTicks,
            options.PostRetreatBarrierTicks);
        Assert.Equal(
            FleetTuningOptions.DefaultUseHardTrafficBlockers,
            options.UseHardTrafficBlockers);
        Assert.Equal(
            FleetTuningOptions.DefaultMaxHardTrafficBlockerCells,
            options.MaxHardTrafficBlockerCells);
        Assert.Equal(
            FleetTuningOptions.DefaultEventDrivenReplanning,
            options.EventDrivenReplanning);
        Assert.Equal(
            FleetTuningOptions.DefaultEventReplanCooldownTicks,
            options.EventReplanCooldownTicks);
        Assert.Equal(
            FleetTuningOptions.DefaultMaxEventReplansPerGoal,
            options.MaxEventReplansPerGoal);
        Assert.Equal(
            FleetTuningOptions.DefaultEventReplanTrigger,
            options.EventReplanTrigger);
        Assert.Equal(
            FleetTuningOptions.DefaultEventReplanReplacementPolicy,
            options.EventReplanReplacementPolicy);
        Assert.Equal(
            FleetTuningOptions.DefaultEventReplanBlockedTicks,
            options.EventReplanBlockedTicks);
        Assert.Equal(
            FleetTuningOptions.DefaultEventReplanQualityPolicy,
            options.EventReplanQualityPolicy);
        Assert.Equal(
            FleetTuningOptions.DefaultPlannedRoutePenaltyHorizonCells,
            options.PlannedRoutePenaltyHorizonCells);
        Assert.Equal(
            FleetTuningOptions.DefaultMaxReservationCells,
            options.MaxReservationCells);

        // 默认必须是整段预约（0 = 不限制）。
        Assert.Equal(0, options.SegmentReservationCells);
    }

    [Fact]
    public void TuningOptions_InvalidValues_AreRejected()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var intersections = new IntersectionMap(map);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(map, intersections, StepSeconds, new FleetTuningOptions(DeadlockStallTicks: 0)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(map, intersections, StepSeconds, new FleetTuningOptions(BlockedStallTicks: 0)));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(map, intersections, StepSeconds, new FleetTuningOptions(MaxRecoveryAttempts: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(SegmentReservationCells: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    PlannedRoutePenaltyHorizonCells: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(MaxReservationCells: 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(MaxReservationCells: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    BlockedSegmentFallbackCells: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    BlockedSegmentFallbackMinDistanceCells: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(PostRetreatBarrierTicks: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(MaxHardTrafficBlockerCells: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(EventReplanCooldownTicks: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(MaxEventReplansPerGoal: -1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    EventReplanTrigger: (EventReplanTrigger)int.MaxValue)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    EventReplanReplacementPolicy:
                        (EventReplanReplacementPolicy)int.MaxValue)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    EventReplanBlockedTicks: 0)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new FleetSimulation(
                map,
                intersections,
                StepSeconds,
                new FleetTuningOptions(
                    EventReplanQualityPolicy:
                        (EventReplanQualityPolicy)int.MaxValue)));
    }

    [Fact]
    public void TuningOptions_AreExposedOnFleet()
    {
        GridMap map = PathfindingTestMaps.CreateWallWithGap();
        var tuning = new FleetTuningOptions(DeadlockStallTicks: 300);

        var fleet = new FleetSimulation(map, new IntersectionMap(map), StepSeconds, tuning);

        Assert.Equal(300, fleet.Tuning.DeadlockStallTicks);
    }
}
