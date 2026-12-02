namespace RobotSim.WinForms.Controls;

/// <summary>统一按钮外观与交互状态。</summary>
internal enum UiButtonVariant
{
    Primary = 0,
    Secondary = 1,
    Danger = 2,
    Quiet = 3,
}

/// <summary>
/// 主题化按钮。保留标准 <see cref="Button"/> 的键盘、焦点与 UI Automation 契约，
/// 只覆盖扁平配色和圆角点击区域。
/// </summary>
internal sealed class UiButton : Button
{
    private UiButtonVariant _variant = UiButtonVariant.Secondary;

    public UiButton()
    {
        DoubleBuffered = true;
        AutoSize = false;
        Font = UiTheme.FontBody;
        Height = UiTheme.Scale(32);
        Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat;
        UseVisualStyleBackColor = false;
        ApplyVariant();
        Resize += (_, _) => UpdateRoundedRegion();
    }

    [System.ComponentModel.DesignerSerializationVisibility(
        System.ComponentModel.DesignerSerializationVisibility.Hidden)]
    public UiButtonVariant Variant
    {
        get => _variant;
        set
        {
            if (_variant == value)
            {
                return;
            }

            _variant = value;
            ApplyVariant();
        }
    }

    private void ApplyVariant()
    {
        switch (_variant)
        {
            case UiButtonVariant.Primary:
                BackColor = UiTheme.Accent;
                ForeColor = Color.White;
                FlatAppearance.BorderSize = 0;
                FlatAppearance.MouseOverBackColor = UiTheme.AccentHover;
                FlatAppearance.MouseDownBackColor = UiTheme.AccentPressed;
                break;

            case UiButtonVariant.Danger:
                BackColor = UiTheme.Card;
                ForeColor = UiTheme.StateFault;
                FlatAppearance.BorderSize = 1;
                FlatAppearance.BorderColor = UiTheme.StateFault;
                FlatAppearance.MouseOverBackColor = UiTheme.StateFaultSoft;
                FlatAppearance.MouseDownBackColor = UiTheme.Mix(UiTheme.StateFaultSoft, UiTheme.StateFault, 0.12);
                break;

            case UiButtonVariant.Quiet:
                BackColor = UiTheme.Card;
                ForeColor = UiTheme.SectionTitle;
                FlatAppearance.BorderSize = 0;
                FlatAppearance.MouseOverBackColor = UiTheme.SurfaceHover;
                FlatAppearance.MouseDownBackColor = UiTheme.SurfacePressed;
                break;

            default:
                BackColor = UiTheme.Card;
                ForeColor = UiTheme.TextPrimary;
                FlatAppearance.BorderSize = 1;
                FlatAppearance.BorderColor = UiTheme.CardBorder;
                FlatAppearance.MouseOverBackColor = UiTheme.SurfaceHover;
                FlatAppearance.MouseDownBackColor = UiTheme.SurfacePressed;
                break;
        }

        UpdateRoundedRegion();
        Invalidate();
    }

    private void UpdateRoundedRegion()
    {
        if (Width <= 0 || Height <= 0)
        {
            return;
        }

        using var path = RoundedRect(new Rectangle(0, 0, Width, Height), UiTheme.Scale(5));
        Region?.Dispose();
        Region = new Region(path);
    }

    private static System.Drawing.Drawing2D.GraphicsPath RoundedRect(Rectangle rect, int radius)
    {
        int d = Math.Max(radius * 2, 0);
        var path = new System.Drawing.Drawing2D.GraphicsPath();
        if (d <= 0)
        {
            path.AddRectangle(rect);
            return path;
        }

        path.AddArc(rect.X, rect.Y, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }
}
