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

## 测试批次 #59 — EXP-0009 全内置场地扩展

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Release Core |
| 测试目标 | 将 EXP-0009 敏感性从 sorting-center/gateway 扩展到全部 4 个内置场地 |
| 结论 | **96 对通过；冲突 0、预约失配 0；改善 54 / 回退 9 / 持平 33；ADR-0008 保持 Proposed** |

| 指标 | 结果 |
|---|---|
| 场地 | sorting-center、gateway、rack-aisle、loop |
| 车数 | 2、5、8、20 |
| 任务流 | light、dense |
| 固定种子 | 20261201、20261202、20261203 |
| 平均等待变化 | −5449.938 车·tick |
| 平均 P95 | 162.604 s → 158.298 s |
| 同格冲突 / 预约失配 | 0 / 0 |

新增反例：

- loop / 20 车 / light / seed 20261202：4 → 3。
- rack-aisle / 5 车 / dense / seed 20261201：6 → 5。
- rack-aisle / 5 车 / light / seed 20261201：6 → 5。

原有 6 个反例保留。交通感知在多场地总体降低等待，但仍不能保证完成数提升，因此 ADR-0008 不升级。

## 测试批次 #58 — WES 页面化人工联调

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Debug WinForms、本机回环 |
| 入口 | 第五个主导航页 `WES`；也可用 `--view wes --wes-loopback 5199 --wes-tcp-events 5200 --wes-udp-observations 5201` |
| 结论 | **新增 WES 交互页；页面自检 12/12；窗口脚本 14/14；Core Debug/Release 698/698；ADR-0010 保持 Proposed** |

### 页面能力

| 能力 | 实际行为 |
|---|---|
| 状态 | 显示运行/停止、HTTP/TCP 地址、UDP 发布目标与累计发包数 |
| 端点配置 | 页面可设置 HTTP、TCP、UDP 三个回环端口 |
| 生命周期 | 页面按钮可启动和停止 WES DevelopmentLoopback |
| 手工任务 | 可编辑外部任务编号、上料站、格口和优先级，并创建、查询、取消任务 |
| 端到端自检 | 实际走 HTTP 创建/重放/查询/取消/机器人/指标，TCP 事件查询，UDP 临时监听 |
| 边界声明 | 页面明确列出未实现 TLS/OIDC/mTLS、gRPC、共享网络匿名写和生产持久介质 |

### 实际验证

| 检查项 | 结果 |
|---|---|
| `verify-wes-ui.ps1` | 14/14 通过 |
| 手工作业编号/站点/优先级 | 可编辑 |
| 手工创建 → 查询 → 取消 | `T0001 Created` → `Cancelled` |
| 页面自检 | 12/12 通过 |
| DevelopmentLoopback 能力 | 通过 |
| 任务创建与幂等重放 | 同一 RCS 任务 |
| 任务查询与取消 | `Created` → `Cancelled` |
| 机器人快照 | 收到数组 |
| 指标快照 | `rcs-metrics-v1` |
| TCP 可靠事件 | status=`OK`，事件数 2 |
| TCP 事件内容 | 页面按 sequence 展示事件类型、外部任务和载荷 |
| UDP 观测 | 临时监听收到 `R01` 的 `robotObservation` |
| 坏协议版本 | HTTP 426 + `PROTOCOL_VERSION_UNSUPPORTED` |
| 坏 schema 版本 | HTTP 415 + `SCHEMA_VERSION_UNSUPPORTED` |
| 相同幂等键不同载荷 | HTTP 409 + `DUPLICATE_REQUEST_CONFLICT` |
| 停止后端口回收 | 页面恢复“未运行”，进程存活 |
| CUA 人工操作 | 页面启动、手工创建/查询/取消、12/12 自检、停止均实际执行 |

### 证据边界

- 页面用于本机开发联调，不是生产 WES 管理后台。
- 手工操作会按用户输入创建/取消外部任务；自动自检会额外创建并取消一个临时外部任务，不修改已有业务任务。
- UDP 抽查使用独立临时回环端口，避免与外部监听者抢占配置端口。
- 认证、共享网络、生产介质和 gRPC 仍未完成，ADR-0010 仍为 Proposed。

## 测试批次 #57 — SIM 预约所有权不变量

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Debug/Release Core |
| 测试目标 | 把“机器人实际所在格必须由自己持有”从实验探针提升为生产 SIM 只读不变量，并验证宿主故障收敛 |
| 结论 | **监督器专项 12/12；Core Debug/Release 698/698；新增 `INV-SIM-CURRENT-CELL-RESERVED`；ADR-0006 保持 Provisional** |

### 实现与判据

| 检查项 | 判据 | 结果 |
|---|---|---|
| 当前格不在自持集合 | `InvariantSupervisorTests.RobotOutsideItsReservedCells_IsReported` | 返回 `INV-SIM-CURRENT-CELL-RESERVED`，消息包含实际格与持有格 |
| 宿主收敛 | 测试反射把 R01 推算位姿移到未预约格 | 宿主进入 `Faulted`，保留该 violation，停止继续推进 |
| 同格冲突优先级 | 两车同格时仍首先产生 `INV-S8` | 既有宿主判据保持通过 |
| 局部失败 | `DeadlockRecoveryFailed` 单车不升级 | 既有判据保持通过 |
| 完整回归 | Core Debug/Release | 698/698 |

### 边界

- 监督器只检查快照中的 `AgvSnapshot.Cell` 是否包含在自身 `ReservedPath` 中，不读取或修改 Fleet 内部预约表。
- 该检查在拍末执行，能阻止错误状态继续发布，但不能替代执行前的交通仲裁。
- 测试通过反射构造越界推算位姿，生产源码没有绕过预约的入口。
- 未升级 ADR-0006；生产级故障策略和其余 SIM 实验仍需评审。

## 测试批次 #56 — EXP-0009 多种子扩展与目标切换并发修复

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Release Core；固定步长 0.05 s |
| 测试目标 | 为 EXP-0009 增加 3 个固定任务种子、P95、规划耗时与位置/预约不变量，并修复首次运行暴露的同格冲突 |
| 结论 | **48 对种子对照通过；同格冲突和所在格未自持均为 0；完成数改善 25 / 回退 6 / 持平 17；ADR-0008 保持 Proposed** |

### 失败证据与根因

首次扩展运行在 `gateway / 20 车 / dense / seed=20261202 / trafficAware=false` 出现 104 次同格冲突，测试按原判据失败。首次预约失配出现在 tick 3096：

```text
R19 cell=(2,13), held=(2,14), state=Executing, goal=(2,14)
```

随后 R19 在 tick 3170 进入 R13 已持有的 `(2,3)`。根因是 `SetGoal` 在自动位移执行中清空路径、释放预约并仅重占当前格，却没有停止旧自动位移。旧指令继续运行，导致实际位置与预约脱节。

### 修复与回归判据

| 检查项 | 判据 | 结果 |
|---|---|---|
| 目标切换前停车 | `SetGoal_WhileExecuting_OverwritesPreviousGoal` 先确认速度 > 0.5 m/s，再切换目标 | 改目标后速度归零 |
| 当前格所有权 | 改目标后及后续每一步，机器人在交通表中的当前格 owner 必须是自己 | 通过 |
| 多种子冲突 | 48 对 baseline/aware 的同格冲突必须为 0 | 通过 |
| 预约失配 | 每 tick 检查实际所在格必须由自己持有 | 0 次 |
| 完整回归 | Core Debug/Release | 696/696 |

### 多种子结果

| 指标 | 结果 |
|---|---|
| 完成数比较 | 改善 25、回退 6、持平 17 |
| 平均等待 | traffic-aware 比 baseline 少 5065.167 车·tick |
| 平均 P95 完成时长 | 165.377 s → 153.476 s |
| 规划耗时 | traffic-aware 在所有分组增加；具体数值依赖机器 |
| 冲突 / 预约失配 | 0 / 0 |

### 边界

- 只覆盖 sorting-center/gateway、2/5/8/20 车、light/dense、4000 tick 和 3 个固定种子。
- 6 个完成数回退反例保留在 EXP-0009，不因平均指标改善而删除。
- 目标切换修复改变自动段中途改目标语义：先停车、再清路径与预约、从实际位置重规划；不再继续旧段。
- ADR-0008 仍为 Proposed；本批次不构成算法最终选型。

## 测试批次 #55 — 自由朝向连续转向与不吸附窗口判据

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Debug WinForms、`tools/verify-manual-rotation.ps1` |
| 测试目标 | 在保留格网模式转向基线的前提下，验证自由朝向持续转向、松开停在实际角度且不吸附 15° 网格 |
| 结论 | **窗口判据 5/5；Core 696/696 保持通过；未修改 ADR** |

### 实际执行

| 检查项 | 实际结果 | 结论 |
|---|---|---|
| 开始仿真 | 状态栏进入“运行中” | 通过 |
| 格网模式连续转向 | 按住 D 约 0.52 s，朝向变化约 45° | 通过 |
| 切换自由朝向 | UIA 点击 `操控：格网朝向`，按钮变为 `操控：自由朝向` | 通过 |
| 自由模式实际角度 | 按住 D 约 0.26 s，角度变化位于 18–30°，最终角度偏离最近 15° 网格至少 2° | 通过 |
| 进程存活 | 两段转向后 WinForms 进程仍存活 | 通过 |

### 判据说明与边界

- 自由模式按约 90°/s 短按，期望转角约 23°；若错误执行格网吸附，最终角度会落到 15° 整角，本判据失败。
- 该判据验证长按连续旋转和松键保留真实角度，不验证旋转中位姿平滑的像素表现。
- 窗口输入通过真实 Canvas 消息链投递；Core 仍负责实际旋转模型。
- 未升级任何 ADR；ADR-0009 保持 Accepted，本批次不涉及身份与位姿所有权变更。

## 测试批次 #54 — 人工直连鼠标组合、取消与失焦窗口闭环

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Debug WinForms、`tools/verify-manual-direct-cancel-focus.ps1` |
| 测试目标 | 证明真实 Canvas 输入链“空格按下→左键点击→空格抬起”可进入人工直连，并独立验证 Esc、右键和失焦 |
| 结论 | **窗口判据 5/5；Core 696/696 保持通过；ADR 状态无变化** |

### 实际执行

| 检查项 | 方法与结果 | 结论 |
|---|---|---|
| 切换人工直连模式 | 通过 UIA 找到 `目的地：路径导航` 并点击，确认按钮变为 `目的地：人工直连` | 通过 |
| 空格+左键直连 | 向真实 Canvas 投递 `WM_KEYDOWN(Space)`、鼠标移动、`WM_LBUTTONDOWN/UP`、`WM_KEYUP(Space)`；目标 `(0,0)` | 通过 |
| 直连目标可靠性 | Core `DefaultDemoStart_HasReachableStraightManualTarget` 在默认场地和 4 车初态证明 `(0,0)` 对 R01 存在可达直线 | 通过 |
| Esc 取消 | 直连启动后投递 Esc，状态栏退出“人工直连” | 通过 |
| 右键取消 | 再次启动直连后投递右键，状态栏退出“人工直连” | 通过 |
| 失焦释放 | 按住 W 后把焦点移到“暂停仿真”，速度从大于 0.1 m/s 降到小于 0.05 m/s | 通过 |
| 进程存活 | 全部交互后 WinForms 进程仍存活 | 通过 |

### 修正记录

1. 首次复跑点击画布几何中心，目标格不保证可直连；改为 Core 已证明可达的 `(0,0)`。
2. 取消判据原先查找自绘事件流文本，UIA 无法稳定获得；改为观察状态栏是否退出“人工直连”。更远目标 `(0,28)` 被运行态拒绝，也证明不能只按坐标百分比猜测目标。

### 证据边界

- 该脚本向真实 WinForms Canvas 消息链投递输入，不调用 Debug 专用直连入口，因此覆盖了此前缺失的鼠标组合跨层路径。
- `PostMessage` 不是 CI 中可移植的 WinForms 测试设施；坐标计算绑定默认 30×30、单格 0.55 m 的分拣中心。
- 本批次只证明默认场地 `(0,0)` 目标与当前窗口尺寸，不代表任意地图、任意遮挡场景或所有 DPI 均自动覆盖。
- 未修改产品源码；未升级任何 Proposed/Provisional ADR。

## 测试批次 #53 — WES HTTP/TCP/UDP 进程级联合启动

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Debug WinForms、本机回环；Core Debug/Release |
| 启动参数 | `--wes-loopback 5199 --wes-tcp-events 5200 --wes-udp-observations 5201` |
| 结论 | **构建 0 警告 0 错误；Core 696/696；发布器专项 8/8；进程 smoke 11/11；ADR-0010 保持 Proposed** |

### 实际验证

| 检查项 | 结果 |
|---|---|
| DevelopmentLoopback profile | 可见 |
| HTTP 任务创建/重放/查询/取消 | 通过 |
| 机器人快照、`rcs-metrics-v1` | 通过 |
| TCP cursor 补发事件 | 收到创建/取消事件，status=OK |
| UDP 外部监听 | 收到 `messageType=robotObservation`，含机器人位姿、状态、仿真时间和序号 |
| UDP 控制回灌 | 外部监听向发布器来源端口回送伪造 `createTask` 与 `cancelTask`；新任务 404、既有任务未改变，观测流继续 |
| 进程存活 | 通过 |

