# 开发进度（DEVELOPMENT_PROGRESS）

> 最后更新：2026-11-26

## 当前里程碑

**S8 已完成 — 死锁自动恢复 + 任务回流与超时 + 地图 schema v2 + 独立仿真线程**
→ 下一步：分拣任务 UI 闭环（主干 2），再多机 UI（主干 3）

| 项 | 数值 |
|---|---:|
| 实际测试用例 | **452**（`dotnet test` 实测，通过 452 / 失败 0 / 跳过 0） |
| 测试方法声明 | **385**（367 `[Fact]` + 18 `[Theory]`） |
| 编译 | 0 警告、0 错误 |
| 专项验证未通过项 | **1**（`verify-v3-path-stable.ps1`） |

**`452/452 通过` 只描述单元测试，不等于系统通过所有验收。**
三个数字口径详见 `docs/06-testing/TEST_REPORT.md` 批次 #10。

### 本轮完成能力（2026-11-26）

| 项 | 依据 |
|---|---|
| 死锁自动恢复 | `DeadlockRecoveryPolicy` + `FleetSimulation` 恢复流程；15 项新测试 |
| 任务回流 `Returning` | `TaskState.Returning = 9`，卸货后返回待命格，到达才 Completed |
| 待命格可配置 | `DispatchOptions.StandbyCells`；排除已占用格后取最近，占满退回最近 |
| 任务超时 | `NoProgressTimeoutSeconds` 默认 120s，仿真时间计时，只对在路上状态生效 |
| 平均任务周期 | `ThroughputMetrics` 补指标，重复完成不重复计入 |
| 地图 schema v2 | `ZoneDto` + v1/v2 双版本加载 + 区域几何校验（无调度语义） |
| **独立仿真线程（主干 1）** | `SimulationHost`：后台线程独占引擎，UI 只投递命令与读快照；UI Timer 降为纯刷新 |

### 本轮修复的串联缺陷（重要）

`FleetSimulation` 到达目标后把计划永久钉在 `Arrived`，而调度器释放任务时不清目标。
`SortingDispatcher` 原来只认 `Idle`，导致**做完一单的车再也接不到第二单**。
370 项测试里没有一条能抓到——单任务周期测试证明不了连续两单能跑通。

修复：空闲判据放宽到 `Idle || Arrived`，靠 `_robotToTask` 排除仍持有任务的车。

### 已知未通过判据（不得被通过率掩盖）

`tools/verify-v3-path-stable.ps1`：路径像素数单调不增判据在序列
`135,123,119,346,339,325,307,307` 的第 4 点上升。已排除界面重算与引擎重规划，
最可疑是**判据前提错误**（`PathIndex` 只在直线段末尾前移，整段行驶期间剩余路径长度不变）。
该脚本仅作取证探针，**不作验收依据**；路径不漂移目前**仅有引擎层单测证据**。

## 历史里程碑

**S6 + S7 — 连续运动内核 + 站点/任务/分拣业务模块（已完成）。**

状态：已完成并通过验证。依据见 `docs/06-testing/TEST_REPORT.md` 批次 #9（当时基线 370） 。

| 项 | 依据 |
|---|---|
| 寻路 | `Pathfinding/`：A* 与 Dijkstra 两套独立主循环，同图同代价；三张固定测试地图 |
| 点击导航 | 点击非障碍格 → 规划 → 沿路径到达 → 回 Idle；点障碍格拒绝并给出提示 |
| 取消目的地 | 右键或 Esc 取消，同时投递 `Stop`，避免界面已取消而机器人仍跑 |
| M3 验收脚本 | `verify-m3-navigation.ps1`（15 项）、`verify-m3-showcase.ps1`（6 项）、`verify-m3-clock.ps1`（4 项） |

### 2026-11-25 本轮新增

| 项 | 说明 |
|---|---|
| `SimulationClock` | 按 `Stopwatch` 实测经过时间换算仿真步数，修设计方案 9.4.1 的时间基准缺陷；余量保留、超限丢弃并同步扣除 |
| 「验收演示」入口 | 顶部控制条新增一键演示，把 M0 视口 → 算法对比 → M3 导航 → M1 键控串成自动序列，可随时中止 |
| `DemoScenarios` | 从当前格挑选「最远的可达角点」作为演示目的地，避免固定目标在机器人已在该格时退化成零路径 |
| 取消目的地 | `SkiaCanvasControl` 新增 `CancelRequested`，右键与 Esc 双入口 |
| `verify-m3-clock.ps1` | 运动学一致性回归守卫。**明确不承担证明时钟修复的职责**，原因见设计方案 9.4.1 的反向实验记录 |

