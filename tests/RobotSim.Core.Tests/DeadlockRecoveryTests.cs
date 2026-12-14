using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Tests;

/// <summary>
/// 死锁自动恢复测试。
/// </summary>
/// <remarks>
/// <para>
/// 场景不是「假想一个环」：三条约一格宽的走廊互锁，两台车各自先拿到**互不重叠**的第一段，
/// 转弯后都需要对方持有的格，于是 <see cref="TrafficController.FindDeadlockCycle"/>
/// 必须真的报出 <c>[R01,R02]</c>。前置断言就是这条环——环没出现，后续判据毫无意义。
/// </para>
/// <para>
/// 实测记录（便于复核）：t=26 R01 先进入 Waiting，t=29 检出 <c>[R01,R02]</c>，
/// t=51 前恢复完成（退让 1 次），t=101 两台车全部 Arrived。
/// </para>
/// </remarks>
public class DeadlockRecoveryTests
{
    /// <summary>
    /// 三条走廊互锁的夹具：行 4 的列 2–4、列 4 的行 3–6、行 5 的列 4–6。
    /// </summary>
    private static GridMap CreateInterlockingMap()
    {
        var open = new HashSet<GridPosition>();

        for (int column = 2; column <= 4; column++)
        {
            open.Add(new GridPosition(4, column));
        }

        for (int row = 3; row <= 6; row++)
        {
            open.Add(new GridPosition(row, 4));
        }

        for (int column = 4; column <= 6; column++)
        {
            open.Add(new GridPosition(5, column));
        }

        var blocked = new List<GridPosition>();
        for (int row = 0; row < 11; row++)
        {
            for (int column = 0; column < 11; column++)
            {
                if (!open.Contains(new GridPosition(row, column)))
                {
                    blocked.Add(new GridPosition(row, column));
                }
            }
        }

        return new GridMap(11, 11, 0.55, blocked);
    }

    private static AgvRobot CreateRobot(GridMap map, string id, GridPosition start)
    {
        WorldPosition center = map.GetCellCenter(start);
        return new AgvRobot(id, new Pose2D(center.XMeters, center.YMeters, 0.0), 3.0, 6.0, 360.0);
    }

    private static FleetSimulation CreateDeadlockFleet(
        DeadlockVictimRule rule = DeadlockVictimRule.LongestWaiting,
        int? seed = null,
        IDeadlockVictimPolicy? victimPolicy = null,
        FleetTuningOptions? tuning = null)
    {
        GridMap map = CreateInterlockingMap();

        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            deadlockVictimPolicy: victimPolicy,
            tuning: tuning);
        fleet.VictimRule = rule;
        fleet.VictimRandom = seed is { } value ? new Random(value) : null;

        fleet.AddRobot(CreateRobot(map, "R01", new GridPosition(4, 2)));
        fleet.AddRobot(CreateRobot(map, "R02", new GridPosition(5, 6)));

