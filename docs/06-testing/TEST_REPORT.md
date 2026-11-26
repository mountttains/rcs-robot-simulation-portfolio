> ## 使用须知（2026-11-26 补注）
>
> **本文件是测试批次的原始记录，不是当前系统质量结论。** 引用时请先读本节。
>
> ### 一、本文采用五类测试证据，不得混用
>
> | 类别 | 含义 | 本文哪里能找到 | 当前覆盖情况 |
> |---|---|---|---|
> | **单元测试** | `tests/RobotSim.Core.Tests`，只覆盖 Core | 各批次「单元测试」行 | 覆盖充分；**不噇盖任何界面代码** |
> | **集成测试** | 多模块联合行为（如引擎+交通+调度） | 批次 #10 的多机/分拣用例 | 部分覆盖（均在 Core 内） |
> | **窗口级测试** | `tools/verify-*.ps1`，驱动真实窗口 | 各批次「窗口级脚本」行 | 24 个脚本；部分依赖前台焦点；部分验收的功能尚未接入 |
> | **算法实验** | 不同实现横向对比 | 本文**无** | 见 `docs/04-validation/算法实验/`（当前 0 个已完成） |
> | **手工验证** | 人工观察截图与交互 | 各批次「人工验收」段落 | 有，但不构成可回归判据 |
>
> ### 二、测试数字口径需重新核实
>
> 本文多处引用「452 用例 / 385 声明」。经 2026-11-26 核对：
> - 源码实际为 **379 个 `[Fact]` + 19 个 `[Theory]`**（合计 398 声明）；
> - 367+18=385 这个组合在 Git 历史中**从未出现过**（历史序列为 306 → 394 → 398）。
>
> **因此本文中的测试数字不得作为当前状态引用。** 数字已保留原文不改，以便追溯当初的记录口径。
>
> ### 三、本文不会做的事
>
> - 不删除失败记录。历史失败与「反向实验未证伪」的记录均原样保留，它们是方法论的证据。
> - 不用新结果覆盖旧结果。新批次只能追加，不得改写旧批次结论。

# 测试报告（TEST_REPORT）

## 测试批次 #10 — 三条并行支线：死锁自动恢复、任务回流与超时、地图 schema v2

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-26 |
| 测试环境 | Windows 11、`dotnet` 11.0.100（全路径调用，不在 PATH）、Debug 配置 |
| 测试目标 | ① 死锁从「仅检测」推进到「自动恢复」；② 任务增加回流与超时；③ 地图 schema 升 v2 并兼容 v1 |
| 结论 | **单元测试 452/452 通过、编译 0 警告 0 错误**；专项验证仍为 **1 项已知未通过**（`verify-v3-path-stable.ps1`） |

### 三个数字必须分开表述

| 概念 | 数值 | 出处 / 含义 |
|---|---:|---|
| **实际测试用例数** | **452** | `dotnet test` 实测：通过 452、失败 0、跳过 0 |
| **测试方法声明数** | **385** | 367 个 `[Fact]` + 18 个 `[Theory]` |
| **已知未通过的专项判据** | **1** | `tools/verify-v3-path-stable.ps1` |

**`452/452 通过` 只描述单元测试，不等于整个系统通过所有验收。**

### 单元测试执行结果

```
已通过! - 失败: 0，通过: 452，已跳过: 0，总计: 452
```

编译 `dotnet build RcsRobotSimulation.sln -c Debug` → **0 个警告、0 个错误**。

### 本轮新增测试（370 → 452，净增 82）

| 支线 | 测试文件 | 用例数 | 覆盖重点 |
|---|---|---:|---|
| 线 A | `DeadlockRecoveryTests.cs` | 8 | 真实死锁环构造、恢复后全到达、退让产生真实位移、失败兜底 |
| 线 A | `DeadlockRecoveryPolicyTests.cs` | 7 | 受害者选择三种规则、平手裁决、确定性、同种子同序列 |
| 线 B | `TaskReturnAndTimeoutTests.cs` 中回流/超时部分 | 16 | `Returning` 全流程、超时触发与释放、平均周期去重 |
| 线 B | `StandbyCellReturnTests`（同文件） | 7 | 待命格优先、两车不落同格、构造期校验、全不可达兜底 |
| 线 C | `MapSchemaV2Tests.cs` | 26 | v1/v2 加载、future 版本拒绝、区域几何校验、坏文件不覆盖 |
| 线 C | `ZoneMapTests.cs` | 16 | 去重排序、重叠检测、按格查区、相容校验 |
| 线 C | `SampleMapFileTests.cs` 扩 | +2 | 示例文件是 v2、zones 与代码布局一致 |

