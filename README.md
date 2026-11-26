# RCS 仿真与调度验证平台

面向仓储机器人集群的仿真与调度验证平台。在软件环境中构造可重复、可观测、可干预的机器人集群运行过程，用于模拟与验证 RCS 中的**任务调度、路径规划、交通控制、任务执行、机器人运动**五类核心过程，并对其结果给出可量化、可复现的评价。

> **本项目的目标不是把机器人画出来，而是让一组调度决策在可控条件下跑出可比较、可归因的结果。**

---

## 一、项目定位

本系统是**仿真与调度验证平台**，不是真实机器人控制系统，也不是商用 RCS 产品。

| 对比对象 | 本系统与之的区别 |
|---|---|
| 真实机器人控制系统 | 不驱动物理设备、不做实时闭环控制、不承担安全责任。对真实硬件的对齐体现在**指令语义**层面，不体现在实时性承诺上 |
| 商用 RCS 产品 | 不承诺 SLA、多租户、权限体系、生产级高可用、设备厂商协议兼容 |
| 单纯的路径规划算法 Demo | 路径规划只是其中一个环节：路径必须能被交通层仲裁、被调度层消费、被机器人真实执行，并反映在产能数字上 |
| 单纯的机器人动画仿真 | 正确性标准是「不变量成立、指标可复现」，动画只是观测手段 |

详细定位与系统边界见 [`docs/01-architecture/RCS系统总体设计方案.md`](docs/01-architecture/RCS系统总体设计方案.md) 第 1、2 章。

---

## 二、建设目标

| 编号 | 目标 |
|---|---|
| G1 | **还原真实运动特性** —— 连续位姿、加减速、转向过程，不允许瞬移 |
| G2 | **支撑产能评估** —— 给定场地、车数、站点布局与任务流，产出吞吐量与任务周期 |
| G3 | **支撑调度算法研究** —— 调度、路径、交通算法可在统一契约下替换并比较 |
| G4 | **支撑跨系统联调** —— 为外部系统提供可运行的对接环境（**规划中，当前未实现**） |
| G5 | **结构可演进** —— 二维展示可替换为其他呈现方式，业务层零改动 |
| G6 | **结论可信** —— 所有能力结论必须有可证伪的判据支撑 |

---

## 三、当前能力概览

> **状态措辞**：本表严格区分「已完成」与「已编码未接线」。后者指代码存在但从未被实例化，**不得表述为已完成**。

### 3.1 可用能力（已被界面真实驱动）

- 30×30 栅格地图、障碍校验、格与世界坐标换算
- 连续位姿机器人：梯形加减速、匀速、减速停车、恒角速度转向、倒车
- 三类底层指令（位移 / 转角 / 读状态）与单槽覆盖语义
- 键盘手动控制（`W`/`↑` 前进、`A`/`←` 左转、`D`/`→` 右转）
- 点击导航、路径高亮、右键或 `Esc` 取消
- 视图缩放、平移、复位
- 多机交通原子授予、换约、等待关系、死锁环检测与告警
- 按实测经过时间换算仿真步长
- 一键验收演示（视口 → 算法对比 → 导航 → 键控）

### 3.2 核内已完成、界面未接入

- 分拣任务领域模型、状态机、调度推进、超时与回流
- 产能统计（含同一任务去重）
- 地图 JSON 读写（schema v1/v2，含版本兼容与坏文件拒绝）
- 死锁自动恢复（Core 有；退让过程无可视化）
- 站点模型

### 3.3 已编码未接线（关键状态说明）

| 组件 | 说明 |
|---|---|
| `SimulationHost` | 独立仿真线程宿主，233 行完整实现，**零实例化**。界面当前仍在 UI 线程内直接推进仿真 |
| `SortingSession` | 分拣业务在仿真线程上的宿主，**零实例化** |
| `TaskListView` | 任务列表控件，**零实例化** |
| `PathCostModel` | 带转向代价的搜索模型，**零引用**，折角优化未生效 |

详细证据见 [`docs/05-progress/DEVELOPMENT_PROGRESS.md`](docs/05-progress/DEVELOPMENT_PROGRESS.md) 第二节。

### 3.4 未实现

多机器人管理界面、真实设备通道抽象、外部系统接口、运行结果持久化、单步/暂停/变速推进、区域语义、路口/保护区语义参与仲裁。

> **当前不得宣称已支持真机接入。** 设备抽象类型在仓库中尚不存在。

### 3.5 算法选型现状

**系统尚未选定任何路径规划算法。** 当前 A* 与 Dijkstra 两份实现均为**候选实现**，不是最终方案。

选型交由实验与 ADR 决定：

