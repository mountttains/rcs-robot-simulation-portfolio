# 测试报告（TEST_REPORT）

## 测试批次 #5 — Pre-M2 Gate：脚本定位修复与 SkiaSharp 依赖验证

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-23 |
| 测试基线 | `5384de0`（本轮改动前 HEAD） |
| 测试目标 | ① 修复自动化脚本的控件定位缺陷并重建 M0/M1 回归基线；② 在**临时工程**中验证 SkiaSharp 可安装、可绘制、可在 WinForms 中启动，为 M2 是否可开工提供依据 |
| 结论 | **全部通过。** 5 个运行脚本全 PASS（退出码均为 0）；单元测试 105/105；SkiaSharp 6 项验证 ALL PASS |
| 执行命令 | `tools/verify-m0.ps1`、`tools/verify-m0-interaction.ps1`、`tools/verify-m0-zoom-limits.ps1`、`tools/verify-m1.ps1`、`tools/verify-m1-ui.ps1`、`dotnet test` |

### 回归基线实测结果

| 编号 | 脚本 | 退出码 | 实际结果 |
|---|---|---|---|
| G1 | `verify-m0.ps1` | **0** | 地图边框 X[316..1083] Y[112..880]；竖线 31 条、横线 31 条；竖向 pitch 25.53 px（期望 25.53）、横向 25.57 px（期望 25.57）→ `PASS: 30x30 grid rendered as expected` |
| G2 | `verify-m0-interaction.ps1` | **0** | 6 项全 PASS：基线 31/31；缩放 25.53→38.87 px（期望 38.83）；锚点漂移 **0 px**；中键平移实测世界位移 (-1.697, -0.99) m（期望 -1.696, -0.989）；网格/世界坐标一致；最小化恢复后线序 28/21 且漂移 0 |
| G3 | `verify-m0-zoom-limits.ps1` | **0** | 3 项全 PASS：上限 20、下限 0.1、上限>初始>下限 |
| G4 | `verify-m1.ps1` | **0** | 7 项全 PASS：机身像素 144、位移 dY=-26px（期望约 -27）、格 (15,15)→(14,15)、朝向 北→东→北、状态栏速度/加速度正确 |
| G5 | `verify-m1-ui.ps1` | **0** | 6 项全 PASS：参数控件与按钮齐备、加速度 2.0→6.0 m/s²、自动演示移动、停止后空闲且速度 0.00、停止后仍渲染 37 px |
| G6 | `dotnet test` | **0** | `Failed: 0, Passed: 105, Skipped: 0, Total: 105` |

### 本轮定位并修复的缺陷

| 编号 | 缺陷 | 根因 | 性质 | 处理 |
|---|---|---|---|---|
| D1 | `verify-m0.ps1` 报「未能识别地图边框」；`verify-m0-interaction.ps1` 报「基线网格线数量不是 31/31」 | **真实产品布局缺陷**。`MainForm.BuildLayout` 的 `Controls.Add` 顺序为 `_controlPanel → _canvas → _statusStrip`，而 WinForms 按 z-order 反向处理 Dock，`Dock=Fill` 的画布必须**先**加入。实测参数面板 `rel=(11,45) size=1378×44` 与画布 `rel=(11,45) size=1378×859` 起点完全相同，即画布被面板盖住顶部 44px，地图上边框因此完全不可见 | 产品代码 | 改为 `_canvas → _controlPanel → _statusStrip`，并在注释中写明 z-order 规则与故障现象 |
| D2 | `verify-m0-interaction.ps1` 扫描区未排除顶部参数面板 | 脚本按 `$drawH = $clientH - 40` 只挖掉状态栏；参数面板的 TrackBar 刻度线与按钮边缘被当成伪网格线 | 测试脚本 | 用 `EnumChildWindows` + `GetWindowRect` 实测上下两条薄横条高度（实测 top=44 / bottom=35），按位置而非写死值区分，`drawTop` 并入坐标入口 |
| D3 | `verify-m0-interaction.ps1` 竖线数 32（应为 31） | 逐行取「最长等间隔序列」时，扫描线恰好穿过机器人图元（格 15,15），机身边缘产生两个 13px 碎片间隙被当成两条额外线 | 测试脚本 | 改为**众数投票**：714 行给出 31 条、22 行给出 32 条，取出现次数最多的序列 |
| D4 | `verify-m0-interaction.ps1` 平移检查始终 FAIL，实测值恒为哨兵 `999` | `GetHoveredWorld` 的正则要求 `世界 (x m, y m)`，但 `MainForm.UpdateCursorStatus` 实际输出 `网格 (13, 4)  (2.702 m, 7.271 m)`，**不含「世界」二字**，正则永远匹配失败 | 测试脚本 | 去掉「世界」前缀要求，直接匹配 `(x m, y m)` |
| D5 | `verify-m1.ps1` 3 项 FAIL（W 前进 / 格坐标 / D 右转） | 画布定位用 `childList[0]`，参数面板排在画布之前 | 测试脚本 | 已于 `5384de0` 改为按面积最大筛选；本轮复测仍全 PASS |

