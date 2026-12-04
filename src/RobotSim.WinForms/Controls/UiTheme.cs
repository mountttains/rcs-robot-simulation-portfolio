namespace RobotSim.WinForms.Controls;

/// <summary>
/// 界面统一视觉规范。集中定义配色、字号与间距，避免每个控件各写一套色值。
/// </summary>
/// <remarks>
/// <para>
/// 采用冷蓝灰工业底色、冰蓝卡片与 1px 描边，主强调色使用安全橙
/// <c>#C65022</c>。颜色只用于建立区域层级与操作优先级，不使用高饱和渐变或装饰性光效。
/// </para>
/// <para>
/// **强调色与机器人机身色必须保持可区分**：机身按调度状态取 <c>RGB(58,116,214)</c> 一系的六种色，
/// 由 <c>Rendering/SkiaRobotRenderer</c> 定义。<c>tools/</c> 下的窗口级脚本按
/// 「三通道各自在 ±14 内」识别机器人像素。橙红与机身蓝的三通道差均远大于 14，
/// 因此换色不影响该判据。
/// </para>
/// </remarks>
internal static class UiTheme
{
    // ---------- 基底 ----------
    /// <summary>页面底色 <c>--bg</c>。冷蓝灰底，与冰蓝卡片形成层次。</summary>
    public static readonly Color Shell = Color.FromArgb(227, 236, 246);

    /// <summary>顶部运行栏。深蓝底用于建立明确的平台级操作区。</summary>
    public static readonly Color Header = Color.FromArgb(23, 75, 164);

    /// <summary>深蓝顶栏上的次要文字。</summary>
    public static readonly Color HeaderMuted = Color.FromArgb(205, 224, 250);

    /// <summary>卡片/面板底色 <c>--panel</c>。</summary>
    public static readonly Color Card = Color.FromArgb(242, 248, 253);

    /// <summary>卡片描边 <c>--line</c>。</summary>
    public static readonly Color CardBorder = Color.FromArgb(205, 218, 233);

    /// <summary>更浅的分隔线 <c>--line-soft</c>，用于卡片内部行分隔与悬停底色。</summary>
    public static readonly Color CardBorderSoft = Color.FromArgb(229, 236, 245);

    /// <summary>区域标题文字 <c>--ink-2</c>。</summary>
    public static readonly Color SectionTitle = Color.FromArgb(66, 88, 111);

    /// <summary>正文文字 <c>--ink</c>。</summary>
    public static readonly Color TextPrimary = Color.FromArgb(24, 35, 47);

    /// <summary>次要文字 <c>--ink-3</c>。白底上的对比度保持在 4.5:1 以上。</summary>
    public static readonly Color TextMuted = Color.FromArgb(83, 101, 120);

    // ---------- 强调与状态 ----------
    /// <summary>主操作色 <c>--brand</c>。安全橙，只用于开始仿真、任务派发等主要动作。</summary>
    public static readonly Color Accent = Color.FromArgb(198, 80, 34);

    /// <summary>主操作色的浅底，用于分段控件选中块。</summary>
    public static readonly Color AccentSoft = Color.FromArgb(252, 239, 232);

    /// <summary>强调色的浅描边 <c>--brand-line</c>。</summary>
    public static readonly Color AccentLine = Color.FromArgb(240, 202, 184);

    /// <summary>导航与业务页签的蓝色选中态。与主操作橙色分工。</summary>
    public static readonly Color NavigationAccent = Color.FromArgb(24, 91, 194);

    /// <summary>导航与业务页签的浅蓝选中底色。</summary>
    public static readonly Color NavigationAccentSoft = Color.FromArgb(229, 239, 252);

    /// <summary>浅色背景上的强调文字。比填充色更深，避免小字号对比不足。</summary>
    public static readonly Color AccentText = Color.FromArgb(168, 59, 25);

    /// <summary>主按钮悬停色。比强调色略浅，避免悬停时整体过暗。</summary>
    public static readonly Color AccentHover = Color.FromArgb(186, 72, 30);

    /// <summary>主按钮按下色。只改变明度，不引入第二种强调色。</summary>
    public static readonly Color AccentPressed = Color.FromArgb(170, 62, 25);

    /// <summary>机器人空闲色。与 <see cref="Accent"/> 拉开色相，避免与主按钮混淆。</summary>
    public static readonly Color StateIdle = Color.FromArgb(58, 116, 214);

