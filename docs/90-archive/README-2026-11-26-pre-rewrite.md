# RCS Robot Simulation

面向学习与阶段验收的仓储机器人网格仿真与调度系统，逐步从二维地图仿真演进到简易仓储控制系统（RCS/WES）。

设计事实源：[`docs/2-RCS系统设计方案-v4.md`](2-RCS系统设计方案-v4.md)（当前现状基线）；
[`docs/2-RCS系统设计方案-v3.md`](2-RCS系统设计方案-v3.md) 保留为历史改造方案与反向实验记录。

## 当前状态

- **当前阶段：S8 部分完成 — 死锁自动恢复 + 任务回流与超时 + 地图 schema v2。**
  下一步：拆独立仿真线程，再把业务内核接入 UI。
- 已验证（**2026-11-26**，Debug 配置、`dotnet` 11.0.100）：编译 **0 警告 0 错误**、单元测试 **452/452 通过**、0 失败。
- 已完成能力：网格视口（M0）→ 单机运动与键控（M1）→ Skia 渲染后端（M2）→ A*/Dijkstra 寻路与导航（M3）→ 连续位姿与梯形速度曲线、多机交通预约、死锁自动恢复、站点/任务/分拣/地图持久化（S6–S8）。
- **一键验收演示**：顶部「验收演示」按钮把 M0 视口 → 算法对比 → M3 导航 → M1 键控串成自动序列，随时可打开观察或中止。
- 详见 [`docs/06-testing/TEST_REPORT.md`](../06-testing/TEST_REPORT.md) 与 [`docs/05-progress/DEVELOPMENT_PROGRESS.md`](../05-progress/DEVELOPMENT_PROGRESS.md)。

### 测试口径：三个数字，不要混用

| 概念 | 数值 | 含义 |
|---|---:|---|
| 实际测试用例数 | **452** | `Theory` 展开后的执行用例；实测 452 通过 / 0 失败 / 0 跳过 |
| 测试方法声明数 | **385** | 367 个 `[Fact]` + 18 个 `[Theory]` |
| 已知未通过的专项判据 | **1** | `tools/verify-v3-path-stable.ps1` |

**452 个单元测试通过，不等于整个系统通过所有验收。** 这两个结论必须分开。

> **已知未通过项**：`tools/verify-v3-path-stable.ps1` 的「路径像素数单调不增」判据实测出现一次上升
> （`135,123,119,346,339,325,307,307`）。已排除界面重算与引擎重规划，最可疑是判据前提错误
> （`PathIndex` 只在直线段末尾前移，整段行驶期间剩余路径长度本来就不变）。
> 该脚本仅作取证探针，**不作验收依据**；路径不漂移目前仅有引擎层单测证据，界面层仍属未验证项。

> 本项目遵守"只记录真实完成的工作"原则：未经实际编译/运行验证的内容一律标注为待验证。

## 环境要求

| 项目 | 要求 / 本机实测 |
|---|---|
| 操作系统 | Windows 10/11 64 位（实测 **Windows 11 家庭版 10.0.26300**） |
| .NET SDK | .NET 10 SDK 或更高（**实测 11.0.100**） |
| .NET 运行时 | 运行 `net10.0-windows10.0.19041` 需 .NET 10 运行时（**本机已装 `WindowsDesktop.App 10.0.15`**） |
| IDE | Visual Studio 2026（Community 18.12.12412.261）—— **「.NET 桌面开发」工作负载已安装** |
| 编辑器 | Visual Studio Code（AI 辅助编码主工作区） |
| 显示器 DPI | 实测 144 dpi（150% 缩放） |

> **注意**：本机 `dotnet` 不在 `PATH` 中。命令行需用全路径 `"C:\Program Files\dotnet\dotnet.exe"`；**VS 内构建也要求 `dotnet` 在 `PATH`**，否则 VS MSBuild 会报找不到 .NET SDK。建议把 `C:\Program Files\dotnet` 加入系统 `PATH`。

