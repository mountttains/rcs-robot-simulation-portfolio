using RobotSim.Core.Map;

namespace RobotSim.Core.Sites;

/// <summary>
/// 固定交通布局的应用推荐元数据。场地、规模、证据编号和布局工厂放在同一目录项，
/// 避免场景装配按场地名称散落条件分支。
/// </summary>
public sealed record TrafficLayoutPreset(
    string PresetId,
    string VenueId,
    int MinimumRobotCount,
    int MaximumRobotCount,
    string EvidenceId,
    Func<ShowcaseVenue, MapTrafficLayout> CreateLayout,
    bool AutomaticallyRecommended = false)
{
    public bool AppliesTo(
        ShowcaseVenue venue,
        int robotCount) =>
        string.Equals(
            VenueId,
            venue.MapFamilyId,
            StringComparison.Ordinal)
        && robotCount >= MinimumRobotCount
        && robotCount <= MaximumRobotCount;
}

public static class TrafficLayoutPresetCatalog
{
    private static readonly IReadOnlyList<TrafficLayoutPreset>
        Presets = Array.AsReadOnly(new[]
        {
            new TrafficLayoutPreset(
                ShowcaseFixedLaneLayouts
                    .SortingCenterCandidateV5Id,
                ShowcaseVenue.Default.Id,
                ShowcaseFixedLaneLayouts
                    .SortingCenterRecommendedMinRobotCount,
                ShowcaseFixedLaneLayouts
                    .SortingCenterRecommendedMaxRobotCount,
                "EXP-0110",
                venue =>
                    ShowcaseFixedLaneLayouts
                        .CreateSortingCenterColumnAlternatingV5(
                            venue),
                AutomaticallyRecommended: true),
        });

    public static IReadOnlyList<TrafficLayoutPreset>
        All => Presets;

    public static TrafficLayoutPreset? Resolve(
        ShowcaseVenue venue,
        int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        return Presets.FirstOrDefault(preset =>
            preset.AutomaticallyRecommended
            && preset.AppliesTo(venue, robotCount));
    }

    /// <summary>
    /// 解析自动固定层实际使用的布局：地图版本显式声明的布局优先于目录生成值。
    /// </summary>
    /// <remarks>
    /// 只有目录仍在同一车数区间启用自动固定层时才读取声明布局；其他车数不因
    /// 地图恰有布局而自动启用。未声明布局的既有版本继续使用目录的 v5 生成值。
    /// </remarks>
    public static MapTrafficLayout? ResolveAutomaticLayout(
        ShowcaseVenue venue,
        int robotCount)
    {
        ArgumentNullException.ThrowIfNull(venue);
        TrafficLayoutPreset? preset =
            Resolve(venue, robotCount);
        return preset is null
            ? null
            : venue.TrafficLayout
                ?? preset.CreateLayout(venue);
    }

    /// <summary>
    /// 为同一地图族的派生版本创建布局。
    /// </summary>
    public static MapTrafficLayout? CreateExplicitLayout(
        ShowcaseVenue venue)
    {
        ArgumentNullException.ThrowIfNull(venue);
        TrafficLayoutPreset? preset =
            Presets.FirstOrDefault(item =>
                string.Equals(
                    item.VenueId,
                    venue.MapFamilyId,
                    StringComparison.Ordinal));
        return preset?.CreateLayout(venue);
    }
}