### 反向实验（本轮 6 次，累计 14 次）

| 实验 | 改法 | 结果 |
|---|---|---|
| 线 A-1 | 受害者改随机（忽略种子） | 2 项 FAIL：确定性选择、同种子同序列 |
| 线 A-2 | 退让改瞬移（只改调度标志） | **首次未证伪**，补判据后 FAIL |
| 线 A-3 | 退让后不收缩预约 | **首次未证伪**，收紧阈值后 FAIL |
| 线 B-1 | 忽略 `StandbyCells`，退回最近 Charging | 2 项 FAIL：两车不同格、待命格优先 |
| 线 C-1 | 相容性失败时返回 `Ok` 半覆盖 | 5 项 FAIL：坏 v2 不破坏当前地图等 |
| 线 C-2 | 版本兼容改回只认 v2 | 3 项 FAIL：v1 加载、未来版本、低于最低版本 |

#### 两次「反向实验未证伪」的收获（本轮最有价值的部分）

**线 A-2：判据只能抓「跳太远」，抓不到「压根没动」。**
原判据 `NeverTeleports` 只检查单步位移是否超限。「只改调度标志、物理位置不动」的错误实现
单步位移是 0，同样满足「不超限」，于是误判通过。补上
`Recovery_RetreatProducesRealDisplacement`（断言累计位移 > 0）后才 FAIL，
报错为「退让期间累计位移仅 0.0000 m」。

**线 A-3：阈值判据太宽，被错误实现刚好满足。**
原判据「退让后持有格数 ≤ 2」，不收缩预约的错误实现恰好也持有 2 格，照样通过。
收紧为「必须严格只剩 1 格」后 FAIL，报错精确指出仍持有 `(4,4)` 与 `(4,3)`。

这是本项目第 3、4 次「反向实验仍 PASS」，前两次分别查出重复代码遮蔽与判据前提错误，
这两次查出的是**判据量纲缺口**与**阈值过宽**。四次共同点：
**「反向实验 PASS」几乎总是判据的问题，不是实现的问题。**

### 本轮发现并修复的串联缺陷（未被任何单元测试覆盖）

`FleetSimulation` 在「已到达目标格且无路径」时把计划永久钉在 `Arrived`，
只有 `SetGoal` 才回到 `Idle`；而调度器释放任务时不清目标。
`SortingDispatcher` 原来只认 `Idle` 为空闲，导致**做完一单的车再也接不到第二单**。

370 项测试里没有任何一条能抓到——`SortingDispatcherTests` 只验证单任务周期。
修复：空闲判据放宽到 `Idle || Arrived`，靠 `_robotToTask` 排除仍持有任务的车。

**教训**：单任务周期的测试跑得再绿，也证明不了连续两个任务能跑通。
凡有「释放资源 → 重新分配」语义的地方，都需要专门的双周期用例。

### 一处设计认知修正（线 A 实测得出）

线 A 最初用「单向走廊对穿」构造死锁，实测**根本不成环**，只让一方饿死。
原因是 `SetGoal` 会释放起始格预约，直线走廊里先申请方一次拿走整段。
最终改用互锁走廊（三条一格宽走廊交叉）才构造出真实死锁。

**含义**：死锁发生在**转弯切断调度段之处**，不在直线对穿上。
若口述或文档中称「直线对穿会死锁」，需要修正。

### 未验证项

| 项 | 原因 |
|---|---|
| 路径不漂移的界面层证据 | 唯一相关判据设计前提错误，引擎层单测不能替代界面验证 |
| 时间基准修复的窗口级证据 | 本机定时器分辨率巧合使旧实现也接近正确 |
| 死锁恢复的界面可视化 | `MainForm` 未接入，退让过程无窗口级观察手段 |
| 多车回流排队（三车以上/共享站点） | 只构造了两车两独立站点 |
| 待命格占满时的排队序列 | 实现里保留了退化行为，未单独构造测试 |
| 任务端到端 UI 闭环 | `MainForm` 尚未实例化 `SortingDispatcher` |
| 超时阈值 120 秒的场地标定 | 只在 30×30、3 m/s 测试场地跑过 |

---