> 说明：D1 是**产品缺陷**（用户可见的地图顶部被面板遮盖），D2~D5 是**测试脚本缺陷**。两者必须分开记录，不能把 D1 当成脚本问题掩盖过去。

### SkiaSharp 依赖验证（临时工程，未污染正式项目）

工程位置：`%TEMP%\skiagate\app`（验证后已清理）。目标框架 `net10.0-windows10.0.19041.0`。

| 编号 | 验证项 | 结果 |
|---|---|---|
| S1 | 能够成功安装并还原依赖 | ✅ `dotnet add package SkiaSharp.Views.WindowsForms --version 4.157.0` 退出码 0，`Restored ... in 708 ms` |
| S2 | 能够创建 SKBitmap | ✅ `300x300, colorType=Bgra8888, alpha=Premul` |
| S3 | 最小绘图并保存 PNG | ✅ 保存 `skia-minimal-draw.png` **1866 字节**；回读解码成功，non-white 像素 **15141** |
| S4 | 能够加载 Windows 原生 SkiaSharp 库 | ✅ 原生库位于 `runtimes/win-x64/native/libSkiaSharp.dll`（13,187,896 字节），`LoadLibrary` 成功；原生互通实测 `bytesPerPixel=4` |
| S5 | WinForms 中创建 SKControl | ✅ `SKControl` 实例化成功，`PaintSurface` 触发 **1 次**，画布 `400x300` |
| S6 | 能够成功编译并启动 | ✅ 编译 0 警告 0 错误；进程实际启动并正常退出（退出码 0） |

### SkiaSharp 关键结论

1. **原生依赖无需显式引用。** 显式 `PackageReference` 只有 **1 个**（`SkiaSharp.Views.WindowsForms`），`project.assets.json` 显示 `SkiaSharp/4.157.0`、`SkiaSharp.NativeAssets.Win32/4.157.0`、`SkiaSharp.Views.Desktop.Common/4.157.0` 均由传递依赖解析。**不需要**额外添加 `SkiaSharp.NativeAssets.Win32`。
2. **必须指定 TargetPlatformVersion。** 包内 `lib` 目录只有 `net10.0-windows10.0.19041`、`net9.0-windows10.0.19041`、`net462`、`net48`，**没有裸 `net10.0-windows`**。若不指定 TPV，NuGet 会回退到 `net48` 并产生 `NU1701` 警告（实测 3 条：`SkiaSharp.Views.WindowsForms`、`OpenTK`、`OpenTK.GLControl`）。加上 `net10.0-windows10.0.19041.0` 后 NU1701 完全消失。
3. **会引入 OpenTK 传递依赖。** 实测解析出 12 个 `OpenTK.*` 包（4.8.2 + GLControl 4.0.1）。这是 `SkiaSharp.Views.WindowsForms` 为 `SKGLControl` 引入的，即便只用 `SKControl` 也无法免除，属于包体积代价。
4. **NuGet 网络：源站不可达，官方中国区镜像可用。** `.NET` 的 HTTP 栈访问 `api.nuget.org` 时报 `Received an unexpected EOF or 0 bytes from the transport stream`，而 `curl`（Schannel）同一地址返回正常；`api.nuget.org` 的包下载会 302 重定向到 `nuget.azure.cn`。把 `https://nuget.azure.cn/v3/index.json` 加为包源后安装成功。该域名证书由 DigiCert 签发、主体为 `CN=nuget.azure.cn, O=Shanghai Blue Cloud Technology Co., Ltd.`，属微软官方中国区节点。

