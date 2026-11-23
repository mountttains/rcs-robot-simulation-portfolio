# RCS Robot Simulation

面向学习与阶段验收的仓储机器人网格仿真与调度系统，逐步从二维地图仿真演进到简易仓储控制系统（RCS/WES）。

完整设计依据见 [`docs/RCS整体方案手册.md`](docs/RCS整体方案手册.md)。

## 当前状态

- **当前里程碑：M0（GDI+ 网格绘制与地图视口系统，对应课题 1）——已通过全部验收**
- 已验证（2026-11-23，批次 #2）：解决方案可编译（0 警告 0 错误）、27 项单元测试通过、程序可启动、30×30 网格渲染正确（31/31 线）、滚轮缩放与锚点不漂移、中键拖拽平移、点击命中网格坐标、最小化恢复无残影、缩放上下限钳制。
- 唯一未通过项：**VS 2026 内无法编译**——缺「.NET 桌面开发」工作负载（命令行构建正常）。
- 详见 [`docs/TEST_REPORT.md`](docs/TEST_REPORT.md)。

> 本项目遵守"只记录真实完成的工作"原则：未经实际编译/运行验证的内容一律标注为待验证。

## 环境要求

| 项目 | 要求 / 本机实测 |
|---|---|
| 操作系统 | Windows 10/11 64 位（实测 **Windows 11 家庭版 10.0.26300**） |
| .NET SDK | .NET 10 SDK 或更高（**实测 11.0.100**） |
| .NET 运行时 | 运行 `net10.0-windows` 需 .NET 10 运行时（**本机已装 `WindowsDesktop.App 10.0.15`**） |
| IDE | Visual Studio 2026（Community 18.12.12412.261）—— **需安装「.NET 桌面开发」工作负载**，本机当前缺失，VS 内编译会报 `MSB4236` |
| 编辑器 | Visual Studio Code（AI 辅助编码主工作区） |
| 显示器 DPI | 实测 144 dpi（150% 缩放） |

> **注意**：本机 `dotnet` 不在 `PATH` 中，命令行需用全路径 `"C:\Program Files\dotnet\dotnet.exe"`。若要在终端直接使用 `dotnet`，请把 `C:\Program Files\dotnet` 加入 `PATH`。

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
│   ├── RCS整体方案手册.md        # 总体设计依据
│   ├── DEVELOPMENT_PROGRESS.md   # 开发进度
│   ├── TEST_REPORT.md            # 测试报告
│   ├── m0_verify.png             # M0 渲染验证截图
│   └── m0-shots/                 # 交互验收截图（baseline/zoom/pan/pre_minimize/restore）
├── src/
│   ├── RobotSim.Core/            # 地图、坐标、视口（不依赖 UI）
│   │   ├── Map/  GridMap.cs · GridMapDefaults.cs · GridPosition.cs · WorldPosition.cs
│   │   └── Viewport/  ViewTransform.cs · ScreenPoint.cs · WorldBounds.cs
│   └── RobotSim.WinForms/        # Windows 桌面界面
│       ├── Program.cs
│       ├── Forms/MainForm.cs
│       ├── Controls/  GridCanvasControl.cs · GridCellEventArgs.cs
│       └── Rendering/GridRenderer.cs
├── tests/
│   └── RobotSim.Core.Tests/      # xUnit 坐标转换与视口测试（27 项）
└── tools/
    ├── verify-m0.ps1             # 启动 + DPI 感知捕获 + 网格线数量/间距验证
    ├── verify-m0-interaction.ps1 # 真实输入消息验证缩放/锚点/平移/命中/最小化恢复
    ├── verify-m0-zoom-limits.ps1 # 缩放上下限钳制验证
    └── analyze-grid-lines.ps1    # 离线分析截图中网格线条数与间距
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

## 可重复验收（M0）

```powershell
$exe = "src\RobotSim.WinForms\bin\Debug\net10.0-windows\RobotSim.WinForms.exe"
.\tools\verify-m0.ps1           -ExePath $exe -OutPath "docs\m0_verify.png"
.\tools\verify-m0-interaction.ps1 -ExePath $exe -OutDir "docs\m0-shots"
.\tools\verify-m0-zoom-limits.ps1 -ExePath $exe
```

三个脚本都以**退出码**表示结论（0 = 通过），并会自行启动/关闭被测程序。运行时会抢占前台焦点与鼠标位置，请在机器空闲时执行。

## M0 操作说明

| 操作 | 效果 |
|---|---|
| 鼠标滚轮 | 以指针位置为锚点缩放 |
| 按住鼠标中键拖动 | 平移地图 |
| 按住空格 + 左键拖动 | 平移地图 |
| 双击画布 | 视图复位（整图居中、完整可见） |
| `Home` 键 | 视图复位 |
| 移动鼠标 | 状态栏显示命中的网格行列与世界坐标 |

状态栏还显示当前缩放倍数。窗口尺寸变化时，若尚未手动缩放/平移，视图会自动重新自适应。

## 相关文档

- 设计依据：[`docs/RCS整体方案手册.md`](docs/RCS整体方案手册.md)
- 开发进度：[`docs/DEVELOPMENT_PROGRESS.md`](docs/DEVELOPMENT_PROGRESS.md)
- 测试报告：[`docs/TEST_REPORT.md`](docs/TEST_REPORT.md)