## 测试批次 #9 — V3 连续运动内核 + S6/S7 业务模块（口径统一批）

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-26 |
| 测试环境 | Windows 11、`dotnet` 11.0.100（全路径调用，不在 PATH）、Debug 配置 |
| 测试目标 | ① 重建连续运动内核并接入 UI；② 站点/持久化/任务/分拣四模块落地；③ 把单元测试、专项验证与文档口径统一到同一代码基线 |
| 结论 | **单元测试 370/370 通过、编译 0 警告 0 错误**；专项验证 **1 项已知未通过**（`verify-v3-path-stable.ps1`） |
| 代码基线 | `0c30c98` 及其后续提交（`3a63f34`、`bfd4505`、`0c30c98`） |

### 三个数字必须分开表述

| 概念 | 数值 | 出处 / 含义 |
|---|---:|---|
| **实际测试用例数** | **370** | `dotnet test` 实测：通过 370、失败 0、跳过 0 |
| **测试方法声明数** | **306** | 289 个 `[Fact]` + 17 个 `[Theory]`；`Theory` 展开后才产生多条用例 |
| **已知未通过的专项判据** | **1** | `tools/verify-v3-path-stable.ps1`，详见下文 |

**`370/370 通过` 只描述单元测试，不等于整个系统通过所有验收。** 这两个结论必须分开。

### 单元测试执行结果

```
已通过! - 失败: 0，通过: 370，已跳过: 0，总计: 370，持续时间: 106 ms
```

编译：`dotnet build RcsRobotSimulation.sln -c Debug` → **0 个警告、0 个错误**。

> 说明：编译与单元测试只证明代码可构建、Core 逻辑符合断言，
> **不构成界面行为验证**。界面行为证据见「专项验证」一节。

### 本轮新增测试模块（288 → 370，新增 82 个用例）

| 模块 | 测试文件 | 覆盖重点 |
|---|---|---|
| 连续位姿 | `Pose2DTests` | 角度归一化、最短转向差、弧度/角度换算 |
| 梯形速度曲线 | `LinearMotionProfileTests`（18） | 刹车不变量 $v^2 \le 2as$、三角形/梯形曲线、末步部分时间解 |
| 恒角速度转向 | `RotationMotionTests`（12） | 角度对齐、超调不发散、零角度 |
| 连续机器人 | `AgvRobotTests`（19） | 三类指令、单槽覆盖、`PutCommand` 清零速度 |
| 路径→指令 | `RouteCommandBuilderTests`（11） | 折线转 Move/Turn 序列、端到端执行 |
| 交通仲裁 | `TrafficControllerTests`（17） | 整段独占、换约语义、死锁环检测 |
| 多机调度 | `FleetSimulationTests`（17） | 无同格冲突、同种子可复现、**直线段整段下发**、**剩余路径稳定** |
| 站点层 | `StationMapTests`（10） | 禁止同 Id、**禁止同格双站点**、地图校验 |
| 地图 JSON | `MapFileServiceTests`（22） | 往返一致、坏文件不破坏当前地图、越界障碍拒绝 |
| 任务状态机 | `TaskStateMachineTests`（16） | 终态绝对稳定、任意非终态可进 Failed/Cancelled |
| 产能统计 | `ThroughputMetricsTests`（11） | 按任务 ID 去重、三类终态计数 |
| 分拣调度 | `SortingDispatcherTests`（13） | 完整周期、卸货 2 秒停留、按实际位置推进状态 |
| 示例场地 | `SortingShowcaseLayoutTests`（6）+ `SampleMapFileTests`（4） | 布局几何约束、手写地图文件与代码布局一致 |

### 专项验证结果（窗口级脚本）

| 脚本 | 定位 | 结果 |
|---|---|---|
| `verify-v3-continuous.ps1` | 单格梯形曲线峰值 | PASS（峰值 ≈1.05，与旧 v2 模型 1.48 可区分） |
| `verify-v3-nav-continuous.ps1` | 多格行驶是否中途停车 | PASS（13 格仅拐角停 1 次，峰值 1.5 进匀速段） |
| `verify-v3-path-stable.ps1` | 路径高亮是否漂移 | **FAIL — 已知未通过，不作验收依据** |
| `verify-m0.ps1` ~ `verify-m3-clock.ps1` 等 9 个 | M0–M3 回归 | 全部 PASS（详见批次 #8） |

### 已知未通过项（不能删，不能被通过率掩盖）

**`tools/verify-v3-path-stable.ps1`**