### 未通过的验收项

无。

### 遗留风险 / 待观察

1. **正式项目尚未引入 SkiaSharp。** 本轮全部验证在临时工程完成，`RobotSim.WinForms.csproj` 依赖仍为零，未做任何 M2 迁移。
2. **`ApplicationHighDpiMode` 与 `SKControl.CanvasSize` 的关系未验证。** 项目当前是 `SystemAware`，`SKControl` 用物理像素；切 M2 后需实测两者是否一致。
3. **`SKControl` 内部仍走 GDI+ 位块传输**（`LockBits` + `SKSurface.Create` + `DrawImage`），每帧多一次拷贝，30FPS 下的开销需在 M2.5 实测。
4. **NuGet 源配置写在用户级 `%APPDATA%\NuGet\NuGet.Config`**，属本机环境改动，不在仓库内。

---

## 测试批次 #4 — M1 补充：参数面板与自动演示

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-23 |
| 测试版本 | M1（完整版，未打标签） |
| 测试目标 | 补齐课题 2 明确要求但批次 #3 未实现的「速度、加速度可调」UI，以及课题 2 的「沿预设测试路线移动」演示入口 |
| 结论 | **全部通过。** 编译 0 警告 0 错误；单元测试 **84 → 105**；6 项新 UI 交互验证全 PASS |
| 执行命令 | `dotnet test`、`tools/verify-m1-ui.ps1`（退出码 0 = 通过） |

### 新增测试项

| 编号 | 测试项 | 方法 | 期望 | 实际结果 | 结论 |
|---|---|---|---|---|---|
| U1 | 参数面板含速度/加速度控件 | UIA 枚举 Text 与 Slider | 2 个标签 + 2 个滑块 | 速度标签 ✓、加速度标签 ✓、**滑块数 2** | ✅ 通过 |
| U2 | 参数面板含演示与停止按钮 | UIA 枚举 Button | 两个按钮存在 | 自动演示 ✓、停止 ✓ | ✅ 通过 |
| U3 | 滑块调整加速度生效 | 向滑块投递 `WM_KEYDOWN(→)` ×40 | 加速度从 2.0 上升 | **2.0 → 6.0 m/s²**，状态栏同步 | ✅ 通过 |
| U4 | 自动演示使机器人移动 | 点击「自动演示」 | 状态变为移动中 | 格 (15,15) → **(13,14)**，`移动中`，速度 1.20/1.50 | ✅ 通过 |
| U5 | 停止按钮使机器人空闲 | 点击「停止」 | 回到空闲且速度归零 | `空闲`、`速度 0.00` | ✅ 通过 |
| U6 | 停止后仍正常渲染机器人 | 捕获窗口 + 机身色像素统计 | 机器人图元仍在 | 命中 43 px（step=2 采样） | ✅ 通过 |

### 单元测试明细（105 项，新增 21 项）

