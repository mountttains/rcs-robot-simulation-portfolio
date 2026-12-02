namespace RobotSim.WinForms.Forms;

internal enum MapFileDialogMode
{
    Open,
    Save,
}

/// <summary>
/// 地图文件路径输入。路径可直接填写，也可通过系统文件选择器浏览。
/// </summary>
/// <remarks>
/// 单独提供可编辑路径，是为了让窗口自动化不依赖系统文件选择器的内部控件树；
/// 普通用户仍可从“浏览…”进入系统选择器。
/// </remarks>
internal sealed class MapFilePathDialog : Form
{
    private readonly MapFileDialogMode _mode;
    private readonly TextBox _path = new();

    private MapFilePathDialog(MapFileDialogMode mode, string? initialPath)
    {
        _mode = mode;
        Text = mode == MapFileDialogMode.Open ? "打开地图文件" : "保存当前地图";
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        ShowInTaskbar = false;
        ClientSize = new Size(620, 154);

        var layout = new TableLayoutPanel
        {
            Dock = DockStyle.Fill,
            ColumnCount = 3,
            RowCount = 3,
            Padding = new Padding(16),
        };
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 96));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 82));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 38));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 42));

        layout.Controls.Add(
            new Label
            {
                Text = "地图文件路径",
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0, 6, 8, 6),
            },
            column: 0,
            row: 0);

        _path.AccessibleName = "地图文件路径";
        _path.Dock = DockStyle.Fill;
        _path.Text = initialPath ?? string.Empty;
        _path.Margin = new Padding(0, 2, 8, 8);
        layout.Controls.Add(_path, column: 1, row: 0);

        var browse = new Button
        {
            Text = "浏览…",
            AccessibleName = "浏览地图文件",
            Dock = DockStyle.Fill,
            Margin = new Padding(0, 1, 0, 7),
        };
        browse.Click += (_, _) => Browse();
        layout.Controls.Add(browse, column: 2, row: 0);

        var hint = new Label
        {
            Text = mode == MapFileDialogMode.Open
                ? "加载失败时保留当前场景；支持 schema v1/v2。"
                : "保存为 schema v2；相同内容使用稳定字段顺序。",
            AutoSize = true,
            ForeColor = SystemColors.GrayText,
            Margin = new Padding(0, 4, 0, 4),
        };
        layout.Controls.Add(hint, column: 1, row: 1);
        layout.SetColumnSpan(hint, 2);

        var actions = new FlowLayoutPanel
        {
            Dock = DockStyle.Fill,
            FlowDirection = FlowDirection.RightToLeft,
            WrapContents = false,
            Margin = Padding.Empty,
        };
        var cancel = new Button
        {
            Text = "取消",
            DialogResult = DialogResult.Cancel,
            AutoSize = true,
        };
        var confirm = new Button
        {
            Text = "确定",
            AccessibleName = "确定地图文件路径",
            AutoSize = true,
        };
        confirm.Click += (_, _) => Confirm();
        actions.Controls.Add(cancel);
        actions.Controls.Add(confirm);
        layout.Controls.Add(actions, column: 1, row: 2);
        layout.SetColumnSpan(actions, 2);

        AcceptButton = confirm;
        CancelButton = cancel;
        Controls.Add(layout);
    }

    public string? FilePath { get; private set; }

    public static string? Prompt(
        IWin32Window owner,
        MapFileDialogMode mode,
        string? initialPath = null)
    {
        using var dialog = new MapFilePathDialog(mode, initialPath);
        return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FilePath : null;
    }

    private void Browse()
    {
        using FileDialog picker = _mode == MapFileDialogMode.Open
            ? new OpenFileDialog
            {
                Title = "选择地图文件",
                Filter = "RCS 地图 (*.json)|*.json|所有文件 (*.*)|*.*",
                CheckFileExists = true,
                Multiselect = false,
            }
            : new SaveFileDialog
            {
                Title = "选择地图保存位置",
                Filter = "RCS 地图 (*.json)|*.json",
                DefaultExt = "json",
                AddExtension = true,
            };

        if (_path.Text.Length > 0)
        {
            string? directory = Path.GetDirectoryName(_path.Text);
            if (!string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory))
            {
                picker.InitialDirectory = directory;
            }
        }

        if (picker.ShowDialog(this) == DialogResult.OK)
        {
            _path.Text = picker.FileName;
        }
    }

    private void Confirm()
    {
        string entered = _path.Text.Trim();
        if (entered.Length == 0)
        {
            ShowValidation("请填写地图文件路径。");
            return;
        }

        try
        {
            string fullPath = Path.GetFullPath(entered);
            if (_mode == MapFileDialogMode.Open && !File.Exists(fullPath))
            {
                ShowValidation("指定的地图文件不存在。");
                return;
            }

            if (_mode == MapFileDialogMode.Save
                && string.IsNullOrEmpty(Path.GetExtension(fullPath)))
            {
                fullPath += ".json";
            }

            FilePath = fullPath;
            DialogResult = DialogResult.OK;
            Close();
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            ShowValidation(ex.Message);
        }
    }

    private void ShowValidation(string message)
    {
        MessageBox.Show(
            this,
            message,
            "地图文件路径无效",
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning);
        _path.Focus();
    }
}
