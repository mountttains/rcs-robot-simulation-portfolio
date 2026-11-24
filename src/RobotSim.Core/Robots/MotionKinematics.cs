namespace RobotSim.Core.Robots;

/// <summary>
/// 直线运动的运动学计算。只做纯函数运算，不持有状态，便于单元测试。
/// 设计方案 5.2 节规定的公式集中在这里，UI 层不得重复实现。
/// </summary>
public static class MotionKinematics
{
    /// <summary>
    /// 匀加速推进一个时间步，返回新的速度与位移。
    /// 速度被限制在 <paramref name="maxSpeed"/> 以内，不会因为加速而超过上限。
    /// </summary>
    /// <param name="currentSpeed">当前速度，单位 m/s，必须是非负有限值。</param>
    /// <param name="acceleration">加速度，单位 m/s²，可为负（减速）。</param>
    /// <param name="maxSpeed">最大速度，单位 m/s，必须为正有限值。</param>
    /// <param name="deltaSeconds">时间步长，单位 s，必须为正有限值。</param>
    public static MotionStep Advance(
        double currentSpeed,
        double acceleration,
        double maxSpeed,
        double deltaSeconds)
    {
        ValidateNonNegativeFinite(currentSpeed, nameof(currentSpeed));
        ValidateFinite(acceleration, nameof(acceleration));
        ValidatePositiveFinite(maxSpeed, nameof(maxSpeed));
        ValidatePositiveFinite(deltaSeconds, nameof(deltaSeconds));

        double nextSpeed = currentSpeed + (acceleration * deltaSeconds);
        nextSpeed = Math.Clamp(nextSpeed, 0.0, maxSpeed);

        // 位移用平均速度计算：匀加速下 s = (v0 + v1) / 2 × t，
        // 比 v0×t 更接近真实轨迹，也不会在减速到 0 时算出负位移。
        double distance = (currentSpeed + nextSpeed) / 2.0 * deltaSeconds;
        if (distance < 0.0)
        {
            distance = 0.0;
        }

        return new MotionStep(nextSpeed, distance);
    }

    /// <summary>
    /// 把一次位移截断到剩余距离内，避免单步越过路径节点。
    /// 返回实际可移动距离与是否已到达目标。
    /// </summary>
    public static (double AllowedDistance, bool ReachedTarget) LimitToTarget(
        double distance,
        double remainingDistance)
    {
        ValidateNonNegativeFinite(distance, nameof(distance));
        ValidateNonNegativeFinite(remainingDistance, nameof(remainingDistance));

        if (distance >= remainingDistance)
        {
            return (remainingDistance, true);
        }

        return (distance, false);
    }

    private static void ValidateFinite(double value, string name)
    {
        if (!double.IsFinite(value))
        {
            throw new ArgumentOutOfRangeException(name, value, "必须是有限数值。");
        }
    }

    private static void ValidateNonNegativeFinite(double value, string name)
    {
        ValidateFinite(value, name);
        if (value < 0.0)
        {
            throw new ArgumentOutOfRangeException(name, value, "不能为负数。");
        }
    }

    private static void ValidatePositiveFinite(double value, string name)
    {
        ValidateFinite(value, name);
        if (value <= 0.0)
        {
            throw new ArgumentOutOfRangeException(name, value, "必须是正数。");
        }
    }
}

/// <summary>单步运动的计算结果。</summary>
public readonly record struct MotionStep(double SpeedMps, double DistanceMeters);