| ADR | 主题 | 状态 |
|---|---|---|
| [ADR-0002](docs/01-architecture/adr/ADR-0002-路径规划算法选择.md) | 路径规划算法选择 | **Proposed**（无决策依据） |
| [ADR-0003](docs/01-architecture/adr/ADR-0003-多机器人交通控制策略.md) | 多机器人交通控制策略 | **Provisional** |
| [ADR-0004](docs/01-architecture/adr/ADR-0004-死锁检测与恢复策略.md) | 死锁检测与恢复策略 | **Provisional** |

---

## 四、系统架构简述

按职责稳定性分四层，依赖只能由上层指向下层。

```mermaid
flowchart TD
    subgraph L4["L4 接入层"]
        ADPT["持久化与外部适配<br/>ADPT"]
        VIEW["UI 展示与交互<br/>VIEW"]
    end
    subgraph L3["L3 编排层"]
        SIM["仿真引擎与时间管理<br/>SIM"]
        STAT["数据统计与结果分析<br/>STAT"]
    end
    subgraph L2["L2 决策层 · 算法集中区"]
        TASK["任务管理与调度<br/>TASK"]
        TRAF["多机器人交通控制<br/>TRAF"]
        PLAN["路径规划<br/>PLAN"]
    end
    subgraph L1["L1 实体层"]
        VEH["机器人模型与运动仿真<br/>VEH"]
        MAP["地图与场景管理<br/>MAP"]
    end
    ADPT --> SIM
    VIEW --> SIM
    VIEW --> ADPT
    SIM --> TASK
    SIM --> TRAF
    SIM --> VEH
    SIM --> STAT
    TASK --> TRAF
    TASK --> PLAN
    TRAF --> MAP
    PLAN --> MAP
    VEH --> MAP
    STAT --> TASK
    STAT --> TRAF
```

**核心分层原则**：

- 路径规划**不负责**机器人运动执行，也**不负责**多机器人资源预约。
- 交通控制**不负责**业务任务分配，只产出「许可」不产出位移。
- 任务调度**不直接实现**路径搜索，只表达「要去哪一格」。
- UI **不得**直接修改仿真核心状态。
- 仿真引擎**只负责协调推进**，不承担业务逻辑。

完整模块职责、流程与数据契约见总体设计方案第 3–6 章。

---

## 五、环境与运行方式

### 5.1 环境要求

| 项目 | 要求 |
|---|---|
| 操作系统 | Windows 10/11 64 位 |
| .NET SDK | .NET 10 或更高 |
| IDE | Visual Studio 2026（需「.NET 桌面开发」工作负载）或 VS Code |

**目标框架**：

| 项目 | 目标框架 |
|---|---|
| `RobotSim.Core` | `net10.0` |
| `RobotSim.WinForms` | `net10.0-windows10.0.19041.0`（SkiaSharp 包资产要求，须写全平台版本） |
| `RobotSim.Core.Tests` | `net11.0` |

**NuGet 依赖**：

- `RobotSim.Core`、`RobotSim.WinForms`：无（仅系统库 + `SkiaSharp.Views.WindowsForms`）
- `RobotSim.Core.Tests`：xUnit、Microsoft.NET.Test.Sdk、coverlet.collector

> `dotnet` 可能不在 `PATH` 中。若命令行找不到，用全路径 `"C:\Program Files\dotnet\dotnet.exe"`。

### 5.2 Visual Studio

1. 打开 `RcsRobotSimulation.sln`
2. 右键 `RobotSim.WinForms` → 设为启动项目
3. 选择 `Debug` / `Any CPU`，按 `F5`

### 5.3 命令行

```powershell
cd D:\Projects\RcsRobotSimulation

# 构建
& "C:\Program Files\dotnet\dotnet.exe" build RcsRobotSimulation.sln -c Debug

# 单元测试
& "C:\Program Files\dotnet\dotnet.exe" test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj

# 运行
& "C:\Program Files\dotnet\dotnet.exe" run --project src\RobotSim.WinForms\RobotSim.WinForms.csproj
```

### 5.4 操作说明

| 操作 | 效果 |
|---|---|
| 鼠标滚轮 | 以指针位置为锚点缩放 |
| 中键拖动 / 空格+左键拖动 | 平移地图 |
| 双击画布 / `Home` | 视图复位 |
| `W` / `↑` | 朝当前朝向前进一格（带加减速） |
| `A` / `←`、`D` / `→` | 左转 / 右转 90° |
| 左键点击非障碍格 | 设定目的地并规划路径 |
| 右键 / `Esc` | 取消目的地 |
| 顶部速度/加速度滑杆 | 在线调参，不中断正在执行的路线 |
| 「验收演示」 | 一键串演视口 → 算法对比 → 导航 → 键控 |

---

## 六、测试方式

本项目区分五类测试证据，**不得混用**：