| 测试类 | 项数 | 覆盖内容 |
|---|---:|---|
| M0 既有（`GridMapTests` / `ViewTransformTests`） | 27 | 地图几何、视口变换、缩放锚点 |
| M1 批次 #3（`MotionKinematicsTests` / `RobotMotionTests` / `RobotKeyboardControlTests` / `SimulationEngineTests`） | 57 | 运动学、键控、引擎命令 |
| **`MotionConfigurationTests`（本批新增）** | **10** | 参数更新、**改参数不丢路线**、不瞬移、调低上限时速度收敛、新加速度生效、非法值拒绝、经引擎命令仍能走完路线 |
| **`DemoRoutesTests`（本批新增）** | **11** | 路线四邻接、全部格在地图内、四角与中心起点、**能被 `StartRoute` 接受**、越界起点拒绝 |

### 过程中发现并修正的缺陷

| 缺陷 | 根因 | 影响范围 | 处理 |
|---|---|---|---|
| 演示路线交给 `StartRoute` 直接抛 `ArgumentException`（"路线在 (15,15) 与 (13,13) 之间不是四邻接"） | **真实产品缺陷**。原实现只生成矩形环线，缺「机器人当前位置 → 环线首格」的接近段，而 `StartRoute` 校验整条路线四邻接 | 「自动演示」按钮在机器人不在环线首格时必崩 | 路线改为以起点开头：先横移到左边界、再纵移到上边界、然后顺时针绕行。新增 `CreateRectangleLoop_IsAcceptedByRobot` 守住该行为 |
| `ConfigureMotion` 会丢弃正在执行的路线 | **真实产品缺陷**。原实现通过重建 `Robot` 实例改参数，路线队列随旧实例丢失（`docs/DEVELOPMENT_PROGRESS.md` 曾把它列为已知风险） | 运动中调参会导致机器人停在半路 | 改为 `Robot.ConfigureMotion` 原地改值；同时把当前速度收敛到新上限，避免调低上限后先超速再回落 |
| UIA 无法设置 TrackBar 值 | WinForms `TrackBar` 不暴露 `RangeValuePattern` | 仅影响测试手段 | 改为 `SetFocus` 后投递 `WM_KEYDOWN(→)`，即 TrackBar 原生键盘路径 |

### 未通过的验收项

无。

### 遗留风险 / 待观察

- **仿真与 UI 同线程**：仍由 WinForms `Timer` 直接调用 `engine.StepMany`。手册 3.4 节建议仿真独立线程；M1 单机器人可接受，M4 多机器人前必须拆分。
- 滑杆范围是 UI 侧的显示约定（速度 0.2~5.0 m/s、加速度 0.2~10.0 m/s²），引擎不限制该范围，仅校验正数。手册未规定上限，属于工程取值。
- 加速度默认值仍为待确认项（手册附录 A P0），当前 2.0 m/s² 是显式声明的可调参数初值。

---

## 测试批次 #3 — M1 单机器人运动与键控

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-23 |
| 测试版本 | M1（未打标签；已推送远端 `zhengjinyan12/rcs-robot-simulation`） |
| 测试目标 | 验证课题 2（机器人沿网格移动、速度/加速度可调、默认 1.5 m/s）与课题 3（前进/左转/右转） |
| 结论 | **全部通过。** 编译 0 警告 0 错误；单元测试 **84/84**；7 项运行验证全 PASS |
| 执行命令 | `dotnet test`、`tools/verify-m1.ps1`（退出码 0 = 通过） |

### 环境修复记录（B3 已解除）

| 项目 | 批次 #2 状态 | 本批次状态 |
|---|---|---|
| VS「.NET 桌面开发」工作负载 | ❌ 未安装（`MSB4236`） | ✅ 已安装 |
| VS 自带 MSBuild 构建 `RcsRobotSimulation.sln` | ⛔ 失败 | ✅ **成功**（3 项目，0 警告 0 错误） |
| 前提条件 | — | **`dotnet` 必须在 PATH 中**（`C:\Program Files\dotnet`），否则 VS MSBuild 仍报找不到 .NET SDK |

### 测试项结果

