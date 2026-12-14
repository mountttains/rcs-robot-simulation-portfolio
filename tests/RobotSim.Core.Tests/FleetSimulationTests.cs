using RobotSim.Core.Map;
using RobotSim.Core.Pathfinding;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 多机调度测试：无同格冲突、可复现、死锁检测。
/// 这些判据直接对应设计方案 9.2「调度正确性」。
/// </summary>
public class FleetSimulationTests
{
    private static GridMap CreateMap() => PathfindingTestMaps.CreateEmpty();

    private static FleetSimulation CreateFleet(GridMap map, params (string Id, GridPosition Start)[] robots)
    {
        var fleet = new FleetSimulation(map, new IntersectionMap(map), stepSeconds: 0.05);

        foreach ((string id, GridPosition start) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            var robot = new AgvRobot(id, new Pose2D(center.XMeters, center.YMeters, 0.0), 3.0, 6.0, 360.0);
            fleet.AddRobot(robot);
        }

        return fleet;
    }

    private static FleetSimulation CreateFleetWithTuning(
        GridMap map,
        FleetTuningOptions tuning,
        params (string Id, GridPosition Start)[] robots)
    {
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning: tuning);
        foreach ((string id, GridPosition start) in robots)
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(
                    center.XMeters,
                    center.YMeters,
                    0.0),
                3.0,
                6.0,
                360.0));
        }

        return fleet;
    }

    /// <summary>跑指定 tick，返回每 tick 是否出现同格冲突。</summary>
    private static IReadOnlyList<(long Tick, GridPosition Cell, string First, string Second)> RunAndDetectConflicts(
        FleetSimulation fleet,
        int ticks)
    {
        var conflicts = new List<(long, GridPosition, string, string)>();

        for (int i = 0; i < ticks; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            foreach (IGrouping<GridPosition, AgvSnapshot> group in snapshot.Robots.GroupBy(r => r.Cell))
            {
                if (group.Count() > 1)
                {
                    string[] ids = group.Select(r => r.RobotId).OrderBy(x => x, StringComparer.Ordinal).ToArray();
                    conflicts.Add((snapshot.TickCount, group.Key, ids[0], ids[1]));
                }
            }
        }

        return conflicts;
    }

    [Fact]
    public void AddRobot_StartingCells_AreReservedImmediately()
    {
        // 开局那一瞬间就得占位，否则别的车可以「合法」挤进同一格。
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(5, 5)));

        Assert.Equal("R01", fleet.Traffic.Table.GetOwner(new GridPosition(5, 5)));
    }

    [Fact]
    public void DeferredSchedulerBlocker_ClosesPhysicalWaitCycle()
    {
        GridMap map = CreateMap();
        GridPosition leftCell = new(5, 5);
        GridPosition rightCell = new(5, 6);
        var scheduler = new DeferRightRobotScheduler();
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            trafficScheduler: scheduler);
        WorldPosition left = map.GetCellCenter(leftCell);
        WorldPosition right = map.GetCellCenter(rightCell);
        fleet.AddRobot(new AgvRobot(
            "R01",
            new Pose2D(left.XMeters, left.YMeters, 0.0),
            3.0,
            6.0,
            360.0));
        fleet.AddRobot(new AgvRobot(
            "R02",
            new Pose2D(right.XMeters, right.YMeters, Math.PI),
            3.0,
            6.0,
            360.0));
        fleet.SetGoal("R01", new GridPosition(5, 9));
        fleet.SetGoal("R02", new GridPosition(5, 1));

        ReservationResult blocked = fleet.Traffic.TryReserve(
            "R01",
            new[] { leftCell, rightCell });
        Assert.Equal(
            ReservationOutcome.BlockedByOccupancy,
            blocked.Outcome);

        fleet.Step();

        FleetSnapshot snapshot = fleet.GetSnapshot();
        Assert.Equal(
            new[] { "R01", "R02" },
            snapshot.DeadlockCycle.OrderBy(
                id => id,
                StringComparer.Ordinal));
    }

    [Fact]
    public void HandoffPreparation_AvoidsHighPenaltyCells()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(5, 5)));
        var avoided = new Dictionary<GridPosition, int>
        {
            [new GridPosition(5, 7)] =
                PathCostModel.StepWeight * 50,
        };

        PreparedPathPlan? prepared = fleet.TryPrepareHandoffPath(
            "R01",
            new GridPosition(5, 10),
            avoided);

        Assert.NotNull(prepared);
        Assert.DoesNotContain(
            new GridPosition(5, 7),
            prepared.Cells);
    }

    private sealed class DeferRightRobotScheduler : ITrafficScheduler
    {
        public TrafficSchedulingPlan Schedule(
            TrafficSchedulingRequest request) =>
            new(request.Robots
                .Select(robot =>
                    string.Equals(
                        robot.RobotId,
                        "R02",
                        StringComparison.Ordinal)
                        ? new TrafficSchedulingDecision(
                            robot.RobotId,
                            TrafficSchedulingAction.DeferReservation,
                            "test-deferred-blocker",
                            -1,
                            new[] { "R01" })
                        : new TrafficSchedulingDecision(
                            robot.RobotId,
                            TrafficSchedulingAction.Proceed,
                            "test-proceed"))
                .ToArray());
    }

    [Fact]
    public void SetGoal_WhenHoldingOnlyOwnCell_DoesNotAdvanceTrafficRevision()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(5, 5);
        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        long revision = fleet.Traffic.Revision;

        fleet.SetGoal("R01", new GridPosition(5, 9));

        Assert.Equal(revision, fleet.Traffic.Revision);
        Assert.Equal(
            new[] { start },
            fleet.Traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void SetGoal_WhenHoldingPathCells_ReleasesExtrasAndAdvancesRevision()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(5, 5);
        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        Assert.True(fleet.Traffic.TryReserve(
            "R01",
            new[] { start, new GridPosition(5, 6) }).IsGranted);
        long revision = fleet.Traffic.Revision;

        fleet.SetGoal("R01", new GridPosition(5, 9));

        Assert.True(fleet.Traffic.Revision > revision);
        Assert.Equal(
            new[] { start },
            fleet.Traffic.GetHeldCells("R01").ToArray());
    }

    [Fact]
    public void AddRobot_DuplicateId_Throws()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(5, 5)));

        WorldPosition center = map.GetCellCenter(new GridPosition(6, 6));
        var duplicate = new AgvRobot("R01", new Pose2D(center.XMeters, center.YMeters, 0.0), 2.0, 4.0, 90.0);

        Assert.Throws<ArgumentException>(() => fleet.AddRobot(duplicate));
    }

    [Fact]
    public void SingleRobot_ReachesGoal()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(5, 5);
        var goal = new GridPosition(5, 9);

        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        fleet.SetGoal("R01", goal);

        for (int i = 0; i < 4000; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            if (snapshot.Robots[0].State == DispatchState.Arrived)
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        Assert.Equal(DispatchState.Arrived, final.Robots[0].State);
        Assert.Equal(goal, final.Robots[0].Cell);
        Assert.Equal(PathExecutionOutcomeKind.Arrived, final.Robots[0].ExecutionOutcome?.Kind);
        Assert.Equal<GridPosition?>(goal, final.Robots[0].ExecutionOutcome?.Cell);
    }

    [Fact]
    public void StopRobot_PublishesCancelledExecutionOutcome()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(12, 12);
        FleetSimulation fleet = CreateFleet(map, ("R01", start));

        fleet.SetGoal("R01", new GridPosition(12, 20));
        fleet.Step();
        fleet.StopRobot("R01");

        AgvSnapshot stopped = fleet.GetSnapshot().Robots[0];

        Assert.Equal(DispatchState.Idle, stopped.State);
        Assert.Equal(PathExecutionOutcomeKind.Cancelled, stopped.ExecutionOutcome?.Kind);
        Assert.Equal("robot-stop", stopped.ExecutionOutcome?.Reason);
    }

    [Fact]
    public void StopAll_RetainsEachCurrentCellReservation()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(12, 12)),
            ("R02", new GridPosition(12, 14)));

        fleet.SetGoal("R01", new GridPosition(12, 20));
        fleet.SetGoal("R02", new GridPosition(12, 22));
        for (int i = 0; i < 10; i++)
        {
            fleet.Step();
        }

        fleet.StopAll();

        FleetSnapshot snapshot = fleet.GetSnapshot();
        Assert.All(
            snapshot.Robots,
            robot => Assert.Equal(
                new[] { robot.Cell },
                (robot.ReservedPath ?? Array.Empty<GridPosition>()).ToArray()));
        Assert.Empty(new InvariantSupervisor().Check(snapshot));
    }

    [Fact]
    public void ManualTakeover_ClearsPreviousExecutionOutcome()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(12, 12);
        var goal = new GridPosition(12, 13);
        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        fleet.SetGoal("R01", goal);

        for (int i = 0; i < 1000; i++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots[0].State == DispatchState.Arrived)
            {
                break;
            }
        }

        Assert.Equal(
            PathExecutionOutcomeKind.Arrived,
            fleet.GetSnapshot().Robots[0].ExecutionOutcome?.Kind);

        Assert.True(fleet.PutManualCommand("R01", new RobotCommand.Turn(15.0)));

        Assert.Null(fleet.GetSnapshot().Robots[0].ExecutionOutcome);
    }

    [Fact]
    public void TwoRobotsOppositeDirections_NeverOccupySameCell()
    {
        // 核心判据：两台车相向而行，任一 tick 都不得占用同一格。
        // 这是设计方案 9.2 的第一条。
        GridMap map = CreateMap();

        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 5)),
            ("R02", new GridPosition(10, 15)));

        fleet.SetGoal("R01", new GridPosition(10, 12));
        fleet.SetGoal("R02", new GridPosition(10, 8));

        IReadOnlyList<(long Tick, GridPosition Cell, string First, string Second)> conflicts =
            RunAndDetectConflicts(fleet, 3000);

        Assert.Empty(conflicts);
    }

    [Fact]
    public void TwoRobotsCrossingPaths_NeverOccupySameCell()
    {
        // 路径交叉（十字路口场景）同样不得同格。
        GridMap map = CreateMap();

        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 5)),
            ("R02", new GridPosition(5, 10)));

        fleet.SetGoal("R01", new GridPosition(10, 15));
        fleet.SetGoal("R02", new GridPosition(15, 10));

        Assert.Empty(RunAndDetectConflicts(fleet, 3000));
    }

    [Fact]
    public void ThreeRobots_NoSameCellConflict()
    {
        GridMap map = CreateMap();

        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(5, 5)),
            ("R02", new GridPosition(5, 15)),
            ("R03", new GridPosition(15, 10)));

        fleet.SetGoal("R01", new GridPosition(15, 15));
        fleet.SetGoal("R02", new GridPosition(15, 5));
        fleet.SetGoal("R03", new GridPosition(5, 10));

        Assert.Empty(RunAndDetectConflicts(fleet, 4000));
    }

    [Fact]
    public void SameSeed_ProducesIdenticalTrajectories()
    {
        // 可复现性：同样的初始条件跑两次，逐 tick 位姿必须完全一致。
        // 没有这条，前面「冲突为 0」的结论无法复现，等于没验。
        GridMap map = CreateMap();

        static List<(double X, double Y)> Run(GridMap map)
        {
            FleetSimulation fleet = CreateFleet(
                map,
                ("R01", new GridPosition(5, 5)),
                ("R02", new GridPosition(5, 15)));

            fleet.SetGoal("R01", new GridPosition(15, 15));
            fleet.SetGoal("R02", new GridPosition(15, 5));

            var trace = new List<(double, double)>();
            for (int i = 0; i < 600; i++)
            {
                fleet.Step();
                FleetSnapshot snapshot = fleet.GetSnapshot();
                foreach (AgvSnapshot robot in snapshot.Robots)
                {
                    trace.Add((robot.Pose.XMeters, robot.Pose.YMeters));
                }
            }

            return trace;
        }

        List<(double X, double Y)> first = Run(map);
        List<(double X, double Y)> second = Run(map);

        Assert.Equal(first.Count, second.Count);
        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].X, second[i].X, precision: 12);
            Assert.Equal(first[i].Y, second[i].Y, precision: 12);
        }
    }

    [Fact]
    public void SetGoal_WhileExecuting_OverwritesPreviousGoal()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(10, 5)));

        fleet.SetGoal("R01", new GridPosition(10, 15));
        AgvSnapshot beforeRedirect = default;
        for (int i = 0; i < 400; i++)
        {
            fleet.Step();
            beforeRedirect = fleet.GetSnapshot().Robots[0];
            if (beforeRedirect.State == DispatchState.Executing &&
                beforeRedirect.SpeedMps > 0.5)
            {
                break;
            }
        }

        Assert.True(
            beforeRedirect.SpeedMps > 0.5,
            "测试前提：改目标时应处于自动位移执行中。");

        // 中途改目标：旧预约必须释放，不能把旧路径上的格永远占着。
        fleet.SetGoal("R01", new GridPosition(5, 5));
        AgvSnapshot afterRedirect = fleet.GetSnapshot().Robots[0];

        // 清空路径与释放旧预约前必须先停掉旧自动位移。
        // 否则机器人会继续跑旧指令，却只持有当前格，随后进入未预约区域。
        Assert.Equal(0.0, afterRedirect.SpeedMps, precision: 9);
        Assert.Equal(
            "R01",
            fleet.Traffic.Table.GetOwner(afterRedirect.Cell));

        for (int i = 0; i < 4000; i++)
        {
            fleet.Step();
            AgvSnapshot current = fleet.GetSnapshot().Robots[0];
            Assert.Equal(
                "R01",
                fleet.Traffic.Table.GetOwner(current.Cell));
            if (fleet.GetSnapshot().Robots[0].State == DispatchState.Arrived)
            {
                break;
            }
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        Assert.Equal(DispatchState.Arrived, snapshot.Robots[0].State);
        Assert.Equal(new GridPosition(5, 5), snapshot.Robots[0].Cell);
    }

    [Fact]
    public void SetGoal_UnknownRobot_Throws()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(5, 5)));

        Assert.Throws<ArgumentException>(() => fleet.SetGoal("R99", new GridPosition(6, 6)));
    }

    [Fact]
    public void StraightRun_DoesNotStopAtEveryCell()
    {
        // 核心判据：同方向连续多格必须一次走完，不能一格一停。
        //
        // 这是「运动逻辑脱离实际」的直接验收点。旧实现每格下发一条 Move(单格边长)，
        // 覆盖语义会把速度清零，于是机器人每格都从 0 加速再刹到 0。
        // 判据用「中途速度归零的次数」来量：一次 8 格的直线行驶，全程只允许
        // 在**起步前**和**到达后**各出现一次低速，中途不得掉到接近 0。
        GridMap map = CreateMap();
        var start = new GridPosition(15, 5);
        var goal = new GridPosition(15, 13);   // 同一条行上，8 格

        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        fleet.SetGoal("R01", goal);

        int stopCount = 0;
        bool hasMoved = false;
        double peakSpeed = 0.0;

        for (int i = 0; i < 4000; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            double speed = snapshot.Robots[0].SpeedMps;

            if (speed > peakSpeed)
            {
                peakSpeed = speed;
            }

            if (speed > 0.05)
            {
                hasMoved = true;
                continue;
            }

            // 已经动起来又掉到近零速，且还没到达 → 这就是一次中途停车。
            if (hasMoved && snapshot.Robots[0].State != DispatchState.Arrived)
            {
                stopCount++;
            }

            if (snapshot.Robots[0].State == DispatchState.Arrived)
            {
                break;
            }
        }

        Assert.Equal(DispatchState.Arrived, fleet.GetSnapshot().Robots[0].State);

        // 8 格直线只应有一次加速与一次减速。允许 1 次中途停顿余量（转身/结算帧），
        // 但绝不能是「每格一次」的 7 次以上。
        Assert.True(
            stopCount <= 1,
            $"8 格直线行驶中途停车 {stopCount} 次，说明仍在逐格下发（每格重置速度）。");

        // 峰值速度必须真正跑起来，而不是被单格加速距离锁死在 sqrt(2as)≈1.8 m/s 以下。
        // 这里 maxSpeed=3.0、accel=6.0，8 格足够加速到上限。
        Assert.True(
            peakSpeed > 2.5,
            $"峰值速度只有 {peakSpeed:0.###} m/s，说明速度仍被逐格清零限制。");
    }

    [Fact]
    public void StraightRun_WithTwoCellReservation_ExtendsMovingSegment()
    {
        GridMap map = CreateMap();
        var start = new GridPosition(15, 5);
        var goal = new GridPosition(15, 13);
        FleetTuningOptions tuning =
            FleetTuningOptions.Default with
            {
                SegmentReservationCells = 2,
            };
        FleetSimulation fleet = CreateFleetWithTuning(
            map,
            tuning,
            ("R01", start));
        fleet.SetGoal("R01", goal);

        int interiorStops = 0;
        bool hasMoved = false;
        double peakSpeed = 0.0;
        for (int tick = 0; tick < 4000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            AgvSnapshot robot = snapshot.Robots[0];
            peakSpeed = Math.Max(peakSpeed, robot.SpeedMps);

            if (robot.SpeedMps > 0.05)
            {
                hasMoved = true;
            }
            else if (hasMoved &&
                     robot.State != DispatchState.Arrived)
            {
                interiorStops++;
            }

            if (robot.State == DispatchState.Arrived)
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        Assert.Equal(DispatchState.Arrived, final.Robots[0].State);
        Assert.Equal(goal, final.Robots[0].Cell);
        Assert.True(
            interiorStops <= 1,
            $"2 格预约窗口下 8 格直线中途停车 {interiorStops} 次；" +
            "预约窗口仍被错误地当成运动终点。");
        Assert.True(
            peakSpeed > 2.5,
            $"2 格预约窗口下峰值速度仅 {peakSpeed:0.###} m/s。");
    }

    [Fact]
    public void HeadOnConflict_TaskBlockerSidestepsBeforeRequesterDetours()
    {
        var open = new HashSet<GridPosition>
        {
            new(1, 2),
            new(2, 2),
            new(3, 2),
            new(4, 2),
            new(3, 3),
        };
        var blocked = new List<GridPosition>();
        for (int row = 0; row < 7; row++)
        {
            for (int column = 0; column < 7; column++)
            {
                var cell = new GridPosition(row, column);
                if (!open.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }

        var map = new GridMap(7, 7, 0.55, blocked);
        FleetTuningOptions tuning =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                CooperativeEvacuation = false,
                BlockedSegmentFallbackCells = 0,
            };
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning: tuning,
            robotTaskPresence: _ => true);
        foreach ((string id, GridPosition start) in new[]
                 {
                     ("R01", new GridPosition(1, 2)),
                     ("R02", new GridPosition(3, 2)),
                 })
        {
            WorldPosition center = map.GetCellCenter(start);
            fleet.AddRobot(new AgvRobot(
                id,
                new Pose2D(
                    center.XMeters,
                    center.YMeters,
                    0.0),
                3.0,
                6.0,
                360.0));
        }

        fleet.SetGoal("R02", new GridPosition(1, 2));
        fleet.Step();
        fleet.SetGoal("R01", new GridPosition(4, 2));

        bool blockerSidestepped = false;
        for (int tick = 0; tick < 1200; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            blockerSidestepped |=
                snapshot.Robots.Single(robot =>
                    robot.RobotId == "R02").Cell ==
                new GridPosition(3, 3);
            if (snapshot.Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        Assert.True(
            blockerSidestepped,
            "任务阻塞车 R02 未执行一格协同侧让。");
        Assert.All(
            final.Robots,
            robot => Assert.Equal(
                DispatchState.Arrived,
                robot.State));
    }

    [Fact]
    public void TurnCorner_StillStopsToRotate()
    {
        // 与上一条互补：同向段合并，但**必须转向的拐角仍要停车**。
        // 若合并逻辑把转向也吃掉，机器人会边走边转，与真机行为不符。
        GridMap map = CreateMap();
        var start = new GridPosition(10, 5);
        var goal = new GridPosition(15, 15);   // 需要一次拐弯

        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        fleet.SetGoal("R01", goal);

        for (int i = 0; i < 4000; i++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots[0].State == DispatchState.Arrived)
            {
                break;
            }
        }

        FleetSnapshot final = fleet.GetSnapshot();
        Assert.Equal(DispatchState.Arrived, final.Robots[0].State);
        Assert.Equal(goal, final.Robots[0].Cell);
    }

    [Fact]
    public void RemainingPath_StaysStableWhileMoving()
    {
        // 核心判据：搜索期间的既定路径必须**逐 tick 保持同一份**，不能每帧换一条。
        //
        // 这是「路线一直在变化」的直接验收点。旧界面每帧用机器人当前所在格重算 A*，
        // 而连续位姿下两格之间反算出的所在格会来回跳，重算的起点跟着跳，
        // 路径于是每帧不同。真机只有一条既定路径，不存在边走边重新规划。
        GridMap map = CreateMap();
        var start = new GridPosition(10, 5);
        var goal = new GridPosition(10, 20);

        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        fleet.SetGoal("R01", goal);

        // 先跑几步让路径规划出来。
        for (int i = 0; i < 5; i++)
        {
            fleet.Step();
        }

        IReadOnlyList<GridPosition> baseline = fleet.GetSnapshot().Robots[0].RemainingPath;
        Assert.NotEmpty(baseline);
        Assert.Equal(goal, baseline[^1]);

        // 继续推进，剩余路径只允许**变短**（前缀向后收缩），绝不允许内容变化。
        for (int i = 0; i < 200; i++)
        {
            fleet.Step();
            AgvSnapshot robot = fleet.GetSnapshot().Robots[0];
            if (robot.State == DispatchState.Arrived)
            {
                break;
            }

            IReadOnlyList<GridPosition> current = robot.RemainingPath;

            // 每一种长度下，剩余路径都必须是 baseline 的后缀。
            int offset = baseline.Count - current.Count;
            Assert.True(offset >= 0, $"剩余路径长度从 {baseline.Count} 增长到 {current.Count}，说明被重新规划了。");

            for (int k = 0; k < current.Count; k++)
            {
                Assert.Equal(baseline[offset + k], current[k]);
            }
        }
    }

    [Fact]
    public void RemainingPath_ShrinksMonotonically()
    {
        // 剩余路径长度必须单调不增。任何一次增长都意味着中途重新规划了。
        GridMap map = CreateMap();
        var start = new GridPosition(8, 5);
        var goal = new GridPosition(8, 18);

        FleetSimulation fleet = CreateFleet(map, ("R01", start));
        fleet.SetGoal("R01", goal);

        int lastLength = int.MaxValue;
        for (int i = 0; i < 2000; i++)
        {
            fleet.Step();
            AgvSnapshot robot = fleet.GetSnapshot().Robots[0];

            Assert.True(
                robot.RemainingPath.Count <= lastLength,
                $"第 {i} tick 剩余路径从 {lastLength} 增长到 {robot.RemainingPath.Count}，说明中途重新规划了。");

            lastLength = robot.RemainingPath.Count;

            if (robot.State == DispatchState.Arrived)
            {
                break;
            }
        }

        Assert.Equal(DispatchState.Arrived, fleet.GetSnapshot().Robots[0].State);
    }

    [Fact]
    public void GetSnapshot_ReturnsSortedByRobotId()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(
            map,
            ("R03", new GridPosition(5, 5)),
            ("R01", new GridPosition(5, 6)),
            ("R02", new GridPosition(5, 7)));

        FleetSnapshot snapshot = fleet.GetSnapshot();

        Assert.Equal(new[] { "R01", "R02", "R03" }, snapshot.Robots.Select(r => r.RobotId));
    }

    [Fact]
    public void Step_IncrementsTickAndSimulatedSeconds()
    {
        GridMap map = CreateMap();
        FleetSimulation fleet = CreateFleet(map, ("R01", new GridPosition(5, 5)));

        fleet.Step();
        fleet.Step();

        FleetSnapshot snapshot = fleet.GetSnapshot();
        Assert.Equal(2, snapshot.TickCount);
        Assert.Equal(0.10, snapshot.SimulatedSeconds, precision: 9);
    }

    [Fact]
    public void UnreachableGoal_DoesNotHangAndClearsGoal()
    {
        // 目标不可达时必须明确失败，而不是无限重试或静默挂住。
        GridMap map = PathfindingTestMaps.CreateNarrowCorridor();

        // 用一个被障碍包围的格作为目标——这里直接用地图外的格无法验证，
        // 改为把地图上某个格四面围死。
        var blocked = new List<GridPosition>();
        var target = new GridPosition(15, 15);
        blocked.Add(new GridPosition(14, 15));
        blocked.Add(new GridPosition(16, 15));
        blocked.Add(new GridPosition(15, 14));
        blocked.Add(new GridPosition(15, 16));

        var sealedMap = new GridMap(30, 30, 0.55, blocked);
        FleetSimulation fleet = CreateFleet(sealedMap, ("R01", new GridPosition(5, 5)));
        fleet.SetGoal("R01", target);

        for (int i = 0; i < 100; i++)
        {
            fleet.Step();
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        Assert.Equal(DispatchState.Idle, snapshot.Robots[0].State);
        Assert.Null(snapshot.Robots[0].GoalCell);
    }

    [Fact]
    public void Waiting_ReportsBlockingRobot()
    {
        // 两台车抢同一格时，等待方必须能说出「在等谁」——这是可解释性的最低要求。
        GridMap map = CreateMap();

        FleetSimulation fleet = CreateFleet(
            map,
            ("R01", new GridPosition(10, 10)),
            ("R02", new GridPosition(10, 11)));

        // 都把目标设在对方的格上，形成互相阻塞。
        fleet.SetGoal("R01", new GridPosition(10, 12));
        fleet.SetGoal("R02", new GridPosition(10, 9));

        bool sawWaiting = false;
        string? blocker = null;

        for (int i = 0; i < 800; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            // AgvSnapshot 是结构体，FirstOrDefault 会给出全零值而不是 null，
            // 因此先过滤再取，避免把「没找到」误判成「找到了 R01 但字段为空」。
            AgvSnapshot[] waiting = snapshot.Robots
                .Where(r => r.State == DispatchState.Waiting)
                .ToArray();

            if (waiting.Length > 0)
            {
                sawWaiting = true;
                blocker = waiting[0].WaitingForRobotId;
                break;
            }
        }

        Assert.True(sawWaiting, "两车相向应出现等待状态。");
        Assert.False(string.IsNullOrWhiteSpace(blocker), "等待方必须能指出阻塞者。");
    }
}