### 自动化判据

| 判据 | 结果 |
|---|---|
| `WesObservationTransportTests` | 8/8 通过 |
| `UdpPublisher_IgnoresInboundCommandsAndContinuesPublishing` | 通过：应用零命令、任务数不变、后续帧仍为 `robotObservation` |
| Core Debug 全量 | 696/696 通过 |
| Core Release 全量 | 696/696 通过 |
| Release 解决方案构建 | 0 警告、0 错误 |

### 边界

- UDP 方向固定为 RCS→WES 观测发布；发布器只读取不可变应用快照，不持有任务应用端口，也不定义入站控制协议。
- 本次负向实验证明伪造 UDP 控制报文不能创建或改变任务；未进行共享网络下的丢包、乱序、重复和吞吐压力实验。
- TCP 未启用 TLS；HTTP/TCP/UDP 均只在 DevelopmentLoopback 使用。
- gRPC、OIDC/mTLS、生产存储和保留策略仍未实现。
- ADR-0010 保持 Proposed。

## 测试批次 #52 — EXEC 双实现动作一致性

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 执行 ADR-0005 T8 的可实施部分：比较完整指令构建器与生产段级执行器 |
| 结论 | **Core 694/694；3 条固定路线的动作顺序与最终位姿一致；ADR-0005 保持 Provisional** |

### 方法

- 参考实现：`RouteCommandBuilder.Build`，逐格生成 Turn/Move。
- 生产实现：`DefaultPathExecutionPlanner.PlanSegment + PlanNextCommand`。
- 比较方式：连续同类 Move 合并为一段，比较动作类型顺序；同时比较最终 X/Y/θ。
- 路线：东后南折线、初始朝北、向西掉头。

### 结果

| 场景 | 动作顺序 | 最终位姿 |
|---|---|---|
| east-then-south | Move → Turn → Move | 一致 |
| initial-heading-north | Turn → Move | 一致 |
| west-turn | Turn → Move | 一致 |

### 边界

- 未覆盖失败路径、动态交通占用、不同段长、取消和多机等待。
- 该实验只覆盖 T8 的有限前置判据，不足以升级 ADR-0005。
- 完整路径移交仍未接入；当前 TASK→EXEC 仍是阶段目标移交。

## 测试批次 #51 — EXP-0009 车数与任务流敏感性

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Release、确定性固定输入 |
| 测试目标 | 将交通感知首次规划扩展至 2/5/8/20 车和 light/dense 两种任务流 |
| 结论 | **Core 691/691；16 对对照完成；完成数改善 6、回退 3、持平 7；ADR-0008 保持 Proposed** |

### 方法

- 场地：`sorting-center`、`gateway`。
- 车数：2、5、8、20。
- 任务流：`light=min(8, 车数×2)`，`dense=max(8, 车数×2)`。
- tick 上限：4000，步长 0.05 s。
- 每次只切换 `TrafficAwarePlanning`。
- 1 个新 Fact，展开 32 次策略运行；全部同格冲突为 0。

### 代表性结果

| 场景 | baseline 完成 | aware 完成 | baseline 等待 | aware 等待 |
|---|---:|---:|---:|---:|
| sorting-center 20 车 dense/40 单 | 9 | **13** | 53896 | **37677** |
| sorting-center 20 车 light/8 单 | **6** | 4 | 17539 | 15396 |
| gateway 2 车 dense/8 单 | **6** | 4 | 215 | 503 |
| gateway 8 车 dense/16 单 | 8 | **12** | 16639 | **5329** |

交通感知有时显著降低等待、提高完成数，有时增加里程或降低完成数。该 trade-off 已写入 EXP-0009。

### ADR 判定

新增车数敏感性仍不足以支持 ADR-0008 升级，且提供两个明确完成数回退反例。仍缺多随机种子、P95、不同地图结构和更长收敛窗口。

## 测试批次 #50 — 人工直连应用内窗口入口

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、Debug WinForms |
| 测试入口 | `--test-manual-direct-cell 0,0` |
| 结论 | **Core 690/690；应用内直连窗口 3/3；鼠标组合输入仍单独未验证** |

### 实际验证

| 检查项 | 实际结果 | 结论 |
|---|---|---|
| 默认场地安全目标 | Core 扫描得到 `(0,0)`，`StartManualDirectMove` 接受 | 通过 |
| 应用内入口 | `MainForm.RunManualDirectSmokeAsync → HandleCellClickedCoreAsync → SortingScenarioHost → Fleet` | 通过 |
| ManualDirect 状态 | 状态栏出现“人工直连” | 通过 |
| Esc 收尾 | 状态退出 ManualDirect，仿真继续运行 | 通过 |
| 进程存活 | 是 | 通过 |

### 证据边界

- 该入口绕过 Canvas 的“空格+左键”组合注入，直接调用真实 MainForm 应用分支。
- 路径导航窗口脚本已独立证明 Canvas 的“空格+左键”会触发 `CellClicked`；Core 已证明模式映射。
- 因而 MainForm→宿主→Fleet 的直连接线已验证，但鼠标组合的最终跨层自动化仍为未验证项。
- Debug 专用参数不进入 Release 行为。

## 测试批次 #49 — WES TCP 显式 ACK 窗口

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、回环 TCP、Debug |
| 测试目标 | 为可靠事件长连接增加显式 ACK 与每连接未确认窗口 |
| 结论 | **Core 689/689；TCP 传输专项 6/6；ACK 窗口和慢订阅者隔离通过** |

### 实际验证

| 检查项 | 实际结果 | 结论 |
|---|---|---|
| 初始补发窗口 | `maxUnacknowledgedEvents=2` 时只发送 sequence 1、2 | 通过 |
| ACK 推进 | ACK=2 后发送 sequence 3、4 | 通过 |
| 窗口阻塞 | ACK 未到 4 前不发送 sequence 5 | 通过 |
| 再次 ACK | ACK=4 后收到 sequence 5 | 通过 |
| 慢订阅者 | 停止读取后继续写 journal，SIM tick 不受影响 | 通过 |
| 连接断开 | ACK 读取 EOF 只取消该连接任务 | 通过 |

### 边界

- ACK 只在回环 TCP 实现，未接入认证、TLS 或生产网络。
- gRPC Watch 和集群级游标恢复未实现。
- 未进行生产多客户端容量和网络抖动实验。
- ADR-0010 保持 Proposed。

## 测试批次 #48 — TASK→EXEC 阶段目标移交与人工取消补验

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug；CUA UI 自动化 |
| 测试目标 | 建立 TASK→EXEC 可注入不可变阶段目标移交，并补验 Esc/右键窗口事件 |
| 结论 | **Core 688/688；移交专项 3/3；Esc/右键事件流可见；人工直连实际点击仍未验证** |

### TASK→EXEC 阶段目标移交

| 检查项 | 实际结果 | 结论 |
|---|---|---|
| 去上料站 | 收到 TaskId、R01、P1 格、`ToPickup` | 通过 |
| 取消驻车 | 收到 `Park`，目标为当前格 | 通过 |
| 行为等价 | 默认 Fleet 与记录型转发端口运行 300 tick 后 Cell/State/Goal/RemainingPath 一致 | 通过 |

新增文件：`Dispatch/TaskExecutionHandoff.cs`、`TaskExecutionHandoffTests.cs`。

该批次只完成“阶段目标意图移交”；整条既定路径仍由 Fleet 在交通上下文中规划，ADR-0005 仍为 Provisional。

### 窗口补验

- CUA 实际右键地图后，运行记录显示“已取消全部目的地（右键）”。
- CUA 实际按 Esc 后，运行记录显示“已取消全部目的地（Esc）”。
- 失焦释放此前已由 `verify-manual-direct-cancel-focus.ps1` 的失焦段验证为通过。
- 人工直连点击仍未产生 `ManualDirect` 状态；脚本修正次数已用尽，不能写成通过。

## 测试批次 #47 — 人工直连、取消与失焦窗口尝试（未通过）

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试脚本 | `tools/verify-manual-direct-cancel-focus.ps1` |
| 脚本纪律 | 连续修正并运行 2 次后停止 |
| 结论 | **代码已实现并接线；最终窗口场景未验证** |

### 尝试记录

| 次数 | 现象 | 性质 |
|---:|---|---|
| 1 | 目的地按钮切换后，检查只扫描 Text 元素，未看到 Button 的可访问名称 | 脚本判据实现错误 |
| 2 | 修正按钮探测后，`GetSpeed` helper 使用非法 PowerShell `return if` 语法 | 脚本语法错误 |

第二次失败后按项目窗口自动化纪律停止试跑。随后只修正了脚本语法，未再次运行，因此不得把人工直连点击、Esc/右键或真实窗口失焦写成通过。

Core 层已有以下独立判据：路径/直连命令形成、任务占用拒绝、Esc/右键来源、失焦 `ReleaseAll`、命令适配 4 Fact、输入状态 4 Fact。窗口层仍记为未验证。

## 测试批次 #46 — WES TCP 长连接、游标恢复与慢订阅者隔离

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、回环 TCP、Debug |
| 测试目标 | 补齐 TCP `Follow=true` 推送、cursor 恢复和慢订阅者隔离 |
| 结论 | **构建 0 警告 0 错误；Core 685/685；WES transport 5/5** |

### 实际验证

| 检查项 | 实际结果 | 结论 |
|---|---|---|
| 首次补发 | cursor=0 返回已有 sequence 1、2 | 通过 |
| 长连接推送 | 连接建立后追加 C，收到 `Event` frame sequence=3 | 通过 |
| 游标过期 | 容量 2、写入 4 后读取 cursor=1 | `EVENT_CURSOR_EXPIRED` |
| 慢 TCP 订阅者 | 客户端停止读取，写入 128×8 KiB 事件 | journal append <2 s；SIM tick 继续 |
| 既有单次 TCP 拉取 | 回归 | 通过 |

### 边界

- 当前“确认”是客户端重连时提交最后 cursor，没有独立 ACK 控制帧。
- 无 TLS、身份认证、多客户端容量配额和生产网络压力数据。
- ADR-0010 保持 Proposed。

## 测试批次 #45 — 路径规划与死锁恢复有限实验

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Release |
| 测试目标 | 执行 EXP-0002/0003 固定路径对比与规模密度敏感性，以及 EXP-0006 当前可复现的非环阻塞恢复失败探针 |
| 结论 | **Core 683/683；三个有限实验完成；ADR-0002/0003/0004 均不升级** |

### 结果摘要

| 实验 | 关键结果 | 证据边界 |
|---|---|---|
| EXP-0002 | 3 张固定图 A*/Dijkstra 代价一致；A* 展开 1300/702/753，Dijkstra 3412/3182/2210 | 100 次 Release；无内存/P95 |
| EXP-0003 | 10/20/30 × 0/0.15/0.30 散点；成功场景代价一致；20/30 的 0.30 密度固定种子不可达 | 单种子、单一障碍分布 |
| EXP-0006 | 静止阻塞在 1201 tick / 60.05 仿真秒收敛为局部失败，仅保留脚下 1 格 | 非环阻塞，不等同完整死锁专项 |

### 验证与边界

- Release 路径探针通过；所有成功路径通过四邻接、端点和障碍检查。
- EXP-0006 首版误用 500 tick 窗口，低于默认 1200 tick 阈值；修正为声明阈值后通过。该失败作为测试方法错误保留记录，不归因于产品缺陷。
- ADR-0002 仍为 Proposed；ADR-0003/0004 仍为 Provisional。缺少多随机种子、障碍形态、P95/内存、多车策略对比和阈值扫描。

## 测试批次 #44 — 真实 WinForms UI 阻塞下宿主推进

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug WinForms |
| 测试目标 | 在真实窗口 UI 线程被同步阻塞时验证后台 SIM 宿主继续推进 |
| 结论 | **窗口脚本 3/3 通过；Debug 注入阻塞 1100 ms，宿主继续推进；Release 不启用测试钩子** |

### 方法与结果

`--test-ui-block-on-start-ms 1100` 只在 Debug 模式下让“开始仿真”按钮处理线程执行 `Thread.Sleep(1100)`；外部脚本用 `BM_CLICK` 投递开始命令，等待 1.7 s 后通过 UI Automation 读取状态栏。

| 检查项 | 实际结果 | 结论 |
|---|---|---|
| Windows 仿真秒数可读取 | 状态栏可解析 | 通过 |
| UI 阻塞期间宿主继续推进 | 仿真时间 ≥ 0.8 s | 通过 |
| UI 阻塞后进程仍存活 | 是 | 通过 |

### 说明

- 本判据能区分“推进仍由 UI 线程执行”的错误结构：后者在 1.1 s 阻塞期间无法产生仿真时间。
- 注入入口为 Debug 条件编译，Release 构建不包含 `Thread.Sleep` 验证逻辑。
- 本实验只验证 UI 消息处理与仿真推进解耦，不验证 20 车长期性能或窗口渲染耗时。

