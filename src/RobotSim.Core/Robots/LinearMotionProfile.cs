namespace RobotSim.Core.Robots;

/// <summary>
/// 直线运动的梯形速度曲线：加速 → 匀速 → 减速，逐步积分推进。
/// </summary>
/// <remarks>
/// <para>
/// 取代 v2 的「匀加速 + 到达即清零」。后者的致命问题不在公式错，而在语义：
/// 每到一个格心就把速度归零，等于施加无限大减速度，物理上不可能，
/// 视觉上就是「一顿一顿」。更要紧的是加速距离被锁死在单格内，
/// 峰值 $v_{peak}=\sqrt{2as}$ 与滑杆上限无关，速度参数形同虚设。
/// </para>
/// <para>
/// 模型核心是一条**刹车曲线**：在任何剩余距离 $s$ 处，速度不得超过
/// $$v_{brake}(s)=\sqrt{2as}$$
/// 这正是在剩余距离内刚好能停住的初速。速度贴着这条曲线走，就会在 $s\to0$ 时
/// 恰好 $v\to0$，**不需要任何硬停**。
/// </para>
/// <para>
/// 逐步积分而非闭式解：闭式解假设形状（梯形/三角形）一开始就确定，运行中参数一改
/// 相位就失效。逐步积分每步只看当前剩余距离，对参数变化天然鲁棒。
/// </para>
/// </remarks>
public sealed class LinearMotionProfile
{
    /// <summary>速度比较容差，单位 m/s。避免「差 1e-17 就换分支」的抖动。</summary>
    private const double SpeedTolerance = 1e-12;

    /// <summary>到达判定容差，单位米。吸收浮点累加误差。</summary>
    private const double DistanceToleranceMeters = 1e-9;

    public LinearMotionProfile(double maxSpeedMps, double accelerationMps2)
    {
        ValidateSpeed(maxSpeedMps);
        ValidateAcceleration(accelerationMps2);

        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
    }

    /// <summary>最大速度，单位 m/s。</summary>
    public double MaxSpeedMps { get; private set; }

    /// <summary>加速度绝对值，单位 m/s²。减速用同一量值。</summary>
    public double AccelerationMps2 { get; private set; }

    /// <summary>当前速度，单位 m/s。</summary>
    public double SpeedMps { get; private set; }

    /// <summary>已走过的距离，单位米。</summary>
    public double TraveledMeters { get; private set; }

    /// <summary>是否已到达目标位移。</summary>
    public bool IsComplete { get; private set; }

    /// <summary>
    /// 运行中调整参数。已走距离与当前速度保留，只换上限与加速度。
    /// </summary>
    /// <remarks>
    /// 不立即把速度压到新上限：若新上限更低，物理上需要减速过程，
    /// 由后续 <see cref="Advance"/> 沿刹车曲线自然收敛。
    /// 直接赋值会在滑杆拖动瞬间造出一次速度跳变，那正是要消除的瞬移感。
    /// </remarks>
    public void Reconfigure(double maxSpeedMps, double accelerationMps2)
    {
        ValidateSpeed(maxSpeedMps);
        ValidateAcceleration(accelerationMps2);

        MaxSpeedMps = maxSpeedMps;
        AccelerationMps2 = accelerationMps2;
    }

