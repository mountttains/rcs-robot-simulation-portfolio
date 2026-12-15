using RobotSim.Core.Algorithms;
using RobotSim.Core.Dispatch;
using RobotSim.Core.Map;
using RobotSim.Core.Simulation;
using RobotSim.Core.Sites;
using RobotSim.Core.Tasks;
using RobotSim.Core.Traffic;
using Xunit.Abstractions;

namespace RobotSim.Core.Tests;

/// <summary>EXP-0105：四场地比较跨拍时间窗租约准入。</summary>
public sealed class TimeWindowLeaseCrossVenueExperimentTests(
    ITestOutputHelper output)
{
    private const int TickLimit = 6000;

    [Fact]
    public void SortingCenter_ComparesRecommendedLeaseAt30And40Robots()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] robotCounts = { 30, 40 };
        foreach (int robotCount in robotCounts)
        {
            foreach (int seed in seeds)
            {
                foreach (bool enabled in new[] { false, true })
                {
                    RunResult result = Run(
                        venue,
                        seed,
                        enabled,
                        robotCount: robotCount,
                        enableProgressDrivenHorizon: enabled,
                        minProgressStalledConflictRobots: 3);
                    output.WriteLine(
                        $"RECOMMENDED-LEASE-FLEET,{venue.Id}," +
                        $"robots={robotCount},{seed}," +
                        $"{(enabled ? "recommended-on" : "off")}," +
                        $"completed={result.Completed},{result.Failed}," +
                        $"throughput={result.Throughput:0.###}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"plans={result.PathPlans}," +
                        $"deferred={result.LeaseDeferred}," +
                        $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                        $"maxStalledConflict=" +
                        $"{result.MaxProgressStalledConflictRobots}," +
                        $"conflicts={result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.Equal(0, result.Failed);
                }
            }
        }
    }

    [Fact]
    public void SortingCenter_AdditionalSeeds_ValidateRecommendedLeaseAt20And30Robots()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261216, 20261217, 20261218 };
        int[] robotCounts = { 20, 30 };
        foreach (int robotCount in robotCounts)
        {
            foreach (int seed in seeds)
            {
                foreach (bool enabled in new[] { false, true })
                {
                    RunResult result = Run(
                        venue,
                        seed,
                        enabled,
                        robotCount: robotCount,
                        enableProgressDrivenHorizon: enabled,
                        minProgressStalledConflictRobots: 3);
                    output.WriteLine(
                        $"RECOMMENDED-LEASE-ADDITIONAL-SEED,{venue.Id}," +
                        $"robots={robotCount},{seed}," +
                        $"{(enabled ? "recommended-on" : "off")}," +
                        $"completed={result.Completed},{result.Failed}," +
                        $"throughput={result.Throughput:0.###}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"plans={result.PathPlans}," +
                        $"deferred={result.LeaseDeferred}," +
                        $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                        $"maxStalledConflict={result.MaxProgressStalledConflictRobots}," +
                        $"conflicts={result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.Equal(
                        40,
                        result.Completed + result.Failed);
                }
            }
        }
    }

    [Fact]
    public void WarehouseA_AdditionalSeeds_ValidateRecommendedLeaseAt20Robots()
    {
        ShowcaseVenue venue = FindSelectableVenue("warehouse-a");
        int[] seeds = { 20261216, 20261217, 20261218 };
        foreach (int seed in seeds)
        {
            foreach (bool enabled in new[] { false, true })
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled,
                    robotCount: 20,
                    enableProgressDrivenHorizon: enabled,
                    minProgressStalledConflictRobots: 3);
                output.WriteLine(
                    $"RECOMMENDED-LEASE-WAREHOUSE-A-SEED,{venue.Id}," +
                    $"robots=20,{seed}," +
                    $"{(enabled ? "recommended-on" : "off")}," +
                    $"completed={result.Completed},{result.Failed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(
                    40,
                    result.Completed + result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_30Robots_AdditionalFiveSeeds_ValidateRecommendedLease()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261219, 20261220, 20261221, 20261222, 20261223 };
        foreach (int seed in seeds)
        {
            foreach (bool enabled in new[] { false, true })
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled,
                    robotCount: 30,
                    enableProgressDrivenHorizon: enabled,
                    minProgressStalledConflictRobots: 3);
                output.WriteLine(
                    $"RECOMMENDED-LEASE-SORTING-30-EXTRA,{venue.Id}," +
                    $"robots=30,{seed}," +
                    $"{(enabled ? "recommended-on" : "off")}," +
                    $"completed={result.Completed},{result.Failed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                    $"maxStalledConflict={result.MaxProgressStalledConflictRobots}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(
                    40,
                    result.Completed + result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_40Robots_ComparesLeaseHorizons()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        var arms = new[]
        {
            new
            {
                Name = "off",
                Enabled = false,
                Horizon = 4,
                ProgressDriven = false,
            },
            new
            {
                Name = "horizon1",
                Enabled = true,
                Horizon = 1,
                ProgressDriven = true,
            },
            new
            {
                Name = "horizon2-progress",
                Enabled = true,
                Horizon = 2,
                ProgressDriven = true,
            },
            new
            {
                Name = "horizon4-progress",
                Enabled = true,
                Horizon = 4,
                ProgressDriven = true,
            },
        };
        foreach (int seed in seeds)
        {
            foreach (var arm in arms)
            {
                RunResult result = Run(
                    venue,
                    seed,
                    arm.Enabled,
                    robotCount: 40,
                    horizonCells: arm.Horizon,
                    enableProgressDrivenHorizon: arm.ProgressDriven,
                    minProgressStalledConflictRobots: 3);
                output.WriteLine(
                    $"DENSE-LEASE-HORIZON,{venue.Id},robots=40,{seed}," +
                    $"{arm.Name},completed={result.Completed}," +
                    $"{result.Failed},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"shrinks={result.ProgressDrivenHorizonShrinks}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(
                    40,
                    result.Completed + result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_40Robots_ComparesPressureDrivenLeaseSuspension()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        var arms = new[]
        {
            new
            {
                Name = "off",
                Enabled = false,
                PressureSuspension = false,
                MinRobots = 3,
                MinTicks = 5,
            },
            new
            {
                Name = "recommended",
                Enabled = true,
                PressureSuspension = false,
                MinRobots = 3,
                MinTicks = 5,
            },
            new
            {
                Name = "pressure-3-5",
                Enabled = true,
                PressureSuspension = true,
                MinRobots = 3,
                MinTicks = 5,
            },
            new
            {
                Name = "pressure-2-5",
                Enabled = true,
                PressureSuspension = true,
                MinRobots = 2,
                MinTicks = 5,
            },
            new
            {
                Name = "pressure-3-1",
                Enabled = true,
                PressureSuspension = true,
                MinRobots = 3,
                MinTicks = 1,
            },
        };
        foreach (int seed in seeds)
        {
            foreach (var arm in arms)
            {
                RunResult result = Run(
                    venue,
                    seed,
                    arm.Enabled,
                    robotCount: 40,
                    enableProgressDrivenHorizon: arm.Enabled,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension:
                        arm.PressureSuspension,
                    minPressureLeaseDeferredRobots: arm.MinRobots,
                    minPressureLeaseDeferredTicks: arm.MinTicks,
                    pressureLeaseSuspensionTicks: 100);
                output.WriteLine(
                    $"PRESSURE-LEASE-SUSPENSION,{venue.Id},robots=40,{seed}," +
                    $"{arm.Name},completed={result.Completed}," +
                    $"{result.Failed},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"suspensions={result.LeaseSuspensionActivations}," +
                    $"reentries={result.LeaseSuspensionReentries}," +
                    $"bypasses={result.LeaseSuspensionBypasses}," +
                    $"maxPressure={result.MaxPressureDeferredRobots}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(0, result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_40Robots_ComparesPressureSuspensionDurations()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] durations = { 50, 100, 200 };
        foreach (int seed in seeds)
        {
            RunResult off = Run(
                venue,
                seed,
                enabled: false,
                robotCount: 40);
            output.WriteLine(
                $"PRESSURE-SUSPENSION-DURATION,{venue.Id},robots=40,{seed}," +
                $"off,throughput={off.Throughput:0.###}," +
                $"wait={off.WaitingRobotTicks}," +
                $"recovery={off.Recoveries}," +
                $"plans={off.PathPlans}," +
                $"conflicts={off.Conflicts}");
            Assert.Equal(0, off.Conflicts);
            foreach (int duration in durations)
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled: true,
                    robotCount: 40,
                    enableProgressDrivenHorizon: true,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension: true,
                    minPressureLeaseDeferredRobots: 3,
                    minPressureLeaseDeferredTicks: 1,
                    pressureLeaseSuspensionTicks: duration);
                output.WriteLine(
                    $"PRESSURE-SUSPENSION-DURATION,{venue.Id},robots=40,{seed}," +
                    $"duration={duration},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"suspensions={result.LeaseSuspensionActivations}," +
                    $"reentries={result.LeaseSuspensionReentries}," +
                    $"bypasses={result.LeaseSuspensionBypasses}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(0, result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_20And30Robots_ComparesPressureSuspension()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] robotCounts = { 20, 30 };
        var arms = new[]
        {
            new
            {
                Name = "off",
                Enabled = false,
                PressureSuspension = false,
            },
            new
            {
                Name = "recommended",
                Enabled = true,
                PressureSuspension = false,
            },
            new
            {
                Name = "pressure-suspension",
                Enabled = true,
                PressureSuspension = true,
            },
        };
        foreach (int robotCount in robotCounts)
        {
            foreach (int seed in seeds)
            {
                foreach (var arm in arms)
                {
                    RunResult result = Run(
                        venue,
                        seed,
                        arm.Enabled,
                        robotCount: robotCount,
                        enableProgressDrivenHorizon: arm.Enabled,
                        minProgressStalledConflictRobots: 3,
                        enablePressureDrivenLeaseSuspension:
                            arm.PressureSuspension,
                        minPressureLeaseDeferredRobots: 3,
                        minPressureLeaseDeferredTicks: 1,
                        pressureLeaseSuspensionTicks: 100);
                    output.WriteLine(
                        $"PRESSURE-SUSPENSION-SCALE,{venue.Id}," +
                        $"robots={robotCount},{seed},{arm.Name}," +
                        $"completed={result.Completed},{result.Failed}," +
                        $"throughput={result.Throughput:0.###}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"plans={result.PathPlans}," +
                        $"deferred={result.LeaseDeferred}," +
                        $"suspensions={result.LeaseSuspensionActivations}," +
                        $"reentries={result.LeaseSuspensionReentries}," +
                        $"bypasses={result.LeaseSuspensionBypasses}," +
                        $"maxPressure={result.MaxPressureDeferredRobots}," +
                        $"conflicts={result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.Equal(0, result.Failed);
                }
            }
        }
    }

    [Fact]
    public void SortingCenter_20Robots_IsolatesPressureFromProgressHorizon()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        foreach (int seed in seeds)
        {
            foreach (bool progressDriven in new[] { true, false })
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled: true,
                    robotCount: 20,
                    enableProgressDrivenHorizon: progressDriven,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension: true,
                    minPressureLeaseDeferredRobots: 3,
                    minPressureLeaseDeferredTicks: 1,
                    pressureLeaseSuspensionTicks: 100);
                output.WriteLine(
                    $"PRESSURE-PROGRESS-ISOLATION,{venue.Id},robots=20," +
                    $"{seed},progress={(progressDriven ? "on" : "off")}," +
                    $"completed={result.Completed},{result.Failed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"suspensions={result.LeaseSuspensionActivations}," +
                    $"bypasses={result.LeaseSuspensionBypasses}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(0, result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_20Robots_ComparesPressureSuspensionProbeTicks()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] probeTicks = { 0, 10, 25 };
        foreach (int seed in seeds)
        {
            foreach (int probe in probeTicks)
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled: true,
                    robotCount: 20,
                    enableProgressDrivenHorizon: true,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension: true,
                    minPressureLeaseDeferredRobots: 3,
                    minPressureLeaseDeferredTicks: 1,
                    pressureLeaseSuspensionTicks: 100,
                    pressureLeaseSuspensionProbeTicks: probe);
                output.WriteLine(
                    $"PRESSURE-PROBE-TICKS,{venue.Id},robots=20,{seed}," +
                    $"probe={probe},completed={result.Completed}," +
                    $"{result.Failed},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"suspensions={result.LeaseSuspensionActivations}," +
                    $"reentries={result.LeaseSuspensionReentries}," +
                    $"earlyReentries={result.LeaseSuspensionEarlyReentries}," +
                    $"bypasses={result.LeaseSuspensionBypasses}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(0, result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_40Robots_ComparesPressureSuspensionProbeTicks()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] probeTicks = { 0, 25 };
        foreach (int seed in seeds)
        {
            foreach (int probe in probeTicks)
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled: true,
                    robotCount: 40,
                    enableProgressDrivenHorizon: true,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension: true,
                    minPressureLeaseDeferredRobots: 3,
                    minPressureLeaseDeferredTicks: 1,
                    pressureLeaseSuspensionTicks: 100,
                    pressureLeaseSuspensionProbeTicks: probe);
                output.WriteLine(
                    $"PRESSURE-PROBE-TICKS,{venue.Id},robots=40,{seed}," +
                    $"probe={probe},completed={result.Completed}," +
                    $"{result.Failed},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"suspensions={result.LeaseSuspensionActivations}," +
                    $"reentries={result.LeaseSuspensionReentries}," +
                    $"earlyReentries={result.LeaseSuspensionEarlyReentries}," +
                    $"bypasses={result.LeaseSuspensionBypasses}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(
                    40,
                    result.Completed + result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_30Robots_ComparesPressureSuspensionProbeTicks()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] probeTicks = { 0, 25 };
        foreach (int seed in seeds)
        {
            foreach (int probe in probeTicks)
            {
                RunResult result = Run(
                    venue,
                    seed,
                    enabled: true,
                    robotCount: 30,
                    enableProgressDrivenHorizon: true,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension: true,
                    minPressureLeaseDeferredRobots: 3,
                    minPressureLeaseDeferredTicks: 1,
                    pressureLeaseSuspensionTicks: 100,
                    pressureLeaseSuspensionProbeTicks: probe);
                output.WriteLine(
                    $"PRESSURE-PROBE-TICKS,{venue.Id},robots=30,{seed}," +
                    $"probe={probe},completed={result.Completed}," +
                    $"{result.Failed},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"suspensions={result.LeaseSuspensionActivations}," +
                    $"reentries={result.LeaseSuspensionReentries}," +
                    $"earlyReentries={result.LeaseSuspensionEarlyReentries}," +
                    $"bypasses={result.LeaseSuspensionBypasses}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(
                    40,
                    result.Completed + result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_20Robots_ComparesBoundedFairnessAssignmentUnderPressure()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        var arms = new[]
        {
            new
            {
                Name = "fairness-first",
                MinimumEtaSavingSeconds = -1.0,
            },
            new
            {
                Name = "fairness-eta-2s",
                MinimumEtaSavingSeconds = 2.0,
            },
            new
            {
                Name = "fairness-eta-5s",
                MinimumEtaSavingSeconds = 5.0,
            },
        };
        foreach (int seed in seeds)
        {
            foreach (var arm in arms)
            {
                ITaskAssignmentPolicy? assignmentPolicy =
                    arm.MinimumEtaSavingSeconds < 0.0
                        ? null
                        : new
                            FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                                new
                                    FairnessBoundedTrafficAwareAssignmentOptions(
                                        MaxAssignmentCountLead: 1,
                                        MinimumEtaSavingSeconds:
                                            arm.MinimumEtaSavingSeconds));
                var outcomes = new List<TaskOutcomeObservation>();
                RunResult result = Run(
                    venue,
                    seed,
                    enabled: true,
                    robotCount: 20,
                    enableProgressDrivenHorizon: true,
                    minProgressStalledConflictRobots: 3,
                    enablePressureDrivenLeaseSuspension: true,
                    minPressureLeaseDeferredRobots: 3,
                    minPressureLeaseDeferredTicks: 1,
                    pressureLeaseSuspensionTicks: 100,
                    assignmentPolicy: assignmentPolicy,
                    taskOutcomes: outcomes);
                TaskOutcomeObservation t29 = outcomes.Single(task =>
                    task.TaskId == "T0029");
                TaskOutcomeObservation t39 = outcomes.Single(task =>
                    task.TaskId == "T0039");
                output.WriteLine(
                    $"BOUNDED-FAIRNESS,{venue.Id},robots=20,{seed}," +
                    $"{arm.Name},completed={result.Completed}," +
                    $"{result.Failed},throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"T0029cycle={t29.CycleSeconds:0.###}," +
                    $"T0039cycle={t39.CycleSeconds:0.###}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.Equal(
                    40,
                    result.Completed + result.Failed);
            }
        }
    }

    [Fact]
    public void SortingCenter_20Robots_ComparesBoundedFairnessAtBaselineLeaseModes()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        var leaseModes = new[]
        {
            new { Name = "lease-off", Enabled = false },
            new { Name = "lease-recommended", Enabled = true },
        };
        var assignmentModes = new[]
        {
            new
            {
                Name = "fairness-first",
                MinimumEtaSavingSeconds = -1.0,
            },
            new
            {
                Name = "fairness-eta-2s",
                MinimumEtaSavingSeconds = 2.0,
            },
            new
            {
                Name = "fairness-eta-5s",
                MinimumEtaSavingSeconds = 5.0,
            },
        };
        foreach (int seed in seeds)
        {
            foreach (var leaseMode in leaseModes)
            {
                foreach (var assignmentMode in assignmentModes)
                {
                    ITaskAssignmentPolicy? assignmentPolicy =
                        assignmentMode.MinimumEtaSavingSeconds < 0.0
                            ? null
                            : new
                                FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                                    new
                                        FairnessBoundedTrafficAwareAssignmentOptions(
                                            MaxAssignmentCountLead: 1,
                                            MinimumEtaSavingSeconds:
                                                assignmentMode
                                                    .MinimumEtaSavingSeconds));
                    RunResult result = Run(
                        venue,
                        seed,
                        leaseMode.Enabled,
                        robotCount: 20,
                        enableProgressDrivenHorizon:
                            leaseMode.Enabled,
                        minProgressStalledConflictRobots: 3,
                        assignmentPolicy: assignmentPolicy);
                    output.WriteLine(
                        $"BOUNDED-FAIRNESS-BASELINE,{venue.Id},robots=20," +
                        $"{seed},{leaseMode.Name},{assignmentMode.Name}," +
                        $"completed={result.Completed},{result.Failed}," +
                        $"throughput={result.Throughput:0.###}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"plans={result.PathPlans}," +
                        $"conflicts={result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.Equal(
                        40,
                        result.Completed + result.Failed);
                }
            }
        }
    }

    [Fact]
    public void SortingCenter_30And40Robots_ComparesBoundedFairnessLeaseModes()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int[] seeds = { 20261214, 20261215 };
        int[] robotCounts = { 30, 40 };
        var leaseModes = new[]
        {
            new
            {
                Name = "recommended",
                PressureSuspension = false,
            },
            new
            {
                Name = "recommended-pressure",
                PressureSuspension = true,
            },
        };
        var assignmentModes = new[]
        {
            new { Name = "fairness-first", Bounded = false },
            new { Name = "fairness-eta-5s", Bounded = true },
        };
        foreach (int robotCount in robotCounts)
        {
            foreach (int seed in seeds)
            {
                foreach (var leaseMode in leaseModes)
                {
                    foreach (var assignmentMode in assignmentModes)
                    {
                        ITaskAssignmentPolicy? assignmentPolicy =
                            assignmentMode.Bounded
                                ? new
                                    FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                                        new
                                            FairnessBoundedTrafficAwareAssignmentOptions(
                                                MaxAssignmentCountLead: 1,
                                                MinimumEtaSavingSeconds: 5.0))
                                : null;
                        RunResult result = Run(
                            venue,
                            seed,
                            enabled: true,
                            robotCount: robotCount,
                            enableProgressDrivenHorizon: true,
                            minProgressStalledConflictRobots: 3,
                            enablePressureDrivenLeaseSuspension:
                                leaseMode.PressureSuspension,
                            minPressureLeaseDeferredRobots: 3,
                            minPressureLeaseDeferredTicks: 1,
                            pressureLeaseSuspensionTicks: 100,
                            assignmentPolicy: assignmentPolicy);
                        output.WriteLine(
                            $"BOUNDED-FAIRNESS-SCALE,{venue.Id}," +
                            $"robots={robotCount},{seed}," +
                            $"{leaseMode.Name},{assignmentMode.Name}," +
                            $"completed={result.Completed}," +
                            $"{result.Failed}," +
                            $"throughput={result.Throughput:0.###}," +
                            $"wait={result.WaitingRobotTicks}," +
                            $"recovery={result.Recoveries}," +
                            $"plans={result.PathPlans}," +
                            $"conflicts={result.Conflicts}");
                        Assert.Equal(0, result.Conflicts);
                        Assert.Equal(
                            40,
                            result.Completed + result.Failed);
                    }
                }
            }
        }
    }

    [Fact]
    public void Warehouses_CompareBoundedFairnessWithVenueDefaultLease()
    {
        int[] seeds = { 20261214, 20261215 };
        var assignmentModes = new[]
        {
            new { Name = "fairness-first", Bounded = false },
            new { Name = "fairness-eta-5s", Bounded = true },
        };
        foreach (ShowcaseVenue venue in ShowcaseVenue.Selectable
                     .Where(venue =>
                         string.Equals(
                             venue.Id,
                             "warehouse-a",
                             StringComparison.Ordinal) ||
                         string.Equals(
                             venue.Id,
                             "warehouse-b",
                             StringComparison.Ordinal) ||
                         string.Equals(
                             venue.Id,
                             "warehouse-c",
                             StringComparison.Ordinal)))
        {
            bool leaseRecommended =
                venue.RecommendsTimeWindowLease &&
                venue.RecommendedTimeWindowLeaseMaxRobotCount >= 20;
            foreach (int seed in seeds)
            {
                foreach (var assignmentMode in assignmentModes)
                {
                    ITaskAssignmentPolicy? assignmentPolicy =
                        assignmentMode.Bounded
                            ? new
                                FairnessBoundedTrafficAwareIdleRobotAssignmentPolicy(
                                    new
                                        FairnessBoundedTrafficAwareAssignmentOptions(
                                            MaxAssignmentCountLead: 1,
                                            MinimumEtaSavingSeconds: 5.0))
                            : null;
                    RunResult result = Run(
                        venue,
                        seed,
                        leaseRecommended,
                        robotCount: 20,
                        enableProgressDrivenHorizon:
                            leaseRecommended,
                        minProgressStalledConflictRobots: 3,
                        assignmentPolicy: assignmentPolicy);
                    output.WriteLine(
                        $"BOUNDED-FAIRNESS-WAREHOUSE,{venue.Id},{seed}," +
                        $"lease={(leaseRecommended ? "recommended" : "off")}," +
                        $"{assignmentMode.Name}," +
                        $"completed={result.Completed},{result.Failed}," +
                        $"throughput={result.Throughput:0.###}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"plans={result.PathPlans}," +
                        $"conflicts={result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.InRange(result.Completed, 0, 40);
                }
            }
        }
    }

    [Fact]
    public void SortingCenter_20Robots_TracesPressureSuspensionImpact()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        int seed = 20261214;
        var recommendedTrace = new List<RunTickObservation>();
        var pressureTrace = new List<RunTickObservation>();
        var recommendedTasks = new List<TaskOutcomeObservation>();
        var pressureTasks = new List<TaskOutcomeObservation>();
        RunResult recommended = Run(
            venue,
            seed,
            enabled: true,
            robotCount: 20,
            enableProgressDrivenHorizon: true,
            minProgressStalledConflictRobots: 3,
            observations: recommendedTrace,
            taskOutcomes: recommendedTasks);
        RunResult pressure = Run(
            venue,
            seed,
            enabled: true,
            robotCount: 20,
            enableProgressDrivenHorizon: true,
            minProgressStalledConflictRobots: 3,
            enablePressureDrivenLeaseSuspension: true,
            minPressureLeaseDeferredRobots: 3,
            minPressureLeaseDeferredTicks: 1,
            pressureLeaseSuspensionTicks: 100,
            observations: pressureTrace,
            taskOutcomes: pressureTasks);

        int firstEventIndex = pressureTrace.FindIndex(
            observation => observation.SuspensionActivations > 0);
        Assert.True(firstEventIndex >= 0);
        int activationTick =
            pressureTrace[firstEventIndex].Tick;
        long previousActivations = 0;
        foreach (RunTickObservation observation in pressureTrace)
        {
            if (observation.SuspensionActivations ==
                previousActivations)
            {
                continue;
            }

            output.WriteLine(
                $"PRESSURE-TRACE-ACTIVATION,{observation.Tick}," +
                $"new={observation.SuspensionActivations - previousActivations}," +
                $"total={observation.SuspensionActivations}," +
                $"pressureCandidates={observation.CurrentPressureCandidates}," +
                $"suspended={observation.CurrentSuspendedRobots}");
            previousActivations =
                observation.SuspensionActivations;
        }

        int[] relativeTicks =
        {
            -10,
            0,
            10,
            25,
            50,
            100,
            200,
            500,
            1_000,
            2_000,
            4_000,
        };
        foreach (int relativeTick in relativeTicks)
        {
            int targetTick = Math.Max(0, activationTick + relativeTick);
            RunTickObservation recommendedAt =
                LastAtOrBefore(recommendedTrace, targetTick);
            RunTickObservation pressureAt =
                LastAtOrBefore(pressureTrace, targetTick);
            output.WriteLine(
                $"PRESSURE-TRACE-SAMPLE,{relativeTick}," +
                $"tick={targetTick}," +
                $"recommended=completed:{recommendedAt.Completed}," +
                $"wait:{recommendedAt.WaitingRobotTicks}," +
                $"plans:{recommendedAt.PathPlans}," +
                $"recovery:{recommendedAt.Recoveries}," +
                $"deferred:{recommendedAt.Deferred}," +
                $"gate:{recommendedAt.GateRejections};" +
                $"pressure=completed:{pressureAt.Completed}," +
                $"wait:{pressureAt.WaitingRobotTicks}," +
                $"plans:{pressureAt.PathPlans}," +
                $"recovery:{pressureAt.Recoveries}," +
                $"deferred:{pressureAt.Deferred}," +
                $"gate:{pressureAt.GateRejections}," +
                $"suspended:{pressureAt.CurrentSuspendedRobots}," +
                $"robots:{pressureAt.SuspendedRobotPositions}");
        }

        RunTickObservation pressureStart =
            LastAtOrBefore(pressureTrace, activationTick);
        RunTickObservation pressureAfter100 =
            LastAtOrBefore(pressureTrace, activationTick + 100);
        RunTickObservation recommendedStart =
            LastAtOrBefore(recommendedTrace, activationTick);
        RunTickObservation recommendedAfter100 =
            LastAtOrBefore(recommendedTrace, activationTick + 100);
        output.WriteLine(
            $"PRESSURE-TRACE-DELTA-100," +
            $"pressure=completed:{pressureAfter100.Completed - pressureStart.Completed}," +
            $"wait:{pressureAfter100.WaitingRobotTicks - pressureStart.WaitingRobotTicks}," +
            $"plans:{pressureAfter100.PathPlans - pressureStart.PathPlans}," +
            $"recovery:{pressureAfter100.Recoveries - pressureStart.Recoveries}," +
            $"deferred:{pressureAfter100.Deferred - pressureStart.Deferred}," +
            $"gate:{pressureAfter100.GateRejections - pressureStart.GateRejections};" +
            $"recommended=completed:{recommendedAfter100.Completed - recommendedStart.Completed}," +
            $"wait:{recommendedAfter100.WaitingRobotTicks - recommendedStart.WaitingRobotTicks}," +
            $"plans:{recommendedAfter100.PathPlans - recommendedStart.PathPlans}," +
            $"recovery:{recommendedAfter100.Recoveries - recommendedStart.Recoveries}," +
            $"deferred:{recommendedAfter100.Deferred - recommendedStart.Deferred}," +
            $"gate:{recommendedAfter100.GateRejections - recommendedStart.GateRejections}");
        RunTickObservation recommendedFinish =
            recommendedTrace.First(observation =>
                observation.Completed == 40);
        RunTickObservation pressureAtRecommendedFinish =
            LastAtOrBefore(
                pressureTrace,
                recommendedFinish.Tick);
        RunTickObservation pressureFinish =
            pressureTrace.First(observation =>
                observation.Completed == 40);
        output.WriteLine(
            $"PRESSURE-TRACE-FINISH," +
            $"recommendedTick={recommendedFinish.Tick}," +
            $"pressureCompletedAtThatTick={pressureAtRecommendedFinish.Completed}," +
            $"pressureTick={pressureFinish.Tick}," +
            $"tailTicks={pressureFinish.Tick - recommendedFinish.Tick}," +
            $"tailPlans={pressureFinish.PathPlans - pressureAtRecommendedFinish.PathPlans}," +
            $"tailGateRejections={pressureFinish.GateRejections - pressureAtRecommendedFinish.GateRejections}," +
            $"tailDeferred={pressureFinish.Deferred - pressureAtRecommendedFinish.Deferred}");
        output.WriteLine(
            $"PRESSURE-TRACE-REMAINING," +
            $"tick={recommendedFinish.Tick}," +
            $"completed={pressureAtRecommendedFinish.Completed}," +
            $"tasks={pressureAtRecommendedFinish.NonTerminalTasks}");
        WriteAssignmentContext(
            output,
            "T0029",
            "R19",
            "R04",
            "R16",
            recommendedTrace,
            pressureTrace);
        WriteAssignmentContext(
            output,
            "T0039",
            "R16",
            "R14",
            "R19",
            recommendedTrace,
            pressureTrace);
        foreach (string taskId in new[] { "T0029", "T0039" })
        {
            TaskOutcomeObservation recommendedTask =
                recommendedTasks.Single(task =>
                    task.TaskId == taskId);
            TaskOutcomeObservation pressureTask =
                pressureTasks.Single(task =>
                    task.TaskId == taskId);
            output.WriteLine(
                $"PRESSURE-TRACE-TASK,{taskId}," +
                $"recommended={recommendedTask.AssignedRobotId}:" +
                $"{recommendedTask.StartedSeconds:0.###}" +
                $"->{recommendedTask.FinishedSeconds:0.###}" +
                $":cycle={recommendedTask.CycleSeconds:0.###};" +
                $"pressure={pressureTask.AssignedRobotId}:" +
                $"{pressureTask.StartedSeconds:0.###}" +
                $"->{pressureTask.FinishedSeconds:0.###}" +
                $":cycle={pressureTask.CycleSeconds:0.###}");
            int recommendedProbeTick = (int)Math.Round(
                (recommendedTask.StartedSeconds ?? 0) * 20.0) + 40;
            int pressureProbeTick = (int)Math.Round(
                (pressureTask.StartedSeconds ?? 0) * 20.0) + 40;
            output.WriteLine(
                $"PRESSURE-TRACE-TASK-DETAIL,{taskId}," +
                $"recommended={TaskDetailAt(recommendedTrace, recommendedProbeTick, taskId)};" +
                $"pressure={TaskDetailAt(pressureTrace, pressureProbeTick, taskId)}");
        }
        Assert.Equal(40, recommended.Completed);
        Assert.Equal(40, pressure.Completed);
        Assert.Equal(0, recommended.Conflicts);
        Assert.Equal(0, pressure.Conflicts);
    }

    private static RunTickObservation LastAtOrBefore(
        IReadOnlyList<RunTickObservation> observations,
        int tick)
    {
        RunTickObservation? result = null;
        foreach (RunTickObservation observation in observations)
        {
            if (observation.Tick > tick)
            {
                break;
            }

            result = observation;
        }

        return result ??
            throw new InvalidOperationException(
                $"Tick {tick} 前没有轨迹样本。");
    }

    private static string TaskDetailAt(
        IReadOnlyList<RunTickObservation> observations,
        int tick,
        string taskId)
    {
        RunTickObservation observation =
            LastAtOrBefore(observations, tick);
        return observation.NonTerminalTasks
            .Split('|', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(item =>
                item.StartsWith(
                    $"{taskId}:",
                    StringComparison.Ordinal)) ??
            "completed-or-missing";
    }

    private static void WriteAssignmentContext(
        ITestOutputHelper output,
        string taskId,
        string recommendedRobotId,
        string pressureRobotId,
        string peerRobotId,
        IReadOnlyList<RunTickObservation> recommendedTrace,
        IReadOnlyList<RunTickObservation> pressureTrace)
    {
        RunTickObservation recommended = recommendedTrace.First(
            observation =>
                TaskDetailForRobot(
                    observation,
                    recommendedRobotId)
                .StartsWith(
                    $"{taskId}:",
                    StringComparison.Ordinal));
        RunTickObservation pressure = pressureTrace.First(
            observation =>
                TaskDetailForRobot(
                    observation,
                    pressureRobotId)
                .StartsWith(
                    $"{taskId}:",
                    StringComparison.Ordinal));
        output.WriteLine(
            $"PRESSURE-TRACE-ASSIGN-CONTEXT,{taskId}," +
            $"recommendedTick={recommended.Tick}," +
            $"recommendedRobot={recommendedRobotId}:" +
            $"{TaskDetailForRobot(recommended, recommendedRobotId)}," +
            $"peer={peerRobotId}:" +
            $"{TaskDetailForRobot(recommended, peerRobotId)};" +
            $"pressureTick={pressure.Tick}," +
            $"pressureRobot={pressureRobotId}:" +
            $"{TaskDetailForRobot(pressure, pressureRobotId)}," +
            $"near={recommendedRobotId}:" +
            $"{TaskDetailForRobot(pressure, recommendedRobotId)}," +
            $"peer={peerRobotId}:" +
            $"{TaskDetailForRobot(pressure, peerRobotId)}");
    }

    private static string TaskDetailForRobot(
        RunTickObservation observation,
        string robotId) =>
        observation.NonTerminalTasks
            .Split('|', StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault(item =>
                item.Split(':').ElementAtOrDefault(2) == robotId) ??
        "idle-or-terminal";

    [Fact]
    public void SelectableVenues_ComparePersistentLeaseAdmission()
    {
        int[] seeds = { 20261214, 20261215, 20261216 };
        var results = new List<RunResult>();
        foreach (ShowcaseVenue venue in ShowcaseVenue.Selectable)
        {
            foreach (int seed in seeds)
            {
                foreach (bool enabled in new[] { false, true })
                {
                    RunResult result = Run(
                        venue,
                        seed,
                        enabled);
                    results.Add(result);
                    output.WriteLine(
                        $"TIME-WINDOW-LEASE,{venue.Id},{seed}," +
                        $"{(enabled ? "on" : "off")}," +
                        $"{result.Completed},{result.Failed}," +
                        $"{result.Throughput:0.###}," +
                        $"{result.WaitingRobotTicks},{result.Recoveries}," +
                        $"{result.PathPlans},{result.LeaseIssued}," +
                        $"{result.LeaseRenewed},{result.LeaseDeferred}," +
                        $"{result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                }
            }
        }

        foreach (IGrouping<(string Venue, bool Enabled), RunResult> group in
                 results.GroupBy(result =>
                     (result.Venue, result.Enabled)))
        {
            output.WriteLine(
                $"TIME-WINDOW-LEASE-SUMMARY,{group.Key.Venue}," +
                $"{(group.Key.Enabled ? "on" : "off")}," +
                $"completed={group.Average(item => item.Completed):0.###}," +
                $"failed={group.Average(item => item.Failed):0.###}," +
                $"throughput={group.Average(item => item.Throughput):0.###}," +
                $"wait={group.Average(item => item.WaitingRobotTicks):0.###}," +
                $"recovery={group.Average(item => item.Recoveries):0.###}," +
                $"plans={group.Average(item => item.PathPlans):0.###}," +
                $"leaseIssued={group.Average(item => item.LeaseIssued):0.###}," +
                $"leaseRenewed={group.Average(item => item.LeaseRenewed):0.###}," +
                $"leaseDeferred={group.Average(item => item.LeaseDeferred):0.###}");
        }
    }

    [Fact]
    public void SmallSample_ComparesDynamicAndFixedEtaWindows()
    {
        RunResult fixedWindow = Run(
            ShowcaseVenue.Default,
            seed: 20261215,
            enabled: true,
            useDynamicEta: false);
        RunResult dynamicWindow = Run(
            ShowcaseVenue.Default,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true);

        output.WriteLine(
            $"TIME-WINDOW-ETA,{fixedWindow.Completed}," +
            $"{fixedWindow.Throughput:0.###}," +
            $"{fixedWindow.WaitingRobotTicks},{fixedWindow.Recoveries}," +
            $"{fixedWindow.LeaseIssued},{fixedWindow.LeaseRenewed}," +
            $"{fixedWindow.LeaseDeferred},{fixedWindow.Conflicts}");
        output.WriteLine(
            $"TIME-WINDOW-ETA,{dynamicWindow.Completed}," +
            $"{dynamicWindow.Throughput:0.###}," +
            $"{dynamicWindow.WaitingRobotTicks}," +
            $"{dynamicWindow.Recoveries}," +
            $"{dynamicWindow.LeaseIssued}," +
            $"{dynamicWindow.LeaseRenewed}," +
            $"{dynamicWindow.LeaseDeferred},{dynamicWindow.Conflicts}");
        Assert.Equal(0, fixedWindow.Conflicts);
        Assert.Equal(0, dynamicWindow.Conflicts);
    }

    [Fact]
    public void SortingCenter_TracesDynamicEtaRecoveryDeltas()
    {
        ShowcaseVenue venue = ShowcaseVenue.Default;
        RunResult fixedWindow = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: false);
        RunResult dynamicWindow = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true);

        output.WriteLine(
            $"SORTING-CENTER-ETA,fixed,{fixedWindow.Completed}," +
            $"{fixedWindow.Throughput:0.###}," +
            $"{fixedWindow.WaitingRobotTicks},{fixedWindow.Recoveries}," +
            $"events={string.Join('|', fixedWindow.RecoveryEvents)}");
        output.WriteLine(
            $"SORTING-CENTER-ETA,dynamic,{dynamicWindow.Completed}," +
            $"{dynamicWindow.Throughput:0.###}," +
            $"{dynamicWindow.WaitingRobotTicks}," +
            $"{dynamicWindow.Recoveries}," +
            $"events={string.Join('|', dynamicWindow.RecoveryEvents)}");
        string divergence = DescribeFirstRouteDivergence(
            fixedWindow,
            dynamicWindow,
            "SORTING-CENTER");
        output.WriteLine(divergence);
        Assert.Equal(0, fixedWindow.Conflicts);
        Assert.Equal(0, dynamicWindow.Conflicts);
        Assert.Contains(
            "CYCLE-ORDER-DIVERGENCE",
            divergence,
            StringComparison.Ordinal);
    }

    [Fact]
    public void WarehouseA_ComparesLeaseValidity5And8()
    {
        ShowcaseVenue venue =
            FindSelectableVenue("warehouse-a");
        RunResult validity5 = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            validityTicks: 5);
        RunResult validity8 = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            validityTicks: 8);

        output.WriteLine(
            $"WAREHOUSE-A-VALIDITY,5,{validity5.Completed}," +
            $"{validity5.Throughput:0.###}," +
            $"{validity5.WaitingRobotTicks},{validity5.Recoveries}," +
            $"{validity5.LeaseDeferred}," +
            $"events={string.Join('|', validity5.RecoveryEvents)}");
        output.WriteLine(
            $"WAREHOUSE-A-VALIDITY,8,{validity8.Completed}," +
            $"{validity8.Throughput:0.###}," +
            $"{validity8.WaitingRobotTicks},{validity8.Recoveries}," +
            $"{validity8.LeaseDeferred}," +
            $"events={string.Join('|', validity8.RecoveryEvents)}");
        output.WriteLine(
            DescribeFirstRouteDivergence(
                validity5,
                validity8,
                "WAREHOUSE-A"));
        Assert.Equal(0, validity5.Conflicts);
        Assert.Equal(0, validity8.Conflicts);
    }

    [Fact]
    public void WarehouseA_ComparesActivationOffset0And4()
    {
        ShowcaseVenue venue =
            FindSelectableVenue("warehouse-a");
        RunResult offset0 = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            activationOffsetTicks: 0);
        RunResult offset4 = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            activationOffsetTicks: 4);

        output.WriteLine(
            $"WAREHOUSE-A-OFFSET,0,{offset0.Completed}," +
            $"{offset0.Throughput:0.###}," +
            $"{offset0.WaitingRobotTicks},{offset0.Recoveries}," +
            $"{offset0.LeaseDeferred}," +
            $"events={string.Join('|', offset0.RecoveryEvents)}");
        output.WriteLine(
            $"WAREHOUSE-A-OFFSET,4,{offset4.Completed}," +
            $"{offset4.Throughput:0.###}," +
            $"{offset4.WaitingRobotTicks},{offset4.Recoveries}," +
            $"{offset4.LeaseDeferred}," +
            $"events={string.Join('|', offset4.RecoveryEvents)}");
        output.WriteLine(
            DescribeFirstRouteDivergence(
                offset0,
                offset4,
                "WAREHOUSE-A"));
        Assert.Equal(0, offset0.Conflicts);
        Assert.Equal(0, offset4.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesActivationOffset0And4_SecondSeed()
    {
        RunResult offset0 = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            activationOffsetTicks: 0);
        RunResult offset4 = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            activationOffsetTicks: 4);

        output.WriteLine(
            $"SORTING-CENTER-OFFSET-SEED-20261214,0," +
            $"{offset0.Completed},{offset0.Throughput:0.###}," +
            $"{offset0.WaitingRobotTicks},{offset0.Recoveries}," +
            $"{offset0.LeaseDeferred},{offset0.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-OFFSET-SEED-20261214,4," +
            $"{offset4.Completed},{offset4.Throughput:0.###}," +
            $"{offset4.WaitingRobotTicks},{offset4.Recoveries}," +
            $"{offset4.LeaseDeferred},{offset4.Conflicts}");
        Assert.Equal(0, offset0.Conflicts);
        Assert.Equal(0, offset4.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesObservedEtaDelayFeedback()
    {
        RunResult noFeedback = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 0);
        RunResult feedback = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100);

        output.WriteLine(
            $"SORTING-CENTER-DELAY-FEEDBACK,0," +
            $"{noFeedback.Completed},{noFeedback.Throughput:0.###}," +
            $"{noFeedback.WaitingRobotTicks},{noFeedback.Recoveries}," +
            $"{noFeedback.LeaseDeferred}," +
            $"informed={noFeedback.DelayInformedWaitDecisions}," +
            $"{noFeedback.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-DELAY-FEEDBACK,100," +
            $"{feedback.Completed},{feedback.Throughput:0.###}," +
            $"{feedback.WaitingRobotTicks},{feedback.Recoveries}," +
            $"{feedback.LeaseDeferred}," +
            $"informed={feedback.DelayInformedWaitDecisions}," +
            $"{feedback.Conflicts}");
        Assert.Equal(0, noFeedback.Conflicts);
        Assert.Equal(0, feedback.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesObservedEtaDelayGain25And50()
    {
        RunResult gain25 = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 25);
        RunResult gain50 = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 50);

        output.WriteLine(
            $"SORTING-CENTER-DELAY-GAIN,25,{gain25.Completed}," +
            $"{gain25.Throughput:0.###},{gain25.WaitingRobotTicks}," +
            $"{gain25.Recoveries},{gain25.LeaseDeferred}," +
            $"{gain25.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-DELAY-GAIN,50,{gain50.Completed}," +
            $"{gain50.Throughput:0.###},{gain50.WaitingRobotTicks}," +
            $"{gain50.Recoveries},{gain50.LeaseDeferred}," +
            $"{gain50.Conflicts}");
        Assert.Equal(0, gain25.Conflicts);
        Assert.Equal(0, gain50.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesFixedAndAdaptiveDelayFeedback()
    {
        RunResult fixedGain = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            observedDelayLowGainPercent: 100);
        RunResult adaptiveGain = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            observedDelayLowGainPercent: 0,
            observedDelayAdaptiveThresholdTicks: 50);

        output.WriteLine(
            $"SORTING-CENTER-ADAPTIVE-FEEDBACK,fixed," +
            $"{fixedGain.Completed},{fixedGain.Throughput:0.###}," +
            $"{fixedGain.WaitingRobotTicks},{fixedGain.Recoveries}," +
            $"{fixedGain.LeaseDeferred}," +
            $"maxDelay={fixedGain.MaximumObservedDelayTicks}," +
            $"{fixedGain.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-ADAPTIVE-FEEDBACK,adaptive," +
            $"{adaptiveGain.Completed}," +
            $"{adaptiveGain.Throughput:0.###}," +
            $"{adaptiveGain.WaitingRobotTicks}," +
            $"{adaptiveGain.Recoveries}," +
            $"{adaptiveGain.LeaseDeferred}," +
            $"maxDelay={adaptiveGain.MaximumObservedDelayTicks}," +
            $"{adaptiveGain.Conflicts}");
        output.WriteLine(
            "SORTING-CENTER-ETA-DELAY-ROBOTS," +
            string.Join(
                '|',
                adaptiveGain.ObservedEtaRobots
                    .Where(robot => robot.SampleCount > 0)
                    .OrderByDescending(robot =>
                        robot.MaximumObservedDelayTicks)
                    .Select(robot =>
                        $"{robot.RobotId}:max=" +
                        $"{robot.MaximumObservedDelayTicks}," +
                        $"bias={robot.DelayBiasTicks}," +
                        $"samples={robot.SampleCount}")));
        Assert.Equal(0, fixedGain.Conflicts);
        Assert.Equal(0, adaptiveGain.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesDelaySignalInWaitDecision()
    {
        RunResult etaOnly = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            useObservedDelayInWaitDecision: false);
        RunResult withWaitSignal = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            useObservedDelayInWaitDecision: true);

        output.WriteLine(
            $"SORTING-CENTER-WAIT-SIGNAL,off," +
            $"{etaOnly.Completed},{etaOnly.Throughput:0.###}," +
            $"{etaOnly.WaitingRobotTicks},{etaOnly.Recoveries}," +
            $"{etaOnly.LeaseDeferred}," +
            $"{etaOnly.DelayInformedWaitDecisions}," +
            $"{etaOnly.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-WAIT-SIGNAL,on," +
            $"{withWaitSignal.Completed}," +
            $"{withWaitSignal.Throughput:0.###}," +
            $"{withWaitSignal.WaitingRobotTicks}," +
            $"{withWaitSignal.Recoveries}," +
            $"{withWaitSignal.LeaseDeferred}," +
            $"{withWaitSignal.DelayInformedWaitDecisions}," +
            $"{withWaitSignal.Conflicts}");
        Assert.Equal(0, etaOnly.Conflicts);
        Assert.Equal(0, withWaitSignal.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesObservedDelayLowerBoundAndUpperOnly()
    {
        RunResult lowerAndUpper = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            useObservedDelayInIdealEta: true);
        RunResult upperOnly = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            useObservedDelayInIdealEta: false);

        output.WriteLine(
            $"SORTING-CENTER-ETA-BOUND,lower-and-upper," +
            $"{lowerAndUpper.Completed}," +
            $"{lowerAndUpper.Throughput:0.###}," +
            $"{lowerAndUpper.WaitingRobotTicks}," +
            $"{lowerAndUpper.Recoveries}," +
            $"{lowerAndUpper.LeaseDeferred}," +
            $"{lowerAndUpper.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-ETA-BOUND,upper-only," +
            $"{upperOnly.Completed},{upperOnly.Throughput:0.###}," +
            $"{upperOnly.WaitingRobotTicks},{upperOnly.Recoveries}," +
            $"{upperOnly.LeaseDeferred},{upperOnly.Conflicts}");
        Assert.Equal(0, lowerAndUpper.Conflicts);
        Assert.Equal(0, upperOnly.Conflicts);
    }

    [Fact]
    public void SortingCenter_ComparesUpperOnlyDelayFeedback_SecondSeed()
    {
        RunResult noFeedback = Run(
            ShowcaseVenue.Default,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 0);
        RunResult upperOnly = Run(
            ShowcaseVenue.Default,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 100,
            useObservedDelayInIdealEta: false);

        output.WriteLine(
            $"SORTING-CENTER-UPPER-ONLY-SEED-20261215,off," +
            $"{noFeedback.Completed},{noFeedback.Throughput:0.###}," +
            $"{noFeedback.WaitingRobotTicks},{noFeedback.Recoveries}," +
            $"{noFeedback.LeaseDeferred},{noFeedback.Conflicts}");
        output.WriteLine(
            $"SORTING-CENTER-UPPER-ONLY-SEED-20261215,on," +
            $"{upperOnly.Completed},{upperOnly.Throughput:0.###}," +
            $"{upperOnly.WaitingRobotTicks},{upperOnly.Recoveries}," +
            $"{upperOnly.LeaseDeferred},{upperOnly.Conflicts}");
        Assert.Equal(0, noFeedback.Conflicts);
        Assert.Equal(0, upperOnly.Conflicts);
    }

    [Fact]
    public void SortingCenter_SamplesLeaseLifecycle()
    {
        RunResult result = Run(
            ShowcaseVenue.Default,
            seed: 20261214,
            enabled: true,
            useDynamicEta: true,
            observedDelayGainPercent: 0);

        output.WriteLine(
            $"LEASE-LIFECYCLE,{result.Completed},{result.Throughput:0.###}," +
            $"active={result.ActiveLeases}," +
            $"issued={result.LeaseIssued}," +
            $"renewed={result.LeaseRenewed}," +
            $"consumed={result.LeaseConsumed}," +
            $"revoked={result.LeaseRevoked}," +
            $"expired={result.LeaseExpired}," +
            $"deferred={result.LeaseDeferred}," +
            $"conflicts={result.Conflicts}");
        Assert.Equal(0, result.Conflicts);
        Assert.True(result.LeaseConsumed > 0);
        Assert.Equal(0, result.ActiveLeases);
        Assert.Equal(
            result.LeaseIssued,
            result.LeaseConsumed +
            result.LeaseRevoked +
            result.LeaseExpired +
            result.ActiveLeases);
    }

    [Fact]
    public void SortingCenter_ComparesLeaseConflictPrefixCandidate()
    {
        var samples = new List<(
            string Label,
            bool PrefixEnabled,
            RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool prefixEnabled in new[] { false, true })
            {
                samples.Add((
                    seed.ToString(
                        System.Globalization.CultureInfo.InvariantCulture),
                    prefixEnabled,
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableFarConflictPrefixAdmission:
                            prefixEnabled)));
            }
        }

        foreach ((string label, bool prefixEnabled, RunResult result)
                 in samples)
        {
            output.WriteLine(
                $"LEASE-CONFLICT-PREFIX,{label}," +
                $"arm={(prefixEnabled ? "prefix-on" : "prefix-off")}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"issued={result.LeaseIssued}," +
                $"renewed={result.LeaseRenewed}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"prefixTruncated={result.LeasePrefixTruncations}," +
                $"firstGate={FormatGateRejection(result.FirstGateRejection)}," +
                $"gateEvidence={result.FirstGateEvidence ?? "none"}," +
                $"conflicts={result.Conflicts}," +
                $"firstConflict={result.FirstConflict ?? "none"}");
        }
        foreach ((_, _, RunResult result) in samples)
        {
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesSelectiveLeasePriorityPreemption()
    {
        var samples = new List<(string Label, RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool selective in new[] { false, true })
            {
                samples.Add((
                    $"{seed}:{(selective ? "selective-on" : "selective-off")}",
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableSelectivePriorityPreemption:
                            selective)));
            }
        }

        foreach ((string label, RunResult result) in samples)
        {
            output.WriteLine(
                $"LEASE-SELECTIVE-PREEMPTION,{label}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"selectivePreemptions={result.SelectivePreemptions}," +
                $"conflicts={result.Conflicts}");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesCombinedLeaseConflictCandidates()
    {
        var samples = new List<(string Label, RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool combined in new[] { false, true })
            {
                samples.Add((
                    $"{seed}:{(combined ? "combined-on" : "baseline")}",
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableFarConflictPrefixAdmission: combined,
                        enableSelectivePriorityPreemption: combined)));
            }
        }

        foreach ((string label, RunResult result) in samples)
        {
            output.WriteLine(
                $"LEASE-COMBINED-CANDIDATES,{label}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"prefixTruncated={result.LeasePrefixTruncations}," +
                $"selectivePreemptions={result.SelectivePreemptions}," +
                $"conflicts={result.Conflicts}");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesAdaptiveLeaseConflictResolution()
    {
        var samples = new List<(string Label, RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool adaptive in new[] { false, true })
            {
                samples.Add((
                    $"{seed}:{(adaptive ? "adaptive-on" : "baseline")}",
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableAdaptiveLeaseConflictResolution:
                            adaptive)));
            }
        }

        foreach ((string label, RunResult result) in samples)
        {
            output.WriteLine(
                $"LEASE-ADAPTIVE-CONFLICT,{label}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"prefixTruncated={result.LeasePrefixTruncations}," +
                $"selectivePreemptions={result.SelectivePreemptions}," +
                $"conflicts={result.Conflicts}");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesConflictAwareLeaseRerouting()
    {
        var samples = new List<(string Label, RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool rerouting in new[] { false, true })
            {
                samples.Add((
                    $"{seed}:{(rerouting ? "reroute-on" : "baseline")}",
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableConflictAwareRerouting: rerouting,
                        maxConflictReroutesPerGoal: 1)));
            }
        }

        foreach ((string label, RunResult result) in samples)
        {
            output.WriteLine(
                $"LEASE-CONFLICT-REROUTE,{label}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"eventAttempts={result.EventReplanAttempts}," +
                $"eventInstalled={result.EventReplanInstalled}," +
                $"eventRejected={result.EventReplanRejected}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"conflicts={result.Conflicts}");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesInitialLeaseAwareRouteSelection()
    {
        var samples = new List<(string Label, RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool leaseAware in new[] { false, true })
            {
                samples.Add((
                    $"{seed}:{(leaseAware ? "lease-aware-on" : "baseline")}",
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableInitialLeaseAwareRouteSelection:
                            leaseAware)));
            }
        }

        foreach ((string label, RunResult result) in samples)
        {
            output.WriteLine(
                $"LEASE-AWARE-ROUTE-SELECTION,{label}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"routeSelections={result.LeaseAwareRouteSelections}," +
                $"conflicts={result.Conflicts}");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesJointLeaseAwareRouteSelection()
    {
        var samples = new List<(string Label, RunResult Result)>();
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (bool joint in new[] { false, true })
            {
                samples.Add((
                    $"{seed}:{(joint ? "joint-on" : "baseline")}",
                    Run(
                        ShowcaseVenue.Default,
                        seed: seed,
                        enabled: true,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        enableJointLeaseAwareRouteSelection: joint,
                        maxJointLeaseRouteRobots: 6)));
            }
        }

        foreach ((string label, RunResult result) in samples)
        {
            output.WriteLine(
                $"LEASE-JOINT-ROUTE-SELECTION,{label}," +
                $"completed={result.Completed}," +
                $"throughput={result.Throughput:0.###}," +
                $"wait={result.WaitingRobotTicks}," +
                $"recovery={result.Recoveries}," +
                $"plans={result.PathPlans}," +
                $"deferred={result.LeaseDeferred}," +
                $"gateRejected={result.LeaseGateRejections}," +
                $"jointSelections={result.JointLeaseAwareRouteSelections}," +
                $"maxJointRobots={result.MaxJointRouteRobotsEvaluated}," +
                $"combinations={result.JointRouteCombinationsEvaluated}," +
                $"conflicts={result.Conflicts}");
            Assert.Equal(0, result.Conflicts);
            Assert.True(result.Completed > 0);
        }
    }

    [Fact]
    public void SortingCenter_ComparesLeaseHorizons1_2_4()
    {
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (int? horizon in new int?[] { null, 1, 2, 4 })
            {
                RunResult result = Run(
                    ShowcaseVenue.Default,
                    seed: seed,
                    enabled: horizon is not null,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: horizon ?? 4);
                output.WriteLine(
                    $"LEASE-HORIZON,{seed}:{(horizon is null ? "off" : horizon)}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void Warehouses_CompareLeaseOffAndHorizon1()
    {
        foreach (string venueId in new[]
                 {
                     "warehouse-a",
                     "warehouse-b",
                     "warehouse-c",
                 })
        {
            ShowcaseVenue venue = FindSelectableVenue(venueId);
            foreach (int? horizon in new int?[] { null, 1 })
            {
                RunResult result = Run(
                    venue,
                    seed: 20261215,
                    enabled: horizon is not null,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: horizon ?? 1);
                output.WriteLine(
                    $"WAREHOUSE-LEASE-HORIZON,{venueId}:" +
                    $"{(horizon is null ? "off" : "h1")}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void SortingCenter_ComparesContentionAdaptiveLeaseHorizon()
    {
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach ((string label, bool enabled, bool adaptive,
                      int maxAdaptiveTicks) in new[]
                     {
                         ("off", false, false, 0),
                         ("fixed4", true, false, 0),
                         ("adaptive-unlimited", true, true, 0),
                         ("adaptive-max8", true, true, 8),
                         ("adaptive-max24", true, true, 24),
                         ("adaptive-max64", true, true, 64),
                     })
            {
                RunResult result = Run(
                    ShowcaseVenue.Default,
                    seed: seed,
                    enabled: enabled,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: 4,
                    enableContentionAdaptiveHorizon: adaptive,
                    contendedHorizonCells: 1,
                    maxContendedHorizonTicks: maxAdaptiveTicks);
                output.WriteLine(
                    $"LEASE-ADAPTIVE-HORIZON,{seed}:{label}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"contendedTicks={result.ContendedHorizonTicks}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void Warehouses_CompareContentionAdaptiveLeaseHorizon()
    {
        foreach (string venueId in new[]
                 {
                     "warehouse-a",
                     "warehouse-b",
                     "warehouse-c",
                 })
        {
            ShowcaseVenue venue = FindSelectableVenue(venueId);
            foreach (bool adaptive in new[] { false, true })
            {
                RunResult result = Run(
                    venue,
                    seed: 20261215,
                    enabled: true,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: 4,
                    enableContentionAdaptiveHorizon: adaptive,
                    contendedHorizonCells: 1);
                output.WriteLine(
                    $"WAREHOUSE-ADAPTIVE-HORIZON,{venueId}:" +
                    $"{(adaptive ? "adaptive4to1" : "fixed4")}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"contendedTicks={result.ContendedHorizonTicks}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void SortingCenter_ComparesContentionHorizonCooldown()
    {
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (int cooldown in new[] { 0, 8, 24, 64 })
            {
                RunResult result = Run(
                    ShowcaseVenue.Default,
                    seed: seed,
                    enabled: true,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: 4,
                    enableContentionAdaptiveHorizon:
                        cooldown > 0,
                    contendedHorizonCells: 1,
                    contendedHorizonCooldownTicks: cooldown);
                output.WriteLine(
                    $"LEASE-ADAPTIVE-COOLDOWN,{seed}:{cooldown}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"contendedTicks={result.ContendedHorizonTicks}," +
                    $"cooldownBlocked={result.ContendedCooldownBlockedTicks}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void SortingCenter_ComparesProgressDrivenLeaseHorizon()
    {
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach ((string label, bool enabled, bool global,
                      bool progressDriven) in new[]
                     {
                         ("off", false, false, false),
                         ("fixed4", true, false, false),
                         ("global-adaptive", true, true, false),
                         ("progress-driven", true, false, true),
                     })
            {
                RunResult result = Run(
                    ShowcaseVenue.Default,
                    seed: seed,
                    enabled: enabled,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: 4,
                    enableContentionAdaptiveHorizon: global,
                    contendedHorizonCells: 1,
                    enableProgressDrivenHorizon: progressDriven,
                    minProgressStalledConflictRobots: 1);
                output.WriteLine(
                    $"LEASE-PROGRESS-HORIZON,{seed}:{label}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                    $"gateRejected={result.LeaseGateRejections}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void SortingCenter_ComparesProgressConflictDensityThresholds()
    {
        foreach (int seed in new[] { 20261214, 20261215 })
        {
            foreach (int threshold in new[] { 0, 1, 2, 3, 4 })
            {
                RunResult result = Run(
                    ShowcaseVenue.Default,
                    seed: seed,
                    enabled: true,
                    useDynamicEta: true,
                    observedDelayGainPercent: 0,
                    horizonCells: 4,
                    contendedHorizonCells: 1,
                    enableProgressDrivenHorizon: threshold > 0,
                    minProgressStalledConflictRobots:
                        threshold > 0 ? threshold : 1);
                output.WriteLine(
                    $"LEASE-PROGRESS-DENSITY,{seed}:" +
                    $"{(threshold == 0 ? "fixed4" : threshold)}," +
                    $"completed={result.Completed}," +
                    $"throughput={result.Throughput:0.###}," +
                    $"wait={result.WaitingRobotTicks}," +
                    $"recovery={result.Recoveries}," +
                    $"plans={result.PathPlans}," +
                    $"deferred={result.LeaseDeferred}," +
                    $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                    $"maxObserved={result.MaxProgressStalledConflictRobots}," +
                    $"conflicts={result.Conflicts}");
                Assert.Equal(0, result.Conflicts);
                Assert.True(result.Completed > 0);
            }
        }
    }

    [Fact]
    public void Warehouses_CompareProgressHorizonThreshold3()
    {
        foreach (string venueId in new[]
                 {
                     "warehouse-a",
                     "warehouse-b",
                     "warehouse-c",
                 })
        {
            ShowcaseVenue venue = FindSelectableVenue(venueId);
            foreach (int seed in new[] { 20261214, 20261215 })
            {
                foreach (bool enabled in new[] { false, true })
                {
                    RunResult result = Run(
                        venue,
                        seed: seed,
                        enabled: enabled,
                        useDynamicEta: true,
                        observedDelayGainPercent: 0,
                        horizonCells: 4,
                        contendedHorizonCells: 1,
                        enableProgressDrivenHorizon: enabled,
                        minProgressStalledConflictRobots: 3);
                    output.WriteLine(
                        $"WAREHOUSE-PROGRESS-H3,{venueId}:{seed}:" +
                        $"{(enabled ? "progress-h3" : "off")}," +
                        $"completed={result.Completed}," +
                        $"throughput={result.Throughput:0.###}," +
                        $"wait={result.WaitingRobotTicks}," +
                        $"recovery={result.Recoveries}," +
                        $"plans={result.PathPlans}," +
                        $"deferred={result.LeaseDeferred}," +
                        $"progressShrinks={result.ProgressDrivenHorizonShrinks}," +
                        $"maxObserved={result.MaxProgressStalledConflictRobots}," +
                        $"conflicts={result.Conflicts}");
                    Assert.Equal(0, result.Conflicts);
                    Assert.True(result.Completed > 0);
                }
            }
        }
    }

    [Fact]
    public void WarehouseB_ComparesActivationOffset0And4()
    {
        ShowcaseVenue warehouseA =
            FindSelectableVenue("warehouse-a");
        ShowcaseVenue venue =
            FindSelectableVenue("warehouse-b");
        Assert.NotEqual(
            GridMapFingerprint.Compute(warehouseA.Map),
            GridMapFingerprint.Compute(venue.Map));
        RunResult offset0 = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            activationOffsetTicks: 0);
        RunResult offset4 = Run(
            venue,
            seed: 20261215,
            enabled: true,
            useDynamicEta: true,
            activationOffsetTicks: 4);

        output.WriteLine(
            $"WAREHOUSE-B-OFFSET,0,{offset0.Completed}," +
            $"{offset0.Throughput:0.###}," +
            $"{offset0.WaitingRobotTicks},{offset0.Recoveries}," +
            $"{offset0.LeaseDeferred},{offset0.Conflicts}");
        output.WriteLine(
            $"WAREHOUSE-B-OFFSET,4,{offset4.Completed}," +
            $"{offset4.Throughput:0.###}," +
            $"{offset4.WaitingRobotTicks},{offset4.Recoveries}," +
            $"{offset4.LeaseDeferred},{offset4.Conflicts}");
        output.WriteLine(
            DescribeFirstRouteDivergence(
                offset0,
                offset4,
                "WAREHOUSE-B"));
        Assert.Equal(0, offset0.Conflicts);
        Assert.Equal(0, offset4.Conflicts);
    }

    private static string DescribeFirstRouteDivergence(
        RunResult fixedRun,
        RunResult dynamicRun,
        string venueLabel)
    {
        foreach (DeadlockCycleRecoveryObservation fixedObservation in
                 fixedRun.RecoveryObservations.OrderBy(item => item.Tick))
        {
            DeadlockCycleRecoveryObservation? dynamicObservation =
                dynamicRun.RecoveryObservations
                    .Where(item =>
                        Math.Abs(item.Tick - fixedObservation.Tick) <= 10)
                    .OrderBy(item =>
                        Math.Abs(item.Tick - fixedObservation.Tick))
                    .ThenBy(item => item.Tick)
                    .FirstOrDefault();
            if (dynamicObservation is null)
            {
                continue;
            }

            foreach (DeadlockCycleRobotRecoveryObservation fixedRobot in
                     fixedObservation.Robots)
            {
                DeadlockCycleRobotRecoveryObservation? dynamicRobot =
                    dynamicObservation.Robots.FirstOrDefault(item =>
                        item.RobotId == fixedRobot.RobotId);
                if (dynamicRobot is null ||
                    fixedRobot.RemainingPath.SequenceEqual(
                        dynamicRobot.RemainingPath))
                {
                    continue;
                }

                return $"{venueLabel}-ROUTE-DIVERGENCE," +
                    $"{fixedObservation.Tick}," +
                    $"{fixedRobot.RobotId}," +
                    $"fixedCycle={string.Join('>', fixedObservation.RobotIds)}," +
                    $"dynamicCycle={string.Join('>', dynamicObservation.RobotIds)}," +
                    $"fixedPath={FormatPath(fixedRobot.RemainingPath)}," +
                    $"dynamicPath={FormatPath(dynamicRobot.RemainingPath)}";
            }
        }

        DeadlockCycleRecoveryObservation[] fixedSequence =
            fixedRun.RecoveryObservations
                .OrderBy(item => item.Tick)
                .ToArray();
        DeadlockCycleRecoveryObservation[] dynamicSequence =
            dynamicRun.RecoveryObservations
                .OrderBy(item => item.Tick)
                .ToArray();
        int commonCount = Math.Min(
            fixedSequence.Length,
            dynamicSequence.Length);
        for (int index = 0; index < commonCount; index++)
        {
            string[] fixedMembers = fixedSequence[index].RobotIds
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            string[] dynamicMembers = dynamicSequence[index].RobotIds
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToArray();
            if (!fixedMembers.SequenceEqual(
                    dynamicMembers,
                    StringComparer.Ordinal))
            {
                return $"{venueLabel}-CYCLE-ORDER-DIVERGENCE," +
                    $"{index}," +
                    $"fixedTick={fixedSequence[index].Tick}," +
                    $"fixedCycle={string.Join('>', fixedMembers)}," +
                    $"dynamicTick={dynamicSequence[index].Tick}," +
                    $"dynamicCycle={string.Join('>', dynamicMembers)}";
            }
        }

        return $"{venueLabel}-ROUTE-DIVERGENCE,none";
    }

    private static string FormatPath(
        IReadOnlyList<GridPosition> path) =>
        string.Join(
            '>',
            path.Take(12).Select(cell =>
                $"{cell.Row},{cell.Column}"));

    private static string FormatGateRejection(
        TimeWindowLeaseGateRejection? rejection) =>
        rejection is null
            ? "none"
            : $"{rejection.RobotId}@{rejection.Tick}:" +
              $"{rejection.Cell.Row},{rejection.Cell.Column}:" +
              $"rev={rejection.PathRevision}";

    private static ShowcaseVenue FindSelectableVenue(string id) =>
        ShowcaseVenue.Selectable.Single(venue =>
            string.Equals(
                venue.Id,
                id,
                StringComparison.Ordinal));

    private static RunResult Run(
        ShowcaseVenue venue,
        int seed,
        bool enabled,
        bool useDynamicEta = true,
        int validityTicks = 5,
        int activationOffsetTicks = 0,
        int observedDelayGainPercent = 0,
        int observedDelayLowGainPercent = 0,
        int observedDelayAdaptiveThresholdTicks = 10,
        bool useObservedDelayInWaitDecision = false,
        bool useObservedDelayInIdealEta = false,
        bool enableFarConflictPrefixAdmission = false,
        bool enableSelectivePriorityPreemption = false,
        bool enableAdaptiveLeaseConflictResolution = false,
        bool enableConflictAwareRerouting = false,
        int maxConflictReroutesPerGoal = 1,
        bool enableInitialLeaseAwareRouteSelection = false,
        bool enableJointLeaseAwareRouteSelection = false,
        int maxJointLeaseRouteRobots = 6,
        int horizonCells = 4,
        bool enableContentionAdaptiveHorizon = false,
        int contendedHorizonCells = 1,
        int maxContendedHorizonTicks = 0,
        int contendedHorizonCooldownTicks = 0,
        bool enableProgressDrivenHorizon = false,
        int minProgressStalledConflictRobots = 3,
        bool enablePressureDrivenLeaseSuspension = false,
        int minPressureLeaseDeferredRobots = 3,
        int minPressureLeaseDeferredTicks = 1,
        int pressureLeaseSuspensionTicks = 100,
        int pressureLeaseSuspensionProbeTicks = 0,
        int robotCount = 20,
        List<RunTickObservation>? observations = null,
        List<TaskOutcomeObservation>? taskOutcomes = null,
        ITaskAssignmentPolicy? assignmentPolicy = null)
    {
        using SortingScenario scenario =
            ScenarioCompositionRoot.CreateSortingScenario(
                venue,
                robotCount: robotCount,
                SortingScenario.DefaultAccelerationMps2,
                SortingScenario.DefaultAngularSpeedDegPerSec,
                AlgorithmProfile.SortingApplicationDefault,
                initialPlacementOptions:
                    new InitialRobotPlacementOptions(
                        InitialRobotPlacementMode.StratifiedByWorkArea,
                        seed),
                assignmentPolicy: assignmentPolicy,
                scenarioTuning: new ScenarioTuningOptions(
                    EnableTimeWindowLease: enabled,
                    RealtimeEtaShadow: new RealtimeEtaShadowOptions(
                        ObservedDelayGainPercent:
                            observedDelayGainPercent,
                        ObservedDelayLowGainPercent:
                            observedDelayLowGainPercent,
                        ObservedDelayAdaptiveThresholdTicks:
                            observedDelayAdaptiveThresholdTicks,
                        UseObservedDelayInIdealEta:
                            useObservedDelayInIdealEta,
                        UseObservedDelayInWaitDecision:
                            useObservedDelayInWaitDecision),
                    TimeWindowLease: new TimeWindowLeaseOptions(
                        HorizonCells: horizonCells,
                        SafetyBufferTicks: 2,
                        ValidityTicks: validityTicks,
                        ActivationOffsetTicks:
                            activationOffsetTicks,
                        UseDynamicEta: useDynamicEta,
                        EnableFarConflictPrefixAdmission:
                            enableFarConflictPrefixAdmission,
                        EnableSelectivePriorityPreemption:
                            enableSelectivePriorityPreemption,
                        EnableAdaptiveLeaseConflictResolution:
                            enableAdaptiveLeaseConflictResolution,
                        EnableConflictAwareRerouting:
                            enableConflictAwareRerouting,
                        MaxConflictReroutesPerGoal:
                            maxConflictReroutesPerGoal,
                        EnableInitialLeaseAwareRouteSelection:
                            enableInitialLeaseAwareRouteSelection,
                        EnableJointLeaseAwareRouteSelection:
                            enableJointLeaseAwareRouteSelection,
                        MaxJointLeaseRouteRobots:
                            maxJointLeaseRouteRobots,
                        EnableContentionAdaptiveHorizon:
                            enableContentionAdaptiveHorizon,
                        ContendedHorizonCells:
                            contendedHorizonCells,
                        MaxContendedHorizonTicks:
                            maxContendedHorizonTicks,
                        ContendedHorizonCooldownTicks:
                            contendedHorizonCooldownTicks,
                        EnableProgressDrivenHorizon:
                            enableProgressDrivenHorizon,
                        MinProgressStalledConflictRobots:
                            minProgressStalledConflictRobots,
                        EnablePressureDrivenLeaseSuspension:
                            enablePressureDrivenLeaseSuspension,
                        MinPressureLeaseDeferredRobots:
                            minPressureLeaseDeferredRobots,
                        MinPressureLeaseDeferredTicks:
                            minPressureLeaseDeferredTicks,
                        PressureLeaseSuspensionTicks:
                            pressureLeaseSuspensionTicks,
                        PressureLeaseSuspensionProbeTicks:
                            pressureLeaseSuspensionProbeTicks)));
        scenario.ConfigureAutoIssue(false);
        IReadOnlyList<Station> pickups =
            scenario.Stations.GetByKind(StationKind.Pickup);
        IReadOnlyList<Station> drops =
            scenario.Stations.GetByKind(StationKind.Drop);
        var tasks = new List<SortingTask>(40);
        for (int index = 0; index < 40; index++)
        {
            tasks.Add(scenario.Dispatcher.CreateTask(
                pickups[index % pickups.Count].Id,
                drops[(index + 1) % drops.Count].Id,
                0.0));
        }

        var supervisor = new InvariantSupervisor();
        int conflicts = 0;
        string? firstConflict = null;
        TimeWindowLeaseGateRejection? firstGateRejection = null;
        string? firstGateEvidence = null;
        for (int tick = 0; tick < TickLimit; tick++)
        {
            int gateRejectionsBefore =
                scenario.TimeWindowLeaseScheduler?
                    .ReservationGateRejectionCount ?? 0;
            FleetSnapshot fleetBeforeStep =
                scenario.Fleet.GetSnapshot();
            TimeWindowLease[] leasesBeforeStep =
                scenario.TimeWindowLeaseScheduler?.LeaseTable
                    .CaptureLeases()
                    .ToArray()
                ?? Array.Empty<TimeWindowLease>();
            scenario.Step();
            if (observations is not null)
            {
                FleetRuntimeMetrics tickMetrics =
                    scenario.Fleet.GetRuntimeMetrics();
                TimeWindowLeaseRuntimeSnapshot? leaseSnapshot =
                    scenario.TimeWindowLeaseScheduler?
                        .CaptureRuntimeSnapshot();
                FleetSnapshot tickFleet =
                    scenario.Fleet.GetSnapshot();
                string suspendedRobotPositions =
                    leaseSnapshot is null
                        ? string.Empty
                        : string.Join(
                            '|',
                            leaseSnapshot.Robots
                                .Where(robot =>
                                    robot.LeaseSuspendedUntilTick is
                                        long until &&
                                    until > tick)
                                .Select(robot =>
                                {
                                    AgvSnapshot? agv =
                                        tickFleet.Robots.FirstOrDefault(
                                            candidate =>
                                                string.Equals(
                                                    candidate.RobotId,
                                                    robot.RobotId,
                                                    StringComparison.Ordinal));
                                    return agv is null
                                        ? $"{robot.RobotId}@missing"
                                        : $"{robot.RobotId}@" +
                                          $"{agv.Value.Cell.Row}," +
                                          $"{agv.Value.Cell.Column}:" +
                                          $"path{agv.Value.RemainingPath.Count}:" +
                                          $"{agv.Value.State}";
                                }));
                string nonTerminalTasks = string.Join(
                    '|',
                    tasks
                        .Where(task => !task.IsTerminal)
                        .Select(task =>
                        {
                            AgvSnapshot? assigned = tickFleet.Robots
                                .FirstOrDefault(candidate =>
                                    string.Equals(
                                        candidate.RobotId,
                                        task.AssignedRobotId,
                                        StringComparison.Ordinal));
                            string taskState = task.AssignedRobotId is null
                                ? $"{task.TaskId}:{task.State}:" +
                                  $"{task.PickupStationId}>{task.DropStationId}:" +
                                  $"stalled=" +
                                  $"{Math.Max(0, tickMetrics.SimulatedSeconds - task.ProgressSeconds):0.###}"
                                : $"{task.TaskId}:{task.State}:" +
                                  $"{task.AssignedRobotId}:" +
                                  $"{task.PickupStationId}>{task.DropStationId}:" +
                                  $"stalled=" +
                                  $"{Math.Max(0, tickMetrics.SimulatedSeconds - task.ProgressSeconds):0.###}:" +
                                  (assigned is null
                                      ? "robot=missing"
                                      : $"cell={assigned.Value.Cell.Row}," +
                                        $"{assigned.Value.Cell.Column}:" +
                                        $"robotState={assigned.Value.State}:" +
                                        $"path={assigned.Value.RemainingPath.Count}");
                            return taskState;
                        }));
                observations.Add(new RunTickObservation(
                    tick,
                    tasks.Count(task =>
                        task.State == TaskState.Completed),
                    tasks.Count(task =>
                        task.State == TaskState.Failed),
                    tickMetrics.WaitingRobotTicks,
                    tickMetrics.PathPlanningCount,
                    tickMetrics.DeadlockRecoveryCount,
                    leaseSnapshot?.DeferredConflictCount ?? 0,
                    leaseSnapshot?.ReservationGateRejectionCount ?? 0,
                    leaseSnapshot?.LeaseSuspensionActivationCount ?? 0,
                    leaseSnapshot?.LeaseSuspensionReentryCount ?? 0,
                    leaseSnapshot?
                        .CurrentPressureLeaseDeferredRobotCount ?? 0,
                    leaseSnapshot?.CurrentLeaseSuspendedRobotCount ?? 0,
                    suspendedRobotPositions,
                    nonTerminalTasks));
            }
            if (firstGateRejection is null &&
                scenario.TimeWindowLeaseScheduler is { } scheduler &&
                scheduler.ReservationGateRejectionCount >
                    gateRejectionsBefore &&
                scheduler.LastReservationGateRejection is
                    { } gateRejection)
            {
                firstGateRejection = gateRejection;
                AgvSnapshot rejectedRobot =
                    fleetBeforeStep.Robots.Single(robot =>
                        string.Equals(
                            robot.RobotId,
                            gateRejection.RobotId,
                            StringComparison.Ordinal));
                firstGateEvidence =
                    $"state={rejectedRobot.State}," +
                    $"current={rejectedRobot.Cell.Row},{rejectedRobot.Cell.Column}," +
                    $"remaining={FormatPath(rejectedRobot.RemainingPath)}," +
                    $"leasesBefore={string.Join(';', leasesBeforeStep
                        .Where(lease => string.Equals(
                            lease.RobotId,
                            gateRejection.RobotId,
                            StringComparison.Ordinal))
                        .Select(lease =>
                            $"{lease.Cell.Row},{lease.Cell.Column}:" +
                            $"{lease.StartTick}-{lease.EndTick}:" +
                            $"valid={lease.ValidUntilTick}:" +
                            $"rev={lease.PathRevision}:v{lease.Version}"))}";
            }
            FleetSnapshot snapshot = scenario.Fleet.GetSnapshot();
            IReadOnlyList<InvariantViolation> violations =
                supervisor.Check(snapshot);
            conflicts += violations.Count;
            if (firstConflict is null && violations.Count > 0)
            {
                InvariantViolation violation = violations[0];
                firstConflict =
                    $"{violation.TickCount}:{violation.Code}:" +
                    $"{violation.RobotIds.FirstOrDefault() ?? "-"}";
            }
            if (tasks.All(task => task.IsTerminal))
            {
                break;
            }
        }

        FleetRuntimeMetrics metrics =
            scenario.Fleet.GetRuntimeMetrics();
        int completed = tasks.Count(task =>
            task.State == TaskState.Completed);
        TimeWindowLeaseDiagnostics lease =
            scenario.TimeWindowLeaseScheduler?.LeaseTable
                .CaptureDiagnostics() ??
            new TimeWindowLeaseDiagnostics(0, 0, 0, 0, 0, 0);
        DeadlockCycleRecoveryObservation[] recoveryObservations =
            scenario.Fleet
                .CaptureDeadlockCycleRecoveryObservations()
                .ToArray();
        ObservedEtaDelayDiagnostics delayDiagnostics =
            scenario.Fleet.CaptureObservedEtaDelayDiagnostics();
        taskOutcomes?.AddRange(tasks.Select(task =>
            new TaskOutcomeObservation(
                task.TaskId,
                task.PickupStationId,
                task.DropStationId,
                task.State,
                task.AssignedRobotId,
                task.StartedSeconds,
                task.FinishedSeconds,
                task.CycleSeconds,
                task.ExecutionReassignmentCount)));
        return new RunResult(
            venue.Id,
            enabled,
            completed,
            tasks.Count(task => task.State == TaskState.Failed),
            metrics.SimulatedSeconds > 0.0
                ? completed / (metrics.SimulatedSeconds / 60.0)
                : 0.0,
            metrics.WaitingRobotTicks,
            metrics.DeadlockRecoveryCount,
            metrics.PathPlanningCount,
            metrics.EventReplanAttemptCount,
            metrics.EventReplanInstalledCount,
            metrics.EventReplanQualityRejectedCount,
            lease.IssuedCount,
            lease.RenewedCount,
            lease.ActiveLeaseCount,
            lease.ConsumedCount,
            lease.RevokedCount,
            lease.ExpiredCount,
            scenario.TimeWindowLeaseScheduler?.DeferredConflictCount ?? 0,
            scenario.TimeWindowLeaseScheduler?.ReservationGateRejectionCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .ConflictPrefixTruncationCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .SelectivePriorityPreemptionCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .LeaseAwareRouteSelectionCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .JointLeaseAwareRouteSelectionCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .MaxJointLeaseRouteRobotsEvaluated ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .JointLeaseRouteCombinationEvaluationCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .CaptureRuntimeSnapshot()
                .ContendedHorizonTickCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .ContendedHorizonCooldownBlockedTickCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .ProgressDrivenHorizonShrinkCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .MaxProgressStalledConflictRobotsObserved ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .LeaseSuspensionActivationCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .LeaseSuspensionReentryCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .LeaseSuspensionEarlyReentryCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .LeaseSuspensionAdmissionBypassCount ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .MaxPressureLeaseDeferredRobotsObserved ?? 0,
            scenario.TimeWindowLeaseScheduler?
                .CurrentLeaseSuspendedRobotCount ?? 0,
            firstGateRejection,
            firstGateEvidence,
            delayDiagnostics.MaximumObservedDelayTicks,
            Array.AsReadOnly(delayDiagnostics.Robots.ToArray()),
            metrics.ObservedDelayInformedWaitDecisionCount,
            metrics.ObservedDelayInformedWaitTicks,
            Array.AsReadOnly(recoveryObservations),
            Array.AsReadOnly(
                recoveryObservations
                    .Select(observation =>
                        $"{observation.Tick}:" +
                        $"{string.Join('>', observation.RobotIds)}" +
                        $":{observation.VictimRobotId ?? "-"}")
                    .ToArray()),
            conflicts,
            firstConflict);
    }

    private sealed record RunResult(
        string Venue,
        bool Enabled,
        int Completed,
        int Failed,
        double Throughput,
        long WaitingRobotTicks,
        int Recoveries,
        int PathPlans,
        int EventReplanAttempts,
        int EventReplanInstalled,
        int EventReplanRejected,
        int LeaseIssued,
        int LeaseRenewed,
        int ActiveLeases,
        int LeaseConsumed,
        int LeaseRevoked,
        int LeaseExpired,
        int LeaseDeferred,
        int LeaseGateRejections,
        int LeasePrefixTruncations,
        int SelectivePreemptions,
        int LeaseAwareRouteSelections,
        int JointLeaseAwareRouteSelections,
        int MaxJointRouteRobotsEvaluated,
        long JointRouteCombinationsEvaluated,
        long ContendedHorizonTicks,
        long ContendedCooldownBlockedTicks,
        long ProgressDrivenHorizonShrinks,
        int MaxProgressStalledConflictRobots,
        long LeaseSuspensionActivations,
        long LeaseSuspensionReentries,
        long LeaseSuspensionEarlyReentries,
        long LeaseSuspensionBypasses,
        int MaxPressureDeferredRobots,
        int CurrentSuspendedRobots,
        TimeWindowLeaseGateRejection? FirstGateRejection,
        string? FirstGateEvidence,
        long MaximumObservedDelayTicks,
        IReadOnlyList<RobotObservedEtaDelayDiagnostic> ObservedEtaRobots,
        int DelayInformedWaitDecisions,
        long DelayInformedWaitTicks,
        IReadOnlyList<DeadlockCycleRecoveryObservation>
            RecoveryObservations,
        IReadOnlyList<string> RecoveryEvents,
        int Conflicts,
        string? FirstConflict);

    private sealed record RunTickObservation(
        int Tick,
        int Completed,
        int Failed,
        long WaitingRobotTicks,
        int PathPlans,
        int Recoveries,
        int Deferred,
        int GateRejections,
        long SuspensionActivations,
        long ReentryCount,
        int CurrentPressureCandidates,
        int CurrentSuspendedRobots,
        string SuspendedRobotPositions,
        string NonTerminalTasks);

    private sealed record TaskOutcomeObservation(
        string TaskId,
        string PickupStationId,
        string DropStationId,
        TaskState State,
        string? AssignedRobotId,
        double? StartedSeconds,
        double? FinishedSeconds,
        double? CycleSeconds,
        int ExecutionReassignmentCount);
}