| 项 | 内容 |
|---|---|
| 判据 | 机器人行驶期间，界面渲染的路径绿色像素总数单调不增 |
| 失败现象 | 实测序列 `135, 123, 119, 346, 339, 325, 307, 307`，第 4 个采样点上升 |
| 已排除 | 界面重复调用重算（`RefreshPathOverlay` 已改为直接画引擎既定路径）；引擎重规划（`PlanPath` 只在 `SetGoal` 时调用一次） |
| 最可疑原因 | **判据前提错误**：`PathIndex` 只在直线段走完时前移，整段行驶期间剩余路径网格数本来就不变，像素数不该持续下降 |
| 复现方式 | 启动程序 → 设置较远目标 → 该脚本按固定间隔采样路径像素数 |
| 当前证据状态 | 路径不漂移**仅有引擎层单测证据**（`RemainingPath_StaysStableWhileMoving`、`RemainingPath_ShrinksMonotonically`），**界面层缺少有效判据 = 未验证项** |
| 待解决方向 | 改用「采样点处折线顶点坐标集合是首帧子集」这类结构性断言，而不是数像素 |

### 反向实验记录（本批累计 8 次）

判据写完必须做反向实验：故意把实现改回错误版本，确认判据真的会 FAIL。

| 实验 | 做法 | 结果 |
|---|---|---|
| 运动模型 | 末步改回 v2「硬停」 | FAIL（单步速度跌幅 2.0，允许 0.1） |
| 多机调度 | 跳过预约直接下发指令 | FAIL（相向/交叉不相撞、阻塞者汇报） |
| 逐格下发 | 退回 `Move(单格边长)` | FAIL（单测 8 格停 8 次 + 窗口级峰值 1.0） |
| 产能去重 | 去掉 `_countedTaskIds` | FAIL（`RecordCompleted_RepeatedCallDoesNotDoubleCount`） |
| 地图坏文件 | 跳过障碍越界校验 | FAIL（`Parse_RejectsObstacleOutOfBounds`） |
| 卸货停留 | `AdvanceDwell` 立即返回 | FAIL（实测 0.05 s 而非 2 s） |
| **路径不漂移** | 退化为每帧重算 A* | **未能证伪**（判据前提错误，见上） |
| **时间基准** | 改回常量 33 ms 推算 | **未能证伪**（定时器分辨率掩盖，见批次 #8） |

**两次「反向实验仍 PASS」都查出了真实问题**：一次是重复代码遮蔽（两处 `Move` 下发只改到一处），
一次是判据前提错误。方法论结论：反向实验的价值不是「确认通过」，
而是逼你回答「失败为什么没有出现」。

### 未验证项

| 项 | 原因 |
|---|---|
| 路径不漂移的界面层证据 | 唯一相关判据设计前提错误，引擎层单测不能替代界面验证 |
| 时间基准修复的窗口级证据 | 本机定时器分辨率巧合使旧实现也接近正确，窗口级不可区分 |
| 「UI 线程被拖慢时新实现按实测补算」 | 需人为制造 200 ms 级阻塞，未构造 |
| 分拣任务端到端 UI 闭环 | `MainForm` 尚未实例化 `SortingDispatcher`，Core 能力无法从界面演示 |
| 多机器人管理界面 | 当前 UI 只初始化 `R01` 一台 |

---

## 测试批次 #8 — M3 收尾：取消目的地、验收演示入口、时间基准

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-25 |
| 测试目标 | ① 修设计方案 9.4.1 的时间基准缺陷；② 提供「随时可演示」的一键入口；③ 取消目的地功能收尾 |
| 结论 | **全部通过。** 单元测试 **180/180**；窗口级脚本 **9/9 全 PASS**（含 2 个新增脚本） |
| 执行命令 | `dotnet test`、`verify-m0.ps1`、`verify-m0-interaction.ps1`、`verify-m0-zoom-limits.ps1`、`verify-m1.ps1`、`verify-m1-ui.ps1`、`verify-m2-skia.ps1`、`verify-m3-navigation.ps1`、`verify-m3-showcase.ps1`、`verify-m3-clock.ps1`、`verify-text-clipping.ps1` |

### 本轮改动

| 项 | 说明 |
|---|---|
| `SimulationClock` | 按 `Stopwatch` 实测经过时间换算仿真步数；不足一步的余量保留，超出单轮上限的部分丢弃并同步从待补时间扣除 |
| `DemoScenarios` | 从当前格挑选「最远的可达角点」，避免固定目标在机器人已在该格时退化成零长度路径 |
| 「验收演示」入口 | 顶部控制条新增按钮，串演 M0 视口 → 算法对比 → M3 导航 → M1 键控；再按一次中止；90 秒单阶段超时保护 |
| 取消目的地 | `SkiaCanvasControl.CancelRequested`，右键与 Esc 双入口；取消时同时投递 `Stop` |
| `_suppressPendingPlan` | 丢弃取消前已排队的规划结果，防止取消后浮出绿线 |