## 测试批次 #43 — STAT 分时产能桶迁移

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 把 UI 本地 30 s 完成数聚合迁入版本化 STAT 快照，移除 VIEW 的业务指标聚合职责 |
| 结论 | **构建 0 警告 0 错误；Core 681/681；STAT 窗口 8/8** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 681/681，失败 0，跳过 0 | 通过 |
| 分时桶去重 | `ThroughputBuckets_AreDeduplicatedAndUseSimulationTime` | 重复 T1 只计一次；30–60 s 桶为 2 单 | 通过 |
| 分时桶顺序 | 同上 | 返回 `[0,30)`、`[30,60)`、`[60,90)` 时间顺序 | 通过 |
| 场景快照接线 | `SortingRuntimeSnapshot.Capture` | 从已完成任务事实生成 buckets，随 `MetricsSnapshot` 整体发布 | 通过（编译与全量回归） |
| VIEW 迁出 | `MainForm.RefreshThroughputChart` | 只遍历 `snapshot.Metrics.ThroughputBuckets`，不再持有 bucket counts/去重集合 | 通过（静态核对） |
| 窗口入口 | `verify-stat-experiment-export.ps1` | 统计页与导出入口 8/8 | 通过 |

### 边界

- 30 s/12 桶是当前暂定口径；Q14 尚未确定最终窗口和采样频率。
- 本批次只迁移完成数分时桶；普通平均等待等尚未建立分时窗口。
- 没有修改调度、交通或仿真推进逻辑。

## 测试批次 #42 — WES DevelopmentLoopback 端到端链路

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug；本机回环 HTTP |
| 测试目标 | 在无第三方依赖条件下实现准入、版本、幂等、outbox、背压、错误、查询和本地 WES 端到端链路 |
| 结论 | **构建 0 警告 0 错误；Core 680/680；WES 专项 27/27；生产进程 smoke 8/8；ADR-0010 保持 Proposed** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 680/680，失败 0，跳过 0 | 通过 |
| WES 专项 | 准入、可靠性、HTTP、UDP/transport 测试组 | 27/27 | 通过 |
| HTTP 创建/查询 | `POST /api/v1/tasks` → `GET /api/v1/tasks/{externalTaskId}` | 201 + `RCS-0001`；任务查询返回同一 RCS 任务 | 通过 |
| 相同请求重放 | 相同 requestId + Idempotency-Key + 载荷 | 返回原 RCS 任务，不重复创建 | 通过 |
| 相同键不同载荷 | 修改卸货站后重放 | 409 `DUPLICATE_REQUEST_CONFLICT` | 通过 |
| 取消 | `DELETE /api/v1/tasks/{externalTaskId}` | 200，实际 `SortingTask` 进入 Cancelled | 通过 |
| 机器人查询 | `GET /api/v1/robots` | 返回不可变机器人视图 | 通过 |
| 指标查询 | `GET /api/v1/metrics/summary` | 返回 `rcs-metrics-v1` | 通过 |
| 版本策略 | protocol 2.0 / schema 2 / 缺失版本 | 426 / 415 / 400 `VERSION_NEGOTIATION_REQUIRED` | 通过 |
| Idempotency-Key 绑定 | header 与 DTO requestId 不同 | 400 INVALID_REQUEST，不产生任务 | 通过 |
| 文件 outbox 恢复 | claim 持久化后重开 store | 新进程实例恢复待处理命令并完成，重放不重复任务 | 通过 |
| 队列饱和 | outbox 容量 1 后再请求 | `QUEUE_CAPACITY_EXCEEDED`，瞬时拒绝不写幂等终态；容量释放后可重试 | 通过 |
| 慢 WES 请求 | 应用处理延迟 350 ms，同时运行 SIM | HTTP 等应用，SIM tick 继续增长 | 通过 |
| 客户端断开 | HttpClient 50 ms 超时 | 后台持久命令继续；稍后相同请求重放成功且只有一个任务 | 通过 |
| 事件游标 | 容量 3 的日志写入 5 条后读取旧游标 | `CursorExpired`，不静默返回缺失序号 | 通过 |
| TCP 可靠事件 | 回环 TCP 发送 cursor=1，读取日志 | 返回 sequence 2/3，顺序与 payload 正确 | 通过 |
| TCP 游标过期 | 容量 2、写入 4 后读取 cursor=1 | `CursorExpired` + `EVENT_CURSOR_EXPIRED` | 通过 |
| UDP 控制拒绝 | 发送 `messageType=createTask` 报文 | 解码拒绝，应用无任务、无命令 | 通过 |
| UDP socket 观测 | 回环服务接收合法观测和控制报文 | 合法观测更新 latest；控制报文只增加拒绝计数 | 通过 |
| 非回环绑定 | `http://0.0.0.0:...` | 构造/启动前抛参数错误 | 通过 |
| 进程 smoke | `RobotSim.WinForms.exe --wes-loopback 5199` | capabilities、创建、重放、查询、取消、机器人、指标、进程存活 8/8 | 通过 |

### 反向实验

| 保护 | 临时修改 | 结果 |
|---|---|---|
| Outbox 容量上限 | 删除容量检查 | `QueueCapacityRejection_IsRetryable...` FAIL；恢复后通过 |
| UDP 只读通道 | 允许非 `robotObservation` 类型 | `UdpCommandMessage...` FAIL；恢复后通过 |

### 真实完成度

- **已实现并接线**：DevelopmentLoopback HTTP、HTTP 任务创建/取消/查询、机器人/指标查询、文件/内存幂等、事务边界内的 outbox 写入、outbox 重启恢复、稳定错误包络、有界 outbox 和事件历史、UDP 观测值解码器、生产 WinForms 场景适配。
- **已实现但未生产接线**：回环 TCP 一连接一请求的可靠事件拉取；回环 UDP 观测 socket。长连接订阅、确认、重连队列尚未实现。
- **未实现**：TLS/OIDC/mTLS、共享网络认证、TCP 长连接可靠事件推送、gRPC、生产持久数据库选择、限速策略、事件保留期。
- **边界**：`priority` 当前只进入 WES DTO，不驱动现有调度优先级；`deadline` 只做准入过期检查，不建立任务超时；RCS 任务仓库本身不持久化。
- ADR-0010 仍为 **Proposed**，不得写“生产 WES 已完整接入”。

## 测试批次 #41 — ADPT 仿真设备端口与故障隔离

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 用最小设备端口隔离 `RobotCommand` 与机器人值快照，验证仿真适配器接线和故障不阻塞 SIM |
| 结论 | **构建 0 警告 0 错误；Core 659/659；设备端口及四种失败状态通过；现有运动行为回归通过** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 659/659，失败 0，跳过 0 | 通过 |
| 仿真适配器投递 | `SimulationAdapter_SubmitsCommandAndReturnsValueSnapshot` | Move 被接收，推进后速度/空闲/位姿快照正确 | 通过 |
| 空命令拒绝 | `SimulationAdapter_RejectsNullWithoutThrowing` | 返回 Rejected 和原因，不抛异常 | 通过 |
| Fleet 接线 | `Fleet_UsesInjectedDeviceAdapterForRobotCommands` | `SetGoal` 后续命令实际进入注入端口 | 通过 |
| 设备拒绝隔离 | FixedResultDevicePort: Rejected | 宿主继续 tick，不进入 Faulted | 通过 |
| 设备超时隔离 | FixedResultDevicePort: TimedOut | 宿主继续 tick，不进入 Faulted | 通过 |
| 设备断连隔离 | FixedResultDevicePort: Disconnected | 宿主继续 tick，不进入 Faulted | 通过 |
| 设备无响应隔离 | FixedResultDevicePort: Unresponsive | 宿主继续 tick，不进入 Faulted | 通过 |
| 运动行为保持不变 | 全量既有运动、交通、死锁与 E2E 判据 | 全部继续通过 | 通过 |

### 状态与边界

- 已实现并接线：`IRobotDevicePort`、`SimulationDeviceAdapter`、Fleet 可注入端口工厂、设备状态值快照。
- 未实现：串口/TCP/UDP/OPC 等真实设备通道、重连、心跳、真实超时网络 I/O、厂商协议。
- 四种失败状态由测试适配器即时返回，证明 SIM 不把局部设备失败升级为全局故障；不代表真实阻塞 I/O 已被线程化隔离。
- 本次不把仿真适配器描述为“支持真机”。

## 测试批次 #40 — STAT 统一指标注册表与版本化快照

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 把分散的任务、Fleet、TRAF、PLAN 指标统一为可追溯快照，并让 VIEW/导出消费该快照 |
| 结论 | **构建 0 警告 0 错误；Core 652/652；STAT 窗口 8/8；缺失周期零值保护反向实验有效** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 652/652，失败 0，跳过 0 | 通过 |
| 指标定义完整性 | `MetricsRegistryTests.Definitions_HaveUniqueIdsAndCompleteMetadata` | 13 个 ID 唯一，均为 `STAT-*`、有单位且成熟度为 Implemented | 通过 |
| 事实映射 | `Snapshot_MapsTaskAndFleetFactsWithSampleMetadata` | 任务计数、吞吐、周期、里程、规划耗时与样本数一致 | 通过 |
| 缺失周期 | `MissingCycleAverage_RemainsNullWithZeroSamples` | 平均值 null，样本数 0 | 通过 |
| 集合不可变 | `Snapshot_ExposesReadOnlyIndependentCollection` | 外部写集合抛 `NotSupportedException` | 通过 |
| 场景快照接线 | `SortingRuntimeSnapshotTests.Capture_ContainsFleetTasksMetricsAndVersion` | Metrics sequence/tick/仿真时间与场景快照一致 | 通过 |
| 实验导出 | `Serialize_ContainsTraceableConfigurationAndSamplePoint` | JSON 含 `rcs-metrics-v1` 与指标 ID | 通过 |
| 窗口接线 | `verify-stat-experiment-export.ps1` | 统计页导出入口与元数据对话框 8/8 | 通过 |
| 反向实验 | 临时把缺失平均周期改为 0 | 判据 FAIL；恢复后通过 | 判据有效 |

### 状态与边界

- 已实现并接线：`MetricRegistry`、不可变 `MetricsSnapshot`、`SortingRuntimeSnapshot.Metrics`、统计页主要 KPI、实验 JSON。
- 指标仍来自两个采集器：`ThroughputMetrics` 与 `FleetRuntimeMetrics`；统一的是对外投影和定义，不是采集实现。
- UI 30 s 分时产能桶仍在 `MainForm` 中自行去重聚合，尚未成为 STAT 指标。
- 本次没有改变调度、交通、路径规划或运行状态；STAT 只读边界保持。
- Q14 最终指标集合、采样频率和导出格式仍未评审；`rcs-metrics-v1` 是当前可逆版本。

## 测试批次 #39 — SIM 故障注入、迁移事件与监督开销

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11 10.0.26300、Intel Core Ultra 5 225H、32 GiB、`dotnet` 11.0.100 |
| 测试目标 | 执行 ADR-0006 当前可实施故障实验，补运行迁移事件并测量监督器开销 |
| 结论 | **构建 0 警告 0 错误；Core 648/648；EXP-0010 有限场景完成；ADR-0006 保持 Provisional** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 648/648，失败 0，跳过 0 | 通过 |
| 同格冲突收敛 | 测试反射折叠 R02 的 `TrackedPose` 到 R01 | 宿主进入 `Faulted`，记录 `INV-S8`，R01/R02 同格证据保留 | 通过 |
| 故障后冻结 | 冲突后等待 120 ms | `TotalSteps` 新增 0 | 通过 |
| 故障证据穷举 | 冲突后检查控制入口 | 开始/继续/单步均拒绝；人工复位后要求新场景 | 通过 |
| 后台异常 | 宿主命令抛 `InvalidOperationException` | `Fault.Message` 保留，状态 Faulted，线程退出 | 通过 |
| 非法运行命令 | Running 下继续/单步 | 被拒绝，状态仍 Running，无 Fault，随后继续推进 | 通过 |
| 观察线程阻塞 | 宿主运行中阻塞测试线程 500 ms | 宿主新增 tick ≥ 3，无 Fault | 通过 |
| 本地失败分层 | 固定非环阻塞场景推进 R02 到 `DeadlockRecoveryFailed` | 宿主继续 Running，无全局 Fault | 通过 |
| 迁移事件日志 | 开始/暂停/继续/故障/复位 | 序号 1–5，源/目标状态正确，故障原因保留 | 通过 |
| 拒绝命令事件 | Running 下继续 | 不追加迁移事件 | 通过 |
| 事件容量 | 超过 128 次成功迁移 | 仅保留最近 128 条，最新序号继续增长 | 通过 |
| 监督反向实验 | 临时令 `InvariantSupervisor.Check` 返回空 | 同格冲突宿主判据 FAIL；恢复后通过 | 判据有效 |
| Release 监督开销 | 2/5/20 车，各 5000 次，100 次预热 | 平均 1.787/3.346/8.164 µs/次；累计分配 8.60/14.84/50.84 MB | 已记录 |

### 解释与边界

- 本批次的“UI 阻塞”是测试观察线程阻塞，不是真实 WinForms 消息泵阻塞；只能证明宿主推进不依赖该线程，不能写成窗口级 A4 已完全通过。
- 本地失败正向判据通过，但“把本地失败错误升级为 Faulted”的反向保护实验未执行。
- 性能只来自本机单轮 Release 聚合，没有 P50/P95、多轮重复、GC 次数或后台负载对照，不能作为生产 SLA。
- 同格冲突注入只存在于测试代码；生产源码未增加绕过预约的入口。
- 运行迁移事件容量 128 是当前实现参数，不是实验确定的最终保留策略。
- ADR-0006 与 ADR-0005 状态均未升级。
- 实验原始定义与结果见 `docs/04-validation/算法实验/EXP-0010-SIM故障注入与监督开销.md`。

