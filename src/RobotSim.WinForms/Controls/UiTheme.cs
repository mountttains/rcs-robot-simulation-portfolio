namespace RobotSim.WinForms.Controls;

/// <summary>
/// 界面统一视觉规范。集中定义配色、字号与间距，避免每个控件各写一套色值。
/// </summary>
/// <remarks>
/// 配色取自对 openTCS 运行期监控台（Operations Desk）与商业产品对外截图的归纳：
/// 深色地图区承载空间信息，浅色周边承载文字信息。两者明度差拉开后，
/// 视线会自然落在中间的地图上，而不是散在四周的控件上。
/// </remarks>
internal static class UiTheme
{
    // ---------- 基底 ----------
    /// <summary>窗口整体底色。偏冷的浅灰，与纯白形成层次。</summary>
    public static readonly Color Shell = Color.FromArgb(238, 241, 245);

    /// <summary>卡片（分区容器）底色。</summary>
    public static readonly Color Card = Color.FromArgb(252, 253, 254);

    /// <summary>卡片描边。</summary>
    public static readonly Color CardBorder = Color.FromArgb(214, 220, 228);

    /// <summary>区域标题文字。</summary>
    public static readonly Color SectionTitle = Color.FromArgb(88, 97, 110);

    /// <summary>正文文字。</summary>
    public static readonly Color TextPrimary = Color.FromArgb(38, 44, 54);

    /// <summary>次要文字。</summary>
    public static readonly Color TextMuted = Color.FromArgb(126, 135, 148);

    // ---------- 强调与状态 ----------
    /// <summary>主强调色，用于运行中、选中、可交互元素。</summary>
    /// <remarks>
    /// 刻意压暗，避免与机器人机身色 RGB(58,116,214) 接近：
    /// 验收脚本按「三通道各自在 ±14 内」识别机器人像素，
    /// 强调色一旦落进这个邻域，指标条上的色块就会被误判成机器人，
    /// 重心被拉到画布上方，前进位移验证随之失效。
    /// 当前取值与机身色的三通道差为 26/28/42，均在容差之外。
    /// </remarks>
    public static readonly Color Accent = Color.FromArgb(32, 88, 172);

    /// <summary>机器人空闲。与 <see cref="Accent"/> 同色，同样须远离机身色。</summary>
    public static readonly Color StateIdle = Color.FromArgb(32, 88, 172);

    /// <summary>机器人移动中。</summary>
    public static readonly Color StateMoving = Color.FromArgb(20, 148, 158);

    /// <summary>被阻挡 / 告警。</summary>
    public static readonly Color StateWarn = Color.FromArgb(196, 108, 24);

    /// <summary>故障。</summary>
    public static readonly Color StateFault = Color.FromArgb(184, 52, 52);

    /// <summary>列表选中行底色。是 <see cref="Accent"/> 的浅色调，不能与机器人机身色接近。</summary>
    public static readonly Color SelectedRow = Color.FromArgb(228, 236, 248);

    // ---------- 字号 ----------
    public static readonly Font FontTitle = new("Segoe UI", 9F, FontStyle.Bold);
    public static readonly Font FontBody = new("Segoe UI", 8.5F, FontStyle.Regular);
    public static readonly Font FontMetric = new("Segoe UI Semibold", 11F, FontStyle.Regular);
    public static readonly Font FontMono = new("Consolas", 8.5F, FontStyle.Regular);

    // ---------- DPI ----------
    /// <summary>
    /// 当前 DPI 相对 96 的倍数。SystemAware 模式下进程内恒定，只初始化一次。
    /// </summary>
    /// <remarks>
    /// 这个系数不能用「字体看起来还好」来判断是否必要：字号以磅为单位，
    /// GDI+ 会按真实 DPI 放大（144 DPI 下 8.5pt 约 18px 行高），
    /// 而代码里的高度全是设计像素。不换算就会出现字长到框外、
    /// 文字下半截被裁掉、按钮标题被截成半句的现象。
    /// </remarks>
    public static float ScaleFactor { get; private set; } = 1.0f;

    /// <summary>
    /// 在类型首次被访问时完成 DPI 探测。
    /// </summary>
    /// <remarks>
    /// 放在静态构造里而不是让入口显式调用：各控件的尺寸常量是静态字段，
    /// 它们的初始化会先触发本类型的静态初始化；若改由入口调用，
    /// 一旦有人在入口之前构造控件，就会以 1.0 的系数算出一套偏小的尺寸。
    /// 静态字段初始化器先于静态构造体执行，而 <see cref="Gap"/> 之类是属性、
    /// 取值时才计算，因此这里的顺序天然正确。
    /// </remarks>
    static UiTheme()
    {
        InitializeDpi();
    }

    /// <summary>以 96 DPI 为基准，把设计像素换算成当前 DPI 下的实际像素。</summary>
    public static int Scale(int designPixels) => (int)Math.Round(designPixels * ScaleFactor);

    /// <summary>
    /// 用桌面 DC 的 DPI 初始化缩放系数。
    /// 必须在创建任何控件之前调用一次，否则控件会按 96 DPI 的尺寸建成后再也不会重算。
    /// </summary>
    public static void InitializeDpi()
    {
        using Graphics desktop = Graphics.FromHwnd(IntPtr.Zero);
        ScaleFactor = desktop.DpiX / 96.0f;
    }

    /// <summary>间距基准值（未缩放），需要实际像素时用 <see cref="Scale"/>。</summary>
    private const int GapDesign = 6;

    private const int CardPaddingDesign = 8;

    /// <summary>间距常量，保持各卡片内边距一致。</summary>
    public static int Gap => Scale(GapDesign);

    public static int CardPadding => Scale(CardPaddingDesign);

    /// <summary>把颜色按比例向白或黑混合，用于生成悬停/按下态，避免手写两套色值。</summary>
    public static Color Mix(Color color, Color target, double ratio)
    {
        ratio = Math.Clamp(ratio, 0.0, 1.0);
        return Color.FromArgb(
            (int)(color.R + ((target.R - color.R) * ratio)),
            (int)(color.G + ((target.G - color.G) * ratio)),
            (int)(color.B + ((target.B - color.B) * ratio)));
    }
}