| 类别 | 命令 / 位置 | 当前覆盖 |
|---|---|---|
| **单元测试** | `dotnet test tests\RobotSim.Core.Tests\...` | 覆盖 Core；**不覆盖任何界面代码** |
| **集成测试** | 同上（多机/分拣相关用例） | 部分覆盖，均在 Core 内 |
| **窗口级测试** | `tools\verify-*.ps1`（24 个脚本） | 部分依赖前台焦点；部分验收的功能尚未接入 |
| **算法实验** | `docs/04-validation/算法实验/` | **0 个已完成** |
| **手工验证** | 人工观察截图与交互 | 有，但不构成可回归判据 |

### 6.1 测试证据分级

| 级别 | 含义 |
|---|---|
| A 已证伪有效 | 做过反向实验且判据确实 FAIL |
| B 有单测但未反向 | 单元测试覆盖，未做反向实验 |
| C 仅引擎层证据 | 界面层无有效判据 |
| D 仅单测、窗口级不可区分 | 窗口级环境掩盖了缺陷 |
| E 未验证 | 明确未构造场景 |

### 6.2 重要提醒

- **测试数量不等于系统质量。** 单元测试通过只描述被断言的部分，不描述未覆盖的部分。
- **界面层零自动化判据。** `tests/` 项目不引用 WinForms。
- **已知未通过项**：`tools/verify-v3-path-stable.ps1` 的像素单调不增判据实测出现一次上升，最可疑原因是判据前提本身错误。该脚本**不作验收依据**。
- 历史文档中的「452 用例 / 385 声明」与源码计数（379 `Fact` + 19 `Theory`）不符，**不可引用为当前状态**。

详见 [`docs/06-testing/TEST_REPORT.md`](docs/06-testing/TEST_REPORT.md)。

---

## 七、文档导航

### 7.1 文档职责划分

**不存在唯一的「事实源」文件。** 不同问题由不同文档回答：

| 你想知道 | 看这份文档 |
|---|---|
| **系统应该是什么样**（目标架构、边界、模块职责、约束） | [`docs/01-architecture/RCS系统总体设计方案.md`](docs/01-architecture/RCS系统总体设计方案.md) |
| **为什么这样决策**（候选方案、对比、选择理由、重评条件） | [`docs/01-architecture/adr/`](docs/01-architecture/adr/) |
| **代码现在是什么样**（逐项功能状态、证据、差距） | [`docs/03-implementation/当前实现基线.md`](docs/03-implementation/当前实现基线.md) |
| **设计要求的符合程度**（逐条核对、差距、行动） | [`docs/03-implementation/设计符合性矩阵.md`](docs/03-implementation/设计符合性矩阵.md) |
| **验证结果如何**（测试批次、反向实验、未通过项） | [`docs/06-testing/TEST_REPORT.md`](docs/06-testing/TEST_REPORT.md) |
| **做到哪一步了**（当前进展、待办、未验证判据） | [`docs/05-progress/DEVELOPMENT_PROGRESS.md`](docs/05-progress/DEVELOPMENT_PROGRESS.md) |
| **算法如何比较**（实验记录与结论） | [`docs/04-validation/算法实验/`](docs/04-validation/算法实验/) |
| **历史怎么演变的**（v1–v4 原始文档） | [`docs/90-archive/`](docs/90-archive/) |

### 7.2 目录结构

```
docs/
├── 01-architecture/              目标设计
│   ├── RCS系统总体设计方案.md      ← 目标架构唯一依据
│   └── adr/                       架构决策记录
│       ├── README.md              索引与状态规则
│       ├── ADR-0001-决策记录模板.md
│       ├── ADR-0002-路径规划算法选择.md
│       ├── ADR-0003-多机器人交通控制策略.md
│       └── ADR-0004-死锁检测与恢复策略.md
├── 02-modules/                   ★ 待建立（刻意预留的编号）
├── 03-implementation/            源码事实
│   ├── 当前实现基线.md
│   └── 设计符合性矩阵.md
├── 04-validation/                验证与实验
│   └── 算法实验/
│       ├── README.md              实验索引（当前全部「计划中」）
│       └── EXP-0001-算法实验记录模板.md
├── 05-progress/
│   └── DEVELOPMENT_PROGRESS.md   开发进度
├── 06-testing/
│   └── TEST_REPORT.md            测试报告（历史批次原文）
├── 07-assets/                    验收资产
│   ├── m0-shots/                  M0 交互验收截图
│   ├── m1-shots/                  M1 验收截图
│   ├── m2-shots/                  M2 SkiaSharp 验收截图
│   ├── m3-shots/                  M3 导航验收截图
│   ├── v3-shots/                  v3 连续导航验证截图
│   ├── pre-m2-gate/               M2 前置门禁截图
│   ├── ui-template/               UI 设计稿（index.html / archive-v1-dark.html）
│   └── m0_verify.png              M0 基线截图
├── 08-input/                     原始输入资料
│   ├── 0-软件任务课题.docx        原始课题需求
│   └── 0-学习记录笔记.md          学习笔记（内容为空的占位说明）
├── maps/                         ★ 地图数据，被测试硬引用，不得迁移
│   └── sorting-showcase.json
└── 90-archive/                   历史归档（不得作为任何结论的依据）
    ├── 2-RCS系统设计方案-v1.md
    ├── 2-RCS系统设计方案-v2.md
    ├── 2-RCS系统设计方案-v3.md
    ├── 2-RCS系统设计方案-v4.md
    ├── 2-系统设计方案-v2过渡稿已停用.md
    ├── 0-智能纪要-2026-11-25.md
    ├── PARALLEL_PLAN.md           并行执行契约（已失效）
    ├── TEST_REPORT.md             旧测试快照（批次 #8 截止）
    ├── DEVELOPMENT_PROGRESS.md    旧进度快照（M3 截止）
    ├── 1-DEVELOPMENT_PROGRESS-2026-11-26-pre-rewrite.md
    └── README-2026-11-26-pre-rewrite.md
```