| 编号 | 测试项 | 方法 | 期望 | 实际结果 | 结论 |
|---|---|---|---|---|---|
| B1 | 解决方案可编译 | `dotnet build` | 成功 | 3 项目，0 警告 0 错误 | ✅ 通过 |
| B2 | 单元测试 | `dotnet test` | 全部通过 | **Failed 0, Passed 84, Total 84** | ✅ 通过 |
| B3 | VS 内构建 | VS MSBuild `-t:Build` | 成功 | 成功（前提：`dotnet` 在 PATH） | ✅ 通过 |
| M1-1 | 启动后渲染机器人 | 捕获窗口 + 机身色像素统计 | 存在机器人图元 | 命中 **158 px**，bbox 15×15，重心 (714,489) | ✅ 通过 |
| M1-2 | 状态栏显示机器人 | UIA 读状态栏 | 含机器人与位置 | `机器人 R01 · 格(15, 15) · 朝向北 · 空闲` | ✅ 通过 |
| M1-3 | W 键前进 | `PostMessage WM_KEYDOWN`(W) | 位置改变 | 重心 Y 从 489 → 462，**位移 27 px = 一个格距** | ✅ 通过 |
| M1-4 | 前进后格坐标正确 | 读状态栏 | (15,15) → (14,15) | 格 (14, 15) | ✅ 通过 |
| M1-5 | D 键右转 | `PostMessage`(D) | 北 → 东 | 朝向北 → **朝向东** | ✅ 通过 |
| M1-6 | A 键左转 | `PostMessage`(A) | 东 → 北 | 朝向东 → **朝向北** | ✅ 通过 |
| M1-7 | 速度/加速度显示 | 读状态栏 | 1.50 m/s / 2.0 m/s² | `速度 0.00 / 1.50 m/s · 加速度 2.0 m/s²` | ✅ 通过 |

### 单元测试明细（84 项）

| 测试类 | 项数 | 覆盖内容 |
|---|---:|---|
| `GridMapTests`（M0） | 16 | 构造校验、默认参数、网格中心、越界不钳制、900 格往返、浮点边界 |
| `ViewTransformTests`（M0） | 11 | `FitToView`、世界↔屏幕可逆、锚点缩放、缩放钳制、可见范围 |
| `MotionKinematicsTests`（M1 新增） | 15 | 匀加速公式手算校验、速度上限钳制、减速到 0 不为负、1.5 m/s × 0.5 s = 0.75 m、非法参数拒绝、目标点截断 |
| `RobotMotionTests`（M1 新增） | 8 | 加速渐进、不超上限、格中心精确吸附、大步长不越格、空闲不动、朝向随行进方向更新 |
| `RobotKeyboardControlTests`（M1 新增） | 22 | 四向左右转映射、四转回原朝向、Step 邻格计算、移动中拒绝转向、四边界拒绝前进、阻挡状态清除 |
| `SimulationEngineTests`（M1 新增） | 12 | 命令先于运动、tick/时间累加、停止归零、路线顺序执行、非四邻接路线拒绝、改配置不瞬移、快照为值拷贝 |

### 过程中发现并修正的问题

| 问题 | 根因 | 影响范围 | 处理 |
|---|---|---|---|
| `FollowRoute_MovesThroughAllCellsInOrder` 测试失败（期望 (6,7) 实得 (5,5)） | **测试缺陷，非产品缺陷**。命令在 `Step()` 内部出队执行，循环条件首次判断时机器人仍是 `Idle`，循环体一次都没跑 | 仅测试 | 循环前先补一次 `Step()` 让命令出队 |
| `verify-m1.ps1` 按键完全无效，但状态栏显示逻辑正常 | `keybd_event` 是系统级输入注入，在当前会话（无真实交互桌面）被静默吞掉 | 仅验证手段 | 改为 `EnumChildWindows` 定位画布句柄后 `PostMessage(WM_KEYDOWN/WM_KEYUP)`，走同一套 WinForms 消息处理。验证后确认产品逻辑本就正确 |
| 机器人重心只移 5 px（实际移了一整格 27 px） | 验证脚本颜色容差 24 过宽，把状态栏文字抗锯齿、标题栏渐变等**整窗范围**的蓝色像素纳入统计，重心被拉向窗口左下 | 仅测量 | 容差收紧到 14，逐像素采样。修复后重心 Y 489 → 462，位移 27 px 与格距一致 |
| 同一 pwsh 会话重复 `Add-Type` 报类型已存在 | 互操作类型名冲突 | 仅脚本 | 类型名加版本后缀 |