### 目标框架

| 项目 | 目标框架 |
|---|---|
| `RobotSim.Core` | `net10.0` |
| `RobotSim.WinForms` | `net10.0-windows` |
| `RobotSim.Core.Tests` | `net11.0`（SDK 模板要求；可直接引用 `net10.0` 的 Core） |

**运行时回滚说明**：`RobotSim.WinForms.csproj` 中设置了 `<RollForward>LatestMajor</RollForward>`。它只影响运行时选择（允许向上选用已装运行时），不改变目标框架。本机现已安装 .NET 10 运行时，该项已非必需，下一轮可确认后移除。

**NuGet 依赖**：
- `RobotSim.Core`、`RobotSim.WinForms`：**无**（仅用系统库）。
- `RobotSim.Core.Tests`：`Microsoft.NET.Test.Sdk` 17.14.1、`xunit` 2.9.3、`xunit.runner.visualstudio` 3.1.5、`coverlet.collector` 6.0.4。

## 工程结构

```
RcsRobotSimulation/
├── RcsRobotSimulation.sln
├── README.md
├── .gitignore
├── docs/
│   ├── 0-软件任务课题.docx       # 原始课题需求（原件）
│   ├── 0-智能纪要-2026-11-25.md  # 需求评审会议纪要
│   ├── 0-学习记录笔记.md         # 学习过程笔记
│   ├── 1-DEVELOPMENT_PROGRESS.md # 开发进度（交付记录）
│   ├── 1-TEST_REPORT.md          # 测试报告（交付记录）
│   ├── 1-ui-template/            # UI 设计模板（人机 review 用）
│   ├── 2-RCS系统设计方案-v4.md    # 系统设计依据（唯一事实源）
│   ├── 2-RCS系统设计方案-v3.md    # 历史改造方案与反向实验记录
│   ├── 2-RCS系统设计方案-v2.md    # V2.0 设计文档（已被 v4 取代）
│   ├── 2-RCS系统设计方案-v1.md    # V1.0 初稿原文留档（按 13 项课题顺序）
│   ├── 2-系统设计方案-v2过渡稿已停用.md  # 已停用过渡稿（仅作错误记录留存）
│   ├── 2-PARALLEL_PLAN.md        # 并行推进计划（支线契约）
│   ├── m0_verify.png             # M0 渲染验证截图
│   └── m0-shots/                 # 交互验收截图（baseline/zoom/pan/pre_minimize/restore）
├── src/
│   ├── RobotSim.Core/            # 地图、坐标、视口、机器人、仿真（不依赖 UI）
│   │   ├── Map/  GridMap.cs · GridMapDefaults.cs · GridPosition.cs · WorldPosition.cs
│   │   ├── Viewport/  ViewTransform.cs · ScreenPoint.cs · WorldBounds.cs
│   │   ├── Robots/  Heading.cs · HeadingExtensions.cs · MotionKinematics.cs · Robot.cs · RobotState.cs · RobotOperationMode.cs
│   │   ├── Pathfinding/  AStarPathfinder.cs · DijkstraPathfinder.cs · GridNeighbors.cs · Pathfinder.cs · PathResult.cs · PathfindingTestMaps.cs
│   │   └── Simulation/  SimulationCommand.cs · SimulationEngine.cs · SimulationClock.cs · DemoRoutes.cs · DemoScenarios.cs · RobotDefaults.cs
│   └── RobotSim.WinForms/        # Windows 桌面界面
│       ├── Program.cs
│       ├── Forms/MainForm.cs
│       ├── Controls/  SkiaCanvasControl.cs · EventLogPanel.cs · RobotDetailPanel.cs · MetricTile.cs · SectionCard.cs · UiTheme.cs · GridCellEventArgs.cs
│       └── Rendering/  SkiaGridRenderer.cs · SkiaRobotRenderer.cs · SkiaOverlayRenderer.cs
├── tests/
│   └── RobotSim.Core.Tests/      # xUnit（452 用例 / 385 声明）
└── tools/
    ├── verify-m0.ps1             # M0：网格线数量/间距
    ├── verify-m0-interaction.ps1 # M0：缩放/锚点/平移/命中/最小化恢复
    ├── verify-m0-zoom-limits.ps1 # M0：缩放上下限钳制
    ├── verify-m1.ps1             # M1：机器人渲染 + W/A/D 键控
    ├── verify-m1-ui.ps1          # M1：参数面板与按钮
    ├── verify-m2-skia.ps1        # M2：Skia 后端渲染自检
    ├── verify-m2-stress.ps1      # M2：稳定性与内存收敛
    ├── bench-m2-draw.ps1         # M2：单帧绘制耗时基准
    ├── verify-m3-navigation.ps1  # M3：点击导航、右键/Esc 取消、障碍拒绝（15 项）
    ├── verify-m3-showcase.ps1    # M3：一键验收演示入口（6 项）
    ├── verify-m3-clock.ps1       # M3：运动学一致性回归守卫（4 项）
    ├── verify-text-clipping.ps1  # 文字裁切检查
    ├── analyze-grid-lines.ps1    # 离线分析截图中网格线
    └── install-vs-desktop-workload.ps1  # 安装 VS「.NET 桌面开发」工作负载
```