## 测试批次 #38 — EXEC 活动路径、游标与段生命周期所有权

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 把活动路径、游标、段末和转向/位移阶段从 `RobotPlan` 迁入独立 EXEC 状态，并保持既有执行行为 |
| 结论 | **构建 0 警告 0 错误；Core 639/639；路径复制反向实验 FAIL；ADR-0005 保持 Provisional** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 639/639，失败 0，跳过 0 | 通过 |
| 不可变路径移交 | `PathExecutionStateTests.Accept_CopiesRouteAndExposesReadOnlySnapshot` | 修改源列表不改变 EXEC 快照，外部写列表抛 `NotSupportedException` | 通过 |
| 清空路径 | `Clear_RemovesActivePath` | 路径、游标和段状态复位 | 通过 |
| 非法空路径 | `Accept_RejectsEmptyRouteWithoutReplacingCurrentPath` | 抛出参数异常且保留旧路径 | 通过 |
| 游标单调 | `Cursor_AdvanceIsMonotonicAndRewindIsExplicit` | 正常只能前进，恢复路径显式后退，非法方向不改变游标 | 通过 |
| 段生命周期 | `SegmentLifecycle_TurnsThenMovesThenSettlesAtSegmentEnd` | 先转向、后位移，完成后游标落到段末并清阶段 | 通过 |
| 路径复制反向实验 | 临时改为直接保存调用方列表 | 变异源列表后快照测试 FAIL；恢复复制后通过 | 判据有效 |
| 既有行为回归 | 全量 Core | 路径稳定、连续运动、交通、死锁和任务既有判据全部继续通过 | 通过 |

### 状态与边界

- 已实现并接线：`PathExecutionState` 由 `RobotPlan.Execution` 持有；生产路径在规划成功后复制接收，正常结算和退让恢复均已改走该状态。
- 仍由 Fleet 持有：交通预约申请、等待归因、死锁退让决策和人工直连状态。
- `PathExecutionController`、执行结果端口、取消安全停稳点仍未实现。
- ADR-0005 状态未升级；本批次不构成 C2 优于 C1 的实验证据。

## 测试批次 #37 — VIEW 人工目的地命令与输入状态

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 把路径导航、人工直连、Esc/右键取消和失焦释放从 WinForms 回调中抽出可测试语义 |
| 结论 | **构建 0 警告 0 错误；Core 634/634；路径导航窗口 4/4、连续转向窗口 3/3；两项关键保护完成反向实验** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 634/634，失败 0，跳过 0 | 通过 |
| 路径命令形成 | `ManualControlCommandAdapterTests` | `RobotId`、目标格与 `PathNavigation` 模式保持 | 通过 |
| 直连命令形成 | 同上 | `RobotId`、目标格与 `Direct` 模式保持 | 通过 |
| Esc / 右键来源 | Theory 两组取消手势 | 均形成带 `Escape` / `RightClick` 来源的取消命令 | 通过 |
| 任务占用直连拒绝 | `ManualDirectCommand_WithActiveTask_DoesNotStartDirectMotion` | 未进入 `ManualDirect`，位姿不变 | 通过 |
| 输入多键状态 | `ManualControlInputStateTests` | 首个按键生效、后续按键按住但不生效、失败撤销保留物理按住 | 通过 |
| 失焦释放 | 同上 | 一次 `ReleaseAll` 返回全部按住动作并清空 active | 通过 |
| 任务守卫反向实验 | 临时删除 `TryApply` 的 takeover 分支 | 直连拒绝判据 FAIL；恢复守卫后通过 | 判据有效 |
| 失焦反向实验 | 临时删除 `ReleaseAll` 的清理 | 焦点释放判据 FAIL；恢复清理后通过 | 判据有效 |
| 真实窗口路径导航 | `verify-v3-nav-continuous.ps1` | 6 格，峰值 1.5 m/s，中途停车 0 次，进程存活 | 4/4 通过 |
| 真实窗口连续转向 | `verify-manual-rotation.ps1` | 按住 D 约 0.52 s，朝向变化约 45° | 3/3 通过 |

### 接线事实与证据边界

- `MainForm` 的空格+左键目的地已通过 `SetManualDestinationCommand` 交给单一应用服务分派，不再在 UI 内分别拼装两种布尔写回调。
- `SkiaCanvasControl` 的 Esc 与右键分别携带 `ManualCancelSource`；`MainForm` 形成 `CancelManualDestinationsCommand` 后进入原有人工接管守卫。
- `MainForm` 的人工键按住集合和 active 动作已改用 Core `ManualControlInputState`。
- 本轮尚未对“人工直连模式实际点击”“Esc/右键实际取消”“真实窗口失焦”建立独立窗口判据；它们只能记为**已实现并接线、窗口未独立验证**。
- 未修改任何 ADR 状态；本批次不涉及算法决策升级。

## 测试批次 #36 — VIEW 连续前进与路径点击窗口回归

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 适配当前 Stopped 初态与“空格+左键”导航语义，恢复人工控制的窗口级判据 |
| 结论 | **连续按住前进 4/4、路径多格导航 4/4、连续转向 3/3 通过；进程全程存活** |

### 脚本失效原因与修正

- 两个旧脚本都默认程序启动后自动运行；当前生产路径装载为 `Stopped`。现先点击“开始仿真”。
- 旧速度正则期待 `速度 x /`，当前状态栏为 `速度 x m/s`。已修正解析。
- 连续运动脚本原先在松键后采样，只能看到制动段；现改为按住期间逐帧采样。
- 路径导航脚本原先只发左键，当前语义要求“空格+左键”；现已同步。

### 实际结果

| 脚本 | 判据 | 结果 |
|---|---|---|
| `verify-v3-continuous.ps1` | 采集到速度样本 | 通过 |
| | 按住时达到配置最高速度 1.5 m/s | 通过 |
| | 按住期间存在连续高速采样 | 通过 |
| | 全程进程存活 | 通过 |
| `verify-v3-nav-continuous.ps1` | 路径导航跨越 6 格 | 通过 |
| | 峰值速度达到上限附近 | 通过 |
| | 多格行驶中途停车 0 次 | 通过 |
| | 全程进程存活 | 通过 |
| `verify-manual-rotation.ps1` | 开始仿真进入运行态 | 通过 |
| | 按住 D 约 0.52 s，朝向变化约 45° | 通过 |
| | 交互后进程存活 | 通过 |

### 未完成项

- 自由朝向模式的持续转向尚未单独验证。
- 空格+左键“人工直连”模式及右键/Esc 取消仍缺独立窗口回归。
- 失焦释放全部按键尚未形成稳定窗口判据。

## 测试批次 #35 — EXP-0009 交通感知首次规划有限场景实验

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug |
| 测试目标 | 在 4 个固定场地、4 台车、16 个任务、5000 tick 下只切换 TrafficAwarePlanning 并比较系统指标 |
| 结论 | **构建 0 警告 0 错误；Core 623/623；实验探针通过且重复运行的确定性指标一致；ADR-0008 触发 T1 降级为 Proposed** |

### 结果与解释

| 场地 | 基线完成 | 感知完成 | 基线等待 | 感知等待 | 里程变化 |
|---|---:|---:|---:|---:|---:|
| sorting-center | 15 | **13** | 2023 | **1762** | 744.463 → **810.563** |
| gateway | 11 | **12** | 3734 | **2439** | 725.450 → 764.278 |
| rack-aisle | 11 | **12** | 4808 | **1316** | 686.391 → 823.465 |
| loop | 6 | **11** | 9525 | **3056** | 418.572 → 716.084 |

所有运行同格冲突为 0。交通感知在 3/4 场地提高完成数并降低等待，但分拣中心出现完成数回退，且所有场地总里程增加。该组合足以触发 ADR-0008 的 T1 重评条件，但不足以选择最终策略。

### 证据边界

- 只有 4 台车，未覆盖 ADR 要求的 2/5/20 台车敏感性。
- 任务集和地图固定，没有多随机种子或多种任务到达率。
- Debug、单次规划耗时不能用于性能结论。
- 未覆盖 P95 完成时间、不同软代价权重、运行中重规划和 Release 压力。
- EXP-0009 标记“已完成（有限场景）”，但“是否足以支持 ADR”仍为否。

## 测试批次 #34 — WES 协议无关安全准入前置

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 在不开网络入口的前提下实现 ADR-0010 认证上下文、scope、版本、站点和输入上限前置校验 |
| 结论 | **构建 0 警告 0 错误；Core 622/622；WES 纯准入 6/6** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 622/622，失败 0，跳过 0 | 通过 |
| principal 所有权 | DTO 无 principal 字段；准入接收独立认证上下文 | 命令 principalId 来自认证上下文 | 通过 |
| 无身份/scope | null principal、`tasks:read` | `AUTH_REQUIRED` / `FORBIDDEN`，命令为 null | 通过（负向） |
| 版本拒绝 | protocol major=2、schema=2 | 分别返回稳定不支持错误码 | 通过（负向） |
| 站点校验 | 未知或类型错误 | `STATION_NOT_FOUND`，命令为 null | 通过（负向） |
| 截止时间与上限 | 过期 deadline、超量 metadata | `DEADLINE_EXPIRED` / `INVALID_REQUEST`，无命令 | 通过（负向） |
| 无共享可变引用 | 校验后修改原 metadata | 准入命令中的副本保持不变 | 通过 |

### 边界与未完成项

- 本轮没有 HTTP/TCP/UDP/gRPC 监听或客户端，没有 TLS/OIDC/mTLS 实现。
- 没有持久幂等、事务性 outbox、事件游标、入站/出站背压或网络错误响应包络。
- 纯准入校验不是完整 WES-T04~T15 验收，不得写成“WES 已接入”。
- ADR-0010 保持 **Proposed**；认证 profile 与持久介质仍需人工评审。

## 测试批次 #33 — ADPT 实验记录文件适配接线

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将实验记录内容生成与文件介质分离，UI 通过可注入存储端口保存 |
| 结论 | **构建 0 警告 0 错误；Core 616/616；既有实验保存与窗口入口判据继续通过** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 616/616，失败 0，跳过 0 | 通过 |
| 内容与介质分离 | 代码核对 | STAT `ExperimentRecordExporter` 只生成/序列化；`IExperimentRecordStore` 负责保存 | 通过（静态结构） |
| JSON 原子保存 | 既有 `SaveAsync_WritesCompleteFileWithoutTempRemainder` | 目标文件写入成功，`.tmp` 不残留 | 通过 |
| UI 接线 | MainForm 保存通过 `IExperimentRecordStore` | 不再直接调用具体文件实现 | 通过（编译与静态检查） |

### 证据边界

- 本轮没有新增 WES HTTP/TCP/UDP/gRPC、认证、版本协商、持久幂等或背压实现。
- 文件选择器后的实际落盘仍由既有 Core 临时目录测试与手工路径验证组合证明，未新增系统文件选择器自动化。
- ADR-0010 继续为 Proposed；本批次不能解释为外部接口治理已通过。

## 测试批次 #32 — TASK 机器人分配策略端口

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将 SortingDispatcher 内嵌的空闲机器人选择规则抽为可注入策略，保持历史默认行为并验证生产接线 |
| 结论 | **构建 0 警告 0 错误；Core 616/616；新增策略判据 3/3** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 616/616，失败 0，跳过 0 | 通过 |
| 默认策略 | 三个空闲车，最近距离相同 | 选择编号最小的 R01，结果稳定 | 通过 |
| 注入策略 | 固定返回 R02 | 任务实际分配给 R02，策略收到任务与候选集合 | 通过 |
| 非法策略结果 | 返回不在空闲集合中的 R99 | 调度器抛出显式 `InvalidOperationException` | 通过（负向） |

### 采用方案与边界

- `ITaskAssignmentPolicy` 只读请求中的任务、上货格世界坐标和冻结的空闲机器人列表。
- 默认 `NearestIdleRobotAssignmentPolicy` 保持历史“曼哈顿最近 + 编号升序”。
- 任务创建顺序、任务状态机、回流传力链和优先级仍由 `SortingDispatcher` 持有；本轮没有把整个 TASK 状态迁入策略。
- 策略只能返回请求集合内的机器人编号；越界结果显式失败，不得静默忽略。
- 回流选址与任务优先级端口仍待独立决策和实验，不能把本批次解释为完整可替换调度器。

## 测试批次 #31 — EXEC 段与动作规划端口独立

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 从 FleetSimulation 抽出同向段拆分与下一 Turn/Move 纯规划端口，注入生产执行路径，并保持既有交通/运动行为 |
| 结论 | **构建 0 警告 0 错误；Core 613/613；新增执行规划 4/4** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 613/613，失败 0，跳过 0 | 通过 |
| 同向段 | 直行两格后折角 | 段在方向改变前结束；预约视窗可进一步截短 | 通过 |
| 轴向前进 | 朝东的机器人沿东向路径 | 生成单个 `Move`，距离为 3 格边长 | 通过 |
| 先转后走 | 朝东、目标在南 | 生成 `Turn`，`NeedsTurn=true`、`SegmentMoving=false` | 通过 |
| 注入生效 | 计数执行规划器注入 FleetSimulation | 生产 `FleetSimulation.Step` 同时调用段规划和动作规划 | 通过 |

