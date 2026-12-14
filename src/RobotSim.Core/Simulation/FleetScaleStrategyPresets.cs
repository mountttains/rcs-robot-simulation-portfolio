using RobotSim.Core.Sites;

namespace RobotSim.Core.Simulation;

/// <summary>按场地和车队密度选出的暂定策略配置。</summary>
public sealed record FleetScaleStrategyResolution(
    FleetTuningOptions Tuning,
    string PresetId,
    string Explanation);

/// <summary>
/// 车队规模预设的统一入口。显式用户开关由调用方在预设之后覆盖。
/// </summary>
public static class FleetScaleStrategyPresets
{
    public const int DefaultDenseFleetThreshold = 30;
    public const string BalancedPresetId = "balanced-current-default";
    public const string SortingDensePresetId =
        "sorting-center-dense-traffic-soft-v1";
    public const string ExplicitOverridePresetId =
        "explicit-user-override";

    public static FleetScaleStrategyResolution Resolve(
        ShowcaseVenue venue,
        int robotCount,
        FleetTuningOptions baseline,
        bool enabled,
        int denseFleetThreshold)
    {
        ArgumentNullException.ThrowIfNull(venue);
        ArgumentNullException.ThrowIfNull(baseline);
        if (robotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(robotCount));
        }
        if (denseFleetThreshold < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(denseFleetThreshold));
        }

        if (!enabled ||
            !string.Equals(
                venue.Id,
                "sorting-center",
                StringComparison.Ordinal) ||
            robotCount < denseFleetThreshold)
        {
            return new FleetScaleStrategyResolution(
                baseline,
                BalancedPresetId,
                "当前场地和车队规模沿用已确认的均衡配置。");
        }

        // EXP-0101：30 车时关闭交通感知首次绕行提高吞吐、P95 和恢复表现；
        // 硬占用格关闭则扩大等待与恢复，因此只放宽首次规划的交通感知开关。
        return new FleetScaleStrategyResolution(
            baseline with { TrafficAwarePlanning = false },
            SortingDensePresetId,
            "分拣中心密集车队暂关闭首次交通感知绕行，保留硬占用格与恢复策略。");
    }

    /// <summary>
    /// 场地资格只说明该场地值得考虑租约；推荐范围还受已验证的车队规模上界约束。
    /// 显式 <c>EnableTimeWindowLease</c> 始终在调用方覆盖此推荐。
    /// </summary>
    public static bool RecommendsTimeWindowLease(
        ShowcaseVenue venue,
        int robotCount,
        int maxRecommendedRobotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        if (robotCount < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(robotCount));
        }
        if (maxRecommendedRobotCount < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxRecommendedRobotCount));
        }

        return venue.RecommendsTimeWindowLease &&
            venue.RecommendedTimeWindowLeaseMinRobotCount > 0 &&
            robotCount >=
                venue.RecommendedTimeWindowLeaseMinRobotCount &&
            robotCount <= maxRecommendedRobotCount;
    }
}
