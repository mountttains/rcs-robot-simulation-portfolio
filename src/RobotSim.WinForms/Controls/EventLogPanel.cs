namespace RobotSim.WinForms.Controls;

/// <summary>
/// 底部事件流。按设计方案第 7.2 节，底部区回答「刚才发生过什么」。
/// </summary>
/// <remarks>
/// 这是后续所有里程碑验收的唯一凭证：任务状态流转、协议收发、模式切换
/// 都在这里留痕，因此必须有时间戳、可区分等级、且容量有上限。
/// 用 <see cref="ListView"/> 的虚拟模式以外的最简方式实现，避免在只有
/// 一台车的阶段引入过多控件复杂度。
/// </remarks>
public sealed class EventLogPanel : Panel
{
    /// <summary>保留的最大事件条数，超出后丢弃最早的。防止长时间运行耗尽内存。</summary>
    private const int MaxEntries = 500;

    /// <summary>一屏大约能看到的事件行数，用于判断是否需要滚动到最新。</summary>
    private const int VisibleRowCapacity = 2;

    private readonly ListView _list = new();

    public EventLogPanel()
    {
        BackColor = Color.FromArgb(248, 249, 251);
        Padding = new Padding(1, 0, 1, 1);

        var header = new Label
        {
            Text = "事件流",
            Dock = DockStyle.Top,
            Height = 22,
            TextAlign = ContentAlignment.MiddleLeft,
            Padding = new Padding(6, 0, 0, 0),
            ForeColor = Color.FromArgb(90, 98, 110),
            BackColor = Color.FromArgb(236, 239, 243),
        };

        _list.Dock = DockStyle.Fill;
        _list.View = View.Details;
        _list.FullRowSelect = true;
        _list.GridLines = false;
        _list.HeaderStyle = ColumnHeaderStyle.Nonclickable;
        _list.MultiSelect = false;
        _list.HideSelection = false;
        _list.BorderStyle = BorderStyle.None;
        _list.Columns.Add("时间", 72, HorizontalAlignment.Left);
        _list.Columns.Add("类型", 56, HorizontalAlignment.Left);
        _list.Columns.Add("事件", 600, HorizontalAlignment.Left);

        // Dock 顺序同样是反的：先加 Fill，再加 Top，否则列表会盖住表头。
        Controls.Add(_list);
        Controls.Add(header);
    }

    /// <summary>
    /// 追加一条事件。只允许 UI 线程调用——事件流是表现层的一部分，
    /// 不承担跨线程缓冲职责，跨线程一侧应先进命令队列。
    /// </summary>
    public void Append(string category, string message)
    {
        var item = new ListViewItem(DateTime.Now.ToString("HH:mm:ss"));
        item.SubItems.Add(category);
        item.SubItems.Add(message);
        item.ForeColor = ColorFor(category);

        _list.Items.Add(item);
        // EnsureVisible 会触发滚动与重绘，在高频调用时（每帧刷新）可能长时间占用 UI 线程。
        // 这里改为仅在列表未满一屏时才滚动，避免每帧都发起滚动请求。
        if (_list.Items.Count <= VisibleRowCapacity)
        {
            item.EnsureVisible();
        }

        while (_list.Items.Count > MaxEntries)
        {
            _list.Items.RemoveAt(0);
        }
    }

    /// <summary>事件类型对应的颜色。与状态色保持一致的语义：等待/故障要能一眼看出。</summary>
    private static Color ColorFor(string category) => category switch
    {
        "故障" => Color.FromArgb(176, 58, 58),
        "警示" => Color.FromArgb(166, 116, 28),
        "任务" => Color.FromArgb(38, 90, 168),
        "协议" => Color.FromArgb(96, 72, 152),
        _ => Color.FromArgb(70, 76, 86),
    };
}
