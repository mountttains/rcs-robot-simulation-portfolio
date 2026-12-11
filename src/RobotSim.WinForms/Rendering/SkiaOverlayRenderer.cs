using RobotSim.Core.Map;
using RobotSim.Core.Robots;
using RobotSim.Core.Simulation;
using RobotSim.Core.Viewport;
using RobotSim.WinForms.Controls;
using SkiaSharp;

namespace RobotSim.WinForms.Rendering;

/// <summary>
/// 地图覆盖层渲染器：规划路径与目的地标记。
/// </summary>
/// <remarks>
/// <para>
/// 独立成一个渲染器而不是塞进 <see cref="SkiaGridRenderer"/>：
/// 网格是静态背景，覆盖层是随规划结果变化的动态内容。分开后网格渲染器不必知道路径的存在，
/// 也不会因为覆盖层要重画就带着整张网格重算。
/// </para>
/// <para>
/// 障碍格既参与寻路与碰撞，也绘制为实心货架/墙体，避免内部货架被误看成空地。
/// 目的地必须最后画，避免被路径覆盖后让人误以为点击没有生效。
/// </para>
/// </remarks>
internal sealed class SkiaOverlayRenderer : IDisposable
{
    /// <summary>障碍填充色。中性灰，避免与机器人蓝、路径绿混淆。</summary>
    private static readonly SKColor ObstacleFill = SkiaPalette.Of(UiTheme.MapObstacle);

    /// <summary>设施外轮廓与内部梁线。使用中性深色，避免出现蓝色设施块。</summary>
    private static readonly SKColor ObstacleEdge =
        SkiaPalette.Of(UiTheme.MapObstacleEdge);

    /// <summary>设施上沿亮边，用来模拟仓架或墙体的薄高光。</summary>
    private static readonly SKColor ObstacleHighlight = new(190, 198, 204, 80);

    /// <summary>连续设施外侧的短阴影，让货架与墙体从地面抬起来。</summary>
    private static readonly SKColor ObstacleShadow = new(40, 48, 60, 24);

    /// <summary>
    /// 路径高亮色。
    /// </summary>
    /// <remarks>
    /// 取低饱和的蓝灰而不是纯绿：机器人改半透明立体球后，四种状态色（蓝/绿/黄/红）
    /// 已经占满了整张图的彩度，路线再用饱和色会和「绿色=载货」直接撞色，
    /// 让人分不清哪是车、哪是路线。降为淡蓝灰后路线退成“背景信息”。
    /// </remarks>
    private static readonly SKColor PathColor = new(31, 105, 169, 230);

    /// <summary>目的地标记色。同样降饱和，只保留“这块格子”的指向性。</summary>
    private static readonly SKColor GoalColor = new(196, 132, 120, 170);
    private static readonly SKColor RetreatColor = new(214, 158, 64, 220);
    private static readonly SKColor DeadlockCycleColor = new(210, 82, 92, 220);
    private static readonly SKColor ReservationColor =
        SkiaPalette.Of(UiTheme.StateWarn);
    private static readonly SKColor SelectedReservationColor =
        SkiaPalette.Of(UiTheme.NavigationAccent);
    private static readonly SKColor BlockedCellColor =
        SkiaPalette.Of(UiTheme.StateFault);

    private readonly SKPaint _obstacleFillPaint;
    private readonly SKPaint _obstacleEdgePaint;
    private readonly SKPaint _obstacleHighlightPaint;
    private readonly SKPaint _obstacleShadowPaint;
    private readonly SKPathEffect _pathDashEffect;
    private readonly SKPaint _pathPaint;
    private readonly SKPaint _pathNodePaint;
    private readonly SKPaint _goalFillPaint;
    private readonly SKPaint _goalStrokePaint;
    private readonly SKPaint _retreatLinePaint;
    private readonly SKPaint _retreatTargetFillPaint;
    private readonly SKPaint _retreatTargetStrokePaint;
    private readonly SKPaint _retreatStepPaint;
    private readonly SKPaint _deadlockCyclePaint;
    private readonly SKPaint _reservationFillPaint;
    private readonly SKPaint _reservationStrokePaint;
    private readonly SKPaint _selectedReservationFillPaint;
    private readonly SKPaint _selectedReservationStrokePaint;
    private readonly SKPaint _blockerReservationFillPaint;
    private readonly SKPaint _blockerReservationStrokePaint;
    private readonly SKPaint _blockedCellFillPaint;
    private readonly SKPaint _blockedCellStrokePaint;
    private GridMap? _cachedMap;
    private IReadOnlyList<ObstacleGroup> _obstacleGroups = Array.Empty<ObstacleGroup>();
    private bool _disposed;