### 采用方案与边界

- 新增 `IPathExecutionPlanner` / `DefaultPathExecutionPlanner`，只做纯规划，不申请交通资源、不修改机器人位姿、不改变任务状态。
- `FleetSimulation` 通过构造参数注入执行规划器；默认仍使用当前行为，兼容既有调用。
- 原有 `FindStraightSegmentEnd` 与段内动作计算已从引擎移出。
- 活动路径、路径游标、等待、死锁和人工接管状态仍在 `FleetSimulation.RobotPlan`，EXEC 的完整状态所有权尚未完成。
- `RouteCommandBuilder` 仍生成逐格完整指令序列，生产执行使用段级规划；两者逐条等价实验尚未执行。
- ADR-0005 保持 **Provisional**。

## 测试批次 #30 — SIM 六态、单步与只读不变量监督

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 按 ADR-0006 暂定结论实现六态运行状态机、真实 tick 单步、停止屏障和只读不变量监督，并接入生产宿主与顶栏 |
| 结论 | **构建 0 警告 0 错误；Core 609/609；SIM 六态窗口 7/7** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 609/609，失败 0，跳过 0 | 通过 |
| 六态迁移 | `SimulationRunControlTests` | 开始/暂停/继续/单步/停止/故障/人工复位及非法迁移 | 通过 |
| 宿主单步 | `SimulationHostTests.SingleStep...` | 单步只推进一个 Fleet tick，随后 RunState=Paused | 通过 |
| 宿主停止屏障 | `SimulationHostTests.Stop...` | Stopping 完成后 TotalSteps 不再增加，RequiresNewScene=true | 通过 |
| 宿主故障 | `SimulationHostTests.Fault...` | 后台异常后 RunState=Faulted，线程退出并暴露 Fault | 通过 |
| 不变量监督 | `InvariantSupervisorTests` | 同格冲突、重复机器人编号可检出；局部单车失败不升级；快照不被修改 | 通过（4 项） |
| 装载初态 | `verify-sim-six-state.ps1` | 场景装载后“未运行”，单步按钮禁用 | 通过 |
| 开始/暂停 | 窗口按钮 | Running → Paused，暂停后单步可用 | 通过 |
| 单步窗口 | 连续 10 次单步 | 每次回到 Paused；仿真时间增量约 0.5 s（10×0.05 s） | 通过 |
| 停止/重启 | 停止后再次开始 | 经 stopping 屏障回 Stopped；再次开始仿真时间从 0 附近重建 | 通过 |
| 进程存活 | 全部状态操作后 | 进程未退出 | 通过 |

### 设计状态与证据边界

- ADR-0006 状态仍为 **Provisional**；本轮实现不足以升级为 Accepted。
- 四类 ADR 故障注入（UI 阻塞、后台异常、非法命令、同格冲突）尚未形成完整的收敛实验记录。
- `InvariantSupervisor` 的生产接线已实现，但生产路径没有留出制造同格冲突的旁路；冲突检出由纯快照测试验证。
- 监督器开销随车数增长的情况尚未测量；界面没有为测试暴露故障注入入口。
- `Faulted` 只能通过顶栏人工复位并重建场景；不得从 Faulted 直接回到 Running。
- 本轮实现的是仿真平台故障收敛，不是真机 `AllStop` 或安全状态机。

## 测试批次 #29 — MAP 文件 UI 与场景原子切换

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 在设置页接通地图文件打开/保存，验证文件场景装配、有效文件切换、保存回读以及坏文件不替换当前场景 |
| 结论 | **构建 0 警告 0 错误；Core 597/597；MAP 文件窗口判据 7/7** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 597/597，失败 0，跳过 0 | 通过 |
| 示例文件装配 | `LoadedMapSceneTests.SampleFile_AssemblesAsVenueWithChargingStandbyCells` | 地图/站点/区域数量一致，4 个充电位成为待命格 | 通过 |
| 无业务站点 | 空白地图 | 首行首个可通行格成为待命参照 | 通过 |
| 无充电位 | 仅停车位地图 | 停车位成为待命格 | 通过 |
| 不可达站点 | 竖墙隔断的 P1 | 构造期抛出 `InvalidOperationException`，包含站点号 | 通过（负向） |
| 设置页按钮 | `verify-map-file-ui.ps1` | 打开/保存按钮可访问 | 通过 |
| 打开有效地图 | 选择 `docs/maps/sorting-showcase.json` | 窗口标题切换为“分拣示例场地” | 通过 |
| 坏地图原子性 | 输入坏 JSON | 显示“地图文件未加载”，当前场景仍为“分拣示例场地” | 通过（负向） |
| 保存并回读 | 另存当前地图 | `schemaVersion=2`、名称、12 个站点、2 个区域保持一致 | 通过 |
| 进程存活 | 全部操作后 | 进程未退出 | 通过 |

### 采用方案与边界

- UI 使用“可编辑路径 + 浏览”对话框。可编辑路径保证窗口自动化不依赖系统文件选择器内部控件树；用户仍可通过“浏览…”使用系统选择器。
- 文件加载成功后，`ShowcaseVenue.CreateLoaded` 校验站点/区域相容性和站点可达性，再由 `ResetScenarioForNewRun` 整体重建场景。
- 新场景构造在释放旧宿主之前完成；构造失败时旧场景保持可用。
- 自定义地图无充电位和停车位时使用首个可通行格作为待命参照，这是**暂定最小规则**，尚未满足通用 `SceneAssembler` 的全部目标要求。
- 区域仍只承载几何与标签，本轮没有引入任何 `Zone.Kind` 业务分支。

## 测试批次 #28 — 实验编号与实际配置导出闭环

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将实验记录从 v1 概括字段升级为 v2 可追溯清单，绑定实验编号、ADR、实际运行配置与拍末采样点，并验证统计页入口 |
| 结论 | **构建成功，0 警告 0 错误；Core 593/593；新增导出专项 9/9；STAT 导出入口窗口判据 8/8** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore` | 593/593，失败 0，跳过 0 | 通过 |
| 实验清单 | `ExperimentRecordExporterTests` | `EXP-0002` 规范化，ADR 去重排序，生成 v2 格式 | 通过（9/9） |
| 非法编号 | Theory：空值、长度错误、错误前缀、模板 `EXP-0001` | 全部抛 `ArgumentException` | 通过（负向判据） |
| 实际配置 | 序列化 Dijkstra、TrafficController、交通感知阈值、地图种子与参数 | JSON 包含对应实际值，不再由 UI 硬写 | 通过 |
| 采样点 | 构造 tick 42、仿真 2.1 s 快照 | JSON 同时包含两个采样值 | 通过 |
| 原子保存 | 写入临时目录 | 目标文件存在，`.tmp` 不残留 | 通过 |
| 窗口入口 | `tools/verify-stat-experiment-export.ps1` | 按钮、默认编号、默认 ADR、备注、下一步/取消、编辑、取消后状态不变、进程存活，共 8/8 | 通过 |

### 设计状态与证据边界

- `rcs-experiment-v2` 是**暂定内部格式**，不是已批准对外协议，也不是最终实验模板。
- 实验编号规则只能校验形状，不能证明编号已在实验索引中登记；当前由操作者在导出对话框中确认。
- 本轮窗口脚本验证到元数据对话框；系统文件选择器后的真实用户目录落盘没有自动化。Core 已单独验证完整 JSON 序列化与临时目录原子保存，但不得将两部分合并表述为“文件选择器端到端已通过”。
- 本轮没有执行任何算法实验，没有产生可用于升级 ADR-0002/0003/0004/0008 的结论。

## 测试批次 #27 — 实验记录导出基础

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将不可变场景快照导出为版本化 JSON 实验记录，并验证原子保存、统计页入口与保存对话框 |
| 结论 | **构建成功，0 警告 0 错误；导出专项 2/2；Core 586/586 通过；统计页导出入口与保存对话框窗口检查通过** |

### 实际验证

| 检查项 | 结果 |
|---|---|
| 格式版本 | JSON 包含 `rcs-experiment-v1` |
| 清单内容 | 包含场景编号/名称、机器人数量、路径实现、交通策略、备注和 UTC 记录时间 |
| 指标内容 | 包含快照版本、Fleet、任务、产能、运行指标和自动补单状态 |
| 中文可读 | 使用 UTF-8 可读 JSON，不转义为 Unicode 编码 |
| 原子保存 | 先写 `.tmp` 再覆盖目标；成功后临时文件不存在 |
| 统计页入口 | 统计页显示“导出实验”按钮，点击后打开“导出实验记录”保存对话框 |

### 证据边界

- `rcs-experiment-v1` 是内部候选格式，不是已批准的对外协议。
- 尚无自动实验编号生成器、基准比较报告或持久幂等清单；本轮只验证保存对话框打开，未向用户目录实际写入文件。

## 测试批次 #26 — 有界异步命令队列

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 为 Core 仿真宿主增加有界命令队列、命令编号和异步完成票据，并把任务、参数、全停和车队调整 UI 入口迁移到异步提交 |
| 结论 | **构建成功，0 警告 0 错误；宿主专项 8/8；人工命令闸门 3/3；Core 584/584；异步任务创建/取消与车队调整窗口回归通过** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| 宿主专项 | `dotnet test ... --filter FullyQualifiedName~SimulationHostTests` | 8/8 通过 | 通过 |
| Core 全量回归 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build` | 584/584 通过 | 通过 |
| 命令编号 | 连续 `Submit` 两次 | 命令编号单调递增，结果分别在宿主线程完成 | 通过 |
| 有界队列 | 容量 1 时连续提交两条 | 第一条受理，第二条票据显式以 `InvalidOperationException` 失败 | 通过 |
| 未执行命令 | 未启动宿主即提交后 `Dispose` | 等待票据以 `ObjectDisposedException` 失败，不悬挂 | 通过 |
| 暂停中异步创建 | 暂停在 `3.2 s` 时提交任务 | 创建 `T0001 · 待分配`，仿真时间不推进 | 通过 |
| 恢复后推进 | 继续运行 | `T0001` 分配至 `R01` 并进入“去上货” | 通过 |
| 异步取消 | 选中任务后取消 | `T0001` 变为“已取消”，按钮禁用 | 通过 |
| 异步车队调整 | 设置页车辆数从 4 调整 | 实际车队和当前车辆更新为 `R30` | 通过 |
| 人工控制同步入口清理 | 搜索 `MainForm` 的 `_host.Invoke` | 无命中；键盘、转向、直连、吸附和制动均改走异步票据 | 通过 |
| 人工长按背压 | 静态检查前进、转向、目的地命令的在途标志 | 上一同类命令未完成时不再重复提交；松开命令仍进入后续队列 | 通过（静态） |
| 人工闸门 | `ManualCommandGateTests` | 同通道第二次进入被拒、不同通道互不阻塞、退出可重入 | 通过 |
| 人工控制窗口回归 | 真实按键与组合点击 | 当前桌面会话仍无法稳定注入持续按键和“空格+左键” | 未验证 |

### 证据边界

- 当前有界队列在满时采用**显式拒绝**，不阻塞生产者，也不静默丢命令。
- 任务、任务取消、运动参数、全停、车队调整和人工控制写命令均已使用异步票据，并增加同类人工命令的在途抑制。
- 窗口回归没有读取命令编号展示；命令编号契约由 Core 测试验证。

