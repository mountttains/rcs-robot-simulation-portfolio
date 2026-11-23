# 开发进度（DEVELOPMENT_PROGRESS）

> 最后更新：2026-11-23

## 当前里程碑

**M1 — 单机器人运动与键控（对应课题 2、3）**

状态：**已实现并通过验证。** 编译 0 警告 0 错误；单元测试 84/84 通过（M0 的 27 项 + M1 新增 57 项）；程序启动后渲染机器人，W/↑ 前进一格、A/← 左转、D/→ 右转均经真实按键消息验证通过，位置与朝向在状态栏与画面上一致。

M0 状态：**全部验收项通过**（含 VS 内构建——工作负载已补齐，需 `dotnet` 在 PATH）。

## M1 已完成的功能

### RobotSim.Core（新增）

| 文件 | 职责 |
|---|---|
| `Robots/Heading.cs` | 四方向枚举，按顺时针排列，转向运算依赖该顺序 |
| `Robots/HeadingExtensions.cs` | 左/右转 90°、朝向前进一格的网格增量、中文显示名 |
| `Robots/MotionKinematics.cs` | 纯函数运动学：匀加速速度推进、位移按平均速度计算、单步截断到目标点 |
| `Robots/RobotState.cs` | Idle / Moving / Blocked 三态（Waiting 属 M4 交通控制，未提前引入） |
| `Robots/Robot.cs` | 位置、朝向、速度、路线队列；键控命令与运动推进；到达格中心吸附 |
| `Simulation/SimulationCommand.cs` | 命令与快照类型（`MoveForward` / `TurnLeft` / `TurnRight` / `FollowRoute` / `Stop` / `ConfigureMotion`） |
| `Simulation/SimulationEngine.cs` | 命令队列 + 固定步长推进 + 快照读取，线程边界按手册 3.4 节 |
| `Simulation/RobotDefaults.cs` | 默认速度 1.5 m/s、步长 0.05s；**加速度不设默认值，必须显式传入** |

### RobotSim.WinForms（新增/改造）

| 文件 | 变更 |
|---|---|
| `Rendering/RobotRenderer.cs` | 新增。画机身、朝向箭头、阻挡红圈、编号徽标；资源实现 `IDisposable` |
| `Controls/GridCanvasControl.cs` | 增加机器人快照绘制、`SimulationCommandRequested` 事件、W/A/D 与方向键映射 |
| `Forms/MainForm.cs` | 增加仿真引擎、33ms UI 定时器、机器人状态栏、阻挡提示（只弹一次） |

### 验证脚本

- `tools/verify-m1.ps1`：启动程序 → 捕获窗口 → 像素分析定位机器人 → 向画布投递真实 `WM_KEYDOWN` 验证前进/左转/右转，7 项判据全部以退出码表达。

### 关键设计选择

- **加速度不虚构默认值**：手册附录 A 列为待确认项，因此 `RobotDefaults` 只提供 1.5 m/s 速度，加速度由 `MainForm.AccelerationMps2 = 2.0` 显式声明并标注为「可调参数的当前取值」。
- **命令先于运动**：`Step()` 先清空命令队列再推进运动，按下前进键的这一帧即开始加速，不白等一个 tick。
- **吸附到格中心**：到达时直接赋值目标中心而非累加位移，避免浮点误差逐格累积。
- **转向只在空闲接受**：四方向网格对齐运动下，移动途中改朝向会使目标格脱离行进轴，属非法状态转移。
- **UI 只读快照**：`SimulationSnapshot` 是值拷贝，画布不持有引擎，不做运动计算。

## 已完成的功能

### 工程与文档

- `RcsRobotSimulation.sln`，含三个项目：
  - `RobotSim.Core`（`net10.0`，类库，不依赖 WinForms）。
  - `RobotSim.WinForms`（`net10.0-windows`，WinExe）。
  - `RobotSim.Core.Tests`（`net11.0`，xUnit，仅测试 Core）。
- 设计手册归档为 `docs/RCS整体方案手册.md`。
- `README.md`、`docs/DEVELOPMENT_PROGRESS.md`、`docs/TEST_REPORT.md`、`.gitignore`。
- `tools/verify-m0.ps1`：启动程序 + DPI 感知捕获 + 网格线数量与间距验证（退出码即结论）。
- `tools/verify-m0-interaction.ps1`：向真实窗口发送滚轮/中键拖拽/点击/最小化消息，验证缩放、锚点不漂移、平移、命中、恢复无残影。
- `tools/verify-m0-zoom-limits.ps1`：滚到上下限，验证 20.00× / 0.10× 钳制。
- `tools/analyze-grid-lines.ps1`：对任意截图做离线网格线统计。

### RobotSim.Core（地图与坐标）

| 文件 | 职责 |
|---|---|
| `Map/GridMap.cs` | 行列数、单格物理尺寸；网格↔世界坐标换算；越界不钳制（手册 4.1） |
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
- 课题 2 的「速度/加速度可调」目前只有引擎命令 `ConfigureMotion`，**UI 上还没有滑杆/输入框**；运行时可调但需改代码或用命令。
- 自动演示路线（`FollowRoute`）已有单元测试，但 UI 未暴露入口。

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

## 已知 Bug

- 无已确认的功能性 Bug。

## 已知风险 / 待观察

- `RollForward=LatestMajor`：本机已具备 .NET 10 运行时，该项已非必需；保留会掩盖"目标框架与运行时不完全匹配"的情况，建议确认后移除。
- `ApplicationHighDpiMode = SystemAware`：跨不同 DPI 显示器拖动窗口时可能缩放错位。
- 极端缩小下只保留每 5 格参考线，视觉密度需人工确认。
- 自动化交互验证依赖窗口前台与状态栏文案格式；文案改动会使脚本报 FAIL。
- **UI 定时器驱动仿真**：当前用 WinForms `Timer`（33ms）直接调用 `engine.StepMany`，仿真与 UI 在同一线程。手册 3.4 节建议仿真跑独立线程，M1 单机器人尚可接受，M4 多机器人前必须拆分，否则调度计算会阻塞 UI。
- `ConfigureMotion` 会重建 `Robot` 实例，路线队列在重配置时会被丢弃（仅保留当前一腿）。UI 尚未暴露该命令，暂无实际影响。

## 下一阶段工作

1. 补 M1 的 UI：速度/加速度滑杆（`ConfigureMotion` 已有引擎支持，缺界面）。
2. 补 M1 的自动演示入口（`FollowRoute` 已有引擎支持与测试，缺按钮/菜单）。
3. 打 M1 标签。
4. 进入 **M2：SkiaSharp 替换 GDI+（课题 4）**，按手册要求保持显示行为一致后逐项对照 M0/M1 验收用例。

## M2 前置条件

- M1 验收通过——**已满足**（84 项单测 + 7 项运行验证）。
- 决定 SkiaSharp 版本并确认与 `net10.0-windows` 兼容（手册 P0 待确认项）。
- 定义 `IMapRenderer` 抽象（手册 3.5 节渲染替换策略），确保视口变换不进渲染器。