### 新增测试明细

| 文件 | 项数 | 覆盖 |
|---|---:|---|
| `SimulationClockTests` | 10 | 不足一步不推进、整步推进、浮点累加不丢步、超限丢弃且不追赶、抖动定时器长期速率一致、非法参数 |
| `DemoScenariosTests` | 7 | 角点可达、确为最远、跳过当前格、地图过小返回 null、全阻塞返回 null、起点可走、null 参数 |

### 窗口级验证结果

| 脚本 | 项数 | 结果 |
|---|---:|---|
| `verify-m0.ps1` | — | PASS（31/31 网格线，pitch 与理论值一致） |
| `verify-m0-interaction.ps1` | 6 | ALL PASS（锚点漂移 0 px） |
| `verify-m0-zoom-limits.ps1` | 3 | ALL PASS（20× / 0.10×） |
| `verify-m1.ps1` | 7 | ALL PASS（W/A/D 键控、格坐标、朝向） |
| `verify-m1-ui.ps1` | 6 | ALL PASS（含新增按钮后 UIA 仍能定位全部控件） |
| `verify-m2-skia.ps1` | 5 | PASS（机身 14631 蓝像素、箭头 373 黄像素） |
| `verify-m3-navigation.ps1` | 15 | ALL PASS（含右键/Esc 取消 4 项） |
| `verify-m3-showcase.ps1` | 6 | ALL PASS（起点 20,15 → 到达 3,27，进程存活） |
| `verify-m3-clock.ps1` | 4 | ALL PASS（均值 0.787 s，理论 0.742 s，比值 1.06） |
| `verify-text-clipping.ps1` | 47 检测 | 无裁切（suspicious=0） |

### 反向实验（重要，本轮最有价值的结论）

`verify-m3-clock.ps1` 写完后做了反向实验：把 UI 循环改回旧的常量推算实现，重新编译并重跑该脚本。

**结果：仍然 ALL PASS。** 实测均值 0.723 s（新实现 0.787 s），相对理论值 0.742 s 只差约 3%。

反推原因：

- WinForms `Timer` 走 `SetTimer`，分辨率受系统时钟 **15.6 ms** 限制；
- 请求 33 ms 被向上取整到 3 × 15.6 ≈ **46.8 ms**，与实测反推的 48.7 ms 吻合；
- 旧实现每轮固定推进 1 tick = 50 ms，与 46.8 ms 只差约 **6.8%**。

**结论**：在本机，旧的常量推算恰好接近正确，时间基准缺陷被定时器分辨率掩盖。
因此：

- 该修复**只有单元测试证据**（`SimulationClockTests`），**窗口级无法证伪**；
- 不得表述为「已通过运行验证证明修复生效」；
- 缺陷真正发作的场景是「UI 线程被拖慢」，该场景**仅由单元测试覆盖**，窗口级验证**未做**，列为未验证项；
- `verify-m3-clock.ps1` 的定位随之修正为**运动学一致性回归守卫**（守卫量纲、步长、加速度是否生效）。

这一条记录的价值高于脚本本身：如果不做反向实验，就会把「脚本 ALL PASS」误当成「修复已验证」。

### 未验证项

| 项 | 原因 |
|---|---|
| 时间基准修复的窗口级证据 | 本机定时器分辨率巧合使旧实现也接近正确，窗口级脚本不可区分 |
| 「UI 线程被拖慢时新实现按实测补算」 | 该场景需人为制造 200 ms 级阻塞，**未构造**；仅 `SimulationClockTests.Advance_LongTick_ClampsToMaxSteps` 覆盖 |
| 拆除 UI 定时器 → 独立仿真线程 | 未开始，M4 前置 | ⚠ *（2026-11-26 补注：`SimulationHost` 已实现但未接线，此行状态已过期，见 `05-progress/DEVELOPMENT_PROGRESS.md` 第二节）*

---

## 测试批次 #7 — UI 完善：顶栏布局、状态栏降级、按钮联动

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-24 |
| 测试目标 | 按 `2-RCS系统设计方案-v2.md` 第 9 章「界面设计」修复已记录的 UI 缺陷 |
| 结论 | **全部通过。** 6 个运行脚本全 PASS（退出码均为 0）；单元测试 105/105；按钮互斥联动经 UI Automation 实测通过 |
| 执行命令 | `verify-m0.ps1`、`verify-m0-interaction.ps1`、`verify-m0-zoom-limits.ps1`、`verify-m1.ps1`、`verify-m1-ui.ps1`、`verify-m2-skia.ps1`、`dotnet test` |

