using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// SkiaSharp 机器人渲染器。与 <see cref="RobotRenderer"/> 行为等价：只负责把快照画到画布上，
/// 不持有仿真状态、不做运动计算。
/// </summary>
internal sealed class SkiaRobotRenderer : IDisposable
{
    /// <summary>机身相对格边长的比例，留出边距便于看清所属格子。</summary>
    private const float BodyScale = 0.62f;

    /// <summary>与 GDI+ 版 8pt 等价的字号。SKFont 用像素单位，8pt 在 96dpi 下约等于 10.67px。</summary>
    private const float LabelFontSizePixels = 8f * 96f / 72f;

    private readonly SKPaint _bodyPaint;
    private readonly SKPaint[] _stateBodyPaints;
    private readonly SKPaint _headingFillPaint;
    private readonly SKPaint _outlinePaint;
    private readonly SKPaint _blockedPaint;
    private readonly SKPaint _labelPaint;
    private readonly SKFont _labelFont;

    /// <summary>
    /// 单位朝向指示器：尖端在 (1, 0)，即 θ=0° 的 +X 方向。坐标 = 机身半径的倍数。
    /// </summary>
    private readonly SKPath _headingArrowPath;
    private bool _disposed;

    public SkiaRobotRenderer()
    {
        _bodyPaint = CreateFillPaint(new SKColor(58, 116, 214));
        _stateBodyPaints = CreateStateBodyPaints();
        _headingFillPaint = CreateFillPaint(new SKColor(255, 255, 255));
        _outlinePaint = CreateStrokePaint(new SKColor(30, 62, 120), 1.5f);
        _blockedPaint = CreateStrokePaint(new SKColor(214, 72, 72), 2.0f);
        _labelPaint = CreateFillPaint(SKColors.White);

        // v4 起 SKPaint 不再承担字体与度量，必须用 SKFont；MeasureText 也挪到了 SKFont 上。
        _labelFont = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), LabelFontSizePixels);

        // 旋转由 canvas 完成，这里只需要一条朝 +X 的单位路径。
        _headingArrowPath = CreateUnitHeadingArrow();
    }

    /// <summary>把机器人画到指定画布上。</summary>
    public void Draw(SKCanvas canvas, RobotSnapshot robot, GridMap map, ViewTransform view)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(robot);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);
        if (cellPixels < 3f)
        {
            // 缩得过小时机身不足 2px，画出来只会是噪点，直接跳过。
            return;
        }

        ScreenPoint screen = view.WorldToScreen(robot.Position);
        float centerX = (float)screen.X;
        float centerY = (float)screen.Y;

        float bodyPixels = cellPixels * BodyScale;
        float half = bodyPixels / 2f;
        var body = new SKRect(centerX - half, centerY - half, centerX + half, centerY + half);

        SKPaint bodyPaint = BodyPaintFor(OperationModeState(robot.State));
        canvas.DrawOval(body, bodyPaint);
        canvas.DrawOval(body, _outlinePaint);

        // 旋转角度必须用「以 +X 为 0°、顺时针为正」的数学角，与 Pose2D 的 θ 约定一致。
        //
        // 不能用 Heading.ToDegrees()：那是以正北为 0° 的罗盘角（N=0/E=90/S=180/W=270），
        // 与这里差 270°，四个朝向会整体转错一个象限。
        // 由方向向量反算角度可以保证两者严格一致。
        (float directionX, float directionY) = GetHeadingVector(robot.Heading);
        float mathDegrees = (float)(Math.Atan2(directionY, directionX) * 180.0 / Math.PI);
        DrawHeadingIndicator(canvas, centerX, centerY, half, mathDegrees);

        if (robot.State == RobotState.Blocked)
        {
            // 阻挡状态用红圈标出，使「命令被拒绝」在画面上可观察，而不只依赖状态栏文字。
            var blockedBody = new SKRect(
                centerX - half - 2f,
                centerY - half - 2f,
                centerX + half + 2f,
                centerY + half + 2f);
            canvas.DrawOval(blockedBody, _blockedPaint);
        }

        if (bodyPixels >= 18f)
        {
            DrawBadge(canvas, robot.RobotId, centerX, centerY, half);
        }
    }

    /// <summary>
    /// 绘制连续位姿机器人（v3 引擎）。机身随朝向旋转，支持任意角度。
    /// </summary>
    /// <remarks>
    /// 与 <see cref="Draw"/> 的区别只有两处：位置取 <see cref="Pose2D"/>（连续坐标而非
    /// 格内插值），朝向取弧度（任意角度而非四值枚举）。这两处正是「运动逻辑脱离实际」
    /// 的直接修复——旧渲染只能画 0/90/180/270 四个方向，转向看起来是瞬间跳变。
    /// </remarks>
    public void DrawAgv(SKCanvas canvas, AgvSnapshot robot, GridMap map, ViewTransform view)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        float cellPixels = (float)(map.CellSizeMeters * view.MetersToPixelsScale);
        if (cellPixels < 3f)
        {
            return;
        }

        ScreenPoint screen = view.WorldToScreen(new WorldPosition(robot.Pose.XMeters, robot.Pose.YMeters));
        float centerX = (float)screen.X;
        float centerY = (float)screen.Y;

        float bodyPixels = cellPixels * BodyScale;
        float half = bodyPixels / 2f;
        var body = new SKRect(centerX - half, centerY - half, centerX + half, centerY + half);

        SKPaint bodyPaint = BodyPaintFor(robot.State);
        canvas.DrawOval(body, bodyPaint);
        canvas.DrawOval(body, _outlinePaint);

        // 朝向直接取连续角度，因此 37.5° 这类角度也能正确显示。
        float headingDegrees = (float)Pose2D.ToNormalizedDegrees(robot.Pose.ThetaRadians);
        DrawHeadingIndicator(canvas, centerX, centerY, half, headingDegrees);

        if (robot.State == DispatchState.Waiting)
        {
            // 等待预约时用红圈标出，让「被谁挡住了」在画面上可观察。
            var waitingBody = new SKRect(
                centerX - half - 2f,
                centerY - half - 2f,
                centerX + half + 2f,
                centerY + half + 2f);
            canvas.DrawOval(waitingBody, _blockedPaint);
        }

        if (bodyPixels >= 18f)
        {
            DrawBadge(canvas, robot.RobotId, centerX, centerY, half);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _bodyPaint.Dispose();
        foreach (SKPaint paint in _stateBodyPaints)
        {
            paint.Dispose();
        }

        _headingFillPaint.Dispose();
        _outlinePaint.Dispose();
        _blockedPaint.Dispose();
        _labelPaint.Dispose();
        _labelFont.Dispose();
        _headingArrowPath.Dispose();

        _disposed = true;
    }

    private static SKPaint CreateFillPaint(SKColor color) => new()
    {
        Color = color,
        Style = SKPaintStyle.Fill,
        IsAntialias = true,
    };

    private static SKPaint CreateStrokePaint(SKColor color, float strokeWidth) => new()
    {
        Color = color,
        StrokeWidth = strokeWidth,
        Style = SKPaintStyle.Stroke,
        IsAntialias = true,
    };

    private void DrawBadge(SKCanvas canvas, string text, float centerX, float centerY, float half)
    {
        // 机器人一开始可能没有编号，空白徽标只会造成视觉噪声。
        if (string.IsNullOrWhiteSpace(text))
        {
            return;
        }

        _labelFont.MeasureText(text, out SKRect bounds);
        float originX = centerX - (bounds.Width / 2f) - bounds.Left;
        float originY = centerY - half - bounds.Height - bounds.Top;
        canvas.DrawText(text, originX, originY, SKTextAlign.Left, _labelFont, _labelPaint);
    }

    private static (float X, float Y) GetHeadingVector(Heading heading) => heading switch
    {
        Heading.North => (0f, -1f),
        Heading.East => (1f, 0f),
        Heading.South => (0f, 1f),
        Heading.West => (-1f, 0f),
        _ => (0f, -1f),
    };

    /// <summary>
    /// 按调度状态给出机身填充色。未命中的状态回退到基础机身色。
    /// </summary>
    /// <remarks>
    /// 颜色只在渲染层决定，不进 Core：状态是调度事实，"用什么颜色画"是表现层的自由。
    /// 把配色写进快照会让 Core 承担渲染知识，换主题就得改仿真层。
    /// </remarks>
    private SKPaint BodyPaintFor(DispatchState state) => state switch
    {
        DispatchState.Idle => _stateBodyPaints[0],
        DispatchState.AwaitingReservation or DispatchState.Executing => _stateBodyPaints[1],
        DispatchState.Waiting => _stateBodyPaints[2],
        DispatchState.Arrived => _stateBodyPaints[3],
        DispatchState.Recovering => _stateBodyPaints[4],
        DispatchState.DeadlockRecoveryFailed => _stateBodyPaints[5],
        _ => _bodyPaint,
    };

    /// <summary>枚举朝向没有调度状态，用它推导一个只用于配色的等价状态。</summary>
    private static DispatchState OperationModeState(RobotState state) => state switch
    {
        RobotState.Moving => DispatchState.Executing,
        RobotState.Blocked => DispatchState.Waiting,
        _ => DispatchState.Idle,
    };

    /// <summary>
    /// 以圆心为中心、按角度旋转绘制朝向指示器（箭杆 + 箭头）。
    /// </summary>
    /// <param name="degrees">罗盘角度：0°=+X（东）、90°=+Y（屏幕下、南），顺时针为正。</param>
    /// <remarks>
    /// 箭杆与箭头三角必须共用**同一次**旋转变换。
    /// 早前箭杆用 (cos, sin) 算而三角用另一种基准叠加旋转，两者相差 90°，
    /// 表现为「指针指向某方向、三角却长在另一个方向」，就是画面上那个斜挂在机身边缘的黄三角。
    /// </remarks>
    private void DrawHeadingIndicator(SKCanvas canvas, float centerX, float centerY, float half, float degrees)
    {
        canvas.Save();
        canvas.Translate(centerX, centerY);
        canvas.RotateDegrees(degrees);
        canvas.Scale(half, half);
        canvas.DrawPath(_headingArrowPath, _headingFillPaint);
        canvas.Restore();
    }

    /// <summary>
    /// 构造单位朝向指示器：尖端在 (1, 0)，箭杆从 -0.30 延伸到 0.55，三角底边在 0.55。
    /// </summary>
    /// <remarks>
    /// 所有坐标都是**机身半径的倍数**，绘制时统一缩放。尖端取 1.0 让箭头正好抵到机身边缘，
    /// 不再伸到相邻格上：相邻格被箭头尖压住时，会让人分不清「车头朝哪」与「要去那格」。
    /// </remarks>
    private static SKPath CreateUnitHeadingArrow()
    {
        const float tipX = 1.0f;
        const float headBaseX = 0.55f;
        const float headHalfWidth = 0.34f;
        const float tailX = -0.30f;
        const float shaftHalfThickness = 0.07f;

        var builder = new SKPathBuilder();

        // 箭杆画成细四边形而不是线段：线段需要单独的画笔宽度，
        // 而画笔宽度不跟着 canvas.Scale 走，缩小后箭杆会比箭头粗得离谱。
        builder.MoveTo(tailX, -shaftHalfThickness);
        builder.LineTo(headBaseX, -shaftHalfThickness);
        builder.LineTo(headBaseX, -headHalfWidth);
        builder.LineTo(tipX, 0f);
        builder.LineTo(headBaseX, headHalfWidth);
        builder.LineTo(headBaseX, shaftHalfThickness);
        builder.LineTo(tailX, shaftHalfThickness);
        builder.Close();

        return builder.Detach();
    }

    /// <summary>
    /// 按调度状态预建机身填充画笔。索引依次对应
    /// 空闲 / 执行中 / 等待 / 已到达 / 恢复中 / 恢复失败。
    /// </summary>
    /// <remarks>
    /// 执行中用紫色（对齐立镖 RCS 的紫点习惯），其余按语义：绿=空闲、黄=等待让行、
    /// 红=失败、橙=恢复中。「已到达」需要用与「空闲」有区别的颜色，
    /// 否则任务完成那一刻会有一次「是不是没跑起来」的误读。
    /// </remarks>
    private static SKPaint[] CreateStateBodyPaints() =>
    [
        CreateFillPaint(new SKColor(58, 116, 214)),   // 空闲：基色蓝，自动化脚本依赖此色
        CreateFillPaint(new SKColor(138, 74, 196)),   // 执行中：紫
        CreateFillPaint(new SKColor(214, 160, 40)),   // 等待让行：黄
        CreateFillPaint(new SKColor(38, 158, 92)),    // 已到达：绿
        CreateFillPaint(new SKColor(226, 118, 36)),   // 死锁恢复中：橙
        CreateFillPaint(new SKColor(196, 48, 48)),    // 恢复失败：红
    ];
}