### 反向实验结论（重要，勿删）

把 UI 循环改回旧的常量推算后重跑 `verify-m3-clock.ps1`，**仍然 ALL PASS**。
反推：WinForms `Timer` 走 `SetTimer`，33 ms 请求被系统时钟 15.6 ms 分辨率向上取整到 ≈46.8 ms，
旧实现每轮推进 50 ms，两者只差约 6.8%，缺陷在本机被掩盖。

结论：时间基准的修复**目前只有单元测试证据**（`SimulationClockTests`，10 项），
窗口级无法证伪，不得表述为「已通过运行验证证明生效」。

## 已完成里程碑

**M2.5 — 五区布局骨架与底部事件流**：已完成。

已完成内容：

| 项 | 说明 |
|---|---|
| 顶部参数栏 | 速度 / 加速度滑杆与演示启停按钮（M1 已有，保持） |
| 地图区 | 直接作为窗体子控件，独占中间区域 |
| 底部事件流 | 新增 `EventLogPanel`，带时间戳、按类型着色、容量上限 500 条 |
| 左栏 / 右栏 | 容器已就位并无条件挂载（M4 填多车列表）；**代码中不存在 `SideRailEnabled` 开关** |
| 状态栏 | 提示段 + 四项数值（M0/M1 已有，保持） |


本轮修掉的两个真实缺陷：

| 缺陷 | 现象 | 根因 | 修复 |
|---|---|---|---|
| 状态滞留 | 到达格中心后状态永久停在「移动中」，不回空闲 | 事件流 `EnsureVisible()` 每帧触发滚动重绘，阻塞 UI 定时器 | 仅在列表未满一屏时滚动 |
| 键盘与平移失效 | W/A/D 与中键平移全部无响应 | 画布被容器面板包裹，容器成为「面积最大的子窗口」抢走消息 | 画布改为窗体的直接子控件 |

**M2 — 渲染后端替换为 SkiaSharp（对应课题 4）**

状态：**已完成并通过全量验收。** 既有 5 个运行脚本全 PASS；新增 Skia 自检 5/5、稳定性与内存 3/3；端到端单帧绘制 p95 **6.35 ms**（帧预算 33.33 ms）。

**M1 — 单机器人运动与键控（对应课题 2、3）**

状态：**已完整实现并通过验证。** W/↑ 前进、A/← 左转、D/→ 右转经真实按键消息验证通过。

M0 状态：**全部验收项通过**。

## UI 完善（本轮）

按 v2 设计文档「观测事实」一节列出的缺陷逐项修复：

| 编号 | 缺陷 | 修复 |
|---|---|---|
| U1 | 状态栏提示被字符级硬截断（`中键或空格+左键平`） | 提示段独占可压缩空间，数值段不参与压缩；按实测宽度在完整/紧凑两档文案间显式降级 |
| U2 | 顶栏绝对坐标，窄窗口控件重叠、宽窗口大片空白 | 改 `TableLayoutPanel` 八列布局，加速度数值与按钮用 `FlowLayoutPanel` 串组 |
| U3 | 「自动演示/停止」无状态联动，可重复叠加路线 | 新增 `UpdateRunStateControls`，按 `Robot.State == Moving` 驱动互斥切换 |
| U4 | 标题停留在 M1 | 改为 `M2 渲染后端（SkiaSharp）` |
| U5 | 数值标签宽度随位数变化致滑块抖动 | 两个数值标签设 `MinimumSize` |

### 布局实测

| 窗口 | 顶栏 | 状态栏 |
|---|---|---|
| 1300×800 | 左对齐紧凑、无重叠、右侧留白 | 完整文案 |
| 780×560 | 全部完整可见、无重叠 | 自动降级为紧凑文案 |

### 按钮联动实测

初始 `演示可用/停止禁用` → 点演示 `禁用/可用` → 点停止 `可用/禁用`，三态闭环。

### 本轮有意未做

- v2 第 11 章「待核对项」（旋转步进、`cellSize` 反解、双击语义）属设计确认，非 UI 缺陷。
- 课题 8 机器人管理 UI（状态列表、增删机器、产能）属 **M4** 范围，单机器人阶段不提前引入。

## M2 已完成的功能

### 依赖与目标框架