### 未通过的验收项

无。

### 遗留风险 / 待观察

- **仿真与 UI 同线程**：当前用 WinForms `Timer` 直接调用 `engine.StepMany`。手册 3.4 节建议仿真独立线程 + 线程安全命令队列；M1 单机器人可接受，M4 多机器人前必须拆分。
- **UI 未暴露可调参数**：引擎已支持 `ConfigureMotion`（命令级可调）与 `FollowRoute`（自动演示），但界面还没有滑杆和入口按钮。课题 2 的"速度/加速度可调"目前需改代码才能调，**验收时应向导师说明这一点**。
- 加速度默认值仍为待确认项（手册附录 A P0）。当前 `MainForm.AccelerationMps2 = 2.0` 是显式声明的可调参数取值，未被包装成"权威默认值"。

---

## 测试批次 #2 — M0 全量回归（编译 / 单元测试 / 渲染 / 交互 / 缩放钳制）

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-23 |
| 测试版本 | M0（未打 Git 标签；工作副本，仓库尚未初始化 Git） |
| 测试目标 | 在真实编译 + 真实 UI 交互下验证 M0 全部 12 项验收要求 |
| 结论 | **全部通过。** 编译 0 警告 0 错误；单元测试 27/27 通过；渲染 31/31 网格线；6 项 UI 交互自动化验收通过；缩放上下限钳制通过 |
| 执行命令 | `tools/verify-m0.ps1`、`tools/verify-m0-interaction.ps1`、`tools/verify-m0-zoom-limits.ps1`（均可重复执行，退出码 0 表示通过） |

### 测试环境（实测）

| 项目 | 实测值 |
|---|---|
| 操作系统 | Microsoft Windows 11 家庭版，10.0.26300，64 位 |
| .NET SDK | **11.0.100**（`C:\Program Files\dotnet\sdk`） |
| .NET 运行时 | `Microsoft.NETCore.App 10.0.15`、`11.0.0`；`Microsoft.WindowsDesktop.App 10.0.15`、`11.0.0`；`Microsoft.AspNetCore.App 11.0.0` |
| `dotnet` 是否在 PATH | **否**（`Get-Command dotnet` 为空，需用全路径 `C:\Program Files\dotnet\dotnet.exe` 调用） |
| Visual Studio | Visual Studio Community 2026，18.12.12412.261 |
| VS「.NET 桌面开发」工作负载 | **未安装**（VS 自带 MSBuild 执行 Build 直接报 `MSB4236: The SDK 'Microsoft.NET.Sdk' specified could not be found`） |
| 显示器 DPI | 144 dpi（150% 缩放） |

> **环境结论**：命令行构建/测试/运行**不受阻塞**（`dotnet` CLI 自带 SDK 与全部所需运行时）。阻塞点在 Visual Studio：缺「.NET 桌面开发」工作负载，导致 VS 内无法解析 SDK、无法编译、无法断点调试。需在 Visual Studio Installer 中安装该工作负载（需交互式提升权限，AI 不代为执行）。

### 测试项结果

