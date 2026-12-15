using RobotSim.Core.Map;
using RobotSim.WinForms.Controls;

namespace RobotSim.WinForms.Forms;

/// <summary>人工设置每列和每行的固定方向；0 表示双向。</summary>
internal sealed class TrafficLaneDirectionDialog : Form
{
    private readonly DataGridView _grid = new();
    private readonly GridMap _map;

    private TrafficLaneDirectionDialog(
        GridMap map,
        IReadOnlyList<ManualTrafficLaneDirection> current)
    {
        _map = map;
        Text = "固定车道方向";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.Sizable;
        MinimizeBox = false;
        ShowInTaskbar = false;
        BackColor = UiTheme.Card;
        Font = UiTheme.FontBody;
        ClientSize = new Size(
            UiTheme.Scale(560),
            UiTheme.Scale(620));
        MinimumSize = new Size(
            UiTheme.Scale(480),
            UiTheme.Scale(420));

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 1,
            RowCount = 3,
            BackColor = UiTheme.Card,
            Padding = new Padding(UiTheme.Scale(14)),
        };
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(46)));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100f));
        layout.RowStyles.Add(
            new RowStyle(SizeType.Absolute, UiTheme.Scale(48)));

        layout.Controls.Add(
            new Label
            {
                Text =
                    "序号与格坐标一致，均从 0 开始。只给连续可通行的整行/整列设置方向；" +
                    "“双向”不产生固定方向。人工配置优先于自动预设。",
                AutoSize = false,
                Dock = DockStyle.Fill,
                ForeColor = UiTheme.TextMuted,
                Font = UiTheme.FontSmall,
            },
            column: 0,
            row: 0);

        _grid.Dock = DockStyle.Fill;
        _grid.AllowUserToAddRows = false;
        _grid.AllowUserToDeleteRows = false;
        _grid.AllowUserToResizeRows = false;
        _grid.RowHeadersVisible = false;
        _grid.AutoSizeColumnsMode =
            DataGridViewAutoSizeColumnsMode.Fill;
        _grid.SelectionMode =
            DataGridViewSelectionMode.CellSelect;
        _grid.MultiSelect = false;
        _grid.BackgroundColor = UiTheme.Card;
        _grid.BorderStyle = BorderStyle.FixedSingle;
        _grid.Columns.Add(
            new DataGridViewTextBoxColumn
            {
                HeaderText = "类型",
                Name = "kind",
                ReadOnly = true,
                FillWeight = 25,
            });
        _grid.Columns.Add(
            new DataGridViewTextBoxColumn
            {
                HeaderText = "行列位置",
                Name = "index",
                ReadOnly = true,
                FillWeight = 32,
            });
        _grid.Columns.Add(
            new DataGridViewComboBoxColumn
            {
                HeaderText = "允许方向",
                Name = "direction",
                FlatStyle = FlatStyle.Flat,
                FillWeight = 55,
            });
        Dictionary<(FixedTrafficLaneAxis Axis, int Coordinate), int>
            existing = current.ToDictionary(
                item => (item.Axis, item.Coordinate),
                item => item.Direction);
        Choice[] columnChoices =
        {
            new(-1, "向上（行号减小）"),
            new(0, "双向"),
            new(1, "向下（行号增加）"),
        };
        Choice[] rowChoices =
        {
            new(-1, "向左（列号减小）"),
            new(0, "双向"),
            new(1, "向右（列号增加）"),
        };
        for (int column = 0; column < map.Columns; column++)
        {
            AddDirectionRow(
                "列",
                column,
                FixedTrafficLaneAxis.Column,
                existing.GetValueOrDefault(
                    (FixedTrafficLaneAxis.Column, column)),
                columnChoices);
        }
        for (int row = 0; row < map.Rows; row++)
        {
            AddDirectionRow(
                "行",
                row,
                FixedTrafficLaneAxis.Row,
                existing.GetValueOrDefault(
                    (FixedTrafficLaneAxis.Row, row)),
                rowChoices);
        }
        layout.Controls.Add(_grid, column: 0, row: 1);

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
        layout.Controls.Add(actions, column: 0, row: 2);
        Controls.Add(layout);
        AcceptButton = confirm;
        CancelButton = cancel;
        Shown += (_, _) => _grid.ClearSelection();
    }

    public IReadOnlyList<ManualTrafficLaneDirection>
        Directions { get; private set; } =
            Array.Empty<ManualTrafficLaneDirection>();

    public static IReadOnlyList<ManualTrafficLaneDirection>?
        Prompt(
            IWin32Window owner,
            GridMap map,
            IReadOnlyList<ManualTrafficLaneDirection> current)
    {
        using var dialog =
            new TrafficLaneDirectionDialog(map, current);
        if (dialog.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }
        dialog._grid.EndEdit();
        var result = new List<ManualTrafficLaneDirection>();
        for (int row = 0;
             row < dialog._grid.Rows.Count;
             row++)
        {
            DataGridViewRow gridRow = dialog._grid.Rows[row];
            (FixedTrafficLaneAxis Axis, int Coordinate) identity =
                ((FixedTrafficLaneAxis Axis, int Coordinate))
                    gridRow.Tag!;
            FixedTrafficLaneAxis axis = identity.Axis;
            int coordinate = identity.Coordinate;
            object? value =
                gridRow.Cells["direction"].Value;
            int direction = value is null
                ? 0
                : Convert.ToInt32(value);
            result.Add(new ManualTrafficLaneDirection(
                axis,
                coordinate,
                direction));
        }
        dialog.Directions = Array.AsReadOnly(
            result.ToArray());
        return dialog.Directions;
    }

    private void AddDirectionRow(
        string kind,
        int coordinate,
        FixedTrafficLaneAxis axis,
        int direction,
        Choice[] choices)
    {
        int row = _grid.Rows.Add(
            kind,
            $"第{coordinate + 1}{kind}（索引{coordinate}）",
            direction);
        DataGridViewRow gridRow = _grid.Rows[row];
        gridRow.Tag = (axis, coordinate);
        var cell = (DataGridViewComboBoxCell)
            gridRow.Cells["direction"];
        cell.DataSource = choices;
        cell.DisplayMember = nameof(Choice.Label);
        cell.ValueMember = nameof(Choice.Direction);
        cell.Value = direction;
    }

    private sealed record Choice(
        int Direction,
        string Label);
}
