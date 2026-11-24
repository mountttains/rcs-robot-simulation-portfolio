# RCS Robot Simulation

面向学习与阶段验收的仓储机器人网格仿真与调度系统，逐步从二维地图仿真演进到简易仓储控制系统（RCS/WES）。

完整设计依据见 [`docs/RCS系统设计方案.md`](docs/RCS系统设计方案.md)。

## 当前状态

- **当前里程碑：UI 完善（依 `docs/系统设计方案-v2.md` 修复顶栏布局、状态栏降级、按钮联动）——已通过全部验收**
- **M2（渲染后端替换为 SkiaSharp，对应课题 4）——已通过全量验收**
- 已验证（2026-11-24，批次 #7）：编译 0 警告 0 错误、**105 项单元测试通过**；6 个运行脚本**断言一字未改**全部 PASS；按钮互斥联动经 UI Automation 三态实测通过。
- M2 性能实测：端到端单帧绘制 **p50 3.49 ms / p95 6.35 ms**（帧预算 33.33 ms）；120 秒压力 10578 次滚轮无崩溃、内存收敛。
- 详见 [`docs/TEST_REPORT.md`](docs/TEST_REPORT.md)。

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
│   ├── RCS系统设计方案.md        # 系统设计依据
│   ├── DEVELOPMENT_PROGRESS.md   # 开发进度
│   ├── TEST_REPORT.md            # 测试报告
│   ├── m0_verify.png             # M0 渲染验证截图
│   └── m0-shots/                 # 交互验收截图（baseline/zoom/pan/pre_minimize/restore）
├── src/
│   ├── RobotSim.Core/            # 地图、坐标、视口、机器人、仿真（不依赖 UI）
│   │   ├── Map/  GridMap.cs · GridMapDefaults.cs · GridPosition.cs · WorldPosition.cs
│   │   ├── Viewport/  ViewTransform.cs · ScreenPoint.cs · WorldBounds.cs
│   │   ├── Robots/  Heading.cs · HeadingExtensions.cs · MotionKinematics.cs · Robot.cs · RobotState.cs
│   │   └── Simulation/  SimulationCommand.cs · SimulationEngine.cs · RobotDefaults.cs
│   └── RobotSim.WinForms/        # Windows 桌面界面
│       ├── Program.cs
│       ├── Forms/MainForm.cs
│       ├── Controls/  SkiaCanvasControl.cs · GridCanvasControl.cs · GridCellEventArgs.cs
│       └── Rendering/ SkiaGridRenderer.cs · SkiaRobotRenderer.cs · GridRenderer.cs · RobotRenderer.cs
├── tests/
│   └── RobotSim.Core.Tests/      # xUnit（105 项）
└── tools/
    ├── verify-m0.ps1             # M0：网格线数量/间距
    ├── verify-m0-interaction.ps1 # M0：缩放/锚点/平移/命中/最小化恢复
    ├── verify-m0-zoom-limits.ps1 # M0：缩放上下限钳制
    ├── verify-m1.ps1             # M1：机器人渲染 + W/A/D 键控
    ├── verify-m1-ui.ps1          # M1：参数面板与按钮
    ├── verify-m2-skia.ps1        # M2：Skia 后端渲染自检
    ├── verify-m2-stress.ps1      # M2：稳定性与内存收敛
    ├── bench-m2-draw.ps1         # M2：单帧绘制耗时基准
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

「自动演示」与「停止」为**互斥状态**：空闲时只有「自动演示」可用，运行中只有「停止」可用并高亮。路线走完后自动回到空闲态，可再次演示。

调整参数**不会中断正在执行的路线**——机器人会带着新参数继续走完。

状态栏实时显示：机器人编号、所在格、朝向、运动状态、当前速度/上限、加速度。
前方越界时拒绝前进并弹出一次提示，机器人身上出现红色圆圈标记阻挡状态。

## 可重复验收

```powershell
$dotnet = "C:\Program Files\dotnet\dotnet.exe"
$exe = "src\RobotSim.WinForms\bin\Debug\net10.0-windows10.0.19041.0\RobotSim.WinForms.exe"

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
```

脚本均以**退出码**表示结论（0 = 通过），并会自行启动/关闭被测程序。运行时会抢占前台焦点与鼠标位置，请在机器空闲时执行。

## 相关文档

- 设计依据：[`docs/RCS系统设计方案.md`](docs/RCS系统设计方案.md)
- 开发进度：[`docs/DEVELOPMENT_PROGRESS.md`](docs/DEVELOPMENT_PROGRESS.md)
- 测试报告：[`docs/TEST_REPORT.md`](docs/TEST_REPORT.md)