| 项目 | 变更 |
|---|---|
| `RobotSim.WinForms.csproj` | TFM `net10.0-windows` → **`net10.0-windows10.0.19041.0`**；新增唯一显式包引用 `SkiaSharp.Views.WindowsForms 4.157.0` |

TFM 必须写全平台版本：该包只提供 `net10.0-windows10.0.19041` 资产，不写会回退到 net48 并触发 NU1701。`SkiaSharp` 与 `SkiaSharp.NativeAssets.Win32` 走传递依赖，无需重复声明；原生库落在 `runtimes/win-{x64,x86,arm64}/native/libSkiaSharp.dll`。

### RobotSim.WinForms（新增）

| 文件 | 职责 |
|---|---|
| `Rendering/SkiaGridRenderer.cs` | Skia 网格渲染。常量、取整方式、三档配色与 GDI+ 版逐一对应；不用 `SetMatrix`，全走 `ViewTransform`，保证像素取整与 GDI+ 一致 |
| `Rendering/SkiaRobotRenderer.cs` | Skia 机器人渲染。机身/朝向箭头/阻挡红圈/编号徽标；箭头路径按朝向预建缓存，绘制时 `Translate`+`Scale` 定位 |
| `Controls/SkiaCanvasControl.cs` | 继承 `SKControl`，承载 Skia 绘制与全部输入逻辑。事件名、`Map`、`Zoom`、`UpdateRobotSnapshot`、`ResetView` 与 GDI+ 版完全一致 |

### 关键实现约束（踩过的坑）

- **必须自行补 `ControlStyles.Selectable`**。`SKControl` 构造函数只设 `DoubleBuffered` 与 `ResizeRedraw`，缺 `Selectable` 时 `Focus()` 静默失败，W/A/D 键盘控制会全部失效。`SkiaCanvasControl` 显式 `SetStyle(ControlStyles.Selectable, true)` 且 `TabStop = true`。
- **必须自行清屏**。`SKControl` 不会用 `BackColor` 填充画面，需在 `OnPaintSurface` 里 `canvas.Clear(new SKColor(248,249,251))`，否则会看到上一帧残留。
- **没有 `InvalidateSurface`**。该 API 属 MAUI/Tizen 等版本，WinForms 版 `SKControl` 的公开方法为空集，刷新统一用继承的 `Invalidate()`。
- **v4 文本 API 已迁移到 `SKFont`**。`SKPaint.MeasureText` 不存在，`DrawText` 新签名要求显式传 `SKTextAlign` 与 `SKFont`。
- **v4 弃用 `SKPath` 的可变方法**。`MoveTo/LineTo/Close` 产生 CS0618，需用 `SKPathBuilder` + `Detach()`。

### 验证脚本

- `tools/verify-m2-skia.ps1`（新增）：子窗口建立、画面非空白、网格/边框、机身蓝、朝向黄，5 项判据。**必须用 `CopyFromScreen`**，`PrintWindow` 对 `SKControl` 抓不到内容。
- `tools/verify-m2-stress.ps1`（新增）：压力期间无崩溃、滚轮次数达标、内存末段收敛，3 项判据。
- `tools/bench-m2-draw.ps1`（新增）：用 `RedrawWindow` + `RDW_UPDATENOW` 同步重绘，测端到端单帧绘制耗时。

### 保留项

`Rendering/GridRenderer.cs`、`Rendering/RobotRenderer.cs`、`Controls/GridCanvasControl.cs` **均未删除**，作为迁移对照保留，待确认后再清理。

## M1 已完成的功能

### RobotSim.Core（新增）

| 文件 | 职责 |
|---|---|
| `Robots/Heading.cs` | 四方向枚举，按顺时针排列，转向运算依赖该顺序 |
| `Robots/HeadingExtensions.cs` | 左/右转 90°、朝向前进一格的网格增量、中文显示名 |
| `Robots/MotionKinematics.cs` | 纯函数运动学：匀加速速度推进、位移按平均速度计算、单步截断到目标点 |
| `Robots/RobotState.cs` | Idle / Moving / Blocked 三态（Waiting 属 M4 交通控制，未提前引入） |
| `Robots/Robot.cs` | 位置、朝向、速度、路线队列；键控命令、运动推进、到达吸附、`ConfigureMotion` 在线调参 |
| `Simulation/SimulationCommand.cs` | 命令与快照类型（`MoveForward` / `TurnLeft` / `TurnRight` / `FollowRoute` / `Stop` / `ConfigureMotion`） |
| `Simulation/SimulationEngine.cs` | 命令队列 + 固定步长推进 + 快照读取，线程边界按设计方案 3.4 节 |
| `Simulation/RobotDefaults.cs` | 默认速度 1.5 m/s、步长 0.05s；**加速度不设默认值，必须显式传入** |
| `Simulation/DemoRoutes.cs` | 内置「接近 + 绕矩形环线」演示路线，保证任意起点都能生成可执行四邻接路线 |

