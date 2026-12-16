using System.Globalization;
using RobotSim.Core.Map;

namespace RobotSim.Core.Pathfinding;

internal readonly record struct RoutePlanningCacheKey(
    string PlannerAlgorithmId,
    string MapFingerprint,
    PathSmoothingMode PathSmoothingMode,
    GridPosition Start,
    GridPosition Goal,
    double? InitialHeadingRadians,
    string BlockedCellsSignature,
    string CellPenaltiesSignature,
    string ForbiddenTransitionsSignature,
    string MacroTransitionsSignature,
    PathMotionParameters? Motion,
    PathCostModel.PathCostWeights? CostWeights,
    long TrafficRevision,
    long PlanRevision)
{
    public static RoutePlanningCacheKey Create(
        string plannerAlgorithmId,
        string mapFingerprint,
        PathSmoothingMode smoothingMode,
        long trafficRevision,
        long planRevision,
        PathPlanningRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return new RoutePlanningCacheKey(
            plannerAlgorithmId,
            mapFingerprint,
            smoothingMode,
            request.Start,
            request.Goal,
            request.InitialHeadingRadians,
            CreateBlockedSignature(request.BlockedCells),
            CreatePenaltySignature(request.CellPenalties),
            CreateForbiddenTransitionSignature(
                request.ForbiddenTransitions),
            CreateMacroTransitionSignature(
                request.MacroTransitions),
            request.Motion,
            request.CostWeights,
            trafficRevision,
            planRevision);
    }

    private static string CreateBlockedSignature(
        IReadOnlySet<GridPosition>? cells)
    {
        if (cells is not { Count: > 0 })
        {
            return string.Empty;
        }

        return string.Join(
            ';',
            cells
                .OrderBy(cell => cell.Row)
                .ThenBy(cell => cell.Column)
                .Select(cell => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{cell.Row},{cell.Column}")));
    }

    private static string CreatePenaltySignature(
        IReadOnlyDictionary<GridPosition, int>? penalties)
    {
        if (penalties is not { Count: > 0 })
        {
            return string.Empty;
        }

        return string.Join(
            ';',
            penalties
                .OrderBy(pair => pair.Key.Row)
                .ThenBy(pair => pair.Key.Column)
                .Select(pair => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{pair.Key.Row},{pair.Key.Column}={pair.Value}")));
    }

    private static string CreateForbiddenTransitionSignature(
        IReadOnlySet<(
            GridPosition From,
            GridPosition To)>? transitions)
    {
        if (transitions is not { Count: > 0 })
        {
            return string.Empty;
        }

        return string.Join(
            ';',
            transitions
                .OrderBy(item => item.From.Row)
                .ThenBy(item => item.From.Column)
                .ThenBy(item => item.To.Row)
                .ThenBy(item => item.To.Column)
                .Select(item => string.Create(
                    CultureInfo.InvariantCulture,
                    $"{item.From.Row},{item.From.Column}>{item.To.Row},{item.To.Column}")));
    }

    private static string CreateMacroTransitionSignature(
        IReadOnlyDictionary<
            GridPosition,
            IReadOnlyList<PathMacroTransition>>? transitions)
    {
        if (transitions is not { Count: > 0 })
        {
            return string.Empty;
        }

        return string.Join(
            '|',
            transitions
                .OrderBy(pair => pair.Key.Row)
                .ThenBy(pair => pair.Key.Column)
                .SelectMany(pair => pair.Value
                    .Select(transition =>
                        FormattableString.Invariant(
                            $"{pair.Key.Row},{pair.Key.Column}:{string.Join(
                                ";",
                                transition.Cells.Select(cell =>
                                    string.Create(
                                        CultureInfo.InvariantCulture,
                                        $"{cell.Row},{cell.Column}")))}"))));
    }
}

internal sealed class RoutePlanningCache
{
    private readonly int _capacity;
    private readonly Dictionary<
        RoutePlanningCacheKey,
        LinkedListNode<CacheEntry>> _entries = new();
    private readonly LinkedList<CacheEntry> _lru = new();
    private long _trafficRevision = long.MinValue;
    private long _planRevision = long.MinValue;

    public RoutePlanningCache(int capacity)
    {
        if (capacity < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(capacity));
        }

        _capacity = capacity;
    }

    public int Count => _entries.Count;

    public bool TryGet(
        RoutePlanningCacheKey key,
        out PathResult result)
    {
        if (_capacity == 0 ||
            !_entries.TryGetValue(key, out LinkedListNode<CacheEntry>? node))
        {
            result = null!;
            return false;
        }

        _lru.Remove(node);
        _lru.AddFirst(node);
        result = node.Value.Result.WithElapsedMilliseconds(0.0);
        return true;
    }

    public void Set(
        RoutePlanningCacheKey key,
        PathResult result)
    {
        ArgumentNullException.ThrowIfNull(result);
        if (_capacity == 0)
        {
            return;
        }

        if (_entries.Count > 0 &&
            (_trafficRevision != key.TrafficRevision ||
             _planRevision != key.PlanRevision))
        {
            Clear();
        }
        _trafficRevision = key.TrafficRevision;
        _planRevision = key.PlanRevision;

        if (_entries.TryGetValue(
                key,
                out LinkedListNode<CacheEntry>? existing))
        {
            existing.Value = new CacheEntry(key, result);
            _lru.Remove(existing);
            _lru.AddFirst(existing);
            return;
        }

        while (_entries.Count >= _capacity)
        {
            LinkedListNode<CacheEntry> oldest = _lru.Last!;
            _lru.RemoveLast();
            _entries.Remove(oldest.Value.Key);
        }

        var node = new LinkedListNode<CacheEntry>(
            new CacheEntry(key, result));
        _lru.AddFirst(node);
        _entries.Add(key, node);
    }

    public int InvalidateIfVersionChanged(
        long trafficRevision,
        long planRevision)
    {
        if (_trafficRevision == trafficRevision &&
            _planRevision == planRevision)
        {
            return 0;
        }

        _trafficRevision = trafficRevision;
        _planRevision = planRevision;
        return Clear();
    }

    public int Clear()
    {
        int removed = _entries.Count;
        _entries.Clear();
        _lru.Clear();
        return removed;
    }

    private sealed record CacheEntry(
        RoutePlanningCacheKey Key,
        PathResult Result);
}