### 修复的 UI 缺陷

| 编号 | v2 文档记录的问题 | 根因 | 处理 |
|---|---|---|---|
| U1 | 窗口变窄时状态栏提示被**从中间硬截断**（如 `中键或空格+左键平` 后直接接 `机器人 R01`），缺少省略号或自适应隐藏策略 | 提示段用 `Spring=true` 但其余数值段也用默认 AutoSize 参与竞争，`ToolStripStatusLabel` 只会做字符级硬截断 | 提示段改为 `AutoSize=false` + `Spring=true` 独占可压缩空间；数值段全部显式 `AutoSize=true` 不参与压缩；新增 `UpdateHintText()` 按实测文本宽度在**完整文案 / 紧凑文案**两档间显式降级，杜绝半截词 |
| U2 | 顶栏控件用绝对坐标（`Location = new Point(8,12)` 等），窗口变窄时「停止」压到加速度数值上，变宽时右侧大片空白 | `BuildControlPanel` 全部硬编码坐标 | 改为 `TableLayoutPanel` 八列布局（1% 留白 + 6 个 AutoSize 控件列 + 99% 留白）。窗口变宽时留白只增长在右侧，控件组保持左对齐、间距恒定；变窄时按 AutoSize 顺序挤压也不会重叠。加速度数值与两个按钮用 `FlowLayoutPanel` 串成一组，保证顺序不乱 |
| U3 | 「自动演示 / 停止」两按钮无状态联动，运行中仍可重复点「自动演示」叠加多条路线 | `WireEvents` 里只做了命令投递，没有任何可用性切换 | 新增 `UpdateRunStateControls(bool)`：运行中「自动演示」禁用、「停止」可用，空闲时相反；由 `AdvanceSimulation` 按 `Robot.State == Moving` 驱动切换，走完路线自动回到空闲态。初始状态显式置为「演示可用 / 停止禁用」 |
| U4 | 窗口标题停留在 M1，与当前里程碑不符 | 标题硬编码未随里程碑更新 | 改为 `RCS 机器人仿真 — M2 渲染后端（SkiaSharp）` |
| U5 | 数值标签宽度随数字位数变化（`1.5` vs `10.0`）导致滑块左右抖动 | 标签 `AutoSize=true` 且无最小宽度 | 给两个数值标签设 `MinimumSize`（58 / 66 px），消除抖动 |

### 回归结果（既有断言未做任何修改）

| 编号 | 脚本 | 退出码 | 实际结果 |
|---|---|---|---|
| U-R1 | `verify-m0.ps1` | **0** | 地图边框与 31/31 网格线识别正常，pitch 与 Skia 版一致 |
| U-R2 | `verify-m0-interaction.ps1` | **0** | 6 项全 PASS：缩放锚点漂移 0 px、平移世界位移与理论值一致、坐标换算一致 |
| U-R3 | `verify-m0-zoom-limits.ps1` | **0** | 3 项全 PASS：上限 20、下限 0.1 |
| U-R4 | `verify-m1.ps1` | **0** | 7 项全 PASS：W/A/D 键控、格坐标切换、朝向转换 |
| U-R5 | `verify-m1-ui.ps1` | **0** | 6 项全 PASS：**顶栏改成 TableLayoutPanel 后 UIA 仍能定位控件并调参**，加速度 2.0→6.0 m/s² |
| U-R6 | `verify-m2-skia.ps1` | **0** | 5 项全 PASS：Skia 后端渲染正常 |
| U-R7 | `dotnet test` | **0** | `Failed: 0, Passed: 105, Skipped: 0, Total: 105` |

### 按钮联动实测（UI Automation）

| 步骤 | 自动演示 | 停止 | 判定 |
|---|---|---|---|
| 启动后初始 | Enabled=True | **Enabled=False** | PASS |
| 点击「自动演示」 | **Enabled=False** | Enabled=True | PASS |
| 点击「停止」 | Enabled=True | **Enabled=False** | PASS |

三态闭环完整，确认互斥关系生效。

### 布局实测（两种窗口宽度）

| 窗口 | 顶栏表现 | 状态栏表现 |
|---|---|---|
| 1300×800 | 控件从左紧凑排列、间距均匀、无重叠、右侧留白 | 提示显示**完整文案** |
| 780×560 | 控件全部完整可见、无重叠 | 提示自动降级为**紧凑文案** `W/A/D 控制 · 滚轮缩放 · 中键或空格平移 · Home 复位`，无半截词 |

截图归档：`docs/07-assets/m2-shots/ui-wide.png`、`ui-narrow.png`、`ui-before.png`、`ui-after.png`。