| 编号 | 测试项 | 方法 | 期望 | 实际结果 | 结论 |
|---|---|---|---|---|---|
| B1 | 解决方案可编译 | `dotnet build RcsRobotSimulation.sln` | 生成成功 | 3 个项目全部成功，**0 警告 0 错误** | ✅ 通过 |
| B2 | 单元测试 | `dotnet test tests\RobotSim.Core.Tests` | 全部通过 | **Failed 0, Passed 27, Total 27** | ✅ 通过 |
| B3 | VS 内构建 | VS 2026 MSBuild `-t:Build` | 生成成功 | `MSB4236: The SDK 'Microsoft.NET.Sdk' specified could not be found`（工作负载缺失） | ⛔ 环境阻塞 |
| R1 | 程序可启动 | 启动 exe → 读主窗口 | 窗口出现 | 主窗口句柄有效，标题 `RCS 机器人仿真 — M0 网格视口` | ✅ 通过 |
| R2 | 30×30 网格绘制 | `PrintWindow` 捕获 → 像素分析 | 31 竖线 + 31 横线 | **竖线 31、横线 31** | ✅ 通过 |
| R3 | 单格物理尺寸 0.55 m | 像素间距反算 | 间距 = 0.55 × px/m | 间距 distinct {26,27,28} px，mean 27.00 px；49.09 px/m × 0.55 m = 27.0 px | ✅ 通过 |
| R4 | 地图为正方形 | 边框跨度 | 宽≈高 | 812 × 813 px（差 1 px，来自像素取整） | ✅ 通过 |
| R5 | 任意缩放下网格线位置正确 | 缩放后重测间距 | 间距按缩放倍数等比变化 | 3 档滚轮（×1.15³）：27.00 → **41.14** px，理论值 41.06 px（偏差 0.2%） | ✅ 通过 |
| I1 | 滚轮缩放生效 | 向真实窗口发 `WM_MOUSEWHEEL` | 比例放大 | 同上，1.15³ 倍等比放大 | ✅ 通过 |
| I2 | 缩放锚点不漂移 | 光标定在某竖线 → 缩放 → 找最近线 | 漂移 ≤ 2 px | 锚点 x=500，缩放后最近线 x=500，**漂移 0 px** | ✅ 通过 |
| I3 | 中键拖拽平移 | 发 `MIDDLEDOWN/MOVE/MIDDLEUP` | 地图跟随位移 | 世界坐标位移 **(-1.606, -0.936) m**，理论值 (-1.604, -0.936) m（ppm=74.83）；原图内列 x=178 平移后 844/844 px 全为背景色 | ✅ 通过 |
| I4 | 点击/悬停命中网格坐标 | 点格子中央 → 读状态栏 | 网格坐标与世界坐标自洽 | 状态栏 `网格 (13, 12)`、`世界 (6.866 m, 7.437 m)`；`floor(6.866/0.55)=12`、`floor(7.437/0.55)=13`，完全一致 | ✅ 通过 |
| I5 | 最小化/恢复无残影 | `SW_MINIMIZE` → `SW_RESTORE` → 重捕获 | 线位置与恢复前一致 | 恢复前后 27/21 条线，**最大线位置偏移 X=0 Y=0 px** | ✅ 通过 |
| Z1 | 缩放上限钳制 | 连续 40 档放大后再加 5 档 | 停在 20.00× | **20**，再加 5 档仍为 **20** | ✅ 通过 |
| Z2 | 缩放下限钳制 | 连续 80 档缩小后再加 5 档 | 停在 0.10× | **0.1**，再缩 5 档仍为 **0.1** | ✅ 通过 |
| Z3 | 上下限包围初始值 | 同上 | max > 初始 > min | 20 > 1 > 0.1 | ✅ 通过 |

### 本次新增的可重复验证脚本

| 脚本 | 作用 | 判据 |
|---|---|---|
| `tools/verify-m0.ps1` | 启动程序、DPI 感知捕获、验证 30×30 网格与间距 | 退出码 0；竖线/横线各 31 条 |
| `tools/verify-m0-interaction.ps1` | 向真实窗口发鼠标消息，验证缩放/锚点/平移/命中/最小化恢复 | 退出码 0；6 项全 PASS |
| `tools/verify-m0-zoom-limits.ps1` | 滚到上下限，验证倍数钳制 | 退出码 0；20.00 / 0.10 且不再变化 |