    public SkiaOverlayRenderer()
    {
        _obstacleFillPaint = new SKPaint
        {
            Color = ObstacleFill,
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };

        _obstacleEdgePaint = new SKPaint
        {
            Color = ObstacleEdge,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.0f,
            IsAntialias = false,
        };

        _obstacleHighlightPaint = new SKPaint
        {
            Color = ObstacleHighlight,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.2f,
            IsAntialias = true,
        };

        _obstacleShadowPaint = new SKPaint
        {
            Color = ObstacleShadow,
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };

        _pathDashEffect = SKPathEffect.CreateDash(
            new[] { 6f, 4f },
            0f);
        _pathPaint = new SKPaint
        {
            Color = PathColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.2f,
            IsAntialias = true,
            StrokeCap = SKStrokeCap.Round,
            StrokeJoin = SKStrokeJoin.Round,
            PathEffect = _pathDashEffect,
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

        _retreatLinePaint = new SKPaint
        {
            Color = RetreatColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true,
        };
        _retreatTargetFillPaint = new SKPaint
        {
            Color = RetreatColor.WithAlpha(42),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };
        _retreatTargetStrokePaint = new SKPaint
        {
            Color = RetreatColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.2f,
            IsAntialias = true,
        };
        _retreatStepPaint = new SKPaint
        {
            Color = RetreatColor,
            Style = SKPaintStyle.Fill,
            IsAntialias = true,
        };
        _deadlockCyclePaint = new SKPaint
        {
            Color = DeadlockCycleColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.4f,
            StrokeCap = SKStrokeCap.Round,
            IsAntialias = true,
        };

        _reservationFillPaint = new SKPaint
        {
            Color = ReservationColor.WithAlpha(52),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };
        _reservationStrokePaint = new SKPaint
        {
            Color = ReservationColor.WithAlpha(205),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 1.2f,
            IsAntialias = true,
        };
        _selectedReservationFillPaint = new SKPaint
        {
            Color = ReservationColor.WithAlpha(86),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };
        _selectedReservationStrokePaint = new SKPaint
        {
            Color = SelectedReservationColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.3f,
            IsAntialias = true,
        };
        _blockerReservationFillPaint = new SKPaint
        {
            Color = BlockedCellColor.WithAlpha(72),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };
        _blockerReservationStrokePaint = new SKPaint
        {
            Color = BlockedCellColor.WithAlpha(225),
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.0f,
            IsAntialias = true,
        };
        _blockedCellFillPaint = new SKPaint
        {
            Color = BlockedCellColor.WithAlpha(105),
            Style = SKPaintStyle.Fill,
            IsAntialias = false,
        };
        _blockedCellStrokePaint = new SKPaint
        {
            Color = BlockedCellColor,
            Style = SKPaintStyle.Stroke,
            StrokeWidth = 2.4f,
            IsAntialias = true,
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
        _obstacleEdgePaint.Dispose();
        _obstacleHighlightPaint.Dispose();
        _obstacleShadowPaint.Dispose();
        _pathDashEffect.Dispose();
        _pathPaint.Dispose();
        _pathNodePaint.Dispose();
        _goalFillPaint.Dispose();
        _goalStrokePaint.Dispose();
        _retreatLinePaint.Dispose();
        _retreatTargetFillPaint.Dispose();
        _retreatTargetStrokePaint.Dispose();
        _retreatStepPaint.Dispose();
        _deadlockCyclePaint.Dispose();
        _reservationFillPaint.Dispose();
        _reservationStrokePaint.Dispose();
        _selectedReservationFillPaint.Dispose();
        _selectedReservationStrokePaint.Dispose();
        _blockerReservationFillPaint.Dispose();
        _blockerReservationStrokePaint.Dispose();
        _blockedCellFillPaint.Dispose();
        _blockedCellStrokePaint.Dispose();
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

    /// <summary>
    /// 绘制动态交通窗口：预约格、选中车预约和选中车当前阻塞格。
    /// </summary>
    /// <remarks>
    /// 这些格来自执行期交通状态，不是静态地图障碍。普通预约用琥珀色，
    /// 选中车用蓝框强化，直接阻塞方与阻塞格用红色；机器人最后绘制，
    /// 因此圆点仍能说明车辆实际位置。
    /// </remarks>
    public void DrawDynamicReservations(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<AgvSnapshot> robots,
        string? selectedRobotId)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(robots);

        AgvSnapshot? selected = null;
        foreach (AgvSnapshot robot in robots)
        {
            if (string.Equals(
                    robot.RobotId,
                    selectedRobotId,
                    StringComparison.Ordinal))
            {
                selected = robot;
                break;
            }
        }

        string? blockerId = selected?.WaitingForRobotId;

        // 普通预约先画，选中车与直接阻塞方后画，避免被其它车的窗口盖住。
        foreach (AgvSnapshot robot in robots)
        {
            if (string.Equals(
                    robot.RobotId,
                    selectedRobotId,
                    StringComparison.Ordinal) ||
                string.Equals(
                    robot.RobotId,
                    blockerId,
                    StringComparison.Ordinal))
            {
                continue;
            }

            DrawReservationCells(
                canvas,
                map,
                view,
                robot.ReservedPath,
                _reservationFillPaint,
                _reservationStrokePaint);
        }

        if (blockerId is { } blockingRobot)
        {
            AgvSnapshot blocker = robots.FirstOrDefault(robot =>
                string.Equals(
                    robot.RobotId,
                    blockingRobot,
                    StringComparison.Ordinal));
            DrawReservationCells(
                canvas,
                map,
                view,
                blocker.ReservedPath,
                _blockerReservationFillPaint,
                _blockerReservationStrokePaint);
        }

        if (selected is { } selectedRobot)
        {
            DrawReservationCells(
                canvas,
                map,
                view,
                selectedRobot.ReservedPath,
                _selectedReservationFillPaint,
                _selectedReservationStrokePaint);
            if (selectedRobot.BlockedCell is { } blockedCell)
            {
                DrawBlockedCell(canvas, map, view, blockedCell);
            }
        }
    }

    private void DrawReservationCells(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<GridPosition>? cells,
        SKPaint fillPaint,
        SKPaint strokePaint)
    {
        if (cells is not { Count: > 0 })
        {
            return;
        }

        foreach (GridPosition cell in cells)
        {
            if (!map.IsWithinBounds(cell))
            {
                continue;
            }

            SKRect rect = GetCellRect(map, view, cell);
            if (rect.Width < 4f || rect.Height < 4f)
            {
                continue;
            }

            rect.Inflate(-1.4f, -1.4f);
            canvas.DrawRect(rect, fillPaint);
            canvas.DrawRect(rect, strokePaint);
        }
    }

    private void DrawBlockedCell(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        GridPosition cell)
    {
        if (!map.IsWithinBounds(cell))
        {
            return;
        }

        SKRect rect = GetCellRect(map, view, cell);
        if (rect.Width < 4f || rect.Height < 4f)
        {
            return;
        }

        rect.Inflate(-2f, -2f);
        canvas.DrawRect(rect, _blockedCellFillPaint);
        canvas.DrawRect(rect, _blockedCellStrokePaint);

        float inset = Math.Max(3f, Math.Min(rect.Width, rect.Height) * 0.24f);
        canvas.DrawLine(
            rect.Left + inset,
            rect.Top + inset,
            rect.Right - inset,
            rect.Bottom - inset,
            _blockedCellStrokePaint);
        canvas.DrawLine(
            rect.Right - inset,
            rect.Top + inset,
            rect.Left + inset,
            rect.Bottom - inset,
            _blockedCellStrokePaint);
    }

    /// <summary>格中心的屏幕坐标。</summary>
    private static SKPoint GetCellCenter(GridMap map, ViewTransform view, GridPosition cell)
    {
        WorldPosition center = map.GetCellCenter(cell);
        return new SKPoint(
            (float)view.WorldXToScreenX(center.XMeters),
            (float)view.WorldYToScreenY(center.YMeters));
    }

    /// <summary>只绘制地图固定设施。每帧调用一次，避免每台车的路径重复重画障碍。</summary>
    public void DrawMap(SKCanvas canvas, GridMap map, ViewTransform view)
    {
        DrawObstacles(canvas, map, view);
    }

    /// <summary>只绘制机器人计划路径与目的地。</summary>
    public void DrawPlan(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<GridPosition>? pathCells,
        GridPosition? goalCell)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        if (pathCells is { Count: > 0 })
        {
            DrawPath(canvas, map, view, pathCells);
        }

        if (goalCell is { } goal)
        {
            DrawGoal(canvas, map, view, goal);
        }
    }

    /// <summary>
    /// 绘制人工直连的真实运动段：从当前连续位姿到世界坐标目标的一条直线。
    /// </summary>
    /// <remarks>
    /// 不能复用格路径绘制。格路径表达的是逐格路线，而直连执行器只下发一次
    /// 朝向目标的位移；交通层的预约格还包含斜穿时用于车体保护、实际不经过的侧格。
    /// </remarks>
    public void DrawDirectRoute(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        Pose2D start,
        WorldPosition target)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        var from = new SKPoint(
            (float)view.WorldXToScreenX(start.XMeters),
            (float)view.WorldYToScreenY(start.YMeters));
        var to = new SKPoint(
            (float)view.WorldXToScreenX(target.XMeters),
            (float)view.WorldYToScreenY(target.YMeters));

        canvas.DrawLine(from, to, _pathPaint);

        if (map.TryGetCell(target, out GridPosition targetCell))
        {
            DrawGoal(canvas, map, view, targetCell);
        }
    }