    /// <summary>
    /// 推进一个时间步。已到达后调用是幂等的，返回 0 位移。
    /// </summary>
    /// <param name="totalDistanceMeters">目标总位移，单位米，必须为非负有限值。</param>
    /// <param name="deltaSeconds">时间步长，单位秒，必须为正有限值。</param>
    /// <returns>本步实际位移，单位米，恒为非负。</returns>
    public double Advance(double totalDistanceMeters, double deltaSeconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(totalDistanceMeters);
        if (!double.IsFinite(totalDistanceMeters))
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalDistanceMeters), totalDistanceMeters, "目标位移必须是有限数值。");
        }

        if (!(deltaSeconds > 0.0) || !double.IsFinite(deltaSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds), deltaSeconds, "时间步长必须是有限正数。");
        }

        if (IsComplete)
        {
            return 0.0;
        }

        double remaining = totalDistanceMeters - TraveledMeters;
        if (remaining <= DistanceToleranceMeters)
        {
            SpeedMps = 0.0;
            IsComplete = true;
            return 0.0;
        }

        double nextSpeed = ComputeNextSpeed(remaining, deltaSeconds);
        double stepDistance = (SpeedMps + nextSpeed) / 2.0 * deltaSeconds;

        // 这一步会越过目标：说明本步内就已到达停车点。
        // 速度直接归零不会造成超限急刹——因为沿刹车曲线走时，临近终点的速度本身
        // 已降到 ≈ a·Δt（见 ComputeNextSpeed 的说明），归零对应的减速度是合法的。
        if (stepDistance >= remaining)
        {
            SpeedMps = 0.0;
            TraveledMeters += remaining;
            IsComplete = true;
            return remaining;
        }

        SpeedMps = nextSpeed;
        TraveledMeters += stepDistance;
        return stepDistance;
    }

    /// <summary>
    /// 决定下一时刻速度：低于刹车曲线则加速，贴在曲线上则沿曲线减速。
    /// </summary>
    /// <remarks>
    /// <para>
    /// 刹车曲线按**当前**剩余距离算，不做任何前瞻。
    /// 早期版本用「剩余距离减去一个满速步」做前瞻，等价于提前一步刹车，
    /// 结果单步跌幅达 0.206 而物理上限只有 0.1——多刹了一倍。前瞻是错的：
    /// 曲线本身已经保证在 $s\to0$ 时 $v\to0$，再前瞻就是重复减速。
    /// </para>
    /// <para>
    /// 减速分支用二次方程求「本步结束后刚好落在曲线上」的速度：
    /// 设步末速度 $u$、步末剩余 $s'=s-\frac{v+u}{2}\Delta t$，要求 $u^2=2as'$，
    /// 联立得
    /// $$u^2 + a\Delta t\,u - \left(2as - a\Delta t\,v\right) = 0$$
    /// 取正根。若 $v$ 本就在曲线上，该式的解恰为 $u=v-a\Delta t$，
    /// 即减速度正好等于 $a$，不会超限。
    /// </para>
    /// <para>
    /// 加速分支只加到曲线上，不加到 $v_{max}$：$\min$ 的结果就是曲线，
    /// 这保证了「永远处于可停住状态」这个不变量。
    /// </para>
    /// </remarks>
    private double ComputeNextSpeed(double remainingMeters, double deltaSeconds)
    {
        double a = AccelerationMps2;

        // 在剩余距离内刚好能停下的初速。
        double brakeCurveSpeed = Math.Sqrt(2.0 * a * remainingMeters);
        double targetSpeed = Math.Min(MaxSpeedMps, brakeCurveSpeed);

        if (SpeedMps < targetSpeed - SpeedTolerance)
        {
            return Math.Min(SpeedMps + (a * deltaSeconds), targetSpeed);
        }

        // 已在曲线之上：解二次方程，落到「本步结束恰好回到曲线」的速度。
        double b = a * deltaSeconds;
        double c = (2.0 * a * remainingMeters) - (a * deltaSeconds * SpeedMps);
        double discriminant = (b * b) + (4.0 * c);

        if (discriminant < 0.0)
        {
            // 只有参数被中途调到「当前速度在剩余距离内根本停不住」时才会走到这里。
            // 按最大减速度推进，让上层尽快观察到偏差。
            return Math.Max(0.0, SpeedMps - b);
        }

        double onCurve = (-b + Math.Sqrt(discriminant)) / 2.0;

        // 不高于当前速度：本分支只负责减速，反向加速没有依据。
        return Math.Clamp(onCurve, 0.0, SpeedMps);
    }

    /// <summary>
    /// 保持当前速度不变，仅推进位移。用于「匀速穿越路口」这类不允许多余停顿的场景。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Advance"/> 分开而不是加开关：两者对速度的处置相反，
    /// 合成一个方法会让调用点每次都要读参数才知道行为。
    /// </remarks>
    public double AdvanceAtConstantSpeed(double totalDistanceMeters, double deltaSeconds)
    {
        if (!double.IsFinite(totalDistanceMeters) ||
            totalDistanceMeters < 0.0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(totalDistanceMeters),
                totalDistanceMeters,
                "目标位移必须是非负有限数值。");
        }

        if (!(deltaSeconds > 0.0) || !double.IsFinite(deltaSeconds))
        {
            throw new ArgumentOutOfRangeException(
                nameof(deltaSeconds), deltaSeconds, "时间步长必须是有限正数。");
        }

        if (IsComplete || SpeedMps <= SpeedTolerance)
        {
            return 0.0;
        }

        double remaining = totalDistanceMeters - TraveledMeters;
        if (remaining <= DistanceToleranceMeters)
        {
            SpeedMps = 0.0;
            IsComplete = true;
            return 0.0;
        }

        double stepDistance = Math.Min(SpeedMps * deltaSeconds, remaining);
        TraveledMeters += stepDistance;

        if (stepDistance >= remaining)
        {
            SpeedMps = 0.0;
            IsComplete = true;
        }

        return stepDistance;
    }

    /// <summary>把进度重置为零，速度清零。用于开始新的位移目标。</summary>
    public void Reset()
    {
        SpeedMps = 0.0;
        TraveledMeters = 0.0;
        IsComplete = false;
    }

    /// <summary>按给定初速重置，用于接续「已经在动」的场景。</summary>
    public void ResetWithSpeed(double initialSpeedMps)
    {
        if (initialSpeedMps < 0.0 || !double.IsFinite(initialSpeedMps))
        {
            throw new ArgumentOutOfRangeException(
                nameof(initialSpeedMps), initialSpeedMps, "初速必须是非负有限数值。");
        }

        SpeedMps = initialSpeedMps;
        TraveledMeters = 0.0;
        IsComplete = false;
    }

    internal LinearMotionCheckpoint CaptureCheckpoint() =>
        new(
            MaxSpeedMps,
            AccelerationMps2,
            SpeedMps,
            TraveledMeters,
            IsComplete);

    internal void RestoreCheckpoint(LinearMotionCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(checkpoint);
        MaxSpeedMps = checkpoint.MaxSpeedMps;
        AccelerationMps2 = checkpoint.AccelerationMps2;
        SpeedMps = checkpoint.SpeedMps;
        TraveledMeters = checkpoint.TraveledMeters;
        IsComplete = checkpoint.IsComplete;
    }

    private static void ValidateSpeed(double maxSpeedMps)
    {
        if (!(maxSpeedMps > 0.0) || !double.IsFinite(maxSpeedMps))
        {
            throw new ArgumentOutOfRangeException(
                nameof(maxSpeedMps), maxSpeedMps, "最大速度必须是有限正数。");
        }
    }

    private static void ValidateAcceleration(double accelerationMps2)
    {
        if (!(accelerationMps2 > 0.0) || !double.IsFinite(accelerationMps2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(accelerationMps2), accelerationMps2, "加速度必须是有限正数。");
        }
    }
}