**两条路径例外，均因外部硬引用而保留原位：**

- `docs/maps/` —— `tests/RobotSim.Core.Tests/SampleMapFileTests.cs` 从 `AppContext.BaseDirectory` 向上逐层查找 `docs/maps/sorting-showcase.json`，找不到即抛 `FileNotFoundException`。迁移会直接破坏测试。
- `docs/07-assets/` 被 `tools/verify-m3-clock.ps1`、`verify-m3-showcase.ps1`、`verify-v3-continuous.ps1`、`verify-v3-nav-continuous.ps1`、`verify-v3-path-stable.ps1` 的 `-OutDir` 默认值引用，本轮已同步更新为 `docs\07-assets\...`。

**关于 `02` 缺号**：`02-modules` 是刻意预留的编号，不是遗漏。模块详细设计的编写前提是模块边界已确定，而边界取决于总体设计第 8 章的 Q1／Q2 等待决事项。边界未定时写模块文档，等于把当前代码结构当成目标设计抄一遍。

### 7.3 引用纪律

- 引用总体设计时引用**章节号与约束编号**（如 `§9.1 P5`、`A1`），不复制条文。
- 引用 ADR 时必须**同时标注状态**。状态为 Proposed / Provisional 的 ADR **不是设计依据**。
- 引用实验时，编号必须在实验索引中登记。
- **归档文档不得作为任何结论的依据。** 它们只是历史记录。

---

## 八、构建与验证脚本

`tools/` 下现有 24 个 PowerShell 脚本，按里程碑命名：

| 前缀 | 用途 |
|---|---|
| `verify-m0*` | 网格线、缩放、平移、命中、恢复 |
| `verify-m1*` | 机器人渲染与键盘控制 |
| `verify-m2*`、`bench-m2-*` | Skia 后端自检、压力、绘制耗时 |
| `verify-m3*` | 导航、验收演示、运动学一致性 |
| `verify-v3-*` | 连续运动、路径稳定性（**含已知未通过项**） |
| `verify-m4-fleet`、`verify-m6-sorting`、`verify-m7-heading-arrow` | 多机、分拣、朝向箭头（验收的功能界面部分尚未接入） |
| `verify-wechat-*` | 企业微信通知 hook 自检（非产品功能） |

脚本均以退出码表示结论（0 = 通过），运行时会抢占前台焦点与鼠标位置，请在机器空闲时执行。

---

## 九、约束与禁止事项

以下为对任何后续改动的准入条件，违反其一应在评审阶段被拒绝：

| 编号 | 约束 |
|---|---|
| A1 | 算法可替换：决策类能力必须通过契约获取实现，不得静态固化 |
| A2 | 模块职责单一：一个模块只有一个变更理由 |
| A3 | UI 与仿真执行解耦：界面不持有可变仿真对象 |
| A4 | 仿真时间与 UI 刷新频率解耦 |
| A5 | 核心逻辑可独立测试 |
| A6 | 结果尽可能可重复：固定步长、固定种子、稳定遍历顺序 |
| A7 | 可通过适配器扩展设备与外部系统 |
| A8 | 状态单一归属 |
| A9 | 失败必须显式，不得静默忽略或无限重试掩盖 |
| A10 | 结论必须可证伪，判据本身需经反向实验验证其能失败 |

完整说明（含判定方式）见总体设计方案第 7 章。

**本仓库的额外纪律**：

- 不修改 `.cs` 源码以迎合文档；文档描述现状，不驱赶代码。
- 不宣称尚未实现的设备接入能力已经存在。
- 不把当前算法认定为最终算法。
- 不把测试数量当作系统质量结论。