    /// <summary>机器人移动中 / 运行正常 <c>--ok</c> 系。</summary>
    public static readonly Color StateMoving = Color.FromArgb(42, 157, 110);

    /// <summary>被阻挡 / 告警 <c>--warn</c> 系。</summary>
    public static readonly Color StateWarn = Color.FromArgb(211, 135, 26);

    /// <summary>故障 <c>--danger</c> 系。</summary>
    public static readonly Color StateFault = Color.FromArgb(207, 68, 62);

    /// <summary>成功态的浅底 <c>--ok-soft</c>。</summary>
    public static readonly Color StateOkSoft = Color.FromArgb(234, 245, 240);

    /// <summary>告警态的浅底 <c>--warn-soft</c>。</summary>
    public static readonly Color StateWarnSoft = Color.FromArgb(251, 243, 228);

    /// <summary>故障态的浅底 <c>--danger-soft</c>。</summary>
    public static readonly Color StateFaultSoft = Color.FromArgb(251, 236, 235);

    /// <summary>列表选中行底色。使用导航蓝浅色，避免与主操作橙色混用。</summary>
    public static readonly Color SelectedRow = Color.FromArgb(229, 239, 252);

    /// <summary>表格行悬停底色 <c>#FAFBFC</c>。</summary>
    public static readonly Color RowHover = Color.FromArgb(250, 251, 252);

    /// <summary>进度条槽与占位块用的浅灰。</summary>
    public static readonly Color TrackGray = Color.FromArgb(219, 229, 240);

    /// <summary>浅色按钮的悬停底色。</summary>
    public static readonly Color SurfaceHover = Color.FromArgb(240, 246, 252);

    /// <summary>浅色按钮的按下底色。</summary>
    public static readonly Color SurfacePressed = Color.FromArgb(233, 241, 249);

    /// <summary>键盘焦点框颜色。</summary>
    public static readonly Color FocusRing = Color.FromArgb(52, 112, 196);

    // ---------- 机器人状态色 ----------
    // 这四色是地图上唯一的「车在哪、在干什么」信号，因此单独成组而不是复用上面的语义色。
    // 语义色里的 StateIdle 是蓝、StateMoving 是绿、StateWarn 是橙、StateFault 是红，
    // 用它们上色会让「卸货」与「警告」同色，操作者分不清是业务阶段还是异常。

    /// <summary>空闲车：蓝色。与 <see cref="StateIdle"/> 同色，因为语义就是同一个。</summary>
    public static readonly Color AgvIdle = Color.FromArgb(58, 116, 214);

    /// <summary>载货 / 任务执行中：绿色。</summary>
    public static readonly Color AgvCarrying = Color.FromArgb(38, 158, 92);

    /// <summary>卸货：黄色。</summary>
    public static readonly Color AgvDropping = Color.FromArgb(214, 160, 40);

    /// <summary>浅色背景上的卸货/取货状态文字色，比机身黄色更深以满足正文对比度。</summary>
    public static readonly Color StateDroppingText = Color.FromArgb(122, 78, 0);

    /// <summary>死锁：红色。</summary>
    public static readonly Color AgvDeadlocked = Color.FromArgb(196, 48, 48);

    // ---------- 地图区 ----------
    /// <summary>地图区域之外的画布底色。保持浅色，让深色地图像嵌在卡片里的独立工作面。</summary>
    public static readonly Color MapCanvasBackground = Card;

    /// <summary>地图实际场地的底色。中性深灰让作业区与站点形成清晰前景层次。</summary>
    public static readonly Color MapBackground = Color.FromArgb(69, 76, 82);

    /// <summary>地图次要网格线 <c>--grid</c>。</summary>
    public static readonly Color MapGrid = Color.FromArgb(100, 109, 116);

    /// <summary>地图每五格的参考线 <c>--grid-bold</c>。</summary>
    public static readonly Color MapGridBold = Color.FromArgb(122, 133, 141);

    /// <summary>地图外边框，比粗网格再深一档，用于框出场地范围。</summary>
    public static readonly Color MapBorder = Color.FromArgb(46, 53, 58);

    /// <summary>作业通道底色。参考工业调度画面，以浅青色把机器人可行区域从底色中抬出来。</summary>
    public static readonly Color LaneFill = Color.FromArgb(211, 248, 249);

    /// <summary>作业通道边缘，比底色深一档，避免多条通道相邻时边界消失。</summary>
    public static readonly Color LaneLine = Color.FromArgb(117, 204, 213);

