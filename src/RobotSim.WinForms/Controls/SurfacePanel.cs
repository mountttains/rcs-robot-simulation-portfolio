namespace RobotSim.WinForms.Controls;

/// <summary>
/// 带圆角裁切的浅色表面容器，用于地图等需要整体包住多个子控件的工作区。
/// </summary>
internal sealed class SurfacePanel : Panel
{
    private int _cornerRadius = UiTheme.CornerRadius;

    public SurfacePanel()
    {
        BackColor = UiTheme.Card;
        DoubleBuffered = true;
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public int CornerRadius
    {
        get => _cornerRadius;
        set
        {
            _cornerRadius = Math.Max(value, 0);
            UpdateRegion();
            Invalidate();
        }
    }

    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        UpdateRegion();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);

        e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        var rect = new Rectangle(0, 0, Width - 1, Height - 1);
        using var path = KpiCard.RoundedRect(rect, CornerRadius);
        using var pen = new Pen(UiTheme.CardBorder);
        e.Graphics.DrawPath(pen, path);
    }

    private void UpdateRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = KpiCard.RoundedRect(
            new Rectangle(0, 0, Width, Height),
            CornerRadius);
        Region?.Dispose();
        Region = new Region(path);
    }
}
