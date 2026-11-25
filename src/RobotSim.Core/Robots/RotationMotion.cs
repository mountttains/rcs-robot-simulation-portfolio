using RobotSim.Core.Robots;

namespace RobotSim.Core.Robots;

/// <summary>
/// 转向：按恒定角速度逐步旋转到目标角度。
/// </summary>
/// <remarks>
/// <para>
/// 需求评审明确豁免角加速度——「转弯无需设置角加速度，直接按匀速转弯实现即可」。
/// 因此这里没有加/减速段，角速度在整个转向过程中恒定。
/// </para>
/// <para>
/// 旋转走**最短方向**：从 350° 转到 10° 只转 +20°，而不是 −340°。
/// 不取最短会造成「机器人绕一大圈」的视觉错误，转向耗时也会差十几倍。
/// </para>
/// <para>
/// 到达时吸附到精确目标角度而不是停在容差范围内：否则每次都残留 1e-3 量级的
/// 角度误差，几十次转向后朝向会明显偏移真实指令。
/// </para>
/// </remarks>
public sealed class RotationMotion
{
    /// <summary>角度到达判定容差，单位弧度。</summary>
    private const double AngleToleranceRadians = 1e-9;

    public RotationMotion(double angularSpeedDegPerSec)
    {
        if (!(angularSpeedDegPerSec > 0.0) || !double.IsFinite(angularSpeedDegPerSec))
        {
            throw new ArgumentOutOfRangeException(
                nameof(angularSpeedDegPerSec), angularSpeedDegPerSec, "角速度必须是有限正数。");
        }

        AngularSpeedDegPerSec = angularSpeedDegPerSec;
    }

    /// <summary>角速度，单位 度/秒。恒定为正，方向由目标角度决定。</summary>
    public double AngularSpeedDegPerSec { get; private set; }

    /// <summary>本轮转向的起始角度，单位弧度。</summary>
    public double StartRadians { get; private set; }

    /// <summary>本轮转向的目标角度，单位弧度。</summary>
    public double TargetRadians { get; private set; }

    /// <summary>累计已转角度的绝对值，单位弧度。</summary>
    public double RotatedRadians { get; private set; }

    /// <summary>剩余待转角度（带符号），单位弧度。0 表示已完成。</summary>
    public double RemainingRadians { get; private set; }

    /// <summary>是否正在转向。</summary>
    public bool IsRotating => Math.Abs(RemainingRadians) > AngleToleranceRadians;

    /// <summary>按当前进度算出本步实际要转的角度（带符号），单位弧度。</summary>
    public double LastStepRadians { get; private set; }

    /// <summary>
    /// 开始一次转向。已在目标角度上时不产生旋转。
    /// </summary>
    /// <param name="currentRadians">当前朝向，单位弧度。</param>
    /// <param name="deltaRadians">要转的角度，带符号，单位弧度。正值为顺时针。</param>
    /// <remarks>
    /// 传入的是**相对角度**而不是绝对目标，因为真机协议就是「转多少度」。
    /// 换绝对角度需要上层自己算差值，那正是最短路径判断容易出错的地方。
    /// </remarks>
    public void Start(double currentRadians, double deltaRadians)
    {
        if (!double.IsFinite(currentRadians) || !double.IsFinite(deltaRadians))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaRadians), deltaRadians, "角度必须是有限数值。");
        }

        StartRadians = Pose2D.NormalizeRadians(currentRadians);
        TargetRadians = Pose2D.NormalizeRadians(currentRadians + deltaRadians);
        RotatedRadians = 0.0;
        LastStepRadians = 0.0;

        // 用归一化后的起止角度重算最短差值：即使上层传了 +350°，实际只转 −10°。
        RemainingRadians = Pose2D.ShortestDeltaRadians(StartRadians, TargetRadians);

        if (!IsRotating)
        {
            // 已在目标角度：直接把剩余清零，避免残留 1e-12 级噪声让上层误判仍在转。
            RemainingRadians = 0.0;
        }
    }

    /// <summary>
    /// 推进一个时间步，返回本步转过的带符号角度（弧度）。
    /// </summary>
    public double Advance(double deltaSeconds)
    {
        if (!(deltaSeconds > 0.0) || !double.IsFinite(deltaSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds), deltaSeconds, "时间步长必须是有限正数。");
        }

        if (!IsRotating)
        {
            LastStepRadians = 0.0;
            return 0.0;
        }

        double maxStepRadians = AngularSpeedDegPerSec * Math.PI / 180.0 * deltaSeconds;
        double direction = Math.Sign(RemainingRadians);

        double stepMagnitude = Math.Min(maxStepRadians, Math.Abs(RemainingRadians));
        double step = direction * stepMagnitude;

        RemainingRadians -= step;
        RotatedRadians += stepMagnitude;
        LastStepRadians = step;

        // 收尾：剩余量小于容差时彻底归零，防止无限逼近。
        if (Math.Abs(RemainingRadians) <= AngleToleranceRadians)
        {
            RemainingRadians = 0.0;
        }

        return step;
    }

    /// <summary>当前朝向，单位弧度。转向中为中间角度，完成后为目标角度。</summary>
    public double CurrentRadians => Pose2D.NormalizeRadians(TargetRadians - RemainingRadians);

    /// <summary>
    /// 立即完成转向，把朝向吸附到精确目标角度。用于「参数改到无法完成」等硬停场景。
    /// </summary>
    public void SnapToTarget()
    {
        RemainingRadians = 0.0;
        StartRadians = TargetRadians;
    }

    /// <summary>重置为未旋转状态。</summary>
    public void Reset()
    {
        StartRadians = TargetRadians;
        RemainingRadians = 0.0;
        RotatedRadians = 0.0;
        LastStepRadians = 0.0;
    }

    /// <summary>运行中调整角速度。已转角度与剩余角度保留。</summary>
    public void Reconfigure(double angularSpeedDegPerSec)
    {
        if (!(angularSpeedDegPerSec > 0.0) || !double.IsFinite(angularSpeedDegPerSec))
        {
            throw new ArgumentOutOfRangeException(
                nameof(angularSpeedDegPerSec), angularSpeedDegPerSec, "角速度必须是有限正数。");
        }

        AngularSpeedDegPerSec = angularSpeedDegPerSec;
    }
}