## 测试批次 #25 — 场景宿主接入与 UI 快照化

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 由后台场景宿主独占 `SortingScenario`，UI 只投递写命令并读取 `SortingRuntimeSnapshot`，断开 UI 定时器直接 `Step` |
| 结论 | **构建通过，0 警告 0 错误；Core 578/578 通过；窗口级启动、暂停、任务创建、恢复、停止和再次开始通过** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| Core 全量回归 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build` | 578/578 通过 | 通过 |
| UI 直接场景引用 | 搜索 `MainForm` 的 `_scenario` 字段 | 无命中；UI 只持有 `SortingScenarioHost` | 通过 |
| UI 直接推进 | 搜索 `MainForm` 的 `_scenario.Step` | 无命中 | 通过 |
| 初始状态 | 启动窗口 | `仿真 0.0 s · 未运行`，`0` 任务 | 通过 |
| 启动推进 | 点击开始后等待 | 状态为运行中，后台宿主推进至 `0.2 s` | 通过 |
| 暂停冻结 | 运行后暂停，等待约 0.7 s | 仿真时间保持 `3.4 s` | 通过 |
| 暂停中命令 | 暂停时创建任务 | 创建 `T0001 · 待分配`，仿真时间仍为 `3.4 s` | 通过 |
| 恢复后业务推进 | 继续运行 | 任务变为 `去上货 · R01`，时间推进至 `4.3 s` | 通过 |
| 停止保留现场 | 点击停止 | 时间保留 `8.3 s`，任务仍在；状态为未运行 | 通过 |
| 再次开始重建 | 停止后再次开始 | 新运行从 `0.1 s` 开始，任务回到 `0` | 通过 |

### 过程中发现并修复的缺陷

首个窗口回归发现：宿主暂停时仍每轮调用场景业务推进，自动补单在“仿真步数为 0”的轮次中反复创建任务，启动界面出现 12 个任务。  
修复为：暂停时仍消费命令，但只有 `DeltaSeconds > 0` 才调用 `AdvanceBusiness`。修复后初始任务数恢复为 0。

### 证据边界

- UI 写命令目前通过同步 `SortingScenarioHost.Invoke` 等待后台执行，已保证单写者，但会短暂阻塞 UI；有界异步命令队列和命令回执仍未实现。
- 本轮窗口回归覆盖任务命令和运行生命周期；键盘持续按压、路径点击和人工直连仍需单独复验。
- UI 自动化仍是窗口操作，不是 CI 中的 WinForms 测试项目。

## 测试批次 #24 — Core 仿真宿主与场景快照

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将后台仿真宿主迁入 Core，验证命令线程归属、快照发布、暂停/继续、故障透出和安全释放；补齐 Fleet+Task+Metrics 场景快照 |
| 结论 | **构建成功，0 警告 0 错误；宿主与场景快照专项 7/7 通过；Core 578/578 通过；宿主尚未接入 MainForm** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| 宿主专项 | `dotnet test ... --filter FullyQualifiedName~SimulationHostTests` | 5/5 通过 | 通过 |
| Core 全量回归 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build` | 578/578 通过 | 通过 |
| 启动后首份快照 | 启动宿主并等待 `Snapshot` | 时限内发布完整 `FleetSnapshot` | 通过 |
| 命令线程归属 | 在 UI/测试线程投递并记录执行线程 ID | 命令在宿主线程执行，结果进入后续快照 | 通过 |
| 暂停与恢复 | 暂停后记录 `TotalSteps`，暂停中投递命令，再恢复 | 暂停期间步数不变但命令仍被消费；恢复后步数继续增长 | 通过 |
| 故障透出 | 在宿主线程命令中注入异常 | `Fault` 获得异常，线程停止 | 通过 |
| 未启动释放 | 构造后直接 `Dispose` | 不抛 `ThreadStateException` | 通过 |
| 场景快照内容 | `SortingRuntimeSnapshot.Capture` | 同时包含发布版本、Fleet、任务投影、产能、运行指标、死锁恢复次数和自动补单状态 | 通过 |
| 快照隔离 | 捕获后取消可变任务 | 旧快照任务仍为 `Created`，不随可变 `SortingTask` 改写 | 通过 |

### 证据边界

- 本轮证明宿主本身具备线程、命令、快照和故障基础，不证明 `MainForm` 已切换。
- 生产代码仍零实例化 `SimulationHost`；`SortingSession` 也仍未接线。
- `SortingRuntimeSnapshot` 已具备场景级内容，但宿主尚未按拍自动发布该快照，生产 UI 也尚未消费它。

## 测试批次 #23 — 任务、参数与车队应用命令边界

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将任务创建/取消、速度/加速度/角速度调整从 UI 直接控制逻辑收敛到 Core 应用命令服务，并把车队增删改为显式成功/失败结果 |
| 结论 | **构建成功，0 警告 0 错误；Core 571/571 通过；命令服务专项 5/5 通过；任务创建/取消、车速调整和车队增删窗口回归通过** |

### 实际验证

| 检查项 | 命令或方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| 命令服务专项 | `dotnet test ... --filter FullyQualifiedName~SortingCommandServiceTests` | 5/5 通过 | 通过 |
| Core 全量回归 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build` | 571/571 通过，0 失败、0 跳过 | 通过 |
| 任务创建窗口回归 | 任务页点击“派发下一单” | 创建 `T0001`，显示“去上货”，状态为 `P1→D2 · R01` | 通过 |
| 任务取消窗口回归 | 选中任务后点击“取消所选任务” | `T0001` 变为“已取消”，取消按钮禁用，取消计数为 1 | 通过 |
| 车队增删窗口回归 | 设置页车辆数滑杆 | UI 路径从 4 台调整至 30 台，当前车辆切换为 `R30` | 通过 |
| 运动参数窗口回归 | 最高速度滑杆 | 标签从 `1.5 m/s` 更新为 `2.6 m/s` | 通过 |
| 无效运动参数 | Core 命令服务传入负速度 | 返回 `InvalidParameter`，机器人原参数不变 | 通过 |
| 缺站点创建任务 | Core 命令服务使用空站点表 | 返回 `MissingStations`，不创建任务 | 通过 |

### 证据边界

- `SortingCommandService` 是当前应用命令边界的**部分实现**：已有 typed result、稳定失败分类、站点缺失校验和任务/参数写入；尚无 `commandId`、有界队列、跨线程投递或持久幂等。
- 窗口回归证明 UI 已使用新结果接口完成任务创建/取消、车队数量和速度调整；不证明所有 VIEW 写入口均已解耦。
- `MainForm` 仍持有可变场景并直接调用 `_scenario.Step()`；本轮没有接入 `SimulationHost` 或 `SnapshotStore`。

## 测试批次 #22 — TASK 人工接管守卫下沉

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 把“活动任务禁止人工接管”的判定从 `MainForm` 下沉到 Core 应用命令服务，并让路径导航、人工直连、手动前进、转向和取消目的地共享同一守卫 |
| 结论 | **构建成功，0 警告 0 错误；Core 566/566 通过；人工接管专项 8/8 通过；任务执行中右键取消目的地窗口回归通过** |

### 实际验证

| 检查项 | 命令或方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| 人工接管专项 | `dotnet test ... --filter FullyQualifiedName~ManualTakeoverPolicyTests` | 8/8 通过 | 通过 |
| Core 全量回归 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build` | 566/566 通过，0 失败、0 跳过 | 通过 |
| UI 直写清理 | 搜索 `MainForm` 中 `Fleet.SetGoal`、`StartManualDirectMove`、`PutManualCommand`、`PutManualForwardRun`、`BeginManualTurn`、`scenario.StopAll` | 人工入口均无直接命中；统一经 `SortingScenario` | 通过 |
| 活动任务阻止人工目标 | `ManualControlCommandService` 调用后比较 Fleet 目标 | 返回拒绝，任务编号与状态可见，目标格保持不变 | 通过 |
| 活动任务阻止全停 | `ManualControlCommandService.TryStopAll` | 返回拒绝，机器人目标保持不变 | 通过 |
| 取消任务后恢复接管 | 取消 TASK 后设置人工目标 | 命令进入 Fleet，目标更新为人工目标 | 通过 |
| 窗口级取消目的地 | 真实任务 `T0001` 分配至 `R01` 后右键地图 | 事件流提示“任务执行中，请先取消任务”；目标 `(29,11)` 保留 | 通过 |
| 窗口级任务连续性 | 拒绝后等待 0.8 s | `R01` 仍为“移动中”，速度恢复至 `1.50 m/s`，任务仍为进行中 | 通过 |
| 键盘 W / 目的地点击守卫 | Windows 输入注入 | 当前桌面会话无法稳定注入 WinForms 按键；点击组合未执行 | 未验证 |

### 反例与边界

- 专项测试的首版错误假设“调度器会留下 `Created` 可观察态”，实际第一拍即完成分配并进入 `ToPickup`。已按既有调度语义修正测试，未改产品逻辑。
- 窗口级验证执行期间一次构建因测试进程仍锁定 `RobotSim.Core.dll` 而失败；关闭窗口后原命令重跑成功，不属于代码缺陷。
- 本轮完成的是**人工控制写入口**的应用层守卫；`MainForm` 仍持有可变场景、仍直接推进仿真，任务创建/取消与参数写入也尚未统一到命令队列。

## 测试批次 #21 — SIM 三态运行控制收口

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 将 `MainForm` 内的 `Stopped / Running / Paused` 生命周期迁移到 Core 可单测对象，保持现有开始、暂停、继续、停止和再次开始重建场景语义 |
| 结论 | **构建成功，0 警告 0 错误；Core 全量 558/558 通过；三态迁移 6/6 通过；开始/暂停/继续/停止/再次开始窗口回归通过** |

### 实际验证

| 检查项 | 命令或方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告、0 错误 | 通过 |
| 新增迁移测试 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build --filter FullyQualifiedName~SimulationRunControlTests` | 6/6 通过，0 失败、0 跳过 | 通过 |
| Core 全量回归 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --no-build` | 558/558 通过，0 失败、0 跳过 | 通过 |
| 旧界面状态字段清理 | 全仓搜索 `_runState`、`_restartScenarioOnStart` | `src/` 与 `tests/` 均无命中 | 通过 |
| 开始/暂停/继续/停止窗口回归 | Windows UI 自动化与可访问性树读取 | 初始 `0.0 s / 未运行`；开始后 `0.1 s / 运行中`；暂停于 `2.6 s`，等待 1.2 s 后仍为 `2.6 s`；继续后 `2.9 s / 运行中` | 通过 |
| 停止保留最终快照 | Windows UI 自动化 | 停止后为 `4.9 s / 未运行`，停止按钮禁用 | 通过 |
| 再次开始时重建场景 | Windows UI 自动化 | 停止后再次开始，仿真时间从 `0.2 s / 运行中` 重新计数，副标题恢复英文场地说明 | 通过 |

### 新增判据覆盖

| 判据 | 实际验证 |
|---|---|
| 初始状态 | 新对象为 `Stopped`，不推进且不请求重建场景 |
| 开始 | 只有 `Stopped` 且没有待处理重建请求时受理，进入 `Running` 后 `CanAdvance=true` |
| 暂停/继续 | 只有 `Running` 可暂停、只有 `Paused` 可继续，非法来源状态被拒绝 |
| 停止 | 活动运行进入 `Stopped` 并请求下一次开始前重建场景；请求未清除时开始被拒绝 |
| 重复停止 | 已停止时拒绝，不产生新的重建请求 |
| 场景重置 | `ResetForNewScene` 清除停止后的重建请求 |

### 证据边界

- 本次只把现有**三态**生命周期抽成 `RobotSim.Core.Simulation.SimulationRunControl`；ADR-0006 的 `Stepping / Stopping / Faulted` 与 `InvariantSupervisor` 仍未实现。
- 窗口回归通过可访问性树中的按钮文本、状态栏时间和禁用状态判定；这仍是脚本化观察，不构成 CI 中可重复的 WinForms 自动化测试项目。
- 仿真推进仍由 UI 定时器直接调用 `_scenario.Step()`；本批次没有完成 UI 与仿真线程解耦。

## 测试批次 #20 — 手动脱困与人工直连轨迹显示

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-02 |
| 测试环境 | Windows 11、`dotnet` 11.0.100 |
| 测试目标 | 修复按住 W 顶住障碍后的逐帧重试/输入占用，并区分人工直连真实轨迹与交通预约格 |
| 结论 | **构建成功，0 警告 0 错误；Core 552/552 通过；人工直连轨迹契约和自由模式受控制动有自动化判据；默认格网操控按钮已完成窗口检查** |

### 验证计划

| 检查项 | 判据 |
|---|---|
| 人工直连目标快照 | 直连启动后目标世界坐标可见，到达后清空 |
| 模式切换清理 | 人工直连切回路径导航后直连目标为 null |
| 现有手动/直连回归 | 定向 38/38 通过 |
| 受控制动 | 松键后滑行距离约等于 `v²/(2a)`，不再等于剩余前视窗口 |
| 操控模式 | 默认按钮显示“操控：格网朝向”，可切换为“操控：自由朝向” |
| 全量回归 | `dotnet test RcsRobotSimulation.sln --no-restore`：552/552 通过 |
| 构建 | `dotnet build RcsRobotSimulation.sln --no-restore`：0 警告、0 错误 |

### 证据边界

- 人工直连轨迹改用快照目标绘制直线；Core 契约已测，像素级直线显示尚无可失败的 UI 自动化判据。
- 桌面自动化无法稳定表达“按住空格 + 左键”和持续按键，因此本轮只把按钮切换写成窗口级检查；
  两种键盘模式及短按/长按转向的完整按键序列仍待补稳定的窗口级判据。

## 测试批次 #19 — 机器人圆环朝向线与栅格恢复

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、144 DPI（150% 缩放） |
| 测试目标 | 放大机器人、移除两侧轮条和朝向三角、恢复清晰栅格、默认隐藏浅蓝通道底纹 |
| 结论 | **构建成功，0 警告 0 错误；Core 551/551 通过；30×30 固定场地和 34×36 随机仓库均完成窗口截图检查** |

### 实际改动

| 项目 | 实际结果 |
|---|---|
| 机器人尺寸 | 直径从格边长的 `0.68` 提升至 `0.84` |
| 机器人形状 | 改为浅色填充圆 + 状态色圆环 + 圆心到车头方向的状态色短线 |
| 删除构件 | 删除圆内三角、左右外凸侧轮条及对应绘制代码 |
| 编号与选中态 | 机器人编号和强调色选中方框保留 |
| 栅格 | 次要网格与 5 格参考线加深；固定场地的 30×30 小格恢复完整显示 |
| 通道底纹 | 主通道数据保留，但渲染默认关闭；地图“图层”菜单新增可选“通道底纹” |
| 场地尺寸 | 固定场地维持 30×30；随机仓库保留 34×36 的尺寸差异 |
| 提示文案 | “圆内三角指示朝向”更新为“圆内朝向线指示车头” |

