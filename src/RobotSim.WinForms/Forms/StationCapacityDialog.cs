using RobotSim.Core.Sites;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>单独修改一个上料口或格口的服务容量。</summary>
internal sealed class StationCapacityDialog : Form
{
    private readonly NumericUpDown _capacity = new();

    private StationCapacityDialog(
        string stationId,
        StationKind kind,
        int currentCapacity)
    {
        Text = "修改站点容量";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = UiTheme.Card;
        Font = UiTheme.FontBody;
        ClientSize = new Size(
            UiTheme.Scale(420),
            UiTheme.Scale(180));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 2,
            RowCount = 4,
            BackColor = UiTheme.Card,
            Padding = new Padding(UiTheme.Scale(16)),
        };
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Absolute, UiTheme.Scale(120)));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(38)));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(42)));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(42)));

        string kindName = kind == StationKind.Pickup
            ? "上料口"
            : "格口";
        layout.Controls.Add(
            new Label
            {
                Text = $"{kindName} {stationId} 的服务容量",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                ForeColor = UiTheme.SectionTitle,
            },
            column: 0,
            row: 0);
        layout.SetColumnSpan(
            layout.GetControlFromPosition(0, 0)!,
            2);

        _capacity.Minimum = 1;
        _capacity.Maximum = Station.MaxServiceCapacity;
        _capacity.Value = Math.Clamp(
            currentCapacity,
            (int)_capacity.Minimum,
            (int)_capacity.Maximum);
        _capacity.AccessibleName = "站点服务容量";
        _capacity.Dock = DockStyle.Fill;
        layout.Controls.Add(_capacity, column: 1, row: 1);
        layout.Controls.Add(
            new Label
            {
                Text = "增加容量会自动补齐可用队列格；容量减少时释放多余队列格。",
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = UiTheme.TextMuted,
                Font = UiTheme.FontSmall,
            },
            column: 0,
            row: 2);
        layout.SetColumnSpan(
            layout.GetControlFromPosition(0, 2)!,
            2);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var confirm = new Button
        {
            Text = "确定",
            DialogResult = DialogResult.OK,
            AutoSize = true,
        };
        var cancel = new Button
        {
            Text = "取消",
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
        };
        actions.Controls.Add(confirm);
        actions.Controls.Add(cancel);
        layout.Controls.Add(actions, column: 0, row: 3);
        layout.SetColumnSpan(
            layout.GetControlFromPosition(0, 3)!,
            2);
        Controls.Add(layout);
        AcceptButton = confirm;
        CancelButton = cancel;
    }

    public int ServiceCapacity => (int)_capacity.Value;

    public static int? Prompt(
        IWin32Window owner,
        string stationId,
        StationKind kind,
        int currentCapacity)
    {
        using var dialog = new StationCapacityDialog(
            stationId,
            kind,
            currentCapacity);
        return dialog.ShowDialog(owner) == DialogResult.OK
            ? dialog.ServiceCapacity
            : null;
    }
}