## 使用 Visual Studio 2026 打开与运行

1. 打开 **Visual Studio 2026** → 「打开项目或解决方案」→ 选择 `D:\Projects\RcsRobotSimulation\RcsRobotSimulation.sln`。
2. 右键 `RobotSim.WinForms` → 「设为启动项目」。
3. 选择 `Debug` / `Any CPU`，按 `F5` 运行。

> **前置条件**：VS 需安装「.NET 桌面开发」工作负载（包含 `Microsoft.NET.Sdk`）。本机当前未安装，VS 内构建会报 `MSB4236`；请在 Visual Studio Installer 中勾选安装后再试。
>
> Visual Studio 2026 与 Visual Studio Code 必须操作同一份 `.sln` / `.csproj`；不要在两个工具中分别创建重复工程。

## 使用命令行构建与测试

`dotnet` 不在 `PATH` 时用全路径（本机实测需如此）：

```powershell
cd D:\Projects\RcsRobotSimulation
& "C:\Program Files\dotnet\dotnet.exe" build RcsRobotSimulation.sln -c Debug
& "C:\Program Files\dotnet\dotnet.exe" test  tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj
& "C:\Program Files\dotnet\dotnet.exe" run --project src\RobotSim.WinForms\RobotSim.WinForms.csproj
```

## 操作说明

### M0 视口操作

| 操作 | 效果 |
|---|---|
| 鼠标滚轮 | 以指针位置为锚点缩放 |
| 按住鼠标中键拖动 | 平移地图 |
| 按住空格 + 左键拖动 | 平移地图 |
| 双击画布 / `Home` 键 | 视图复位（整图居中、完整可见） |
| 移动鼠标 | 状态栏显示命中的网格行列与世界坐标 |

### M1 机器人键控（画布需先获得焦点，启动时已自动获取）

| 操作 | 效果 |
|---|---|
| `W` 或 `↑` | 朝当前朝向前进一格（带加减速过程） |
| `A` 或 `←` | 左转 90° |
| `D` 或 `→` | 右转 90° |

### M1 顶部参数面板

| 控件 | 效果 |
|---|---|
| 速度滑杆 | 调整最大速度（0.2~5.0 m/s），拖动即生效 |
| 加速度滑杆 | 调整加速度（0.2~10.0 m/s²），拖动即生效 |
| 自动演示 | 让机器人沿内置矩形环线自动巡航一圈 |
| 停止 | 立即停车，速度归零 |
| **验收演示** | **一键串演 M0 视口 → 算法对比 → M3 导航 → M1 键控**，再按一次中止 |

