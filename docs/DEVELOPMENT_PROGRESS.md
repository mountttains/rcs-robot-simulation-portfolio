# 开发进度（DEVELOPMENT_PROGRESS）

> 最后更新：2026-11-23

## 当前里程碑

**M0 — GDI+ 网格绘制与地图视口系统（对应课题 1）**

状态：**全部验收项通过。** 编译 0 警告 0 错误；单元测试 27/27；渲染 31/31 网格线；缩放/锚点/平移/命中/最小化恢复 6 项交互自动化验证通过；缩放上下限钳制通过。唯一未通过项是 VS 内构建（环境缺工作负载，非代码问题）。详见 `docs/TEST_REPORT.md` 批次 #2。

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

- **VS 2026 内无法编译/调试**：缺「.NET 桌面开发」工作负载（`MSB4236`）。命令行构建运行正常。
- 尚未为 `GridRenderer` 的 GDI+ 输出建立进程内自动化断言（当前以窗口捕获 + 像素分析验证，需真实桌面会话）。
- 尚未初始化 Git 仓库、未打 M0 标签。
- 空格+左键平移未纳入自动化脚本（只验证了中键；`OnKeyDown` 的 Space 分支已由代码路径覆盖，但真实按键注入未验证）。

## 已解决的问题

| 问题 | 处理 |
|---|---|
| 工作目录二义性（VS Code 打开桌面空目录 vs 指令要求 `D:\Projects\RcsRobotSimulation`） | 确认以 `D:\Projects\RcsRobotSimulation` 为唯一工程根目录 |
| 目标框架未定 | 开发者确认为 `net10.0-windows` |
| 本机无 .NET SDK，无法编译 | 安装 .NET SDK 11.0.100 后编译通过；注意 `dotnet` 不在 PATH，需用全路径 |
| 首次运行失败（缺 .NET 10 运行时，`0x80008076`） | `RobotSim.WinForms.csproj` 加 `RollForward=LatestMajor`；本机现已装 `WindowsDesktop.App 10.0.15`，该项已非必需 |
| 自定义绘制控件收不到键盘输入 | 设 `ControlStyles.Selectable` + `OnMouseDown` 内 `Focus()`，并重写 `IsInputKey` 放行空格 |
| 失焦后空格平移修饰键卡住 | `OnLostFocus` 中复位修饰键状态 |
| `verify-m0.ps1` 报 33/1 条线（渲染本身正常） | 验证脚本沿图像中心扫描，正好命中第 15 条 5 格参考线，整行整列全暗导致计数退化；改为按边框 Pen 亮度定位边框 + 取内部等间隔序列行扫描 |
| 交互脚本平移判定位移错误（79/-12 px，实际正确） | 判定改用状态栏世界坐标（产品真实输出）比对理论位移，并用背景色探测独立校验 |
| 交互脚本把状态栏分隔线算成额外水平线 | 扫描区高度从 `clientH-30` 改为 `clientH-40` |

## 已知 Bug

- 无已确认的功能性 Bug。

## 已知风险 / 待观察

- `RollForward=LatestMajor`：本机已具备 .NET 10 运行时，该项已非必需；保留会掩盖“目标框架与运行时不完全匹配”的情况，建议下一轮确认后移除。
- `ApplicationHighDpiMode = SystemAware`：跨不同 DPI 显示器拖动窗口时可能缩放错位。
- 极端缩小下只保留每 5 格参考线，视觉密度需人工确认。
- 自动化交互验证依赖窗口前台与状态栏文案格式；文案改动会使脚本报 FAIL。

## 下一阶段工作

1. 安装 VS「.NET 桌面开发」工作负载，恢复 VS 内编译与断点调试能力。
2. 确认是否移除 `RollForward=LatestMajor`（需授权改 csproj）。
3. 初始化 Git 仓库并打 M0 标签（需开发者授权）。
4. 进入 **M1：单机器人运动与键控（课题 2、3）**。

## M1 前置条件

- M0 全部验收项通过（含自动化交互项）——**已满足**。
- VS 工作负载补齐（建议，非硬阻塞：命令行可构建运行）。
- 确定机器人默认加速度等参数（手册附录 A P0/P1 待确认项）。
- 确立仿真线程 / UI 线程边界与命令队列（手册 3.3 / 3.4）。
