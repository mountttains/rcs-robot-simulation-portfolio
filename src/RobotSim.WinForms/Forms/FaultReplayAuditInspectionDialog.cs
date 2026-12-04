namespace RobotSim.WinForms.Forms;

/// <summary>只读显示一份经过严格回读校验的故障重放审计。</summary>
internal sealed class FaultReplayAuditInspectionDialog : Form
{
    public FaultReplayAuditInspectionDialog(string detailText)
    {
        ArgumentNullException.ThrowIfNull(detailText);
        Text = "故障重放审计";
        AccessibleName = "故障重放审计";
        AccessibleDescription =
            "只读显示原始证据、候选现场、执行窗口和重放终态。";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(900, 620);
        MinimumSize = new Size(620, 400);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;

        var detail = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            BorderStyle = BorderStyle.FixedSingle,
            Text = detailText,
            AccessibleName = "故障重放审计详情",
            AccessibleDescription = detailText,
            AccessibleRole = AccessibleRole.Text,
            HideSelection = false,
        };
        var close = new Button
        {
            Text = "关闭",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
        };
        var buttons = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttons.Controls.Add(close);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 2,
            Padding = new Padding(12),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(detail, 0, 0);
        layout.Controls.Add(buttons, 0, 1);
        Controls.Add(layout);

        AcceptButton = close;
        CancelButton = close;
        ActiveControl = detail;
    }
}
