using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Metrics;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

public sealed class JointTrafficPlanningExperimentTests(
    ITestOutputHelper output)
{
    private const int RobotCount = 30;
    private const int TickLimit = 6_000;
    private static readonly int[] Seeds = [20261209, 20261210, 20261211];

    [Fact]
    public void ThirtyRobots_CompareBackpressureAndJointPrefixPlanning()
    {
        Candidate[] candidates =
        [
            new("current", null, null),
            new(
                "backpressure-30",
                null,
                30),
            new(
                "joint-prefix",
                () => new JointRouteSelectionTrafficScheduler(),
                null),
            new(
                "joint-prefix-backpressure-30",
                () => new JointRouteSelectionTrafficScheduler(),
                30),
        ];

        var records = new List<RunRecord>();
        foreach (int seed in Seeds)
        {
            foreach (Candidate candidate in candidates)
            {
                RunRecord record = Run(seed, candidate);
                records.Add(record);
                output.WriteLine(
                    $"EXP-0056,{seed},{candidate.Name}," +
                    $"completed={record.Completed}," +
                    $"failed={record.Failed}," +
                    $"throughput={record.ThroughputPerMinute:0.###}," +
                    $"cycleP95={record.CycleP95Seconds:0.###}," +
                    $"averageCycle={record.AverageCycleSeconds:0.###}," +
                    $"waiting={record.WaitingRobotTicks}," +
                    $"deadlockRecovery={record.DeadlockRecoveryCount}," +
                    $"violations={record.InvariantViolations}");
            }
        }

        Assert.All(
            records,
            record => Assert.Equal(0, record.InvariantViolations));
        Assert.All(
            records,
            record => Assert.True(
                record.Completed > 0,
                $"{record.Candidate} seed {record.Seed} 未完成任务。"));

        string resultPath = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-results.csv");
        File.WriteAllLines(
            resultPath,
            records.Select(record =>
                $"{record.Seed},{record.Candidate},{record.Completed}," +
                $"{record.Failed},{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.AverageCycleSeconds:0.###}," +
                $"{record.WaitingRobotTicks},{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}"));
        output.WriteLine($"EXP-0056-RESULT-PATH,{resultPath}");

        foreach (Candidate candidate in candidates.Skip(1))
        {
            output.WriteLine(
                $"EXP-0056-SUMMARY,{candidate.Name}," +
                $"completed={records.Where(record => record.Candidate == candidate.Name).Sum(record => record.Completed)}," +
                $"waiting={records.Where(record => record.Candidate == candidate.Name).Sum(record => record.WaitingRobotTicks)}," +
                $"deadlockRecovery={records.Where(record => record.Candidate == candidate.Name).Sum(record => record.DeadlockRecoveryCount)}," +
                $"averageCycleP95={Average(records.Where(record => record.Candidate == candidate.Name).Select(record => record.CycleP95Seconds)):0.###}");
        }
    }

    [Fact]
    public void DiagnoseJointPrefixFailureCodes()
    {
        const int seed = 20261209;
        var scheduler = new DiagnosticJointScheduler();
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                trafficScheduler: scheduler);
        var supervisor = new InvariantSupervisor();
        int violations = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            violations += supervisor.Check(
                scenario.Fleet.GetSnapshot()).Count;
        }

        Dictionary<string, int> failureCodes =
            scenario.Dispatcher.Tasks
                .Where(task => task.State == TaskState.Failed)
                .GroupBy(
                    task => task.LastFailureCode ?? "<null>",
                    StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Count(),
                    StringComparer.Ordinal);
        Dictionary<TaskState, int> taskStates =
            scenario.Dispatcher.Tasks
                .GroupBy(task => task.State)
                .ToDictionary(group => group.Key, group => group.Count());
        Dictionary<DispatchState, int> robotStates =
            scenario.Fleet.GetSnapshot().Robots
                .GroupBy(robot => robot.State)
                .ToDictionary(group => group.Key, group => group.Count());

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-joint-prefix-diagnostic.txt");
        File.WriteAllLines(
            path,
            new[]
            {
                $"violations={violations}",
                "failureCodes=" + string.Join(
                    ";",
                    failureCodes.OrderBy(pair => pair.Key)
                        .Select(pair => $"{pair.Key}:{pair.Value}")),
                "taskStates=" + string.Join(
                    ";",
                    taskStates.OrderBy(pair => pair.Key)
                        .Select(pair => $"{pair.Key}:{pair.Value}")),
                "robotStates=" + string.Join(
                    ";",
                    robotStates.OrderBy(pair => pair.Key)
                        .Select(pair => $"{pair.Key}:{pair.Value}")),
                "schedulerReasons=" + string.Join(
                    ";",
                    scheduler.ReasonCounts.OrderBy(pair => pair.Key)
                        .Select(pair => $"{pair.Key}:{pair.Value}")),
                $"planningMetrics=path:{scenario.RuntimeMetrics.PathPlanningCount}," +
                $"trafficAware:{scenario.RuntimeMetrics.TrafficAwarePlanningCount}," +
                $"trafficFallback:{scenario.RuntimeMetrics.TrafficAwarePlanningFallbackCount}," +
                $"routeCandidates:{scenario.RuntimeMetrics.TrafficRouteCandidatePlanningCount}," +
                $"routeAllocated:{scenario.RuntimeMetrics.TrafficRouteAllocatedCount}",
            });
        output.WriteLine($"EXP-0056-DIAGNOSTIC,{path}");
        Assert.Equal(0, violations);
        Assert.NotEmpty(failureCodes);
    }

    [Fact]
    public void ScanThirtyRobotOpenTaskCaps()
    {
        int[] caps = [8, 12, 16, 20, 24, 30, 40, 60];
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            RunRecord record = Run(
                20261209,
                new Candidate($"open-cap-{cap}", null, cap));
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-open-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithCorridorAdmission()
    {
        int[] caps = [8, 12, 16, 20, 24];
        GridPosition[] leftLane = Enumerable.Range(2, 27)
            .Select(row => new GridPosition(row, 3))
            .ToArray();
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"corridor-cap-{cap}",
                () => new CorridorAdmissionTrafficScheduler(
                    leftLane,
                    maxVehiclesInside: 4),
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-corridor-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-CORRIDOR-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithPerLaneAdmission()
    {
        int[] caps = [8, 12, 16, 20];
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"per-lane-cap-{cap}",
                () => CreatePerLaneScheduler(),
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-per-lane-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-PER-LANE-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithDirectionalBand()
    {
        int[] caps = [8, 12, 16, 20, 24];
        GridPosition[] band = Enumerable.Range(2, 27)
            .SelectMany(row => Enumerable.Range(2, 4)
                .Select(column => new GridPosition(row, column)))
            .ToArray();
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"directional-band-cap-{cap}",
                () => new DirectionalBandTrafficScheduler(
                    band,
                    maxVehiclesInside: 12),
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-directional-band-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-DIRECTIONAL-BAND-CAP-SCAN,{path}");
    }

    [Fact]
    public void DiagnoseDeadlockHotspotsAtCap24()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed: 20261209),
                maxOpenTasks: 24);
        var cycleCells = new Dictionary<GridPosition, int>();
        var cycleCounts = new Dictionary<string, int>(
            StringComparer.Ordinal);
        string? previousCycle = null;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            string cycle = string.Join(
                ",",
                snapshot.DeadlockCycle.Order(StringComparer.Ordinal));
            if (cycle.Length == 0 || cycle == previousCycle)
            {
                continue;
            }

            previousCycle = cycle;
            cycleCounts[cycle] =
                cycleCounts.GetValueOrDefault(cycle) + 1;
            foreach (string robotId in snapshot.DeadlockCycle)
            {
                AgvSnapshot? robot = snapshot.Robots.FirstOrDefault(item =>
                    item.RobotId == robotId);
                if (robot is { } found &&
                    found.ValidCell is { } cell)
                {
                    cycleCells[cell] =
                        cycleCells.GetValueOrDefault(cell) + 1;
                }
            }
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-deadlock-hotspots.txt");
        File.WriteAllLines(
            path,
            cycleCells.OrderByDescending(pair => pair.Value)
                .ThenBy(pair => pair.Key.Row)
                .ThenBy(pair => pair.Key.Column)
                .Select(pair =>
                    $"cell=({pair.Key.Row},{pair.Key.Column}),count={pair.Value}")
                .Concat(cycleCounts.OrderByDescending(pair => pair.Value)
                    .Select(pair => $"cycle={pair.Key},count={pair.Value}")));
        output.WriteLine($"EXP-0056-DEADLOCK-HOTSPOTS,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithHorizontalBandAdmission()
    {
        int[] caps = [8, 12, 16, 20, 24];
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"horizontal-band-cap-{cap}",
                CreateHorizontalBandScheduler,
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-horizontal-band-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-HORIZONTAL-BAND-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithCriticalZones()
    {
        int[] caps = [8, 12, 16, 20, 24];
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"critical-zone-cap-{cap}",
                CreateCriticalZoneScheduler,
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-critical-zone-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-CRITICAL-ZONE-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithGlobalHotspotMutex()
    {
        int[] caps = [4, 8, 12, 16, 20, 24];
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        TrafficCriticalZone[] sourceZones =
            CreateCriticalZones().ToArray();
        GridPosition[] union = sourceZones
            .SelectMany(zone => zone.Cells)
            .Distinct()
            .ToArray();
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"global-hotspot-cap-{cap}",
                () => new CriticalZoneTrafficScheduler(
                    new[]
                    {
                        new TrafficCriticalZone(
                            "all-hotspots",
                            union),
                    }),
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-global-hotspot-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-GLOBAL-HOTSPOT-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithIntersectionNeighborhoodZones()
    {
        int[] caps = [8, 12, 16, 20, 24];
        ShowcaseVenue venue = ShowcaseVenue.Default;
        var intersections = new IntersectionMap(venue.Map).Intersections;
        TrafficCriticalZone[] zones = intersections
            .Select((cell, index) =>
                new TrafficCriticalZone(
                    $"intersection-{index}-{cell.Row}-{cell.Column}",
                    Neighborhood(venue.Map, cell)))
            .ToArray();
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"intersection-zone-cap-{cap}",
                () => new CriticalZoneTrafficScheduler(zones),
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-intersection-zone-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-INTERSECTION-ZONE-CAP-SCAN,{path}");
    }

    [Fact]
    public void ScanThirtyRobotCapsWithDisjointBatches()
    {
        int[] caps = [8, 12, 16, 20, 24];
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks,deadlock_recovery_episodes",
        };
        foreach (int cap in caps)
        {
            Candidate candidate = new(
                $"disjoint-batch-cap-{cap}",
                () => new DisjointBatchTrafficScheduler(),
                cap);
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-disjoint-batch-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-DISJOINT-BATCH-CAP-SCAN,{path}");
    }

    [Fact]
    public void SmokeThirtyRobotExclusivePathPlanning()
    {
        RunRecord record = Run(
            20261209,
            new Candidate(
                "exclusive-path",
                () => new ExclusivePathTrafficScheduler(),
                null));
        output.WriteLine(
            $"EXP-0056-EXCLUSIVE-PATH," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
        Assert.True(record.Completed > 0);
    }

    [Fact]
    public void DiagnoseExclusivePathDeadlocks()
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed: 20261209),
                trafficScheduler:
                    new ExclusivePathTrafficScheduler());
        var cycles = new List<string>();
        string? previousCycle = null;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            string cycle = string.Join(
                ",",
                snapshot.DeadlockCycle.Order(StringComparer.Ordinal));
            if (cycle.Length > 0 && cycle != previousCycle)
            {
                cycles.Add($"{snapshot.TickCount}:{cycle}");
            }
            previousCycle = cycle;
        }

        FleetSnapshot final = scenario.Fleet.GetSnapshot();
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-exclusive-path-diagnostic.txt");
        File.WriteAllLines(
            path,
            new[]
            {
                $"deadlockRecovery={scenario.RuntimeMetrics.DeadlockRecoveryEpisodes.StartedCount}",
                $"planContentRejected={scenario.Fleet.PlanContentCommitRejectedCount}",
                $"deferred={scenario.RuntimeMetrics.TrafficSchedulingDeferredCount}",
                "cycles=" + string.Join(";", cycles),
                "robotStates=" + string.Join(
                    ";",
                    final.Robots
                        .GroupBy(robot => robot.State)
                        .OrderBy(group => group.Key)
                        .Select(group =>
                            $"{group.Key}:{group.Count()}")),
                "failures=" + string.Join(
                    ";",
                    scenario.Dispatcher.Tasks
                        .Where(task => task.State == TaskState.Failed)
                        .GroupBy(
                            task => task.LastFailureCode ?? "<null>",
                            StringComparer.Ordinal)
                        .OrderBy(group => group.Key)
                        .Select(group =>
                            $"{group.Key}:{group.Count()}")),
            });
        output.WriteLine($"EXP-0056-EXCLUSIVE-DIAGNOSTIC,{path}");
    }

    [Fact]
    public void SmokeThirtyRobotDirectionalLanes()
    {
        RunRecord record = Run(
            20261209,
            new Candidate(
                "directional-lanes",
                CreateDirectionalLaneScheduler,
                8));
        output.WriteLine(
            $"EXP-0056-DIRECTIONAL-LANES," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void DiagnoseDirectionalLaneDeadlocks()
    {
        var scheduler = CreateDirectionalLaneScheduler();
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed: 20261209),
                trafficScheduler:
                    scheduler);
        var cycles = new List<string>();
        string? previousCycle = null;
        for (int tick = 0; tick < 2_000; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            string cycle = string.Join(
                ",",
                snapshot.DeadlockCycle.Order(StringComparer.Ordinal));
            if (cycle.Length > 0
                && cycle != previousCycle
                && cycles.Count < 30)
            {
                var members = snapshot.DeadlockCycle
                    .Select(id =>
                    {
                        AgvSnapshot? robot = snapshot.Robots
                            .FirstOrDefault(item => item.RobotId == id);
                        return robot is { } found
                            ? $"{id}@{found.ValidCell}/" +
                              $"b{found.BlockedCell}/" +
                              $"w{found.WaitingForRobotId}/" +
                              $"{found.State}"
                            : $"{id}@missing";
                    });
                cycles.Add(
                    $"{snapshot.TickCount}:" +
                    string.Join("|", members));
            }
            previousCycle = cycle;
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-directional-lane-diagnostic.txt");
        File.WriteAllLines(
            path,
            new[]
            {
                $"deadlockRecovery={scenario.RuntimeMetrics.DeadlockRecoveryEpisodes.StartedCount}",
                $"planContentRejected={scenario.Fleet.PlanContentCommitRejectedCount}",
                $"reverseRejected={scheduler.ReverseRejectionCount}",
                $"headOnRejected={scheduler.HeadOnRejectionCount}",
                $"routeUnavailable={scheduler.RouteUnavailableCount}",
                $"deferred={scenario.RuntimeMetrics.TrafficSchedulingDeferredCount}",
                "samples=" + string.Join(
                    ";",
                    scheduler.RejectionSamples),
                "failures=" + string.Join(
                    ";",
                    scenario.Dispatcher.Tasks
                        .Where(task => task.State == TaskState.Failed)
                        .GroupBy(
                            task => task.LastFailureCode ?? "<null>",
                            StringComparer.Ordinal)
                        .OrderBy(group => group.Key)
                        .Select(group =>
                            $"{group.Key}:{group.Count()}")),
            }.Concat(cycles));
        output.WriteLine($"EXP-0056-DIRECTIONAL-DIAGNOSTIC,{path}");
    }

    [Fact]
    public void SmokeThirtyRobotAcyclicTraffic()
    {
        RunRecord record = Run(
            20261209,
            new Candidate(
                "acyclic-traffic",
                () => new AcyclicTrafficScheduler(),
                null));
        output.WriteLine(
            $"EXP-0056-ACYCLIC-TRAFFIC," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void SmokeThirtyRobotDynamicLaneDirection()
    {
        RunRecord record = Run(
            20261209,
            new Candidate(
                "dynamic-lane-direction",
                () => new DynamicLaneDirectionTrafficScheduler(
                    new[] { 2, 3, 4, 5 }),
                null));
        output.WriteLine(
            $"EXP-0056-DYNAMIC-LANE-DIRECTION," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void SmokeThirtyRobotRoundBarrier()
    {
        RunRecord record = Run(
            20261209,
            new Candidate(
                "round-barrier",
                () => new RoundBarrierTrafficScheduler(),
                null));
        output.WriteLine(
            $"EXP-0056-ROUND-BARRIER," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void SmokeThirtyRobotStableQueuesWithoutEventReplanning()
    {
        RunRecord record = Run(
            20261209,
            new Candidate(
                "stable-queues",
                null,
                24,
                FleetTuningOptions.IntersectionAwareFallback with
                {
                    EventDrivenReplanning = false,
                    MaxEventReplansPerGoal = 0,
                }));
        output.WriteLine(
            $"EXP-0056-STABLE-QUEUES," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void ScanStableGlobalTrafficCandidates()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        Candidate[] candidates =
        [
            new("stable-bottleneck", null, 24, stable),
            new(
                "stable-directional-lanes",
                CreateDirectionalLaneScheduler,
                24,
                stable),
            new(
                "stable-acyclic",
                () => new AcyclicTrafficScheduler(),
                24,
                stable),
            new(
                "stable-dynamic-lanes",
                () => new DynamicLaneDirectionTrafficScheduler(
                    new[] { 2, 3, 4, 5 }),
                24,
                stable),
            new(
                "stable-exclusive-path",
                () => new ExclusivePathTrafficScheduler(),
                24,
                stable),
        ];

        var lines = new List<string>
        {
            "candidate,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (Candidate candidate in candidates)
        {
            RunRecord record = Run(20261209, candidate);
            lines.Add(
                $"{candidate.Name},{record.Completed}," +
                $"{record.Failed},{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
            output.WriteLine(
                $"EXP-0056-STABLE-SCAN,{lines[^1]}");
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-global-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-STABLE-SCAN-PATH,{path}");
    }

    [Fact]
    public void SmokeThirtyRobotWaitAcyclicBottleneck()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        RunRecord record = Run(
            20261209,
            new Candidate(
                "stable-wait-acyclic",
                () => new WaitAcyclicBottleneckTrafficScheduler(),
                24,
                stable));
        output.WriteLine(
            $"EXP-0056-WAIT-ACYCLIC," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void SmokeStableAcyclicHorizon16()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        RunRecord record = Run(
            20261209,
            new Candidate(
                "stable-acyclic-h16",
                () => new AcyclicTrafficScheduler(16),
                24,
                stable));
        output.WriteLine(
            $"EXP-0056-STABLE-ACYCLIC-H16," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");
    }

    [Fact]
    public void ScanStableAcyclicFullPathCaps()
    {
        int[] caps = [12, 16, 20, 24, 30, 40];
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (int cap in caps)
        {
            RunRecord record = Run(
                20261209,
                new Candidate(
                    $"stable-acyclic-full-cap-{cap}",
                    () => new AcyclicTrafficScheduler(int.MaxValue),
                    cap,
                    stable));
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
            output.WriteLine($"EXP-0056-STABLE-ACYCLIC-CAP,{lines[^1]}");
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-acyclic-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine($"EXP-0056-STABLE-ACYCLIC-CAP-PATH,{path}");
    }

    [Fact]
    public void ScanStableAcyclicLowCaps()
    {
        int[] caps = [6, 8, 10, 11, 12, 13, 14];
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "open_task_cap,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (int cap in caps)
        {
            RunRecord record = Run(
                20261209,
                new Candidate(
                    $"stable-acyclic-low-cap-{cap}",
                    () => new AcyclicTrafficScheduler(int.MaxValue),
                    cap,
                    stable));
            lines.Add(
                $"{cap},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
            output.WriteLine(
                $"EXP-0056-STABLE-ACYCLIC-LOW-CAP,{lines[^1]}");
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-acyclic-low-cap-scan.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-STABLE-ACYCLIC-LOW-CAP-PATH,{path}");
    }

    [Fact]
    public void ValidateStableAcyclicThirtyRobotThreeSeeds()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "seed,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (int seed in Seeds)
        {
            RunRecord record = Run(
                seed,
                new Candidate(
                    "stable-acyclic-cap-12",
                    () => new AcyclicTrafficScheduler(int.MaxValue),
                    12,
                    stable));
            lines.Add(
                $"{seed},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-acyclic-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-STABLE-ACYCLIC-THREE-SEEDS,{path}");
        foreach (string line in lines.Skip(1))
        {
            output.WriteLine(line);
        }
    }

    [Fact]
    public void ValidateStableAcyclicThirtyRobotThreeSeedsCap8()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "seed,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (int seed in Seeds)
        {
            RunRecord record = Run(
                seed,
                new Candidate(
                    "stable-acyclic-cap-8",
                    () => new AcyclicTrafficScheduler(int.MaxValue),
                    8,
                    stable));
            lines.Add(
                $"{seed},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-acyclic-cap8-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-STABLE-ACYCLIC-CAP8-THREE-SEEDS,{path}");
        foreach (string line in lines.Skip(1))
        {
            output.WriteLine(line);
        }
    }

    [Fact]
    public void ScanStableAcyclicVeryLowCapsThreeSeeds()
    {
        int[] caps = [4, 5, 6];
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "open_task_cap,seed,completed,failed," +
            "throughput_per_minute,cycle_p95_seconds," +
            "waiting_robot_ticks,deadlock_recovery_episodes," +
            "violations",
        };
        foreach (int cap in caps)
        {
            foreach (int seed in Seeds)
            {
                RunRecord record = Run(
                    seed,
                    new Candidate(
                        $"stable-acyclic-very-low-cap-{cap}",
                        () => new AcyclicTrafficScheduler(int.MaxValue),
                        cap,
                        stable));
                lines.Add(
                    $"{cap},{seed},{record.Completed},{record.Failed}," +
                    $"{record.ThroughputPerMinute:0.###}," +
                    $"{record.CycleP95Seconds:0.###}," +
                    $"{record.WaitingRobotTicks}," +
                    $"{record.DeadlockRecoveryCount}," +
                    $"{record.InvariantViolations}");
                output.WriteLine(
                    $"EXP-0056-STABLE-ACYCLIC-VERY-LOW,{lines[^1]}");
            }
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-acyclic-very-low-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-STABLE-ACYCLIC-VERY-LOW-PATH,{path}");
    }

    [Fact]
    public void ScanAcyclicHistoricalQuotaMatrixSeed20261209()
    {
        string[] venueIds =
        [
            "sorting-center",
            "warehouse-a",
            "warehouse-b",
            "warehouse-c",
        ];
        int[] robotCounts = [8, 20, 30, 40];
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "venue,robot_count,seed,completed,failed," +
            "throughput_per_minute,cycle_p95_seconds," +
            "waiting_robot_ticks,deadlock_recovery_episodes," +
            "violations",
        };
        foreach (string venueId in venueIds)
        {
            ShowcaseVenue venue = ShowcaseVenue.Selectable.Single(
                item => string.Equals(
                    item.Id,
                    venueId,
                    StringComparison.Ordinal));
            foreach (int robotCount in robotCounts)
            {
                RunRecord record = RunScenario(
                    venue,
                    robotCount,
                    20261209,
                    new Candidate(
                        $"acyclic-cap-5-{venueId}-{robotCount}",
                        () => new AcyclicTrafficScheduler(int.MaxValue),
                        Math.Min(robotCount, 5),
                        stable));
                lines.Add(
                    $"{venueId},{robotCount},20261209," +
                    $"{record.Completed},{record.Failed}," +
                    $"{record.ThroughputPerMinute:0.###}," +
                    $"{record.CycleP95Seconds:0.###}," +
                    $"{record.WaitingRobotTicks}," +
                    $"{record.DeadlockRecoveryCount}," +
                    $"{record.InvariantViolations}");
                output.WriteLine(
                    $"EXP-0056-PRODUCTION-MATRIX,{lines[^1]}");
            }
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-production-matrix-seed-20261209.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-PRODUCTION-MATRIX-PATH,{path}");
    }

    [Fact]
    public void ScanWarehouseCFortyCapsThreeSeeds()
    {
        int[] caps = [2, 3, 4, 5];
        ShowcaseVenue venue = ShowcaseVenue.Selectable.Single(
            item => item.Id == "warehouse-c");
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "open_task_cap,seed,completed,failed," +
            "throughput_per_minute,cycle_p95_seconds," +
            "waiting_robot_ticks,deadlock_recovery_episodes," +
            "violations",
        };
        foreach (int cap in caps)
        {
            foreach (int seed in Seeds)
            {
                RunRecord record = RunScenario(
                    venue,
                    40,
                    seed,
                    new Candidate(
                        $"warehouse-c-40-cap-{cap}",
                        () => new AcyclicTrafficScheduler(int.MaxValue),
                        cap,
                        stable));
                lines.Add(
                    $"{cap},{seed},{record.Completed},{record.Failed}," +
                    $"{record.ThroughputPerMinute:0.###}," +
                    $"{record.CycleP95Seconds:0.###}," +
                    $"{record.WaitingRobotTicks}," +
                    $"{record.DeadlockRecoveryCount}," +
                    $"{record.InvariantViolations}");
                output.WriteLine(
                    $"EXP-0056-WAREHOUSE-C-40,{lines[^1]}");
            }
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-warehouse-c-40-cap-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-WAREHOUSE-C-40-PATH,{path}");
    }

    [Fact]
    public void ScanWarehouseBFortyCapsThreeSeeds()
    {
        int[] caps = [2, 3, 4];
        ShowcaseVenue venue = ShowcaseVenue.Selectable.Single(
            item => item.Id == "warehouse-b");
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "open_task_cap,seed,completed,failed," +
            "throughput_per_minute,cycle_p95_seconds," +
            "waiting_robot_ticks,deadlock_recovery_episodes," +
            "violations",
        };
        foreach (int cap in caps)
        {
            foreach (int seed in Seeds)
            {
                RunRecord record = RunScenario(
                    venue,
                    40,
                    seed,
                    new Candidate(
                        $"warehouse-b-40-cap-{cap}",
                        () => new AcyclicTrafficScheduler(int.MaxValue),
                        cap,
                        stable));
                lines.Add(
                    $"{cap},{seed},{record.Completed},{record.Failed}," +
                    $"{record.ThroughputPerMinute:0.###}," +
                    $"{record.CycleP95Seconds:0.###}," +
                    $"{record.WaitingRobotTicks}," +
                    $"{record.DeadlockRecoveryCount}," +
                    $"{record.InvariantViolations}");
                output.WriteLine(
                    $"EXP-0056-WAREHOUSE-B-40,{lines[^1]}");
            }
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-warehouse-b-40-cap-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-WAREHOUSE-B-40-PATH,{path}");
    }

    [Fact]
    public void ValidateWarehouseBFortyCap1ThreeSeeds()
    {
        ShowcaseVenue venue = ShowcaseVenue.Selectable.Single(
            item => item.Id == "warehouse-b");
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "seed,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (int seed in Seeds)
        {
            RunRecord record = RunScenario(
                venue,
                40,
                seed,
                new Candidate(
                    "warehouse-b-40-cap-1",
                    () => new AcyclicTrafficScheduler(int.MaxValue),
                    1,
                    stable));
            lines.Add(
                $"{seed},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
            output.WriteLine(
                $"EXP-0056-WAREHOUSE-B-40-CAP1,{lines[^1]}");
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-warehouse-b-40-cap1-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-WAREHOUSE-B-40-CAP1-PATH,{path}");
    }

    [Fact]
    public void ScanAcyclicHistoricalQuotaMatrixAllSeeds()
    {
        string[] venueIds =
        [
            "sorting-center",
            "warehouse-a",
            "warehouse-b",
            "warehouse-c",
        ];
        int[] robotCounts = [8, 20, 30, 40];
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        var lines = new List<string>
        {
            "venue,robot_count,seed,open_task_cap,completed,failed," +
            "throughput_per_minute,cycle_p95_seconds," +
            "waiting_robot_ticks,deadlock_recovery_episodes," +
            "violations",
        };
        var records = new List<RunRecord>();
        foreach (string venueId in venueIds)
        {
            ShowcaseVenue venue = ShowcaseVenue.Selectable.Single(
                item => string.Equals(
                    item.Id,
                    venueId,
                    StringComparison.Ordinal));
            foreach (int robotCount in robotCounts)
            {
                int cap =
                    robotCount == 40 && venueId == "warehouse-b"
                        ? 1
                        : robotCount == 40 && venueId == "warehouse-c"
                            ? 2
                            : Math.Min(robotCount, 5);
                foreach (int seed in Seeds)
                {
                    RunRecord record = RunScenario(
                        venue,
                        robotCount,
                        seed,
                        new Candidate(
                            $"acyclic-matrix-{venueId}-" +
                            $"{robotCount}-{seed}",
                            () => new AcyclicTrafficScheduler(
                                int.MaxValue),
                            cap,
                            stable));
                    records.Add(record);
                    lines.Add(
                        $"{venueId},{robotCount},{seed},{cap}," +
                        $"{record.Completed},{record.Failed}," +
                        $"{record.ThroughputPerMinute:0.###}," +
                        $"{record.CycleP95Seconds:0.###}," +
                        $"{record.WaitingRobotTicks}," +
                        $"{record.DeadlockRecoveryCount}," +
                        $"{record.InvariantViolations}");
                    output.WriteLine(
                        $"EXP-0056-PRODUCTION-MATRIX-ALL," +
                        $"{lines[^1]}");
                }
            }
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-production-matrix-all-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-PRODUCTION-MATRIX-ALL-PATH,{path}");
        Assert.Equal(48, records.Count);
        Assert.All(
            records,
            record =>
            {
                Assert.Equal(0, record.Failed);
                Assert.Equal(0, record.DeadlockRecoveryCount);
                Assert.Equal(0, record.InvariantViolations);
                Assert.True(
                    record.Completed > 0,
                    $"{record.Candidate} 没有完成任务。");
                Assert.True(
                    record.ThroughputPerMinute >= 1.99,
                    $"{record.Candidate} 吞吐低于 2.0 单/分钟。");
                Assert.True(
                    record.CycleP95Seconds <= 120.0,
                    $"{record.Candidate} 周期 P95 超过 120 秒。");
            });
    }

    [Fact]
    public void ValidateAcyclicCap5WithEventReplanning()
    {
        var lines = new List<string>
        {
            "seed,completed,failed,throughput_per_minute," +
            "cycle_p95_seconds,waiting_robot_ticks," +
            "deadlock_recovery_episodes,violations",
        };
        foreach (int seed in Seeds)
        {
            RunRecord record = Run(
                seed,
                new Candidate(
                    "acyclic-cap-5-event-replanning",
                    () => new AcyclicTrafficScheduler(int.MaxValue),
                    5,
                    FleetTuningOptions.IntersectionAwareFallback));
            lines.Add(
                $"{seed},{record.Completed},{record.Failed}," +
                $"{record.ThroughputPerMinute:0.###}," +
                $"{record.CycleP95Seconds:0.###}," +
                $"{record.WaitingRobotTicks}," +
                $"{record.DeadlockRecoveryCount}," +
                $"{record.InvariantViolations}");
            output.WriteLine(
                $"EXP-0056-ACYCLIC-CAP5-EVENT,{lines[^1]}");
        }
        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-acyclic-cap5-event-three-seeds.csv");
        File.WriteAllLines(path, lines);
        output.WriteLine(
            $"EXP-0056-ACYCLIC-CAP5-EVENT-PATH,{path}");
    }

    [Fact]
    public void SmokeThirtyRobotTimeSlots()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        RunRecord record = Run(
            20261209,
            new Candidate(
                "time-slots",
                () => new TimeSlotTrafficScheduler(),
                24,
                stable));
        output.WriteLine(
            $"EXP-0056-TIME-SLOTS," +
            $"completed={record.Completed}," +
            $"failed={record.Failed}," +
            $"throughput={record.ThroughputPerMinute:0.###}," +
            $"cycleP95={record.CycleP95Seconds:0.###}," +
            $"waiting={record.WaitingRobotTicks}," +
            $"deadlockRecovery={record.DeadlockRecoveryCount}," +
            $"violations={record.InvariantViolations}");

        Assert.Equal(0, record.InvariantViolations);
    }

    [Fact]
    public void DiagnoseTimeSlotDeadlocks()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed: 20261209),
                trafficScheduler: new TimeSlotTrafficScheduler(),
                maxOpenTasks: 24,
                fleetTuning: stable);
        var cycles = new List<string>();
        string? previousCycle = null;
        for (int tick = 0; tick < 2_000; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            string cycle = string.Join(
                ",",
                snapshot.DeadlockCycle.Order(StringComparer.Ordinal));
            if (cycle.Length > 0
                && cycle != previousCycle
                && cycles.Count < 20)
            {
                cycles.Add(
                    $"{snapshot.TickCount}:" +
                    string.Join(
                        "|",
                        snapshot.DeadlockCycle.Select(id =>
                        {
                            AgvSnapshot robot = snapshot.Robots.Single(
                                item => item.RobotId == id);
                            return $"{id}@{robot.ValidCell}/" +
                                $"b{robot.BlockedCell}/" +
                                $"w{robot.WaitingForRobotId}";
                        })));
            }
            previousCycle = cycle;
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-time-slot-diagnostic.txt");
        File.WriteAllLines(path, cycles);
        output.WriteLine($"EXP-0056-TIME-SLOT-DIAGNOSTIC,{path}");
    }

    [Fact]
    public void DiagnoseStableAcyclicDeadlocks()
    {
        FleetTuningOptions stable =
            FleetTuningOptions.IntersectionAwareFallback with
            {
                EventDrivenReplanning = false,
                MaxEventReplansPerGoal = 0,
            };
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                ShowcaseVenue.Default,
                RobotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed: 20261209),
                trafficScheduler: new AcyclicTrafficScheduler(),
                maxOpenTasks: 24,
                fleetTuning: stable);
        var cycles = new List<string>();
        string? previousCycle = null;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            string cycle = string.Join(
                ",",
                snapshot.DeadlockCycle.Order(StringComparer.Ordinal));
            if (cycle.Length > 0
                && cycle != previousCycle
                && cycles.Count < 20)
            {
                cycles.Add(
                    $"{snapshot.TickCount}:" +
                    string.Join(
                        "|",
                        snapshot.DeadlockCycle.Select(id =>
                        {
                            AgvSnapshot robot = snapshot.Robots.Single(
                                item => item.RobotId == id);
                            return $"{id}@{robot.ValidCell}/" +
                                $"b{robot.BlockedCell}/" +
                                $"w{robot.WaitingForRobotId}";
                        })));
            }
            previousCycle = cycle;
        }

        string path = Path.Combine(
            Path.GetTempPath(),
            "rcs-exp0056-stable-acyclic-diagnostic.txt");
        File.WriteAllLines(path, cycles);
        output.WriteLine($"EXP-0056-STABLE-ACYCLIC-DIAGNOSTIC,{path}");
    }

    private static DirectionalLaneTrafficScheduler
        CreateDirectionalLaneScheduler()
    {
        var lanes = Enumerable.Range(2, 4)
            .Select(column =>
                new TrafficDirectionalLane(
                    $"vertical-{column}",
                    coordinate: column,
                    minimum: 2,
                    maximum: 28,
                    direction: column <= 3 ? -1 : 1))
            .ToList();
        foreach ((int row, int direction) in new[]
        {
            (5, 1),
            (6, 1),
            (8, -1),
            (9, -1),
            (19, 1),
            (20, 1),
            (22, -1),
            (23, -1),
        })
        {
            lanes.Add(new TrafficDirectionalLane(
                $"horizontal-{row}",
                coordinate: row,
                minimum: 2,
                maximum: 27,
                direction,
                TrafficDirectionalLaneAxis.Row,
                enforceDirection: false));
        }
        return new DirectionalLaneTrafficScheduler(lanes);
    }

    private static GridPosition[] Neighborhood(
        GridMap map,
        GridPosition center) =>
        new[]
        {
            center,
            new GridPosition(center.Row - 1, center.Column),
            new GridPosition(center.Row + 1, center.Column),
            new GridPosition(center.Row, center.Column - 1),
            new GridPosition(center.Row, center.Column + 1),
        }
        .Where(map.IsWalkable)
        .Distinct()
        .ToArray();

    private static CriticalZoneTrafficScheduler
        CreateCriticalZoneScheduler()
    {
        return new CriticalZoneTrafficScheduler(
            CreateCriticalZones().ToArray());
    }

    private static IEnumerable<TrafficCriticalZone> CreateCriticalZones()
    {
        var zones = new List<TrafficCriticalZone>();
        int[] topColumns = [2, 8, 14];
        int[] bottomColumns = [2, 8, 14];
        foreach (int startColumn in topColumns)
        {
            zones.Add(new TrafficCriticalZone(
                $"top-{startColumn}",
                Rectangle(
                    startRow: 4,
                    rowCount: 5,
                    startColumn,
                    columnCount: Math.Min(
                        6,
                        26 - startColumn))));
        }
        foreach (int startColumn in bottomColumns)
        {
            zones.Add(new TrafficCriticalZone(
                $"bottom-{startColumn}",
                Rectangle(
                    startRow: 19,
                    rowCount: 6,
                    startColumn,
                    columnCount: Math.Min(
                        6,
                        26 - startColumn))));
        }

        return zones;
    }

    private static GridPosition[] Rectangle(
        int startRow,
        int rowCount,
        int startColumn,
        int columnCount) =>
        Enumerable.Range(startRow, rowCount)
            .SelectMany(row => Enumerable.Range(startColumn, columnCount)
                .Select(column => new GridPosition(row, column)))
            .ToArray();

    private static CompositeTrafficScheduler CreateHorizontalBandScheduler()
    {
        GridPosition[] top = Enumerable.Range(2, 6)
            .SelectMany(row => Enumerable.Range(2, 26)
                .Select(column => new GridPosition(row, column)))
            .ToArray();
        GridPosition[] bottom = Enumerable.Range(19, 6)
            .SelectMany(row => Enumerable.Range(2, 26)
                .Select(column => new GridPosition(row, column)))
            .ToArray();
        return new CompositeTrafficScheduler(new ITrafficScheduler[]
        {
            new DirectionalBandTrafficScheduler(
                top,
                maxVehiclesInside: 12,
                axis: BandTrafficAxis.Column),
            new DirectionalBandTrafficScheduler(
                bottom,
                maxVehiclesInside: 12,
                axis: BandTrafficAxis.Column),
        });
    }

    private static CompositeTrafficScheduler CreatePerLaneScheduler()
    {
        ITrafficScheduler[] lanes = Enumerable.Range(2, 4)
            .Select(column =>
            {
                GridPosition[] lane = Enumerable.Range(2, 27)
                    .Select(row => new GridPosition(row, column))
                    .ToArray();
                return (ITrafficScheduler)
                    new CorridorAdmissionTrafficScheduler(
                        lane,
                        maxVehiclesInside: 4);
            })
            .ToArray();
        return new CompositeTrafficScheduler(lanes);
    }

    private static RunRecord Run(int seed, Candidate candidate)
        => RunScenario(
            ShowcaseVenue.Default,
            RobotCount,
            seed,
            candidate);

    private static RunRecord RunScenario(
        ShowcaseVenue venue,
        int robotCount,
        int seed,
        Candidate candidate)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                trafficScheduler: candidate.CreateScheduler(),
                maxOpenTasks: candidate.MaxOpenTasks,
                fleetTuning: candidate.FleetTuning);
        var supervisor = new InvariantSupervisor();
        int violations = 0;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            scenario.Step();
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            violations += supervisor.Check(snapshot).Count;
            if (violations > 0)
            {
                break;
            }
        }

        FleetSnapshot finalFleet = scenario.Fleet.GetSnapshot();
        ThroughputSnapshot throughput =
            scenario.Dispatcher.CaptureThroughputSnapshot(
                finalFleet.SimulatedSeconds);
        double[] completedCycles = scenario.Dispatcher.Tasks
            .Where(task => task.State == TaskState.Completed)
            .Select(task => Math.Max(
                0.0,
                task.CycleSeconds ?? 0.0))
            .Order()
            .ToArray();
        double cycleP95 = Percentile(completedCycles, 0.95);
        return new RunRecord(
            seed,
            candidate.Name,
            throughput.CompletedTasks,
            throughput.FailedTasks,
            throughput.ThroughputPerMinute,
            cycleP95,
            throughput.AverageCycleSeconds ?? 0.0,
            scenario.RuntimeMetrics.WaitingRobotTicks,
            scenario.RuntimeMetrics.DeadlockRecoveryEpisodes.StartedCount,
            violations);
    }

    private static double Percentile(
        IReadOnlyList<double> sortedValues,
        double percentile)
    {
        if (sortedValues.Count == 0)
        {
            return 0.0;
        }

        int index = Math.Clamp(
            (int)Math.Ceiling(percentile * sortedValues.Count) - 1,
            0,
            sortedValues.Count - 1);
        return sortedValues[index];
    }

    private static double Average(IEnumerable<double> values)
    {
        double[] snapshot = values.ToArray();
        return snapshot.Length == 0 ? 0.0 : snapshot.Average();
    }

    private sealed record Candidate(
        string Name,
        Func<ITrafficScheduler>? SchedulerFactory,
        int? MaxOpenTasks,
        FleetTuningOptions? FleetTuning = null)
    {
        public ITrafficScheduler? CreateScheduler() =>
            SchedulerFactory?.Invoke();
    }

    private sealed record RunRecord(
        int Seed,
        string Candidate,
        int Completed,
        int Failed,
        double ThroughputPerMinute,
        double CycleP95Seconds,
        double AverageCycleSeconds,
        long WaitingRobotTicks,
        int DeadlockRecoveryCount,
        int InvariantViolations);

    private sealed class DiagnosticJointScheduler
        : ITrafficScheduler,
          ITrafficSchedulerIdentity,
          IJointRouteCommitPolicy
    {
        private readonly JointRouteSelectionTrafficScheduler _inner =
            new();

        public string PolicyId => nameof(DiagnosticJointScheduler);

        public bool AllocatesRoutes => _inner.AllocatesRoutes;

        public int CommittedPrefixCells =>
            _inner.CommittedPrefixCells;

        public Dictionary<string, int> ReasonCounts { get; } =
            new(StringComparer.Ordinal);

        public TrafficSchedulingPlan Schedule(
            TrafficSchedulingRequest request)
        {
            TrafficSchedulingPlan plan = _inner.Schedule(request);
            foreach (TrafficSchedulingDecision decision in
                     plan.Decisions)
            {
                ReasonCounts[decision.Reason] =
                    ReasonCounts.GetValueOrDefault(decision.Reason) + 1;
            }
            return plan;
        }
    }
}