「自动演示」与「停止」为**互斥状态**：空闲时只有「自动演示」可用，运行中只有「停止」可用并高亮。路线走完后自动回到空闲态，可再次演示。

「验收演示」运行期间「自动演示」禁用，按钮文案改为「中止演示」，随时可打断。

调整参数**不会中断正在执行的路线**——机器人会带着新参数继续走完。

状态栏实时显示：机器人编号、所在格、朝向、运动状态、当前速度/上限、加速度。
前方越界时拒绝前进并弹出一次提示，机器人身上出现红色圆圈标记阻挡状态。

### M3 寻路与导航

| 操作 | 效果 |
|---|---|
| 左键点击空地 | 设目的地 → A* 规划 → 路径高亮 → 机器人沿路径行驶 → 到达回空闲 |
| 左键点击障碍格 | 拒绝并写一条警示，不投递命令 |
| 右键 / `Esc` | 取消当前目的地，同时停车并清除路径与目的地标记 |

进入自动导航后模式显示 `AUTO`，到达或停止后回到 `MANUAL`。按 W/A/D 可在 AUTO 模式下**强行接管**，机器人先吸附到最近格中心再执行手动命令。

路径高亮为绿色，目的地为红棕半透明框，障碍为灰色斜纹。

## 可重复验收

```powershell
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
$exe = "src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe"

# 单元测试
& $dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj

# M0
.\tools\verify-m0.ps1            -ExePath $exe -OutPath "docs\m0_verify.png"
.\tools\verify-m0-interaction.ps1 -ExePath $exe -OutDir  "docs\m0-shots"
.\tools\verify-m0-zoom-limits.ps1 -ExePath $exe -OutDir  "docs\m0-shots"

# M1
.\tools\verify-m1.ps1            -ExePath $exe -OutDir  "docs\m1-shots"
.\tools\verify-m1-ui.ps1         -ExePath $exe -OutDir  "docs\m1-shots"

# M2
.\tools\verify-m2-skia.ps1       -ExePath $exe -OutDir  "docs\m2-shots"
.\tools\verify-m2-stress.ps1     -ExePath $exe -DurationSeconds 120
.\tools\bench-m2-draw.ps1        -ExePath $exe -Iterations 200

# M3
.\tools\verify-m3-navigation.ps1 -ExePath $exe -OutDir  "docs\m3-shots"
.\tools\verify-m3-showcase.ps1   -ExePath $exe -OutDir  "docs\m3-shots"
.\tools\verify-m3-clock.ps1      -ExePath $exe -OutDir  "docs\m3-shots"
.\tools\verify-text-clipping.ps1 -ExePath $exe -OutDir  "docs\m3-shots"
```

脚本均以**退出码**表示结论（0 = 通过），并会自行启动/关闭被测程序。运行时会抢占前台焦点与鼠标位置，请在机器空闲时执行。

> **注意**：`verify-m3-clock.ps1` 的定位是**运动学一致性回归守卫**，不承担「证明时间基准修复生效」的职责。
> 原因见设计方案 9.4.1 的反向实验记录：本机定时器分辨率巧合使旧实现也接近正确，窗口级脚本无法区分两者。

## 相关文档

- 设计依据：[`docs/2-RCS系统设计方案-v4.md`](2-RCS系统设计方案-v4.md)
- 历史设计记录：[`docs/2-RCS系统设计方案-v1.md`](2-RCS系统设计方案-v1.md)（V1.0 原文）、[`v2`](2-RCS系统设计方案-v2.md)、[`v3`](2-RCS系统设计方案-v3.md)
- 并行推进计划：[`docs/90-archive/PARALLEL_PLAN.md`](../90-archive/PARALLEL_PLAN.md)
- 开发进度：[`docs/05-progress/DEVELOPMENT_PROGRESS.md`](../05-progress/DEVELOPMENT_PROGRESS.md)
- 测试报告：[`docs/06-testing/TEST_REPORT.md`](../06-testing/TEST_REPORT.md)
