using RobotSim.Core.Map;

namespace RobotSim.Core.Simulation;

public sealed record RobotObservedEtaDelayDiagnostic(
    string RobotId,
    long DelayBiasTicks,
    long LastObservedDelayTicks,
    long MaximumObservedDelayTicks,
    int SampleCount);

public sealed record ObservedEtaDelayDiagnostics(
    IReadOnlyList<RobotObservedEtaDelayDiagnostic> Robots)
{
    public long MaximumObservedDelayTicks => Robots.Count == 0
        ? 0
        : Robots.Max(robot => robot.MaximumObservedDelayTicks);
}

/// <summary>按车保留的实测 ETA 延迟结转，只用于后续预测修正。</summary>
internal sealed class ObservedEtaDelayTracker
{
    private readonly RealtimeEtaShadowOptions _options;
    private readonly Dictionary<string, Track> _tracks =
        new(StringComparer.Ordinal);

    public ObservedEtaDelayTracker(RealtimeEtaShadowOptions options)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _options.Validate();
    }

    public long GetDelayBiasTicks(string robotId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        return _tracks.TryGetValue(robotId, out Track? track)
            ? track.BiasTicks
            : 0;
    }

    public ObservedEtaDelayDiagnostics CaptureDiagnostics() =>
        new(Array.AsReadOnly(_tracks
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => new RobotObservedEtaDelayDiagnostic(
                pair.Key,
                pair.Value.BiasTicks,
                pair.Value.LastObservedDelayTicks,
                pair.Value.MaximumObservedDelayTicks,
                pair.Value.SampleCount))
            .ToArray()));

    public void RegisterPrediction(
        string robotId,
        GridPosition targetCell,
        long predictedEntryTick,
        long pathRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (predictedEntryTick < 0 || pathRevision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(predictedEntryTick));
        }

        Track track = GetOrCreate(robotId);
        if (track.PendingCell is { } pendingCell &&
            pendingCell == targetCell &&
            track.PendingPathRevision == pathRevision)
        {
            return;
        }

        track.PendingCell = targetCell;
        track.PendingPredictedEntryTick = predictedEntryTick;
        track.PendingPathRevision = pathRevision;
    }

    public void Observe(
        string robotId,
        GridPosition currentCell,
        long currentTick,
        long pathRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(robotId);
        if (currentTick < 0 || pathRevision < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(currentTick));
        }

        Track track = GetOrCreate(robotId);
        if (track.PendingCell is not { } pendingCell ||
            pendingCell != currentCell ||
            track.PendingPathRevision != pathRevision ||
            track.PendingPredictedEntryTick is not { } predictedTick)
        {
            return;
        }

        long observedDelay = Math.Min(
            _options.MaxObservedDelayTicks,
            Math.Max(0, currentTick - predictedTick));
        track.LastObservedDelayTicks = observedDelay;
        track.MaximumObservedDelayTicks = Math.Max(
            track.MaximumObservedDelayTicks,
            observedDelay);
        track.SampleCount = track.SampleCount == int.MaxValue
            ? int.MaxValue
            : track.SampleCount + 1;
        if (observedDelay > 0)
        {
            int gainPercent =
                observedDelay >=
                _options.ObservedDelayAdaptiveThresholdTicks
                    ? _options.ObservedDelayGainPercent
                    : _options.ObservedDelayLowGainPercent;
            long gainAdjusted =
                (observedDelay *
                     gainPercent +
                 99) /
                100;
            track.BiasTicks = Math.Min(
                _options.MaxObservedDelayTicks,
                Math.Max(track.BiasTicks, gainAdjusted));
        }
        else
        {
            long decayed =
                track.BiasTicks *
                (100 - _options.ObservedDelayDecayPercent) /
                100;
            track.BiasTicks = Math.Max(0, decayed);
        }

        track.PendingCell = null;
        track.PendingPredictedEntryTick = null;
        track.PendingPathRevision = null;
    }

    public void Reset()
    {
        _tracks.Clear();
    }

    private Track GetOrCreate(string robotId)
    {
        if (!_tracks.TryGetValue(robotId, out Track? track))
        {
            track = new Track();
            _tracks[robotId] = track;
        }
        return track;
    }

    private sealed class Track
    {
        public long BiasTicks { get; set; }

        public long LastObservedDelayTicks { get; set; }

        public long MaximumObservedDelayTicks { get; set; }

        public int SampleCount { get; set; }

        public GridPosition? PendingCell { get; set; }

        public long? PendingPredictedEntryTick { get; set; }

        public long? PendingPathRevision { get; set; }
    }
}
