namespace RobotSim.Core.Robots;

/// <summary>
/// 连续二维位姿：位置（米）与朝向（弧度）。
/// </summary>
/// <remarks>
/// <para>
/// 取代 v2 的四值 <c>Heading</c> 枚举。真机转向是任意角度，枚举连「转 37.5°」
/// 都表达不了；更要紧的是枚举会把「朝向」锁成离散状态，一旦路径含斜向或需要
/// 平滑转角，整条链路都得改。
/// </para>
/// <para>
/// 坐标约定：原点在地图左上角，+X 向右，+Y **向下**（与屏幕一致，渲染层不做 Y 翻转），
/// <see cref="ThetaRadians"/> 从 +X 轴起算、**顺时针为正**。
/// 由此罗盘对应 θ=0° 东、90° 南、180° 西、270° 北——罗盘名称只用于显示。
/// </para>
/// </remarks>
public readonly record struct Pose2D(double XMeters, double YMeters, double ThetaRadians)
{
    /// <summary>2π。角度归一化用。</summary>
    private const double Tau = Math.PI * 2.0;

    /// <summary>单位方向向量 (cos θ, sin θ)。</summary>
    public (double X, double Y) Direction => (Math.Cos(ThetaRadians), Math.Sin(ThetaRadians));

    /// <summary>朝向的罗盘名称，仅用于界面显示，不参与运算。</summary>
    public string CompassName
    {
        get
        {
            // 四舍五入到最近的 90°，再映射到罗盘。
            // 用取整而不是区间判断，是为了让 44.9° 与 45.1° 落在不同侧，
            // 不会因为恰好等于边界而产生「都算北」的歧义。
            int quadrant = (int)Math.Round(ToNormalizedDegrees(ThetaRadians) / 90.0) % 4;

            // θ 顺时针增长：0° 东、90° 南、180° 西、270° 北。
            return quadrant switch
            {
                0 => "东",
                1 => "南",
                2 => "西",
                _ => "北",
            };
        }
    }

    /// <summary>把角度归一化到 [0, 2π)。</summary>
    public static double NormalizeRadians(double radians)
    {
        if (!double.IsFinite(radians))
        {
            throw new ArgumentOutOfRangeException(nameof(radians), radians, "角度必须是有限数值。");
        }

        double normalized = radians % Tau;
        if (normalized < 0.0)
        {
            normalized += Tau;
        }

        // 防止 -1e-17 % 2π 归一化后仍为负，以及 2π 恰好溢出成 2π。
        if (normalized >= Tau)
        {
            normalized = 0.0;
        }

        return normalized;
    }

    /// <summary>把弧度归一化到 [0, 360) 度。返回的是**度**。</summary>
    public static double ToNormalizedDegrees(double radians) =>
        NormalizeRadians(radians) * 180.0 / Math.PI;

    /// <summary>两个角度之间的最短有符号差，落在 (-π, π]。正值为顺时针。</summary>
    /// <remarks>
    /// 必须取最短路径：从 350° 转到 10° 应该转 +20°，而不是 -340°。
    /// 不做这层归一化，转向耗时会算成 17 倍，机器人表现为「绕一大圈」。
    /// </remarks>
    public static double ShortestDeltaRadians(double fromRadians, double toRadians)
    {
        double delta = NormalizeRadians(toRadians) - NormalizeRadians(fromRadians);
        if (delta > Math.PI)
        {
            delta -= Tau;
        }
        else if (delta <= -Math.PI)
        {
            delta += Tau;
        }

        return delta;
    }

    /// <summary>两个位姿位置部分之间的欧氏距离，单位米。</summary>
    public double DistanceTo(Pose2D other)
    {
        if (!IsFinite(this) || !IsFinite(other))
        {
            throw new ArgumentOutOfRangeException(
                nameof(other),
                "计算距离的两个位姿必须由有限坐标和朝向组成。");
        }

        double dx = other.XMeters - XMeters;
        double dy = other.YMeters - YMeters;
        double distance = Math.Sqrt((dx * dx) + (dy * dy));
        if (!double.IsFinite(distance))
        {
            throw new ArgumentOutOfRangeException(
                nameof(other),
                "两位姿的距离超出可表示有限范围。");
        }

        return distance;
    }

    /// <summary>沿当前朝向前进 <paramref name="distance"/> 米后的新位姿。朝向不变。</summary>
    public Pose2D Advance(double distance)
    {
        if (!double.IsFinite(distance) || !IsFinite(this))
        {
            throw new ArgumentOutOfRangeException(nameof(distance), distance, "位移必须是有限数值。");
        }

        (double dx, double dy) = Direction;
        double nextX = XMeters + (dx * distance);
        double nextY = YMeters + (dy * distance);
        if (!double.IsFinite(nextX) || !double.IsFinite(nextY))
        {
            throw new ArgumentOutOfRangeException(
                nameof(distance),
                distance,
                "位移结果必须是有限坐标。");
        }

        return this with { XMeters = nextX, YMeters = nextY };
    }

    /// <summary>把执行器返回的相对运动增量应用到操作层推算位姿。</summary>
    public Pose2D ApplyMotion(RobotMotionDelta delta)
    {
        if (!IsFinite(this))
        {
            throw new ArgumentOutOfRangeException(
                nameof(delta),
                "当前位姿必须由有限坐标和朝向组成。");
        }

        Pose2D result = this;

        if (delta.TurnRadians != 0.0)
        {
            result = result with
            {
                ThetaRadians = NormalizeRadians(result.ThetaRadians + delta.TurnRadians),
            };
        }

        if (delta.ForwardMeters != 0.0)
        {
            result = result.Advance(delta.ForwardMeters);
        }

        return result;
    }

    private static bool IsFinite(Pose2D pose) =>
        double.IsFinite(pose.XMeters) &&
        double.IsFinite(pose.YMeters) &&
        double.IsFinite(pose.ThetaRadians);

    public override string ToString() =>
        $"({XMeters:0.00}, {YMeters:0.00}) θ={ToNormalizedDegrees(ThetaRadians):0.0}°";
}