证据截图：`docs/m0_verify.png`（基线）、`docs/m0-shots/`（baseline / zoom / pan / pre_minimize / restore）。

### 单元测试明细（`tests/RobotSim.Core.Tests`，27 项全通过）

- `GridMapTests`（16 项）：构造参数校验、默认参数（30/30/0.55/16.5 m）、网格中心坐标、`GetCellCenter` 越界抛异常、900 格往返一致、越界拒绝（不钳制）、浮点半开区间语义、`IsWithinBounds`。
- `ViewTransformTests`（11 项）：`FitToView` 限制轴与居中、世界↔屏幕可逆、`ZoomAt` 锚点不变性、缩放钳制、非法缩放因子拒绝、`Pan` 位移、可见世界范围、参数校验、屏幕→世界→网格整链命中。

### 过程中发现并修正的问题

| 问题 | 根因 | 影响范围 | 处理 |
|---|---|---|---|
| 本批首次运行 `verify-m0.ps1` 报 33/1 条线（批次 #1 记录是 31/31） | **验证脚本缺陷，不是产品缺陷**。脚本沿图像几何中心扫描，而地图中心正好落在第 15 条参考线上（5 的倍数），整行/整列都是深色线，被当成一条超长连续暗游程，计数退化为 1；同时旧脚本用亮度 < 110 猜边框，把地图外元素也纳入 bbox | 仅影响测量结论 | 改为“暗像素 < 110 只匹配边框 Pen(#2E3642)”“2px 成对 + 排除窗口边缘”定位边框；扫描基线改为地图内部能形成等间隔序列的行/列。修复后稳定输出 31/31 |
| 交互脚本平移判定给出错误位移（79 / -12 px），但截图肉眼可见平移正确 | 判定算法用“命中计数”打分，网格间距固定时多个位移得到相同命中数，返回并列错解 | 仅影响判定 | 最终改用**状态栏世界坐标**（产品真实输出）验证平移量，并用“原图内列是否变为背景色”独立校验像素位移 |
| 交互脚本把状态栏分隔线算成第 32 条水平线 | 扫描区按 `clientH - 30` 裁剪仍包含状态栏分隔线（实际在 client y=859） | 仅影响测量 | 扫描区改为 `clientH - 40` |
| VS 2026 内无法编译（`MSB4236`） | VS 未安装「.NET 桌面开发」工作负载，`MSBuild\Sdks\Microsoft.NET.Sdk` 目录不存在 | 阻塞 VS 编译与断点调试，不阻塞 CLI | 需在 Visual Studio Installer 安装该工作负载（待用户执行） |

### 未通过的验收项

- **B3（VS 内构建）**：环境阻塞，非代码缺陷。需安装 VS「.NET 桌面开发」工作负载。

### 与批次 #1 的差异

- 批次 #1 记为“待人工验收”的四项交互验收（滚轮手感、拖拽平移、最小化恢复、点击命中），本批次已通过向真实窗口发送输入消息的自动化脚本验证（I1–I5），不再是人工待办项。
- 批次 #1 记录的「缺 .NET 10 运行时」在本批次已不成立：`Microsoft.WindowsDesktop.App 10.0.15` 已安装。`RollForward=LatestMajor` 仍保留，但已非必要（是否移除以严格贴合框架，待确认）。
- 批次 #1 的环境记录「Windows 10 Home 26H2」与实测不符，本批次更正为 **Windows 11 家庭版 10.0.26300**。

### 遗留风险 / 待观察

- `ApplicationHighDpiMode = SystemAware`：跨不同 DPI 显示器拖动窗口时可能错位，M0 未定为阻塞项。
- 自动化交互验证依赖窗口处于前台，且依赖状态栏文案格式（`缩放 x.xx×` / `网格 (r, c)` / `世界 (x m, y m)`）。文案变化会表现为 FAIL 而非静默通过。
- 极低缩放（接近 0.1×）下只保留每 5 格的参考线，视觉密度是否可接受需人工确认。
