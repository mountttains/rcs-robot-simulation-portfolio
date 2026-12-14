namespace RobotSim.WinForms.Forms;

/// <summary>任务仓库恢复前的只读检查与确认入口。</summary>
public sealed class TaskRepositoryInspectionDialog : Form
{
    public TaskRepositoryInspectionDialog(
        string sourcePath,
        string detailText)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourcePath);
        ArgumentNullException.ThrowIfNull(detailText);

        Text = "检查并恢复任务仓库";
        AccessibleName = "检查并恢复任务仓库";
        AccessibleDescription =
            "只读展示任务、机器人、策略、交通和执行检查点，确认后重建场景。";
        StartPosition = FormStartPosition.CenterParent;
        ClientSize = new Size(980, 720);
        MinimumSize = new Size(680, 460);
        AutoScaleMode = AutoScaleMode.Dpi;
        Font = SystemFonts.MessageBoxFont;

        var source = new Label
        {
            Dock = DockStyle.Fill,
            AutoEllipsis = true,
            Text = sourcePath,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(4, 4, 0, 4),
            AccessibleName = "任务仓库文件路径",
        };
        var detail = new TextBox
        {
            Dock = DockStyle.Fill,
            Multiline = true,
            ReadOnly = true,
            ScrollBars = ScrollBars.Both,
            WordWrap = false,
            BorderStyle = BorderStyle.FixedSingle,
            BackColor = SystemColors.Window,
            ForeColor = SystemColors.WindowText,
            Text = detailText,
            AccessibleName =
                $"任务仓库检查详情，{detailText.Count(character => character == '\n') + 1} 行",
            AccessibleRole = AccessibleRole.Text,
            HideSelection = false,
        };
        var restoreButton = new Button
        {
            Text = "确认恢复",
            AutoSize = true,
            DialogResult = DialogResult.OK,
            AccessibleName = "确认恢复任务仓库",
        };
        var cancelButton = new Button
        {
            Text = "取消",
            AutoSize = true,
            DialogResult = DialogResult.Cancel,
            AccessibleName = "取消恢复任务仓库",
        };
        var buttonBar = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            AutoSize = true,
            Padding = new Padding(0, 8, 0, 0),
        };
        buttonBar.Controls.Add(restoreButton);
        buttonBar.Controls.Add(cancelButton);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            Padding = new Padding(12),
        };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.Controls.Add(source, 0, 0);
        layout.Controls.Add(detail, 0, 1);
        layout.Controls.Add(buttonBar, 0, 2);
        Controls.Add(layout);

        AcceptButton = restoreButton;
        CancelButton = cancelButton;
        ActiveControl = restoreButton;
        Shown += (_, _) => restoreButton.Focus();
    }
}