### 验证结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| Core 单元测试 | `dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj --no-restore` | Failed 0、Passed 551、Skipped 0 | 通过 |
| 30×30 分拣中心 | 150% DPI 窗口捕获 | 小格栅格完整；机器人圆环和朝向线明显；无侧轮条 | 通过 |
| 随机仓库 A | 150% DPI 窗口捕获 | 34×36 小格仍清晰；无默认浅蓝通道背景 | 通过 |
| 朝向表现 | 静止机器人截图检查 | 朝向线从圆心指向车头，车体旋转关系可辨认 | 通过 |

### 证据边界

- 机器人新样式已通过窗口截图检查，但尚未通过自动化像素判据验收。
- 通道底纹改为默认关闭，仍可在“图层”菜单中手动开启。

## 测试批次 #18 — 演示运行生命周期与任务入口重构

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、桌面自动化输入可用性不稳定 |
| 测试目标 | 启动不自动运行；区分暂停与停止；任务派发/取消移入任务页；手动演示默认不被自动任务占满 |
| 结论 | **构建通过；运行状态窗口级手验通过；首次 Core 测试 551/551，最终复测因并行修改的生成仓库越界回归为 540/551；键盘持续按压未形成稳定窗口级判据** |

### 实际验证

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln -c Debug` | 3 个项目成功，0 警告 0 错误 | 通过 |
| Core 单元测试（首次） | `dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj --no-restore` | Failed 0、Passed 551、Skipped 0 | 通过 |
| Core 单元测试（最终复测） | 同一命令在后续源码状态下重新执行 | Failed 11、Passed 540、Skipped 0；根因是 `ShowcaseVenue.CreateGeneratedWarehouse` 生成越界障碍 `(7,30)` | **失败，非本轮 UI 改动引入** |
| 初始状态 | 启动窗口读取状态栏 | `仿真 0.0 s · 未运行`、`4 车 · 0 任务`，停止按钮禁用 | 通过 |
| 开始 | 点击「开始仿真」 | 状态变为 `运行中`，顶栏显示「暂停仿真」 | 通过 |
| 暂停 | 点击「暂停仿真」 | 状态变为 `已暂停`，快照与仿真时间保留 | 通过 |
| 停止 | 暂停后点击「停止」 | 状态变为 `未运行`，保留 `3.2 s` 最终快照，停止按钮禁用 | 通过 |
| 再次开始 | 停止后点击「开始仿真」 | 场景重建，仿真时间从 `0.0 s` 开始 | 通过 |
| 任务入口分层 | 窗口检查与源码核对 | 顶栏只剩运行控制；任务页新增「派发下一单」「取消所选任务」 | 通过 |
| 键盘路由 | 窗口输入诊断 | 自动化输入到达窗体时可能把 `KeyDown` 暴露为 `Keys.ProcessKey`；已增加 `KeyPress` 字符回退路由 | **未完全验证** |

### 证据边界

- 本批次没有把 `MainForm` 的三态生命周期描述为 ADR-0006 的完整六态状态机。
- 键盘持续按压需要真实长按语义；桌面自动化工具无法稳定表达长按和释放，因此不能用本次窗口操作宣称 A/D 持续转向已通过回归。
- 现有窗口级脚本仍按旧版“启动即运行/顶栏任务按钮”假设编写，尚未整体迁移，不能直接作为本批次通过证据。
- `ShowcaseVenue.cs` 在本次验证期间发生并行修改（时间戳 17:55），最终 Core 回归失败来自该文件生成仓库越界，不应归因于运行生命周期重构，也不能被隐藏。

## 测试批次 #17 — 任务页遮挡修复与车队数量输入简化

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、144 DPI（150% 缩放） |
| 测试目标 | 消除任务页右侧搜索框/表头与滚动条遮挡；车队数量仅保留滑杆与数字输入 |
| 结论 | **构建通过，0 警告 0 错误；宽窗口和 1385×1050 窄窗口截图检查通过** |

### 实际改动

| 问题 | 处理 |
|---|---|
| 任务页搜索框贴近卡片右边 | 工具条右侧固定预留安全距离；搜索框宽度按剩余空间收缩 |
| 任务表头与滚动条宽度不一致 | 表头改用 `_header.ClientSize.Width` 计算列宽和分隔线 |
| 滚动条遮挡最后一列 | 表头、行单元格和滚动条使用一致的右侧边界 |
| 移除机器人语义含糊 | 删除“添加机器人”和“移除当前车辆”按钮及对应 UI 事件 |
| 车辆数量输入 | 设置页只保留“车辆数滑杆 + 数字输入框”，并隐藏原生上下微调箭头；两者继续同步实际车数 |

### 验证结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| Core 单元测试 | `dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj --no-restore` | Failed 0、Passed 551、Skipped 0 | 通过 |
| 任务页宽窗口 | 150% DPI 窗口捕获 | 搜索框、表头、滚动条和七列内容均在卡片边界内 | 通过 |
| 任务页窄窗口 | 1385×1050 窗口捕获 | 搜索框自动缩短，周期列与滚动条无重叠 | 通过 |
| 设置页窄窗口 | 1385×1050 窗口捕获 | 仅显示车辆数、滑杆和数字输入；无增加/移除按钮 | 通过 |
| 车辆数量控件 | 代码检查 | 滑杆 `ValueChanged` 与数字框去抖输入仍统一进入 `ApplyRobotCount` | 通过 |

### 证据边界

- 任务页遮挡修复经过实际窗口截图确认；本轮未新增 WinForms 自动化布局测试。
- 全量 Core 测试在最终工作区状态为 551/551 通过；本轮窗口检查仍不等同于完整的 WinForms 自动化回归。

## 测试批次 #16 — 交通感知首次规划接入

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows、`dotnet` 11.0.100 |
| 测试目标 | 将已有 `BlockedCells` / `CellPenalties` 上下文接入任务首次规划，并验证默认兼容、动态避让与硬障碍回退 |
| 结论 | **构建通过，0 警告 0 错误；Core 551/551 通过；窗口级行为未执行** |

### 本轮验证结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| 新增交通感知判据 | `dotnet test ... --filter "FullyQualifiedName~TrafficAwarePlanningTests"` | 5/5 通过 | 通过 |
| Core 全量测试 | `dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-build` | 551/551 通过，0 失败，0 跳过 | 通过 |
| WinForms 窗口回归 | 未执行 | — | 未验证 |

### 新增判据覆盖

| 判据 | 实际验证 |
|---|---|
| 演示配置启用 | `FleetTuningOptions.EfficiencyFirst.TrafficAwarePlanning=true` 且软代价大于 0 |
| 默认配置兼容 | `TrafficAwarePlanning=false` 时，规划请求不携带 `BlockedCells` / `CellPenalties` |
| 当前占用避让 | 其他机器人当前持有的格作为硬障碍传入，规划路线不再穿过该格 |
| 未来路线软代价 | 其他机器人既定剩余路径出现在 `CellPenalties` 中 |
| 硬障碍回退 | 单格宽走廊被其他车辆占住时，硬障碍版本不可达后回退为软代价版本，不清空目标 |

### 证据边界

- 本轮证明动态上下文已进入首次规划，并具备回退与默认兼容；**不证明**交通感知规划优于独立规划。
- 尚无 EXP-0009 的完成数、等待车·tick、每单里程、死锁恢复次数与规划耗时横向数据。
- 运行中连续重规划仍未启用，且不属于本轮改动。

## 测试批次 #15 — 地图设施加厚与随机仓库生成

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、144 DPI（150% 缩放） |
| 测试目标 | 扩大障碍实体和主通道，并增加可复现的随机仓库场地 |
| 结论 | **构建通过，0 警告 0 错误；随机生成器 3 项专项测试通过；排除已有 Relay 探针后 545/545 通过；六个场地均完成窗口截图检查** |

### 本轮地图改动

| 场地 | 实际结果 |
|---|---|
| 分拣中心 | 中央隔断由 1 格加厚为 3 格；两个门洞由 1 格扩大为 3 格高 |
| 门字形 | U 形设施改为双列/双行实体厚度，入口回转区域扩大 |
| 货架形 | 四排单深/双深货架改为四排三深货架，排间主通道保持 4 格 |
| 回字形 | 环墙由 1 格加厚为 2 格，四边门洞扩大为 3 格 |
| 随机仓库 A/B | 新增 34×36、单格 0.65 m 的随机仓库，使用固定种子 20261201/20261202 |
| 随机策略 | 只随机货架块宽度、深度和位置；三条纵向主通道、横向主通道、站点和作业区保持结构性约束 |
| 可复现性 | 相同种子生成完全一致的地图；不同种子生成不同货架拓扑 |
| 安全校验 | 构造期继续校验站点可达、区域无碰撞、主通道不越界；20 台车容量测试覆盖全部六个场地 |

### 验证结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| 地图与容量测试 | `dotnet test ... --filter "FullyQualifiedName!~RelayThroughputProbe"` | Passed 545、Failed 0、Skipped 0 | 通过 |
| 全量测试 | `dotnet test ...` | Passed 545、Failed 1，唯一失败为已有 `RelayThroughputProbe` 接力产能断言 | 非地图回归 |
| 分拣中心截图 | 150% DPI 窗口捕获 | 三格厚隔断与三格高门洞可见，主通道宽于机器人 | 通过 |
| 门字形截图 | 150% DPI 窗口捕获 | U 形设施有明显实体厚度，底部回转区完整 | 通过 |
| 货架形截图 | 150% DPI 窗口捕获 | 三深货架形成实体体量，四格横向通道清晰 | 通过 |
| 回字形截图 | 150% DPI 窗口捕获 | 双格厚环墙、三格门洞和贯通主通道可见 | 通过 |
| 随机仓库截图 | 种子 20261201/20261202 | 两张地图货架尺寸不同，站点与通道布局均完整 | 通过 |
| 设置页场地选择 | 150% DPI 窗口捕获 | 六个场地选项完整显示，无挤出 | 通过 |

### 证据边界

- 随机仓库是程序化示意地图，不是从真实仓库 CAD/BIM 导入的生产地图。
- 随机生成采用固定种子以保证实验和回归可复现；当前没有“运行时重新生成并替换当前场地”的按钮。
- 全量测试中的 `RelayThroughputProbe` 失败在此之前已经存在，与本轮地图生成和设施加厚无关。

## 测试批次 #14 — 设计系统、页面信息架构与可访问性优化

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、144 DPI（150% 缩放） |
| 测试目标 | 统一颜色、字体、按钮、滑杆、开关、导航与状态表达；改善任务筛选、地图图层和侧栏层级 |
| 结论 | **UI 工程构建 0 警告 0 错误；四页面与窄窗口截图检查通过；关键 UIA 交互契约通过。最终全量重跑为 542/543，唯一失败来自并行修改中的 Core 接力产能探针，不属于本轮 UI 改动** |

### 本轮实际改动

| 类别 | 实际结果 |
|---|---|
| 颜色 | `TextMuted` 调深至 `#68717E`；强调色调整为 `#CC4020`；新增 `AccentText`、`FocusRing`。白字/强调底色对比度约 4.86:1，次要文字/白底约 4.94:1 |
| 字阶 | 品牌/页面标题 14pt、卡片标题 10.5pt、正文 9.5pt、辅助文字 9pt、KPI 20pt |
| 按钮 | 新增 Primary / Secondary / Danger / Quiet 四种主题按钮；取消任务在未选中可取消任务时禁用；停止和移除车辆使用危险样式 |
| 滑杆与开关 | 自绘主题滑杆和开关替换原生蓝色控件；保留 1px 原生代理以兼容既有 UIA Slider/CheckBox 查找与键盘操作 |
| 导航 | 左侧导航改为统一线性图标，支持上下方向键、Home/End 和焦点框 |
| 侧栏 | 独立为“业务态势”卡片；车辆、任务、格口行增加圆角状态徽标；页签支持左右方向键 |
| 任务页 | 新增“全部 / 执行中 / 已完成 / 异常”筛选和任务搜索；不同筛选条件下显示对应空状态 |
| 地图 | 新增“图层”菜单，可直接切换业务区域、站点与格口、规划路线；场地标题与副标题随场地切换 |
| 状态栏与文案 | 更新“圆内三角指示朝向”；KPI 英文标签改为中文；窄窗口显示紧凑图例与短操作提示 |