### RobotSim.WinForms（新增/改造）

| 文件 | 变更 |
|---|---|
| `Rendering/RobotRenderer.cs` | 新增。画机身、朝向箭头、阻挡红圈、编号徽标；`IDisposable` |
| `Controls/GridCanvasControl.cs` | 增加机器人快照绘制、`SimulationCommandRequested` 事件、W/A/D 与方向键映射 |
| `Forms/MainForm.cs` | 增加仿真引擎、33ms UI 定时器、机器人状态栏、阻挡提示；**新增顶部参数面板（速度/加速度滑杆 + 自动演示/停止按钮）** |

### 验证脚本

- `tools/verify-m1.ps1`：机器人渲染 + W/A/D 键控，7 项判据。
- `tools/verify-m1-ui.ps1`：参数面板控件存在性、滑块调参生效、自动演示启动、停止按钮、停止后渲染，6 项判据。

### 关键设计选择

- **加速度不虚构默认值**：设计方案附录 A 列为待确认项，因此 `RobotDefaults` 只提供 1.5 m/s 速度，加速度由 `MainForm.AccelerationMps2 = 2.0` 显式声明并标注为「可调参数的当前取值」。
- **命令先于运动**：`Step()` 先清空命令队列再推进运动，按下前进键的这一帧即开始加速。
- **吸附到格中心**：到达时直接赋值目标中心而非累加位移，避免浮点误差逐格累积。
- **转向只在空闲接受**：四方向网格对齐运动下，移动途中改朝向会使目标格脱离行进轴。
- **参数原地调整而非重建实例**：`Robot.ConfigureMotion` 原地改值，因此调整速度/加速度**不会丢弃正在执行的路线**；同时把当前速度收敛到新上限，避免调低上限后先超速再回落。
- **滑杆合并成一条命令**：速度与加速度两个滑杆的变化合并为单条 `ConfigureMotion`，避免出现「先改速度、再改加速度」的中间态造成轨迹跳变。
- **演示路线以起点开头**：`StartRoute` 要求整条路线四邻接，直接把矩形环线交进去会在「当前位置 → 环线首格」之间缺一段腿而被拒绝，因此路线先生成接近段。

## 已完成的功能

### 工程与文档

- `RcsRobotSimulation.sln`，含三个项目：
  - `RobotSim.Core`（`net10.0`，类库，不依赖 WinForms）。
  - `RobotSim.WinForms`（`net10.0-windows`，WinExe）。
  - `RobotSim.Core.Tests`（`net11.0`，xUnit，仅测试 Core）。
- 系统设计方案归档为 `docs/2-RCS系统设计方案-v2.md`。
- `README.md`、`docs/05-progress/DEVELOPMENT_PROGRESS.md`、`docs/06-testing/TEST_REPORT.md`、`.gitignore`。
- `tools/verify-m0.ps1`：启动程序 + DPI 感知捕获 + 网格线数量与间距验证（退出码即结论）。
- `tools/verify-m0-interaction.ps1`：向真实窗口发送滚轮/中键拖拽/点击/最小化消息，验证缩放、锚点不漂移、平移、命中、恢复无残影。
- `tools/verify-m0-zoom-limits.ps1`：滚到上下限，验证 20.00× / 0.10× 钳制。
- `tools/analyze-grid-lines.ps1`：对任意截图做离线网格线统计。

### RobotSim.Core（地图与坐标）

| 文件 | 职责 |
|---|---|
| `Map/GridMap.cs` | 行列数、单格物理尺寸；网格↔世界坐标换算；越界不钳制（设计方案 4.1） |
| `Map/GridMapDefaults.cs` | 30 × 30、0.55 m 的集中常量 |
| `Map/GridPosition.cs` | 不可变网格坐标值对象 |
| `Map/WorldPosition.cs` | 不可变世界坐标值对象（米） |
| `Viewport/ViewTransform.cs` | 唯一持有缩放/平移并做世界↔屏幕换算；锚点缩放、平移、`FitToView` |
| `Viewport/ScreenPoint.cs` | 控件客户区像素坐标（不复用 `PointF`，保持 Core 零绘图依赖） |
| `Viewport/WorldBounds.cs` | 视口覆盖的世界范围，用于绘制裁剪 |

