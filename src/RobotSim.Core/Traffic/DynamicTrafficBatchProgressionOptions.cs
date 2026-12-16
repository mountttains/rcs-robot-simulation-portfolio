using RobotSim.Core.Map;

namespace RobotSim.Core.Traffic;

/// <summary>默认关闭的显式动态批次配置；不提供自动控制域推断。</summary>
public sealed record DynamicTrafficBatchProgressionOptions(
    bool Enabled = false,
    string BatchId = "dynamic-batch",
    IReadOnlyList<GridPosition>? OrderedProgressionCells = null,
    IReadOnlySet<GridPosition>? EntryCells = null,
    IReadOnlyDictionary<GridPosition, IReadOnlySet<GridPosition>>? Exits = null,
    int MinimumRobotCount = 0,
    int MaximumRobotCount = int.MaxValue,
    IReadOnlySet<string>? ApplicableVenueIds = null,
    bool PreserveDirectionWhileMultipleMembers = false,
    bool DeferDirectionFlipUntilEntryDrain = false,
    bool RevokeBlockedPreEntryOnDirectionChange = false,
    bool LimitPreEntryReservationToOutsidePrefix = false,
    bool RegisterPreEntryDirectionClaim = false,
    bool PrioritizeEntryDirectionClaims = false,
    bool ReleaseOutsideCorridorPrefixOnObservation = false,
    bool ReleaseOutsideCorridorPrefixOnExitOnly = false,
    bool ReleaseOutsideCorridorPrefixOnlyWithoutWaitEdges = false,
    bool AllowObservedFrontHandoff = false,
    bool ReleaseOutsideCorridorPrefixOnlySingleton = false,
    bool ReleaseOutsideCorridorPrefixOnlyExitingMember = false,
    bool PreserveApprovedSegmentDuringBlockedRequesterTailShrink = false,
    bool RouteAwareBlockedRequesterTailTrim = false,
    bool BlockedRequesterTailShrinkOnlyForLeafWaiter = false,
    bool BlockedRequesterTailShrinkOnlyWhenBlockerNotWaiting = false,
    bool BlockedRequesterTailShrinkAllowReciprocalBlocker = false)
{
    public static DynamicTrafficBatchProgressionOptions Disabled { get; } =
        new();

    internal void Validate()
    {
        if (!Enabled)
        {
            return;
        }
        if (MinimumRobotCount < 0
            || MaximumRobotCount < MinimumRobotCount)
        {
            throw new ArgumentException(
                "动态批次适用车数范围非法。");
        }
        if (ApplicableVenueIds is not null
            && (ApplicableVenueIds.Count == 0
                || ApplicableVenueIds.Any(string.IsNullOrWhiteSpace)))
        {
            throw new ArgumentException(
                "动态批次适用场地集合不能为空或包含空白标识。");
        }
        if (OrderedProgressionCells is null
            || EntryCells is null
            || Exits is null)
        {
            throw new ArgumentException(
                "启用动态批次必须显式给出推进格、入口和出口。");
        }
        _ = new DynamicTrafficBatchProgressionContract(
            BatchId,
            OrderedProgressionCells,
            EntryCells,
            Exits,
            PreserveDirectionWhileMultipleMembers,
            DeferDirectionFlipUntilEntryDrain);
    }

    internal bool AppliesTo(string venueId, int robotCount) =>
        robotCount >= MinimumRobotCount
        && robotCount <= MaximumRobotCount
        && (ApplicableVenueIds is null
            || ApplicableVenueIds.Contains(venueId));
}