    /// <summary>业务区域虚线框描边。与导航蓝同族。</summary>
    public static readonly Color ZoneLine = Color.FromArgb(135, 211, 242);

    /// <summary>业务区域填充。用蓝色区分“上料/待命”等区域与青色作业通道。</summary>
    public static readonly Color ZoneFill = Color.FromArgb(47, 139, 196);

    /// <summary>第二个业务区域色。仅作视觉区分，不表达限速、禁入等调度语义。</summary>
    public static readonly Color ZoneFillSecondary = Color.FromArgb(38, 142, 132);

    /// <summary>第三个业务区域色。仅作视觉区分，供地图包含更多区域时使用。</summary>
    public static readonly Color ZoneFillTertiary = Color.FromArgb(105, 91, 158);

    /// <summary>待命/停靠区域虚线框描边，中性灰。</summary>
    public static readonly Color StandbyLine = Color.FromArgb(214, 220, 228);

    /// <summary>待命/停靠区域填充。</summary>
    public static readonly Color StandbyFill = Color.FromArgb(241, 246, 251);

    /// <summary>障碍格填充。冷蓝灰实体块，比空地更明确，但不抢机器人状态色。</summary>
    public static readonly Color MapObstacle = Color.FromArgb(168, 188, 210);

    /// <summary>障碍格斜纹。</summary>
    public static readonly Color MapObstacleStripe = Color.FromArgb(102, 127, 158);

    /// <summary>障碍镂空边缘。深色地图上必须比底色亮，否则墙体轮廓会消失。</summary>
    public static readonly Color MapObstacleEdge = Color.FromArgb(150, 164, 174);

    /// <summary>格口空闲态填充。</summary>
    public static readonly Color ChuteIdleFill = Color.FromArgb(49, 139, 99);

    /// <summary>格口空闲态描边。</summary>
    public static readonly Color ChuteIdleLine = Color.FromArgb(27, 91, 65);

    /// <summary>上料口橙色内芯。</summary>
    public static readonly Color PickupFill = Color.FromArgb(242, 132, 25);

    /// <summary>上料口黑色外框。</summary>
    public static readonly Color PickupFrame = Color.FromArgb(18, 21, 24);

    // ---------- 字号 ----------
    /// <summary>
    /// 字族。模板用微软雅黑，与 Windows 中文界面默认观感一致；
    /// 英文与数字由 GDI+ 自动回落，字形更紧凑。
    /// </summary>
    private const string FontFamilyName = "Microsoft YaHei UI";

    /// <summary>等宽字族，用于编号、时间戳、坐标。</summary>
    private const string MonoFontFamilyName = "Consolas";

    /// <summary>品牌或页面级标题。</summary>
    public static readonly Font FontPageTitle = new(FontFamilyName, 16F, FontStyle.Bold);

    /// <summary>卡片标题 / 区域标题。</summary>
    public static readonly Font FontTitle = new(FontFamilyName, 11.5F, FontStyle.Bold);

    /// <summary>正文。</summary>
    public static readonly Font FontBody = new(FontFamilyName, 10F, FontStyle.Regular);

    /// <summary>小号辅助文字（表头、副标题、图例）。</summary>
    public static readonly Font FontSmall = new(FontFamilyName, 9.5F, FontStyle.Regular);

    /// <summary>KPI 大号数值。</summary>
    public static readonly Font FontMetric = new(FontFamilyName, 24F, FontStyle.Bold);

    /// <summary>等宽字体。用于编号与坐标。</summary>
    public static readonly Font FontMono = new(MonoFontFamilyName, 10F, FontStyle.Regular);

    // ---------- DPI ----------
    /// <summary>
    /// 当前 DPI 相对 96 的倍数。SystemAware 模式下进程内恒定，只初始化一次。
    /// </summary>
    /// <remarks>
    /// 这个系数不能用「字体看起来还好」来判断是否必要：字号以磅为单位，
    /// GDI+ 会按真实 DPI 放大（144 DPI 下 9pt 约 18px 行高），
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
    private const int GapDesign = 8;

    private const int CardPaddingDesign = 12;

    /// <summary>间距常量，保持各卡片内边距一致。</summary>
    public static int Gap => Scale(GapDesign);

    public static int CardPadding => Scale(CardPaddingDesign);

    /// <summary>卡片圆角半径。工业卡片统一使用 8px。</summary>
    public static int CornerRadius => Scale(8);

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