### RobotSim.WinForms（界面与绘制）

| 文件 | 职责 |
|---|---|
| `Program.cs` | 入口；`ApplicationConfiguration.Initialize()` + 运行 `MainForm` |
| `Forms/MainForm.cs` | 窗口布局与状态栏；代码构建布局，不生成 Designer 文件 |
| `Controls/GridCanvasControl.cs` | GDI+ 绘制承载；滚轮缩放、中键/空格+左键平移、命中测试；抛出视口/命中事件 |
| `Controls/GridCellEventArgs.cs` | 单元格事件参数 |
| `Rendering/GridRenderer.cs` | GDI+ 网格绘制，资源可释放；缩放过小隐藏次要网格线 |

### RobotSim.Core.Tests（27 项，全部通过）

- `GridMapTests`：构造校验、默认参数、网格中心、越界抛异常/拒绝（不钳制）、900 格往返、浮点边界语义。
- `ViewTransformTests`：`FitToView` 居中与限制轴、世界↔屏幕可逆、缩放锚点不变性、缩放钳制、平移、可见范围、参数校验、屏幕→世界→网格整链命中。

### 关键技术选择

- `UserPaint + AllPaintingInWmPaint + OptimizedDoubleBuffer + ResizeRedraw` 组合规避残影；绘制走 `OnPaint`，**未使用 `CreateGraphics()`**。
- 三层坐标换算集中在 `ViewTransform` 与 `GridMap`，UI 不重复计算。
- 0.55 m 经 `pixelsPerMeter` 基准比例换算，不会被当作 0.55 像素。
- 缩放围绕鼠标锚点：改 `zoom` 后重算 `offset`，锚点世界点屏幕位置不变。
- `Pen` 等 GDI+ 资源在 `GridRenderer.Dispose()` 统一释放。
- `MainForm` 不生成 `.Designer.cs`，避免与 Visual Studio 可视化设计器冲突。

## 尚未完成的功能

- 尚未为 `GridRenderer` / `RobotRenderer` 的 GDI+ 输出建立进程内自动化断言（当前以窗口捕获 + 像素分析验证，需真实桌面会话）。
- 未打 M1 标签（Git 仓库已初始化并推送远端）。
- 空格+左键平移未纳入自动化脚本（只验证了中键；`OnKeyDown` 的 Space 分支已由代码路径覆盖，但真实按键注入未验证）。

## 已解决的问题

| 问题 | 处理 |
|---|---|
| 工作目录二义性（VS Code 打开桌面空目录 vs 指令要求 `D:\Projects\RcsRobotSimulation`） | 确认以 `D:\Projects\RcsRobotSimulation` 为唯一工程根目录 |
| 目标框架未定 | 开发者确认为 `net10.0-windows` |
| 本机无 .NET SDK，无法编译 | 安装 .NET SDK 11.0.100 后编译通过；注意 `dotnet` 不在 PATH，需用全路径 |
| 首次运行失败（缺 .NET 10 运行时，`0x80008076`） | `RobotSim.WinForms.csproj` 加 `RollForward=LatestMajor`；本机现已装 `WindowsDesktop.App 10.0.15`，该项已非必需 |
| **VS 2026 内无法编译（`MSB4236`）** | 已安装「.NET 桌面开发」工作负载；VS 自带 MSBuild 编译通过。**前提是 `dotnet` 必须在 PATH 中**，否则仍报找不到 .NET SDK |
| 自定义绘制控件收不到键盘输入 | 设 `ControlStyles.Selectable` + `OnMouseDown` 内 `Focus()`，并重写 `IsInputKey` 放行空格 |
| 失焦后空格平移修饰键卡住 | `OnLostFocus` 中复位修饰键状态 |
| `verify-m0.ps1` 报 33/1 条线（渲染本身正常） | 验证脚本沿图像中心扫描，正好命中第 15 条 5 格参考线，整行整列全暗导致计数退化；改为按边框 Pen 亮度定位边框 + 取内部等间隔序列行扫描 |
| 交互脚本平移判定位移错误（79/-12 px，实际正确） | 判定改用状态栏世界坐标（产品真实输出）比对理论位移，并用背景色探测独立校验 |
| 交互脚本把状态栏分隔线算成额外水平线 | 扫描区高度从 `clientH-30` 改为 `clientH-40` |
| `verify-m1.ps1` 用 `keybd_event` 按键无效，但产品逻辑正确 | `keybd_event` 是系统级注入，在无交互桌面/被过滤时静默失效。改为 `EnumChildWindows` 找到画布句柄后 `PostMessage` 投递 `WM_KEYDOWN/WM_KEYUP` |
| `verify-m1.ps1` 机器人重心只移 5px（实际移了一整格） | 颜色容差从 24 收紧到 14。容差 24 会把状态栏文字抗锯齿、标题栏渐变等整窗范围的蓝色像素纳入统计，导致重心被拉向窗口左下 |
| 演示路线直接交给 `StartRoute` 抛 `ArgumentException`（"(15,15) 与 (13,13) 之间不是四邻接"） | 原实现生成的是矩形环线，未包含「机器人当前位置 → 环线首格」的接近段，而 `StartRoute` 要求整条路线四邻接。改为路线以起点开头，先横移到左边界、再纵移到上边界，然后顺时针绕行 |
| `ConfigureMotion` 会丢弃正在执行的路线 | 原实现通过重建 `Robot` 实例来改参数，路线队列随旧实例丢失。改为 `Robot.ConfigureMotion` 原地改值，并顺带把当前速度收敛到新上限 |
| `verify-m1-ui.ps1` 无法用 UIA 设置 TrackBar | WinForms `TrackBar` 不暴露 `RangeValuePattern`（实测「不支持的模式」）。改为 `SetFocus` 后投递 `WM_KEYDOWN(→)`，这是 TrackBar 的原生键盘路径，与用户按键等价 |