### 未做的项（有意保留）

- v2 第 11 章列出的「待核对项」（旋转步进 90°/45°、`cellSize` 反解、双击语义）属**设计确认**范畴，不是 UI 缺陷，未擅自改动。
- 课题 8 的机器人管理 UI（DataGridView 状态列表、增删机器、产能显示）属 **M4** 范围，当前单机器人阶段不提前引入。

---

## 测试批次 #6 — M2：GDI+ 渲染替换为 SkiaSharp

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-23 |
| 测试目标 | 把 WinForms 绘制后端从 GDI+ 换成 SkiaSharp，保持全部公开契约与既有验收断言不变 |
| 结论 | **全部通过。** 7 个运行脚本/基准全 PASS（退出码均为 0）；单元测试 105/105；绘制耗时 p95 6.35 ms |
| 执行命令 | `verify-m0.ps1`、`verify-m0-interaction.ps1`、`verify-m0-zoom-limits.ps1`、`verify-m1.ps1`、`verify-m1-ui.ps1`、`verify-m2-skia.ps1`、`verify-m2-stress.ps1`、`bench-m2-draw.ps1`、`dotnet test` |

### 回归结果（断言未做任何修改）

| 编号 | 脚本 | 退出码 | 实际结果 |
|---|---|---|---|
| M2-R1 | `verify-m0.ps1` | **0** | 地图边框 X[316..1083] Y[112..880]；竖线 31 条、横线 31 条；pitch 25.53/25.57 px，**与 GDI+ 版完全一致** → 像素级对齐无偏差 |
| M2-R2 | `verify-m0-interaction.ps1` | **0** | 6 项全 PASS：31/31；缩放 25.53→38.87 px；锚点漂移 **0 px**；平移实测 (-1.697,-0.99) m（期望 -1.696,-0.989）；坐标一致；最小化恢复漂移 0 |
| M2-R3 | `verify-m0-zoom-limits.ps1` | **0** | 3 项全 PASS：上限 20、下限 0.1、序关系正确 |
| M2-R4 | `verify-m1.ps1` | **0** | 7 项全 PASS：dY=-25 px、格 (15,15)→(14,15)、朝向 北→东→北。**该结果同时证明 `ControlStyles.Selectable` 补丁生效** |
| M2-R5 | `verify-m1-ui.ps1` | **0** | 6 项全 PASS：加速度 2.0→6.0 m/s²、演示移动、停止后空闲、停止后渲染 36 px |
| M2-R6 | `verify-m2-skia.ps1`（新增） | **0** | 5 项全 PASS：子窗口 11 个、非背景像素 19.31%、深色像素 15630、机身蓝 2522、朝向黄 435 |
| M2-R7 | `dotnet test` | **0** | `Failed: 0, Passed: 105, Skipped: 0, Total: 105` |

### 性能与稳定性（M2.5）

| 编号 | 项目 | 实测 | 判据 | 结果 |
|---|---|---|---|---|
| P1 | 端到端单帧绘制（Skia） | min 2.683 / **p50 3.492** / p95 **6.347** / max 7.525 ms | p95 < 16 ms | **PASS** |
| P2 | 端到端单帧绘制（GDI+ 对照） | min 2.342 / **p50 2.962** / p95 **5.186** / max 7.016 ms | p95 < 16 ms | PASS |
| P3 | 稳定性压力（120 s，10578 次滚轮） | 进程存活、无崩溃 | 无崩溃 | **PASS** |
| P4 | 内存收敛性 | 基线 24.78 MB → 稳态 32.77 MB（连续 47 s 不变）→ 末段 34.3 s 内增长 **0.34 MB** | 末段增长 < 1.0 MB | **PASS** |

> P1 与 P2 的对照结论：Skia 端到端 p95 比 GDI+ 高约 **22%**（6.35 vs 5.19 ms），原因是 `SKControl` 内部走 `LockBits` + `DrawImage` 做一次位图复制。两者都远低于 33.33 ms 帧预算，当前场景不构成瓶颈。

### 本轮修正的三处计划偏差

