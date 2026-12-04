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
/// <see cref="Start"/> 执行上游给出的**有符号相对转角**，不自行改写方向。
/// 自动路径在生成命令时已经计算最短有符号角；手动按住则发送很大的正/负角，
/// 再用零角命令停止。若在这一层强制折叠到最短角，就无法表达持续转向。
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

    /// <summary>本次命令要求转动的有符号总角度，单位弧度。</summary>
    public double CommandedRadians { get; private set; }

    /// <summary>本次命令已执行的有符号净角度，单位弧度。</summary>
    public double SignedRotatedRadians { get; private set; }

    /// <summary>剩余待转角度（带符号），单位弧度。0 表示已完成。</summary>
    public double RemainingRadians { get; private set; }

    /// <summary>是否正在转向。</summary>
    public bool IsRotating => Math.Abs(RemainingRadians) > AngleToleranceRadians;

    /// <summary>按当前进度算出本步实际要转的角度（带符号），单位弧度。</summary>
    public double LastStepRadians { get; private set; }

    /// <summary>开始一次有符号相对转向。零角度不产生旋转。</summary>
    /// <param name="currentRadians">当前朝向，单位弧度。</param>
    /// <param name="deltaRadians">要转的角度，带符号，单位弧度。正值为顺时针。</param>
    /// <remarks>
    /// 传入的是**相对角度**而不是绝对目标，因为真机协议就是「转多少度」。
    /// 自动执行层负责计算最短有符号角；本层只忠实执行传入的符号与幅度。
    /// </remarks>
    public void Start(double currentRadians, double deltaRadians)
    {
        if (!double.IsFinite(currentRadians) || !double.IsFinite(deltaRadians))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaRadians), deltaRadians, "角度必须是有限数值。");
        }

        StartRadians = Pose2D.NormalizeRadians(currentRadians);
        CommandedRadians = deltaRadians;
        TargetRadians = Pose2D.NormalizeRadians(currentRadians + deltaRadians);
        RotatedRadians = 0.0;
        SignedRotatedRadians = 0.0;
        LastStepRadians = 0.0;
        RemainingRadians = deltaRadians;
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
        SignedRotatedRadians += step;
        LastStepRadians = step;

        // 收尾：剩余量小于容差时彻底归零，防止无限逼近。
        if (Math.Abs(RemainingRadians) <= AngleToleranceRadians)
        {
            RemainingRadians = 0.0;
        }

        return step;
    }

    /// <summary>当前朝向，单位弧度。转向中为中间角度，完成后为目标角度。</summary>
    public double CurrentRadians =>
        Pose2D.NormalizeRadians(StartRadians + SignedRotatedRadians);

    /// <summary>
    /// 立即完成剩余转角，把朝向吸附到精确目标角度。用于硬停场景。
    /// </summary>
    public void SnapToTarget()
    {
        double completed = Pose2D.NormalizeRadians(StartRadians + CommandedRadians);
        StartRadians = completed;
        TargetRadians = completed;
        RemainingRadians = 0.0;
        RotatedRadians = Math.Abs(CommandedRadians);
        SignedRotatedRadians = 0.0;
        LastStepRadians = 0.0;
    }

    /// <summary>按当前真实角度停止转向，不吸附任何整角。</summary>
    public void StopPreservingCurrent()
    {
        double current = CurrentRadians;
        StartRadians = current;
        TargetRadians = current;
        CommandedRadians = 0.0;
        RemainingRadians = 0.0;
        RotatedRadians = 0.0;
        SignedRotatedRadians = 0.0;
        LastStepRadians = 0.0;
    }

    /// <summary>重置为未旋转状态。</summary>
    public void Reset()
    {
        StartRadians = TargetRadians;
        CommandedRadians = 0.0;
        RemainingRadians = 0.0;
        RotatedRadians = 0.0;
        SignedRotatedRadians = 0.0;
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

    internal RotationMotionCheckpoint CaptureCheckpoint() =>
        new(
            AngularSpeedDegPerSec,
            StartRadians,
            TargetRadians,
            RotatedRadians,
            CommandedRadians,
            SignedRotatedRadians,
            RemainingRadians,
            LastStepRadians);

    internal void RestoreCheckpoint(RotationMotionCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        AngularSpeedDegPerSec = checkpoint.AngularSpeedDegPerSec;
        StartRadians = checkpoint.StartRadians;
        TargetRadians = checkpoint.TargetRadians;
        RotatedRadians = checkpoint.RotatedRadians;
        CommandedRadians = checkpoint.CommandedRadians;
        SignedRotatedRadians = checkpoint.SignedRotatedRadians;
        RemainingRadians = checkpoint.RemainingRadians;
        LastStepRadians = checkpoint.LastStepRadians;
    }
}
