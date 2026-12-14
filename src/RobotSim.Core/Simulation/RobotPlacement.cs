using RobotSim.Core.Robots;

namespace RobotSim.Core.Simulation;

/// <summary>场景启动时机器人初始投放方式。</summary>
public enum InitialRobotPlacementMode
{
    /// <summary>历史行为：优先放在待命格及其附近。</summary>
    NearStandby = 0,

    /// <summary>按场地工作带分层，在可通行且未保留的格中确定性抽取。</summary>
    StratifiedByWorkArea = 1,

    /// <summary>调用方提供了显式机器人位姿，不再由场景选格。</summary>
    Explicit = 2,
}

/// <summary>
/// 初始投放配置。随机只影响选格，不改变机器人状态或调度策略。
/// </summary>
public sealed record InitialRobotPlacementOptions
{
    public const int DefaultStratifiedSeed = 20261209;

    public static InitialRobotPlacementOptions NearStandby { get; } =
        new(InitialRobotPlacementMode.NearStandby, seed: null);

    public static InitialRobotPlacementOptions StratifiedByWorkArea { get; } =
        new(
            InitialRobotPlacementMode.StratifiedByWorkArea,
            DefaultStratifiedSeed);

    public static InitialRobotPlacementOptions Explicit { get; } =
        new(InitialRobotPlacementMode.Explicit, seed: null);

    public InitialRobotPlacementOptions(
        InitialRobotPlacementMode mode,
        int? seed = null)
    {
        if (!Enum.IsDefined(mode))
        {
            throw new ArgumentOutOfRangeException(
                nameof(mode),
                mode,
                "未定义的初始投放方式。");
        }

        if ((mode is
                 InitialRobotPlacementMode.NearStandby or
                 InitialRobotPlacementMode.Explicit)
            && seed is not null)
        {
            throw new ArgumentException(
                "固定待命格附近的初始投放不使用随机种子。",
                nameof(seed));
        }

        if (mode == InitialRobotPlacementMode.StratifiedByWorkArea
            && seed is null)
        {
            throw new ArgumentException(
                "分层随机初始投放必须提供固定随机种子。",
                nameof(seed));
        }

        Mode = mode;
        Seed = seed;
    }

    public InitialRobotPlacementMode Mode { get; }

    public int? Seed { get; }

    public string PolicyId => Mode switch
    {
        InitialRobotPlacementMode.NearStandby =>
            nameof(InitialRobotPlacementMode.NearStandby),
        InitialRobotPlacementMode.StratifiedByWorkArea =>
            nameof(InitialRobotPlacementMode.StratifiedByWorkArea),
        InitialRobotPlacementMode.Explicit =>
            nameof(InitialRobotPlacementMode.Explicit),
        _ => throw new ArgumentOutOfRangeException(nameof(Mode)),
    };
}

/// <summary>新建车队时一台机器人的完整静止初始化事实。</summary>
public sealed record RobotPlacement
{
    public RobotPlacement(
        string robotId,
        Pose2D pose,
        double maxSpeedMps,
        double accelerationMps2,
        double angularSpeedDegPerSec)
    {
        if (!IsValidRobotId(robotId)
            || !double.IsFinite(pose.XMeters)
            || !double.IsFinite(pose.YMeters)
            || !double.IsFinite(pose.ThetaRadians)
            || !(maxSpeedMps > 0.0)
            || !double.IsFinite(maxSpeedMps)
            || !(accelerationMps2 > 0.0)
            || !double.IsFinite(accelerationMps2)
            || !(angularSpeedDegPerSec > 0.0)
            || !double.IsFinite(angularSpeedDegPerSec))
        {
            throw new ArgumentException(
                "机器人初始位置必须具有规范编号、有限位姿和正有限运动参数。");
        }

        RobotId = robotId;
        Pose = pose;
        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
        AngularSpeedDegPerSec = angularSpeedDegPerSec;
    }

    public string RobotId { get; }

    public Pose2D Pose { get; }

    public double MaxSpeedMps { get; }

    public double AccelerationMps2 { get; }

    public double AngularSpeedDegPerSec { get; }

    private static bool IsValidRobotId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => !char.IsControl(character))
        && string.Equals(
            value,
            value.Trim(),
            StringComparison.Ordinal);
}