        return fleet;
    }

    private static void SetDeadlockGoals(FleetSimulation fleet)
    {
        fleet.SetGoal("R01", new GridPosition(6, 4));
        fleet.SetGoal("R02", new GridPosition(3, 4));
    }

    /// <summary>
    /// 跑死锁场景，返回检出的环、是否全部到达、消耗 tick、以及进入失败态的车。
    /// </summary>
    private static (List<IReadOnlyList<string>> Cycles, bool AllArrived, int Ticks, IReadOnlyList<string> Stuck)
        RunDeadlockScenario(FleetSimulation fleet, int maxTicks)
    {
        var cycles = new List<IReadOnlyList<string>>();

        for (int i = 0; i < maxTicks; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            if (snapshot.DeadlockCycle.Count > 0)
            {
                cycles.Add(snapshot.DeadlockCycle);
            }

            bool allArrived = snapshot.Robots.All(r => r.State == DispatchState.Arrived);
            if (allArrived || snapshot.StuckRobotIds.Count > 0)
            {
                return (cycles, allArrived, i + 1, snapshot.StuckRobotIds);
            }
        }

        FleetSnapshot last = fleet.GetSnapshot();
        return (
            cycles,
            last.Robots.All(r => r.State == DispatchState.Arrived),
            maxTicks,
            last.StuckRobotIds);
    }

    [Fact]
    public void InterlockingCorridors_ProducesRealDeadlockCycleBeforeRecovery()
    {
        // 前置判据：环必须由引擎自己检出来，且必须同时包含两台车。
        // 这条不成立，后面所有「恢复成功」都是在验证一个不存在的场景。
        FleetSimulation fleet = CreateDeadlockFleet();
        SetDeadlockGoals(fleet);

        (List<IReadOnlyList<string>> cycles, bool _, int _, IReadOnlyList<string> _) =
            RunDeadlockScenario(fleet, 400);

        Assert.NotEmpty(cycles);

        bool sawTwoRobotCycle = cycles.Any(c =>
            c.Count == 2 &&
            c.Contains("R01", StringComparer.Ordinal) &&
            c.Contains("R02", StringComparer.Ordinal));

        Assert.True(
            sawTwoRobotCycle,
            $"未检出同时包含 R01 与 R02 的等待环，实际观测：{DescribeCycles(cycles)}。"
            + "死锁恢复若没有真实环做前提，测试就不成立。");
    }

    [Fact]
    public void QuickBlockerReleaseWindow_DelaysRetreatSelection()
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                RetreatCooldownTicks = 1000,
                PostRetreatBarrierTicks = 0,
            };
        FleetSimulation fleet = CreateDeadlockFleet(tuning: tuning);
        SetDeadlockGoals(fleet);

        int cycleTick = -1;
        for (int tick = 0; tick < 200; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().DeadlockCycle.Count > 0)
            {
                cycleTick = tick;
                break;
            }
        }

        Assert.True(cycleTick >= 0, "固定互锁场景未形成等待环。");
        for (int tick = 0; tick < 40; tick++)
        {
            fleet.Step();
            Assert.DoesNotContain(
                fleet.GetSnapshot().Robots,
                robot => robot.State == DispatchState.Recovering);
        }
    }

    [Fact]
    public void InjectedVictimPolicy_ReceivesRealDeadlockCandidates()
    {
        var policy = new RecordingVictimPolicy();
        FleetSimulation fleet = CreateDeadlockFleet(victimPolicy: policy);
        SetDeadlockGoals(fleet);

        RunDeadlockScenario(fleet, maxTicks: 400);

        Assert.Same(policy, fleet.DeadlockVictimPolicy);
        Assert.NotNull(policy.LastRequest);
        Assert.Contains(
            policy.LastRequest!.Value.Candidates,
            candidate => candidate.RobotId == "R01");
    }

    [Fact]
    public void PostRetreatBarrier_IsObservedAndClearsDuringRecovery()
    {
        FleetTuningOptions tuning =
            FleetTuningOptions.EfficiencyFirst with
            {
                RetreatCooldownTicks = 0,
                PostRetreatBarrierTicks = 300,
                AvoidDeadlockReentry = true,
            };
        FleetSimulation fleet = CreateDeadlockFleet(tuning: tuning);
        SetDeadlockGoals(fleet);

        bool observedBarrier = false;
        bool observedClear = false;
        for (int tick = 0; tick < 1000; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();
            foreach (AgvSnapshot robot in snapshot.Robots)
            {
                if (fleet.TryGetPostRetreatBarrier(
                        robot.RobotId,
                        out PostRetreatBarrier _))
                {
                    observedBarrier = true;
                    Assert.Equal(
                        DispatchState.Recovering,
                        robot.State);
                }
                else if (observedBarrier)
                {
                    observedClear = true;
                }
            }

            if (observedClear &&
                snapshot.Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        Assert.True(
            fleet.PostRetreatBarrierStartCount > 0,
            "退让后屏障从未建立。");
        Assert.True(observedBarrier, "未观察到退让后屏障。");
        Assert.True(observedClear, "屏障未在阻塞关系解除后清除。");
        Assert.All(
            fleet.GetSnapshot().Robots,
            robot => Assert.Equal(DispatchState.Arrived, robot.State));
    }

    [Fact]
    public void InterlockingCorridors_AfterRecovery_AllRobotsArrive()
    {
        FleetSimulation fleet = CreateDeadlockFleet();
        SetDeadlockGoals(fleet);

        (List<IReadOnlyList<string>> cycles, bool allArrived, int ticks, IReadOnlyList<string> stuck) =
            RunDeadlockScenario(fleet, 800);

        Assert.NotEmpty(cycles);
        Assert.True(
            allArrived,
            $"死锁恢复后未全部到达目标（耗时 {ticks} tick，失败态 {DescribeIds(stuck)}）。"
            + $"检出的环：{DescribeCycles(cycles)}");
        Assert.Empty(stuck);
        Assert.True(
            fleet.DeadlockRecoveryCount > 0,
            "全程没有执行过任何退让动作，恢复路径未被覆盖。");
        DeadlockRecoveryEpisodeMetrics episodes =
            fleet.GetRuntimeMetrics().DeadlockRecoveryEpisodes;
        Assert.True(
            episodes.StartedCount > 0,
            "未记录死锁恢复 episode 起点。");
        Assert.True(
            episodes.CompletedCount > 0,
            "未记录已完成恢复 episode。");
        Assert.NotNull(episodes.DurationP50Ticks);
        Assert.NotNull(episodes.DurationP95Ticks);
        Assert.True(
            episodes.DurationP50Ticks!.Value <=
            episodes.DurationP95Ticks!.Value);
    }

    [Fact]
    public void RealDeadlock_ExecutingAfterRetreat_DoesNotResetAttempts()
    {
        FleetSimulation fleet = CreateDeadlockFleet();
        SetDeadlockGoals(fleet);

        string? recoveringRobotId = null;
        int attemptsDuringRecovery = 0;
        bool observedExecutingAfterRetreat = false;

        for (int tick = 0; tick < 800; tick++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            if (recoveringRobotId is null)
            {
                AgvSnapshot? recovering = snapshot.Robots.FirstOrDefault(
                    robot =>
                        robot.State == DispatchState.Recovering &&
                        robot.RecoveryAttempts > 0);
                if (recovering is { } victim)
                {
                    recoveringRobotId = victim.RobotId;
                    attemptsDuringRecovery = victim.RecoveryAttempts;
                }

                continue;
            }

            AgvSnapshot tracked = snapshot.Robots.Single(
                robot => robot.RobotId == recoveringRobotId);
            if (tracked.State == DispatchState.Executing)
            {
                Assert.True(
                    tracked.RecoveryAttempts >= attemptsDuringRecovery,
                    $"{tracked.RobotId} 退让后开始执行时 RecoveryAttempts " +
                    $"从 {attemptsDuringRecovery} 降到 {tracked.RecoveryAttempts}；" +
                    "同一路径游标上的执行动作不应清除无进展尝试。");
                observedExecutingAfterRetreat = true;
                break;
            }
        }

        Assert.True(
            observedExecutingAfterRetreat,
            "真实互锁场景未观察到退让后重新进入 Executing 的判据时机。");
    }

    [Fact]
    public void InterlockingCorridors_Recovery_NeverTeleports()
    {
        // 位移必须符合运动学：每一 tick 的位移不得超过「最大速度 × 步长」。
        // 这条专门抓「直接瞬移到安全格」的实现——它会立刻让本断言 FAIL。
        const double maxSpeedMps = 3.0;
        const double stepSeconds = 0.05;
        double maxStep = maxSpeedMps * stepSeconds * 1.05; // 5% 容差吸收浮点误差。

        FleetSimulation fleet = CreateDeadlockFleet();
        SetDeadlockGoals(fleet);

        var previous = new Dictionary<string, Pose2D>(StringComparer.Ordinal);
        foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
        {
            previous[robot.RobotId] = robot.Pose;
        }

        double worst = 0.0;

        for (int i = 0; i < 600; i++)
        {
            fleet.Step();

            foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
            {
                Pose2D before = previous[robot.RobotId];
                double moved = Math.Sqrt(
                    Math.Pow(robot.Pose.XMeters - before.XMeters, 2) +
                    Math.Pow(robot.Pose.YMeters - before.YMeters, 2));

                worst = Math.Max(worst, moved);

                Assert.True(
                    moved <= maxStep,
                    $"tick {robot.RobotId} 单步位移 {moved:F4} m 超过运动学上限 {maxStep:F4} m，"
                    + "说明恢复动作走了瞬移而不是真实位移。");

                previous[robot.RobotId] = robot.Pose;
            }
        }

        Assert.True(worst > 0.0, "全程没有发生任何位移，场景无效。");
    }

    [Fact]
    public void InterlockingCorridors_Recovery_RetreatProducesRealDisplacement()
    {
        // 直接判据：退让动作必须真实产生位移。
        // 「调度层认定已退到位、物理位置没动」这类实现会让本断言 FAIL——
        // 上面那条单步位移上限只能抓「跳太远」，抓不到「压根没动」。
        FleetSimulation fleet = CreateDeadlockFleet();
        SetDeadlockGoals(fleet);

        var previous = new Dictionary<string, Pose2D>(StringComparer.Ordinal);
        foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
        {
            previous[robot.RobotId] = robot.Pose;
        }

        double retreatDisplacement = 0.0;

        for (int i = 0; i < 800; i++)
        {
            fleet.Step();

            foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
            {
                Pose2D before = previous[robot.RobotId];
                double moved = Math.Sqrt(
                    Math.Pow(robot.Pose.XMeters - before.XMeters, 2) +
                    Math.Pow(robot.Pose.YMeters - before.YMeters, 2));

                if (robot.State == DispatchState.Recovering)
                {
                    retreatDisplacement += moved;
                }

                previous[robot.RobotId] = robot.Pose;
            }
        }

        Assert.True(
            retreatDisplacement > 0.1,
            $"退让期间累计位移仅 {retreatDisplacement:F4} m，"
            + "说明退让没有真实移动机器人（疑似直接改位姿或只改调度标志）。");
    }

    [Fact]
    public void InterlockingCorridors_Recovery_HoldsAtMostTwoCellsWhileRetreating()
    {
        // 释放与退让的顺序：退让期间只允许持有「脚下 + 下一小步」两格；
        // 退让**完成的那一刻**则必须只剩脚下这一格。
        // 若先位移后释放，完成后它仍持有前方整段，阻塞方拿不到资源，环解不开。
        //
        // **判据锚在「上一 tick 还在 Recovering」而不是 RecoveryAttempts > 0**：
        // 后者会一直为正直到车重新跑起来，于是「退让刚完成 → 下一 tick 立即
        // 申请下一段预约」这个正常时序会被误判成「退让结束仍持有整段」。
        FleetSimulation fleet = CreateDeadlockFleet();
        SetDeadlockGoals(fleet);

        bool observedRetreating = false;
        bool observedCompleted = false;
        var wasRecovering = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < 800; i++)
        {
            fleet.Step();
            FleetSnapshot snapshot = fleet.GetSnapshot();

            foreach (AgvSnapshot robot in snapshot.Robots)
            {
                IReadOnlyList<GridPosition> held = fleet.Traffic.GetHeldCells(robot.RobotId);
                if (held.Count == 0)
                {
                    continue;
                }

                if (robot.State == DispatchState.Recovering)
                {
                    Assert.True(
                        held.Count <= 2,
                        $"退让期间 {robot.RobotId} 持有 {held.Count} 格"
                        + $"（{string.Join(" ", held)}），超出「脚下 + 下一小步」。");

                    observedRetreating = true;
                    wasRecovering.Add(robot.RobotId);
                    continue;
                }

                // 退让刚结束的那一 tick：此时必须只剩脚下这一格。
                if (wasRecovering.Remove(robot.RobotId) &&
                    robot.State != DispatchState.DeadlockRecoveryFailed)
                {
                    Assert.True(
                        held.Count == 1,
                        $"退让结束后 {robot.RobotId} 仍持有 {held.Count} 格"
                        + $"（{string.Join(" ", held)}），"
                        + "说明前方整段没有在退让完成时释放，阻塞方拿不到资源。");

                    observedCompleted = true;
                }
            }

            if (snapshot.Robots.All(r => r.State == DispatchState.Arrived))
            {
                break;
            }
        }

        Assert.True(observedRetreating, "全程未观察到退让过程，判据未被覆盖。");
        Assert.True(observedCompleted, "全程未观察到退让完成后的状态，判据未被覆盖。");
    }

    [Fact]
    public void SameSeed_DeadlockScenario_ProducesIdenticalTrajectories()
    {
        // 可复现性：同种子跑两次，逐 tick 位姿必须完全一致。
        List<(string Id, double X, double Y, DispatchState State)> first = RunTrajectory(seed: 20240607);
        List<(string Id, double X, double Y, DispatchState State)> second = RunTrajectory(seed: 20240607);

        Assert.Equal(first.Count, second.Count);

        for (int i = 0; i < first.Count; i++)
        {
            Assert.Equal(first[i].Id, second[i].Id);
            Assert.Equal(first[i].X, second[i].X, precision: 12);
            Assert.Equal(first[i].Y, second[i].Y, precision: 12);
            Assert.Equal(first[i].State, second[i].State);
        }
    }

    [Fact]
    public void StationaryIdleBlocker_IsEvacuatedBeforeWatchdogFailure()
    {
        var open = new HashSet<GridPosition>
        {
            new(2, 1),
            new(2, 2),
            new(2, 3),
            new(2, 4),
            new(3, 2),
        };
        var blocked = new List<GridPosition>();
        for (int row = 0; row < 6; row++)
        {
            for (int column = 0; column < 6; column++)
            {
                var cell = new GridPosition(row, column);
                if (!open.Contains(cell))
                {
                    blocked.Add(cell);
                }
            }
        }

        var map = new GridMap(6, 6, 0.55, blocked);
        var fleet = new FleetSimulation(
            map,
            new IntersectionMap(map),
            stepSeconds: 0.05,
            tuning: FleetTuningOptions.Default with
            {
                CooperativeEvacuation = true,
            });
        fleet.AddRobot(CreateRobot(map, "R01", new GridPosition(2, 2)));
        fleet.AddRobot(CreateRobot(map, "R02", new GridPosition(2, 1)));
        fleet.SetGoal("R02", new GridPosition(2, 4));

        for (int tick = 0; tick < 2000; tick++)
        {
            fleet.Step();
            if (fleet.GetSnapshot().Robots.All(robot =>
                    robot.State == DispatchState.Arrived))
            {
                break;
            }
        }

        FleetSnapshot snapshot = fleet.GetSnapshot();
        AgvSnapshot blocker = snapshot.Robots.Single(
            robot => robot.RobotId == "R01");
        AgvSnapshot waiting = snapshot.Robots.Single(
            robot => robot.RobotId == "R02");
        Assert.NotEqual(new GridPosition(2, 2), blocker.Cell);
        Assert.Equal(DispatchState.Arrived, waiting.State);
        Assert.Equal(new GridPosition(2, 4), waiting.Cell);
        Assert.DoesNotContain(
            snapshot.Robots,
            robot => robot.State ==
                DispatchState.DeadlockRecoveryFailed);
    }

    [Fact]
    public void UnresolvableDeadlock_NoSafeCell_EntersObservableFailedState()
    {
        // 不可解场景：四格 Z 形死角，两台车的路径互为逆行，
        // 各自唯一的退路都落在对方的必经路径上 → 谁都退不成。
        // 恢复必须判无解并明确报失败，而不是静默卡在 Waiting 里。
        GridMap map = CreateTrapMap();

        var fleet = new FleetSimulation(map, new IntersectionMap(map), stepSeconds: 0.05);
        fleet.AddRobot(CreateRobot(map, "R01", new GridPosition(5, 4)));
        fleet.AddRobot(CreateRobot(map, "R02", new GridPosition(3, 5)));

        fleet.SetGoal("R01", new GridPosition(3, 5));
        fleet.SetGoal("R02", new GridPosition(5, 4));

        (List<IReadOnlyList<string>> cycles, bool allArrived, int ticks, IReadOnlyList<string> stuck) =
            RunDeadlockScenario(fleet, 4000);

        Assert.NotEmpty(cycles);
        Assert.False(allArrived, "死角互穿竟然全部到达，场景未造出不可解冲突。");
        Assert.NotEmpty(stuck);
        Assert.True(ticks > 0, "应在有限 tick 内给出可观测失败态，而不是无限等待。");

        // 失败态必须在快照里可见，且该车确实停机。
        FleetSnapshot snapshot = fleet.GetSnapshot();
        foreach (string id in stuck)
        {
            AgvSnapshot failed = snapshot.Robots.Single(r => r.RobotId == id);
            Assert.Equal(DispatchState.DeadlockRecoveryFailed, failed.State);
            Assert.Equal(0.0, failed.SpeedMps, precision: 9);
        }
    }

    /// <summary>
    /// 四格 Z 形死角：(5,4)-(4,4)-(4,5)-(3,5)，其余全为障碍。
    /// </summary>
    /// <remarks>
    /// 两台车路径互为逆行，且每台车唯一的退路都在对方剩余路径上，
    /// 因此环一旦形成就无解——这正是失败兜底要覆盖的情形。
    /// </remarks>
    private static GridMap CreateTrapMap()
    {
        var open = new HashSet<GridPosition>
        {
            new(5, 4), new(4, 4), new(4, 5), new(3, 5),
        };

        var blocked = new List<GridPosition>();
        for (int row = 0; row < 11; row++)
        {
            for (int column = 0; column < 11; column++)
            {
                if (!open.Contains(new GridPosition(row, column)))
                {
                    blocked.Add(new GridPosition(row, column));
                }
            }
        }

        return new GridMap(11, 11, 0.55, blocked);
    }

    private static List<(string Id, double X, double Y, DispatchState State)> RunTrajectory(int seed)
    {
        FleetSimulation fleet = CreateDeadlockFleet(DeadlockVictimRule.Random, seed);
        SetDeadlockGoals(fleet);

        var trace = new List<(string, double, double, DispatchState)>();

        for (int i = 0; i < 300; i++)
        {
            fleet.Step();

            foreach (AgvSnapshot robot in fleet.GetSnapshot().Robots)
            {
                trace.Add((robot.RobotId, robot.Pose.XMeters, robot.Pose.YMeters, robot.State));
            }
        }

        return trace;
    }

    private static string DescribeCycles(IReadOnlyList<IReadOnlyList<string>> cycles)
    {
        if (cycles.Count == 0)
        {
            return "（全程无环）";
        }

        return string.Join(
            " | ",
            cycles.Take(5).Select(c => $"[{string.Join(",", c)}]"));
    }

    private static string DescribeIds(IReadOnlyList<string> ids) =>
        ids.Count == 0 ? "（无）" : string.Join(",", ids);

    private sealed class RecordingVictimPolicy : IDeadlockVictimPolicy
    {
        public DeadlockVictimSelectionRequest? LastRequest { get; private set; }

        public RecoveryCandidate? SelectVictim(
            DeadlockVictimSelectionRequest request)
        {
            LastRequest = request;
            return DeadlockRecoveryPolicy.SelectVictim(
                request.Candidates,
                request.Rule,
                request.Random);
        }
    }
}
