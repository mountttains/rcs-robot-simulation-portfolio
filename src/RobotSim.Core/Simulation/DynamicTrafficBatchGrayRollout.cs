using RobotSim.Core.Map;
using RobotSim.Core.Sites;
using RobotSim.Core.Traffic;

namespace RobotSim.Core.Simulation;

/// <summary>
/// 分拣中心20–30车的显式可观测灰度配置。未显式请求或场地不匹配时返回null，
/// 调用方继续使用原交通基线，不在运行时推断控制域。
/// </summary>
public static class DynamicTrafficBatchGrayRollout
{
    public const string CommandLineSwitch = "--traffic-batch-gray";
    public const string DisableCommandLineSwitch =
        "--disable-traffic-batch-gray";
    public const string FortyRobotCommandLineSwitch =
        "--traffic-batch-40-gray";
    public const string DisableFortyRobotCommandLineSwitch =
        "--disable-traffic-batch-40-gray";
    public const string LeafWaiterShrinkGrayCommandLineSwitch =
        "--traffic-leaf-waiter-shrink-gray";
    public const string DisableLeafWaiterShrinkGrayCommandLineSwitch =
        "--disable-traffic-leaf-waiter-shrink-gray";
    public const string SortingCenterVenueId = "sorting-center";

    public static bool IsEnabledByArguments(
        IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return !args.Any(item => string.Equals(
            item,
            DisableCommandLineSwitch,
            StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsFortyRobotEnabledByArguments(
        IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return !args.Any(item => string.Equals(
                item,
                DisableFortyRobotCommandLineSwitch,
                StringComparison.OrdinalIgnoreCase));
    }

    public static bool IsLeafWaiterShrinkEnabledByArguments(
        IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        return !args.Any(item => string.Equals(
                item,
                DisableLeafWaiterShrinkGrayCommandLineSwitch,
                StringComparison.OrdinalIgnoreCase));
    }

    public static bool UsesBlockedRequesterTailShrink(
        ShowcaseVenue venue,
        int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        return robotCount == 20
            && string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal);
    }

    public static DynamicTrafficBatchProgressionOptions? Resolve(
        bool requested,
        ShowcaseVenue venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }

        GridPosition[] corridor =
        {
            new(14, 3),
            new(15, 3),
            new(16, 3),
        };
        if (corridor.Any(cell => !venue.Map.IsWalkable(cell)))
        {
            return null;
        }
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: "gray-sorting-center-r14-16",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 20,
            MaximumRobotCount: 30,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            });
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveFortyRobot(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 40
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }

        GridPosition[] corridor =
        {
            new(14, 3),
            new(15, 3),
            new(16, 3),
        };
        if (corridor.Any(cell => !venue.Map.IsWalkable(cell)))
        {
            return null;
        }
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: "gray-sorting-center-40-r14-16-direction-claim",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 40,
            MaximumRobotCount: 40,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            },
            RegisterPreEntryDirectionClaim: true);
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveTwentyRobot(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 20
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }
        GridPosition[] corridor =
        {
            new(3, 3),
            new(4, 3),
            new(5, 3),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: "gray-sorting-center-20-r3-5",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 20,
            MaximumRobotCount: 20,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            });
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveFortyEfficiency(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 40
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }
        GridPosition[] corridor =
        {
            new(19, 3),
            new(20, 3),
            new(21, 3),
            new(22, 3),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: "gray-sorting-center-40-r19-22-claim",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 40,
            MaximumRobotCount: 40,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            },
            RegisterPreEntryDirectionClaim: true);
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveThirtyEfficiency(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 30
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }
        GridPosition[] corridor =
        {
            new(19, 3),
            new(20, 3),
            new(21, 3),
            new(22, 3),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: "gray-sorting-center-30-r19-22",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 30,
            MaximumRobotCount: 30,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            });
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveThirtyEfficiencyLeafWaiterShrink(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        DynamicTrafficBatchProgressionOptions? resolved =
            ResolveThirtyEfficiency(
                requested,
                venue,
                robotCount);
        return resolved is null
            ? null
            : resolved with
            {
                BlockedRequesterTailShrinkOnlyForLeafWaiter = true,
            };
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveFortyEfficiencyLeafWaiterShrink(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        DynamicTrafficBatchProgressionOptions? resolved =
            ResolveFortyEfficiency(
                requested,
                venue,
                robotCount);
        return resolved is null
            ? null
            : resolved with
            {
                BlockedRequesterTailShrinkOnlyForLeafWaiter = true,
            };
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveFiftyEfficiencyLeafWaiterShrink(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 50
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }
        GridPosition[] corridor =
        {
            new(19, 3),
            new(20, 3),
            new(21, 3),
            new(22, 3),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId: "gray-sorting-center-50-r19-22-claim-leaf-shrink",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 50,
            MaximumRobotCount: 50,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            },
            RegisterPreEntryDirectionClaim: true,
            BlockedRequesterTailShrinkOnlyForLeafWaiter: true);
    }

    public static IReadOnlyList<DynamicTrafficBatchProgressionOptions>?
        ResolveFiftyTwoDomainPilot(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 50
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }
        DynamicTrafficBatchProgressionOptions? lower =
            ResolveFiftyEfficiencyLeafWaiterShrink(
                requested: true,
                venue,
                robotCount);
        if (lower is null)
        {
            return null;
        }
        GridPosition[] corridor =
        {
            new(3, 3),
            new(4, 3),
            new(5, 3),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new[]
        {
            new DynamicTrafficBatchProgressionOptions(
                Enabled: true,
                BatchId: "pilot-sorting-center-50-r3-5-leaf-shrink",
                OrderedProgressionCells: corridor,
                EntryCells: corridor.ToHashSet(),
                Exits: exits,
                MinimumRobotCount: 50,
                MaximumRobotCount: 50,
                ApplicableVenueIds: new HashSet<string>(
                    StringComparer.Ordinal)
                {
                    venue.Id,
                },
                BlockedRequesterTailShrinkOnlyForLeafWaiter: true),
            lower,
        };
    }

    public static DynamicTrafficBatchProgressionOptions?
        ResolveSixtyEfficiencyReciprocalBlockerShrink(
            bool requested,
            ShowcaseVenue venue,
            int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (!requested
            || robotCount != 60
            || !string.Equals(
                venue.Id,
                SortingCenterVenueId,
                StringComparison.Ordinal))
        {
            return null;
        }
        GridPosition[] corridor =
        {
            new(19, 3),
            new(20, 3),
            new(21, 3),
            new(22, 3),
        };
        var exits = new Dictionary<
            GridPosition,
            IReadOnlySet<GridPosition>>();
        foreach (GridPosition cell in corridor)
        {
            IReadOnlySet<GridPosition> targets = new[]
                {
                    new GridPosition(cell.Row, cell.Column - 1),
                    new GridPosition(cell.Row, cell.Column + 1),
                    new GridPosition(cell.Row - 1, cell.Column),
                    new GridPosition(cell.Row + 1, cell.Column),
                }
                .Where(target =>
                    venue.Map.IsWalkable(target)
                    && !corridor.Contains(target))
                .ToHashSet();
            if (targets.Count == 0)
            {
                return null;
            }
            exits[cell] = targets;
        }
        return new DynamicTrafficBatchProgressionOptions(
            Enabled: true,
            BatchId:
                "gray-sorting-center-60-r19-22-claim-reciprocal-leaf-shrink",
            OrderedProgressionCells: corridor,
            EntryCells: corridor.ToHashSet(),
            Exits: exits,
            MinimumRobotCount: 60,
            MaximumRobotCount: 60,
            ApplicableVenueIds: new HashSet<string>(
                StringComparer.Ordinal)
            {
                venue.Id,
            },
            RegisterPreEntryDirectionClaim: true,
            BlockedRequesterTailShrinkOnlyForLeafWaiter: true,
            BlockedRequesterTailShrinkAllowReciprocalBlocker: true);
    }
}
