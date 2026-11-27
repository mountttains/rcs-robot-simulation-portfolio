using RobotSim.Core.Map;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// 地图覆盖层渲染器：障碍格、规划路径、目的地标记。
/// </summary>
/// <remarks>
/// <para>
/// 独立成一个渲染器而不是塞进 <see cref="SkiaGridRenderer"/>：
/// 网格是静态背景，覆盖层是随规划结果变化的动态内容。分开后网格渲染器不必知道路径的存在，
/// 也不会因为覆盖层要重画就带着整张网格重算。
/// </para>
/// <para>
/// 绘制顺序固定为「障碍 → 路径 → 目的地」。路径必须压在障碍之上（绕行线要能看清走过哪些格），
/// 目的地必须最后画（它是当前动作的焦点，被任何东西盖住都会让人以为点击没生效）。
/// </para>
/// </remarks>
internal sealed class SkiaOverlayRenderer : IDisposable
{
    /// <summary>障碍填充色。中性灰，避免与机器人蓝、路径绿混淆。</summary>
    private static readonly SKColor ObstacleFill = SkiaPalette.Of(UiTheme.MapObstacle);

    /// <summary>障碍斜纹色，略深于填充色，让障碍看起来是「实体」而不是普通格子。</summary>
    private static readonly SKColor ObstacleStripe = SkiaPalette.Of(UiTheme.MapObstacleStripe);

    /// <summary>
    /// 路径高亮色。
    /// </summary>
    /// <remarks>
    /// 取低饱和的蓝灰而不是纯绿：机器人改半透明立体球后，四种状态色（蓝/绿/黄/红）
    /// 已经占满了整张图的彩度，路线再用饱和色会和「绿色=载货」直接撞色，
    /// 让人分不清哪是车、哪是路线。降为淡蓝灰后路线退成“背景信息”。
    /// </remarks>
    private static readonly SKColor PathColor = new(120, 158, 196, 150);

    /// <summary>目的地标记色。同样降饱和，只保留“这块格子”的指向性。</summary>
    private static readonly SKColor GoalColor = new(196, 132, 120, 170);

    private readonly SKPaint _obstacleFillPaint;
    private readonly SKPaint _obstacleStripePaint;
    private readonly SKPaint _pathPaint;
    private readonly SKPaint _pathNodePaint;
    private readonly SKPaint _goalFillPaint;
    private readonly SKPaint _goalStrokePaint;
    private bool _disposed;

    public SkiaOverlayRenderer()
    {
        _obstacleFillPaint = new SKPaint
        {
            Color = ObstacleFill,
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };

        _obstacleStripePaint = new SKPaint
        {
            Color = ObstacleStripe,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.0f,
            IsAntialias = false,
        };

        _pathPaint = new SKPaint
        {
            Color = PathColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
        };

        _pathNodePaint = new SKPaint
        {
            Color = PathColor,
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };

        // 目的地用半透明填充 + 淡描边：半透明让底下的网格仍然可见，
        // 说明「这是叠加标记」而不是地图上真有一块新障碍。
        _goalFillPaint = new SKPaint
        {
            Color = GoalColor.WithAlpha(46),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };

        _goalStrokePaint = new SKPaint
        {
            Color = GoalColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.6f,
            IsAntialias = false,
        };
    }

    /// <summary>
    /// 画障碍、路径与目的地。
    /// </summary>
    /// <param name="pathCells">规划路径，可为空。相邻两格之间会连一条线。</param>
    /// <param name="goalCell">目的地，可为 null。</param>
    public void Draw(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<GridPosition>? pathCells,
        GridPosition? goalCell)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        DrawObstacles(canvas, map, view);

        if (pathCells is { Count: > 0 })
        {
            DrawPath(canvas, map, view, pathCells);
        }

        if (goalCell is { } goal)
        {
            DrawGoal(canvas, map, view, goal);
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _obstacleFillPaint.Dispose();
        _obstacleStripePaint.Dispose();
        _pathPaint.Dispose();
        _pathNodePaint.Dispose();
        _goalFillPaint.Dispose();
        _goalStrokePaint.Dispose();
        _disposed = true;
    }

    /// <summary>单格在世界坐标下的矩形。</summary>
    private static SKRect GetCellRect(GridMap map, ViewTransform view, GridPosition cell)
    {
        double left = view.WorldXToScreenX(cell.Column * map.CellSizeMeters);
        double right = view.WorldXToScreenX((cell.Column + 1) * map.CellSizeMeters);
        double top = view.WorldYToScreenY(cell.Row * map.CellSizeMeters);
        double bottom = view.WorldYToScreenY((cell.Row + 1) * map.CellSizeMeters);

        return new SKRect((float)left, (float)top, (float)right, (float)bottom);
    }

    /// <summary>格中心的屏幕坐标。</summary>
    private static SKPoint GetCellCenter(GridMap map, ViewTransform view, GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        return new SKPoint(
            (float)view.WorldXToScreenX(center.XMeters),
            (float)view.WorldYToScreenY(center.YMeters));
    }

    private void DrawObstacles(SKCanvas canvas, GridMap map, ViewTransform view)
    {
        foreach (GridPosition obstacle in map.Obstacles)
        {
            SKRect rect = GetCellRect(map, view, obstacle);

            // 缩得太小时格子不足 2px，画了也只是噪点，直接跳过。
            if (rect.Width < 2.0f || rect.Height < 2.0f)
            {
                continue;
            }

            canvas.DrawRect(rect, _obstacleFillPaint);
            canvas.DrawLine(rect.Left, rect.Bottom, rect.Right, rect.Top, _obstacleStripePaint);
        }
    }

    private void DrawPath(SKCanvas canvas, GridMap map, ViewTransform view, IReadOnlyList<GridPosition> cells)
    {
        // 折线一次成形，避免逐段 DrawLine 时端点圆角叠加成疙瘩。
        // 用 SKPathBuilder 而不是 SKPath 的可变 API：后者在 SkiaSharp 4.x 已标注过时。
        using var builder = new SKPathBuilder();
        for (int i = 0; i < cells.Count; i++)
        {
            SKPoint point = GetCellCenter(map, view, cells[i]);
            if (i == 0)
            {
                builder.MoveTo(point);
            }
            else
            {
                builder.LineTo(point);
            }
        }

        using SKPath polyline = builder.Detach();
        canvas.DrawPath(polyline, _pathPaint);

        // 拐点画小圆点，让路径能被「数」出来，也方便肉眼确认它确实逐格经过。
        // 圆点半径取 1.2 而不是 1.5：路径整体降淡后，原点会成为最显眼的部分。
        foreach (GridPosition cell in cells)
        {
            canvas.DrawCircle(GetCellCenter(map, view, cell), 1.2f, _pathNodePaint);
        }
    }

    private void DrawGoal(SKCanvas canvas, GridMap map, ViewTransform view, GridPosition goal)
    {
        SKRect rect = GetCellRect(map, view, goal);
        canvas.DrawRect(rect, _goalFillPaint);
        canvas.DrawRect(rect, _goalStrokePaint);
    }
}