| 编号 | 计划原文 | 实际 | 影响与处理 |
|---|---|---|---|
| E1 | 「`MainForm.cs` 第 49 行画布字段」 | 实际在**第 38 行** | 按实际行号定位，改 `private readonly GridCanvasControl` → `SkiaCanvasControl` |
| E2 | 「`SKControl` 自带双缓冲即可」 | `SKControl` 构造函数只设 `DoubleBuffered` + `ResizeRedraw`，**不含 `ControlStyles.Selectable`** | **若不补，键盘焦点拿不到，M1 的 W/A/D 全部失效**。已在 `SkiaCanvasControl` 显式补 `SetStyle(ControlStyles.Selectable, true)` + `TabStop = true`，M2-R4 全 PASS 证明有效 |
| E3 | 「`Invalidate()` → `InvalidateSurface()`」 | WinForms 版 `SKControl` **没有** `InvalidateSurface`（反射确认其公开方法为空集，`Invalidate*` 全部继承自 `Control`） | 统一使用继承的 `Invalidate()`，5 处调用全部改为 `Invalidate()` |

### 实施中发现并处理的技术要点

| 编号 | 问题 | 处理 |
|---|---|---|
| F1 | 包只提供 `net10.0-windows10.0.19041` 资产，不写平台版本会回退 net48 并触发 NU1701 | TFM 改为 `net10.0-windows10.0.19041.0`，`dotnet restore` 无 NU1701 |
| F2 | v4 弃用 `SKPath.MoveTo/LineTo/Close`（CS0618） | 改用 `SKPathBuilder` + `Detach()`；箭头路径按朝向预建 4 个缓存在字段里，绘制时用 `Translate`+`Scale` 定位，避免每帧分配 |
| F3 | `SKControl` 不会用 `BackColor` 填充画面 | 在 `OnPaintSurface` 里 `canvas.Clear(new SKColor(248,249,251))` 显式清屏 |
| F4 | `SKPaint.MeasureText` 在 v4 已移除，`DrawText` 签名变更 | 改用 `SKFont` + `font.MeasureText(text, out SKRect)` + `canvas.DrawText(text,x,y,SKTextAlign.Left,font,paint)` |
| F5 | `PrintWindow` 对 `SKControl` 抓不到内容 | M2 新增脚本统一用 `CopyFromScreen`；既有脚本经实测仍可用 |

### 保留项说明

`GridRenderer.cs`、`RobotRenderer.cs`、`GridCanvasControl.cs` **均未删除**，按计划保留到 M2 全量验收通过且用户确认后再清理。当前 `MainForm` 已切到 `SkiaCanvasControl`，GDI+ 三件套不再被引用，仅作迁移对照。

---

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
| `ConfigureMotion` 会丢弃正在执行的路线 | **真实产品 缺陷**。原实现通过重建 `Robot` 实例改参数，路线队列随旧实例丢失（`docs/05-progress/DEVELOPMENT_PROGRESS.md` 曾把它列为已知风险） | 运动中调参会导致机器人停在半路 | 改为 `Robot.ConfigureMotion` 原地改值；同时把当前速度收敛到新上限，避免调低上限后先超速 再回落 |
| UIA 无法设置 TrackBar 值 | WinForms `TrackBar` 不暴露 `RangeValuePattern` | 仅影响测试手段 | 改为 `SetFocus` 后投递 `WM_KEYDOWN(→)`，即 TrackBar 原生键盘路径 |

### 未通过的验收项

无。

### 遗留风险 / 待观察

- **仿真与 UI 同线程**：仍由 WinForms `Timer` 直接调用 `engine.StepMany`。设计方案 3.4 节建议仿真独立线程；M1 单机器人可接受，M4 多机器人前必须拆分。
- 滑杆范围是 UI 侧的显示约定（速度 0.2~5.0 m/s、加速度 0.2~10.0 m/s²），引擎不限制该范围，仅校验正数。设计方案未规定上限，属于工程取值。
- 加速度默认值仍为待确认项（设计方案附录 A P0），当前 2.0 m/s² 是显式声明的可调参数初值。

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

- **仿真与 UI 同线程**：当前用 WinForms `Timer` 直接调用 `engine.StepMany`。设计方案 3.4 节建议仿真独立线程 + 线程安全命令队列；M1 单机器人可接受，M4 多机器人前必须拆分。
- **UI 未暴露可调参数**：引擎已支持 `ConfigureMotion`（命令级可调）与 `FollowRoute`（自动演示），但界面还没有滑杆和入口按钮。课题 2 的"速度/加速度可调"目前需改代码才能调，**验收时应向导师说明这一点**。
- 加速度默认值仍为待确认项（设计方案附录 A P0）。当前 `MainForm.AccelerationMps2 = 2.0` 是显式声明的可调参数取值，未被包装成"权威默认值"。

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

证据截图：`docs/07-assets/m0_verify.png`（基线）、`docs/07-assets/m0-shots/`（baseline / zoom / pan / pre_minimize / restore）。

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