### 验证结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| Core 单元测试 | `dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj --no-restore` | UI 集成期间曾 543/543 通过；最终重跑为 Passed 542、Failed 1，失败项为 `RelayThroughputProbe.Relay_CompletesAtLeastAsManyTasks_WithLessDrivingPerTask`（接力版 19 单、关闭版 23 单） | 需由 Core 修改方处理，非本轮 UI 回归 |
| 监控页 | 150% DPI 窗口捕获 | 侧栏独立卡片、状态徽标、图层菜单、动态标题正常 | 通过 |
| 任务页 | 150% DPI 窗口捕获 | 筛选条、搜索框、七列表格无重叠 | 通过 |
| 任务搜索 | UIA 将搜索值设为 `T0001` | 列表只余 `T0001` 一行 | 通过 |
| 统计页 | 150% DPI 窗口捕获 | KPI 中文标签、空数据说明正常 | 通过 |
| 设置页 | 150% DPI 窗口捕获 | 主题滑杆、开关、宽屏双列布局正常 | 通过 |
| 窄窗口 | 1385×1050 窗口捕获 | 顶栏只显示场地名；紧凑图例完整；侧栏和任务筛选无横向裁切 | 通过 |
| 场馆标题联动 | `--venue gateway` 启动截图 | 标题显示“门字形 · RCS 调度仿真”，副标题显示 Gateway Flow Simulation | 通过 |
| 地图图层 | UIA 打开“地图图层”并点击“规划路线” | 路线覆盖层隐藏，地图设施与机器人保持显示 | 通过 |
| UIA 按钮 | UIA 检查暂停、停止、创建任务 | 均为 `ControlType.Button` 且 `InvokePattern` 可用 | 通过 |
| UIA 滑杆/开关 | UIA 检查设置页 | 4 个 Slider、3 个 CheckBox 可见；按键调整加速度后标签从 2.0 更新为 3.0 m/s² | 通过 |

### 证据边界

- 本轮未新增 WinForms 自动化测试项目；“通过”表示上述窗口级检查实际执行成功。
- 自绘 Slider/CheckBox 使用 1px 原生不可见代理保留既有 UIA 控件发现能力；这不是通用辅助技术 Provider 实现。
- 四个页面和窄窗口已截图检查，但未覆盖所有 DPI、多显示器移动和全部 24 个历史验收脚本。
- 验证末尾 `src/RobotSim.Core/Pathfinding/PathResult.cs` 处于并行编辑状态，导致最后一次全量测试无法启动；WinForms 项目以 `BuildProjectReferences=false` 单独构建仍为 0 警告 0 错误。

## 测试批次 #13 — 场地地图设施化渲染

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、144 DPI（150% 缩放） |
| 测试目标 | 四个内置场地从单格障碍示意改为可辨识的仓储设施平面图，同时保持站点可达和 20 台车容量 |
| 结论 | **构建通过，0 警告 0 错误；Core 单元测试 543/543 通过；四个场地与窄窗口均完成窗口级截图检查** |

### 本轮实际改动

| 项 | 实际结果 |
|---|---|
| 连续设施 | 相邻障碍先按连通块合并，再绘制统一填充、外轮廓、阴影和梁线，不再逐格画成独立灰色方块 |
| 设施分类 | 根据连通块形状区分横向货架、纵向隔断、U/回形围挡与普通块体；仅用于显示，不改变 `GridMap` 寻路事实 |
| 货架形场地 | 四排单格货架改为四排双深货架；每排两格深，排间留出主通道 |
| 主通道 | `ShowcaseVenue` 新增展示用 `Lanes`；四个场地分别配置主通道底纹与中性中心虚线；构造期校验通道不越界 |
| 站点表现 | 上料位增加托盘内框，充电位增加闪电标记，格口与站点编号保持原标识 |
| 栅格观感 | 次要网格显著减淡，保留 5 格参考线；路径线降低透明度，避免路线噪声压过场地设施 |
| 布局图例 | 地图图例新增“设施 / 墙体”项 |

### 验证结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| Core 单元测试 | `dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj --no-restore` | Failed 0、Passed 543、Skipped 0 | 通过 |
| 分拣中心渲染 | 150% DPI 窗口捕获 | 中部隔断、双门洞、主通道、站点与路径可辨识 | 通过 |
| 门字形渲染 | 150% DPI 窗口捕获 | U 形设施形成连续围挡，左下与底部通道可辨识 | 通过 |
| 货架形渲染 | 150% DPI 窗口捕获 | 四排双深货架、横向主通道、左右端部通道可辨识 | 通过 |
| 回字形渲染 | 150% DPI 窗口捕获 | 环状围挡与四个开口可辨识，路线不再被逐格栅栏淹没 | 通过 |
| 窄窗口 | 1385×1050 窗口捕获 | 设施、图例和站点在窄窗口中仍可见，无横向裁切 | 通过 |
| 站点可达与车队容量 | 全量 Core 测试 | `ShowcaseVenue.Build` 构造期可达性检查及 `FleetCapacityTests` 均通过 | 通过 |

### 证据边界

- 这些地图仍是项目内置的**程序化仓储示意场地**，不是从真实仓库 CAD/BIM 或地图文件导入的生产地图。
- “真实感”指设施拓扑、通道、货架深度与视觉语义更接近仓储场景，不表示其尺寸和布局对应任何真实项目现场。
- 本轮没有新增 WinForms 自动化视觉回归测试；判断依据为四个场地与窄窗口的实际截图检查。

## 测试批次 #12 — UI 响应式布局与表格可读性优化

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-12-01 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、144 DPI（150% 缩放）；物理工作区 2560×1528 |
| 测试目标 | 高 DPI 下窗口边界完整；顶栏、侧栏与事件区随宽度调整；设置页支持宽屏双列；任务表按真实列显示 |
| 结论 | **构建通过，0 警告 0 错误；Core 单元测试 543/543 通过；四个视图与窄窗口均完成窗口级截图检查** |

### 执行结果

| 检查项 | 方法 | 实际结果 | 结论 |
|---|---|---|---|
| 解决方案构建 | `dotnet build RcsRobotSimulation.sln --no-restore` | 3 个项目成功，0 警告 0 错误 | 通过 |
| Core 单元测试 | `dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj --no-restore` | Failed 0、Passed 543、Skipped 0 | 通过 |
| 监控页完整可见 | 150% DPI 窗口捕获 | 顶栏操作组、地图、右侧车辆/任务/格口页签、事件流、图例与状态栏均在窗口内 | 通过 |
| 任务页列布局 | 150% DPI 窗口捕获 + UIA 检查 | 任务号、状态、起点、终点、车辆、耗时、周期分列显示；首列保留整行无障碍摘要 | 通过 |
| 统计页 KPI | 150% DPI 窗口捕获 | 四项 KPI 与右侧格口分流无换行、重叠或裁切 | 通过 |
| 设置页宽屏 | 150% DPI 窗口捕获 | 场地卡整行；车队与仿真参数双列；任务与显示整行 | 通过 |
| 设置页窄窗 | 1385×1050 窗口捕获 | 低于双列阈值后自动回退单列，控件无横向裁切 | 通过 |
| 窄窗顶栏与监控页 | 1385×1050 窗口捕获 | 品牌副标题隐藏、操作按钮完整；侧栏收窄，地图和运行记录仍可操作 | 通过 |
| 截图工具 DPI 一致性 | `tools/capture-ui.ps1`、`tools/shot-view.ps1` | 脚本先声明 DPI 感知；同一 PowerShell 会话连续调用不再发生互操作类型名冲突 | 通过 |

### 证据边界

- 本轮新增的是界面布局与显示修正，**没有新增 WinForms 自动化测试项目**。
- 上方“通过”仅表示本次实际捕获的窗口与检查项正常，不表示所有分辨率、缩放比例或交互路径均已自动覆盖。
- 任务表首列保留完整行摘要作为 `AccessibleName`，用于兼容既有 UIA 读取契约；该兼容性经 UIA 探针验证，但未把 `verify-m6-sorting.ps1` 的全流程验收纳入本轮。

## 测试批次 #11 — 手动长按前进改为滚动前视（续约下沉到仿真 tick）

| 项目 | 内容 |
|---|---|
| 测试日期 | 2026-11-27 |
| 测试环境 | Windows 11、`dotnet` 11.0.100、Debug 配置 |
| 测试目标 | 手动长按前进不再「一格一顿」：跨格保持速度连续；松键后只在有限视窗内刹停 |
| 结论 | **单元测试 528/528 通过**；编译 **0 警告 0 错误**；反向实验 **1 次，双向成立** |

### 三个数字必须分开表述

| 概念 | 数值 | 出处 / 含义 |
|---|---:|---|
| **实际测试用例数** | **528** | `dotnet test` 实测：通过 528、失败 0、跳过 0 |
| 本轮新增用例 | **9** | `ManualRunAndFleetGrowthTests` +6（净）、`AgvRobotTests` +3 |
| 已知未通过的专项判据 | 1 | `tools/verify-v3-path-stable.ps1`（历史遗留，本轮未处理） |

**`528/528 通过` 只描述单元测试，不含界面层。** 界面调用序列（按下登记窗口、松键撤销窗口）
本身仍无自动化判据，见下文「未验证项」。

### 单元测试执行结果

```
Passed! - Failed: 0, Passed: 528, Skipped: 0, Total: 528
```

编译 `dotnet build RcsRobotSimulation.sln --no-incremental` → **0 个警告、0 个错误**。

### 本轮改动的方法学说明：为什么续约下沉到 tick

原实现把续约放在界面每帧（`MainForm.RepeatHeldManualActions`），
但界面一帧可推进多个仿真 tick（`MaxCatchUpTicksPerLoop = 8`），也会掉帧或失焦。
按帧续约一旦漏拍，车就走完视窗停在格心，速度照样归零。

因此本轮把前视窗口存进 `RobotPlan.ManualForwardRun.LookaheadMeters`，
由 `FleetSimulation.Step()` 每 tick 调用 `RenewManualForwardLookahead` 续约。
界面只在按下时登记一次、松键时 `ReleaseManualForwardLookahead` 撤销一次。

### 本轮新增 / 改写的测试

| 测试文件 | 用例 | 覆盖重点 |
|---|---|---|
| `ManualRunAndFleetGrowthTests.cs` | `ManualForwardRun_RollingLookahead_KeepsSpeedAcrossCells`（改写） | **全程只调 `Step()`，一次不碰续约接口**；连走 ≥6 格、零中途停、峰值 > 1.49 m/s（越过单格三角曲线上限 1.483） |
| 同上 | `ManualForwardRun_RollingLookahead_StopsWithinWindowAndShrinksReservation`（新） | 松键后滑行 ≤ 视窗 + 一格；最终 Idle、速度 0、预约收缩为脚下 1 格 |
| 同上 | `ManualForwardRun_WithoutLookahead_StillMovesAboutOneCell`（新） | 点按只走约一格（0.55–0.825 m），落点 (10,6) |
| 同上 | `ManualForwardRun_BlockedWithWindow_ResumesWhenObstacleLeaves`（新） | 被挡停稳后窗口仍在；障碍移除后无需任何输入即可续行 |
| 同上 | `ManualForwardRun_FullyStoppedWithWindow_ResumesWhenObstacleLeaves`（新） | 更严：「已完全停稳（速度 0）+ 窗口保留」时障碍让开，走调度分支的重起步路径自动续行 |
| 同上 | `ManualForwardRun_RollingLookahead_StopsBeforeOccupiedCell`（改写为 tick 驱动） | 停在 (10,11)，(10,12) 不入预约 |
| 同上 | `ManualForwardRun_RollingLookahead_DoesNotCornerCutSideCell`（改写） | 停在 (21,11)；(22,11) 与 (21,12) 均不在预约内 |
| `AgvRobotTests.cs` | `ExtendCurrentMove_*`（3 项，沿用上一轮） | 保速度与已走距离、空闲时拒绝、非法距离抛异常 |

### 反向实验（本轮 1 次，双向均留证据）

| 步骤 | 操作 | 结果 |
|---|---|---|
| 1 | 注释掉 `Step()` 中的 `RenewManualForwardLookahead` 调用 | `ManualForwardRun_RollingLookahead_KeepsSpeedAcrossCells` **FAIL**（1 failed / 12 total） |
| 2 | 还原源码 + `dotnet build --no-incremental` | **全量 PASS** |

**步骤 2 必须强制重建**：本仓库已知增量构建会复用旧产物，还原后直接跑会得到假失败
（见 `DEVELOPMENT_PROGRESS` 与仓库记忆中的同类记录）。首次还原后不加 `--no-incremental`
确实复现了假失败，强制重建后转绿。

### 本轮发现并修复的串联缺陷

**提前收缩标志污染最终收缩**：被挡停稳时 `TryAdvanceDispatch` 会调
`ShrinkReservationToCurrentCell`，把 `ReservationShrunk` 置 `true`。
此后若障碍让开、车继续走完剩余视窗，最终停稳那次收缩会被该标志挡掉，
**整条走廊预约永久不被释放**。

处置：`TryExtendManualForward` 续约成功后把 `plan.ReservationShrunk = false` 复位。
该缺陷未被任何单元测试自然覆盖（需要「被挡 → 让开 → 长距离续行 → 停稳」的组合），
已由 `ManualForwardRun_BlockedWithWindow_ResumesWhenObstacleLeaves` 间接守住。

### 未验证项

| 项 | 为什么未验证 |
|---|---|
| 界面按键序列（按住 → 松键）实际行为 | `tests/` 不引用 WinForms；本轮未做窗口级脚本验证 |
| 手感（加速度滑杆与视窗大小 0.8 s 的配合） | 需人工观察；视窗秒数是经验值，未标定 |
| 高倍速（如 4×）下的持续行驶 | 单元测试用固定 0.05 s tick，未模拟 `MaxCatchUpTicksPerLoop` 多 tick 单帧 |
| ~~倒车长按~~ | **已失效**：本阶段机器人不支持倒车，`Move` 负距在构造处抛异常；退让改为掉头后前进 |

---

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