    /// <summary>绘制活动死锁退让目标与下一小步。</summary>
    public void DrawDeadlockRetreat(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        GridPosition? currentCell,
        GridPosition targetCell,
        GridPosition? stepCell)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);

        SKPoint target = GetCellCenter(map, view, targetCell);
        if (currentCell is { } current)
        {
            canvas.DrawLine(
                GetCellCenter(map, view, current),
                target,
                _retreatLinePaint);
        }

        SKRect targetRect = GetCellRect(map, view, targetCell);
        canvas.DrawRect(targetRect, _retreatTargetFillPaint);
        canvas.DrawRect(targetRect, _retreatTargetStrokePaint);

        if (stepCell is { } step)
        {
            SKPoint stepCenter = GetCellCenter(map, view, step);
            SKRect stepRect = GetCellRect(map, view, step);
            float radius = Math.Max(
                2.0f,
                Math.Min(stepRect.Width, stepRect.Height) * 0.13f);
            canvas.DrawCircle(stepCenter, radius, _retreatStepPaint);
        }
    }

    /// <summary>绘制死锁环成员之间的闭合高亮。</summary>
    public void DrawDeadlockCycle(
        SKCanvas canvas,
        GridMap map,
        ViewTransform view,
        IReadOnlyList<GridPosition> cycleCells)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(map);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(cycleCells);
        if (cycleCells.Count < 2)
        {
            return;
        }

        SKPoint[] centers = cycleCells
            .Select(cell => GetCellCenter(map, view, cell))
            .ToArray();
        for (int index = 0; index < centers.Length; index++)
        {
            canvas.DrawLine(
                centers[index],
                centers[(index + 1) % centers.Length],
                _deadlockCyclePaint);
        }

        foreach (GridPosition cell in cycleCells)
        {
            SKRect rect = GetCellRect(map, view, cell);
            canvas.DrawCircle(
                GetCellCenter(map, view, cell),
                Math.Max(3.0f, Math.Min(rect.Width, rect.Height) * 0.34f),
                _deadlockCyclePaint);
        }
    }

    private void DrawObstacles(SKCanvas canvas, GridMap map, ViewTransform view)
    {
        foreach (ObstacleGroup group in GetObstacleGroups(map))
        {
            // 先画偏移阴影，再画实心设施。连续格使用同一颜色且不描内部网格，
            // 视觉上才会成为一块货架/墙体，而不是一组独立的灰色调试方块。
            foreach (GridPosition cell in group.Cells)
            {
                SKRect shadowRect = GetCellRect(map, view, cell);
                shadowRect.Offset(1.6f, 1.8f);
                canvas.DrawRect(shadowRect, _obstacleShadowPaint);
            }

            foreach (GridPosition cell in group.Cells)
            {
                SKRect rect = GetCellRect(map, view, cell);
                if (rect.Width >= 2.0f && rect.Height >= 2.0f)
                {
                    canvas.DrawRect(rect, _obstacleFillPaint);
                }
            }

            DrawFacilityEdges(canvas, map, view, group);
        }
    }

    private IReadOnlyList<ObstacleGroup> GetObstacleGroups(GridMap map)
    {
        if (ReferenceEquals(_cachedMap, map))
        {
            return _obstacleGroups;
        }

        var remaining = new HashSet<GridPosition>(map.Obstacles);
        var groups = new List<ObstacleGroup>();

        foreach (GridPosition seed in remaining.OrderBy(cell => cell.Row).ThenBy(cell => cell.Column))
        {
            if (!remaining.Remove(seed))
            {
                continue;
            }

            var cells = new List<GridPosition>();
            var queue = new Queue<GridPosition>();
            queue.Enqueue(seed);

            while (queue.Count > 0)
            {
                GridPosition current = queue.Dequeue();
                cells.Add(current);

                foreach (GridPosition neighbor in new[]
                         {
                             new GridPosition(current.Row - 1, current.Column),
                             new GridPosition(current.Row + 1, current.Column),
                             new GridPosition(current.Row, current.Column - 1),
                             new GridPosition(current.Row, current.Column + 1),
                         })
                {
                    if (remaining.Remove(neighbor))
                    {
                        queue.Enqueue(neighbor);
                    }
                }
            }

            groups.Add(new ObstacleGroup(cells));
        }

        _cachedMap = map;
        _obstacleGroups = groups;
        return _obstacleGroups;
    }

    private void DrawFacilityEdges(SKCanvas canvas, GridMap map, ViewTransform view, ObstacleGroup group)
    {
        var cells = group.Cells.ToHashSet();

        foreach (GridPosition cell in group.Cells)
        {
            SKRect rect = GetCellRect(map, view, cell);
            if (rect.Width < 2f || rect.Height < 2f)
            {
                continue;
            }

            if (!cells.Contains(new GridPosition(cell.Row - 1, cell.Column)))
            {
                canvas.DrawLine(rect.Left, rect.Top, rect.Right, rect.Top, _obstacleEdgePaint);
                canvas.DrawLine(
                    rect.Left + 1f,
                    rect.Top + 1f,
                    rect.Right - 1f,
                    rect.Top + 1f,
                    _obstacleHighlightPaint);
            }

            if (!cells.Contains(new GridPosition(cell.Row + 1, cell.Column)))
            {
                canvas.DrawLine(rect.Left, rect.Bottom, rect.Right, rect.Bottom, _obstacleEdgePaint);
            }

            if (!cells.Contains(new GridPosition(cell.Row, cell.Column - 1)))
            {
                canvas.DrawLine(rect.Left, rect.Top, rect.Left, rect.Bottom, _obstacleEdgePaint);
            }

            if (!cells.Contains(new GridPosition(cell.Row, cell.Column + 1)))
            {
                canvas.DrawLine(rect.Right, rect.Top, rect.Right, rect.Bottom, _obstacleEdgePaint);
            }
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

    private sealed record ObstacleGroup(IReadOnlyList<GridPosition> Cells);
}