## 已知 Bug

- 无已确认的功能性 Bug。

## 已知风险 / 待观察

- `RollForward=LatestMajor`：本机已具备 .NET 10 运行时，该项已非必需；保留会掩盖"目标框架与运行时不完全匹配"的情况，建议确认后移除。
- `ApplicationHighDpiMode = SystemAware`：跨不同 DPI 显示器拖动窗口时可能缩放错位。
- 极端缩小下只保留每 5 格参考线，视觉密度需人工确认。
- 自动化交互验证依赖窗口前台与状态栏文案格式；文案改动会使脚本报 FAIL。
- **UI 定时器驱动仿真**（未解决，M4 前置）：当前用 WinForms `Timer` 直接调用 `engine.StepMany`，仿真与 UI 在同一线程。时间基准已改为按实测间隔补算，但**调度计算本身仍会阻塞 UI**。M4 多机交通控制一旦有等待与重试，必须拆独立仿真线程。
- 事件流容量 500 条：M4 起交通等待与放行、M6 任务流转、M7 协议收发都会写入，**会最先被冲爆**，需要分级过滤。
- 渲染性能：30×30 + 单机余量充足（p95 6.35 ms / 33.33 ms 预算）；M4 多机场景需复评每帧绘制量与 GC 压力。

## 已过期记录（保留供追溯，勿据此判断现状）

以下条目对应的事实已被后续改动推翻：

| 原记录 | 现状 |
|---|---|
| `ConfigureMotion` 会重建 `Robot` 实例，路线队列被丢弃 | **已过期**。`SimulationEngine` 改为原地调用 `Robot.ConfigureMotion`，路线保留，并有 `MotionConfigurationTests` 覆盖 |
| 左右栏有 `SideRailEnabled` 开关 | **不存在**。左右栏无条件挂载，全仓无该标识符 |
| 「下一阶段：打 M1 标签 → 进 M2」 | **已过期**。M1/M2/M3 均已完成，当前进入 M4 |
| 「M2 前置条件：定义 `IMapRenderer` 抽象」 | **未采用**。实际按 `SkiaGridRenderer`/`SkiaRobotRenderer` 具体类替换，未引入接口抽象 |

## 下一阶段工作（M4 多机与管理 UI）

推进计划与并行分组见 [`docs/90-archive/PARALLEL_PLAN.md`](../90-archive/PARALLEL_PLAN.md)。要点：

1. **P0 闸门**（必须先做）：拆仿真线程、固定种子回放、清理 M2 迁移遗留的死代码。
2. **线 A**（关键路径）：课题 7 多机交通——13 项里唯一 5/5 难度，单独占线。
3. **线 B**（独立支线）：课题 9 地图 JSON，且 map schema 要在 M4 新实体（区域/站点/充电位/分拣口）落地**之前**定稿。
4. **线 C**（串行）：课题 10 分拣回流 → 课题 11 HTTP → 12 TCP/UDP → 13 gRPC。三个协议共用同一业务层，不做并行。
