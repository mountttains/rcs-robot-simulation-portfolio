# MOD-10 · EXEC · 路径执行

| 项 | 内容 |
|---|---|
| 上级设计 | ARCH-01 §3.5、ADR-0005（Provisional） |
| 成熟度 | 详细设计基线；ADR-0005 Provisional；活动路径、游标、段末与转向/位移阶段已迁入独立 `PathExecutionState`；通行申请、等待归因和死锁恢复仍在 FleetSimulation |
| 所属层 | L2 |

## 1. 模块速览

EXEC 接收已确认的格路径，持有活动路径与游标，逐段申请通行权并向 VEH 下发相对动作。

| 能力 | EXEC 负责 | 明确不负责 |
|---|---|---|
| 活动路径 | 接收、持有、取消和替换 | 搜索路径 |
| 段拆分 | 同向连续格合段、计算段末 | 决定业务优先级 |
| 通行申请 | 向 TRAF 提交段申请并消费结果 | 修改占用规则 |
| 动作规划与下发 | 规划先转向/后轴向位移，交给 VEH；等待动作完成 | 自行推进位姿 |
| 结果发布 | 到达、取消、阻塞、失败 | 更改任务生命周期 |

## 2. 职责与边界

负责：
- 持有活动路径、路径游标和当前直线段；
- 计算转向和位移；
- 向 TRAF 申请与释放通行资源；
- 处理等待、取消、到达和失败；
- 向 TASK 发布可读取的不可变执行结果。

不负责：
- 任务分配和优先级；
- 路径搜索算法；
- 交通仲裁规则；
- 直接修改机器人位姿；
- 回调 TASK。

上下游：

- 上游：TASK 移交已确认活动路径；SIM 在拍内调用执行推进；VIEW 可提交接管请求。
- 下游：TRAF 提供通行许可；VEH 执行底层动作；结果由 TASK 在后续拍主动读取。
- 当前实现中申请、等待、退让和动作下发都在 `FleetSimulation` 内。

信任边界：

- TASK 移交的是整条已确认路径，不是逐格询问。
- EXEC 不得读写 TASK 的生命周期字段，也不得回调 TASK。
- TRAF 的许可只代表资源可用；EXEC 仍需保证“未获许可不下发进入下一段”。
- VEH 不知道目标格和整条路径，EXEC 必须自行维护段边界和游标。

## 3. 当前实现

当前执行逻辑位于：

- `FleetSimulation.TryAdvanceDispatch`
- `FleetSimulation.IssueCommandForSegment`
- `PathExecutionState` 的活动路径、游标和当前段生命周期

已新增 `IPathExecutionPlanner` / `DefaultPathExecutionPlanner`，生产 `FleetSimulation` 通过该端口生成同向段与下一动作。
生产路径已由 `PathExecutionState` 复制接收不可变活动路径，并独占游标、段末、转向前和位移执行中标志；
通行申请、等待归因、退让和死锁状态仍在 `FleetSimulation.RobotPlan`，尚未完成 C2 的全部状态迁移。

当前代码分布：

| 责任 | 当前承载位置 | 性质 |
|---|---|---|
| 活动路径与游标 | `PathExecutionState.ActivePath` / `PathIndex` | **已独立，已接入生产路径** |
| 当前段生命周期 | `PathExecutionState.BeginSegment` / `MarkTurning` / `MarkMoving` / `CompleteSegment` | **已独立，已接入生产路径** |
| 阶段意图移交 | `TaskExecutionHandoff` + `ITaskExecutionCommandPort`；`FleetTaskExecutionPort` 兼容调用 SetGoal | **第一层已接入；整条路径移交未完成** |
| 找同向直段 | `DefaultPathExecutionPlanner.PlanSegment` | 已独立为可注入端口，由引擎消费 |
| 通行申请 | `FleetSimulation.TryAdvanceDispatch` | 执行与交通消费同处 |
| 转向前进 | `DefaultPathExecutionPlanner.PlanNextCommand` + `FleetSimulation.IssueCommandForSegment` | 规划已独立；下发与计划状态仍由引擎执行 |
| 等待归因 | `RobotPlan.WaitingFor` / `BlockedCell` | 交通与执行状态混存 |
| 到达收尾 | `TryAdvanceDispatch` / `ShrinkReservationToCurrentCell` | 执行逻辑在引擎 |
| 同向段与动作规划 | `Simulation/PathExecutionPlanner.cs` | **已独立并接入生产** |
| 人类可读完整指令计划 | `RouteCommandBuilder` | 有测试；生产执行使用段级规划端口 |

这组事实说明当前系统具备执行行为，但没有满足目标职责边界。

## 4. 目标设计

| 组件 | 职责 |
|---|---|
| `PathExecutionController` | 单机器人活动路径与段生命周期 | **部分实现**：状态容器已独立；协调器/控制端口尚未建立 |
| `SegmentPlan` | 同向连续格、转向、预约范围 |
| `ExecutionOutcome` | 到达、取消、阻塞、失败分类 |
| `CommandDispatcher` | 向 VEH 下发相对指令 |

目标组件关系：

```text
TASK --活动路径移交--> EXEC
SIM  --拍内推进------> EXEC
EXEC --段申请/释放---> TRAF
EXEC --Turn/Move-----> VEH
EXEC --不可变结果----> TASK 后续读取
```

组件约束：

- `PathExecutionController` 每台机器人最多一个实例，持有该车唯一活动路径。
- `SegmentPlan` 只描述一段同向连续格，不承载任务优先级。
- `CommandDispatcher` 在下发前检查 VEH 是否空闲。
- `ExecutionOutcome` 不带任务状态，只带执行事实。

## 5. 核心契约

活动路径：
- 完整格序列；
- 当前格与游标；
- 所属机器人编号；
- 目标格。

执行结果：
- `Arrived`
- `Cancelled`
- `Blocked`
- `Failed`

### 5.1 活动执行状态

| 状态 | 含义 | 允许动作 |
|---|---|---|
| `Idle` | 无活动路径 | 接收新路径 |
| `PlanningPending` | 目标已确认，等待路径 | 不推进 |
| `AwaitingReservation` | 有路径，等待下一段申请 | 申请、取消 |
| `Waiting` | 申请被拒，等待阻塞解除 | 重试、取消 |
| `Turning` | 当前段已获准，VEH 正在转向 | 等待动作完成 |
| `Moving` | 当前段已获准，VEH 正在位移 | 等待动作完成、安全停止 |
| `Finishing` | 路径已完成，等待收尾快照 | 释放多余预约 |
| `Terminal` | 到达、取消或失败已发布 | 等待清理或新路径 |

段生命周期：

```text
Unrequested -> Requesting -> Granted -> Turning -> Moving -> Completed
                     |          |          |         |
                     +----------+----------+---------> Waiting / Cancelled / Failed
```

### 5.2 输入与输出

| 输入 | 必填 | 约束 |
|---|---|---|
| 机器人编号 | 是 | 存在且未被其他活动路径占用 |
| 活动格路径 | 是 | 非空、四邻接、端点与请求一致 |
| 当前位姿 | 是 | 操作层 `RobotTrack.TrackedPose` |
| 通行结果 | 执行期 | 含授予、阻塞方和阻塞格 |
| 控制命令 | 否 | 取消、手动接管、安全停止 |

| 输出 | 含义 |
|---|---|
| `Arrived` | 已完成整条活动路径并处于目标格 |
| `Cancelled` | 已在安全点停止并完成资源释放 |
| `Blocked` | 当前持续等待，附直接阻塞方和阻塞格 |
| `Failed` | 路径或动作无法继续，附稳定失败分类 |
| `Progress` | 当前格、路径游标、段末和等待 tick |

## 6. 核心流程

### 6.1 接收路径

1. TASK 在 SIM 驱动阶段内提交整条路径。
2. EXEC 校验路径非空、四邻接、首格与当前所属格兼容。
3. 若上一条活动路径未取消，拒绝覆盖或先完成受控取消。
4. 建立新游标和空段状态。
5. 发布 `PATH_ACCEPTED`，不改变任务状态。

### 6.2 推进一段

1. SIM 在当前拍调用 EXEC 的单车推进入口。
2. EXEC 读取最近一次只读位姿并同步游标。
3. 当前段未申请时，计算从游标开始的同向连续格段。
4. 将包含当前格的段序列提交 TRAF。
5. 获拒时记录阻塞方、阻塞格和等待起始时刻，返回 `Blocked`。
6. 获准时进入 `Granted`，根据朝向决定先转向还是直接位移。
7. VEH 非空闲时不下发新指令。
8. 转向完成后在后续拍下发位移；单槽语义禁止同拍连发两类动作。
9. VEH 完成后同步实际位置和游标，释放新持有集合中不再需要的旧格。

### 6.3 到达

1. 游标到达路径末格且 VEH 已空闲。
2. 以实际推算位姿确认目标格，不以“指令已下发”确认。
3. 将交通持有收缩到当前格。
4. 清理活动路径与段状态。
5. 发布不可变 `Arrived` 结果。

### 6.4 取消

1. 收到取消请求后停止接受新的段申请。
2. 若车辆已获批并在运动，选择当前段内可安全停稳点。
3. 等待 VEH 停止或达到显式超时。
4. 释放除当前落脚格外的预约。
5. 发布 `Cancelled`。
6. 任务终态仍由 TASK 决定，EXEC 不自行标记任务取消。

### 6.5 人工接管

1. VIEW 提交人工接管意图，SIM 在拍内转交指挥层。
2. 指挥层判断任务是否允许暂停、取消或拒绝接管。
3. 若允许，EXEC 停止自动动作并清空活动路径。
4. 释放自动路径预约，保留机器人当前落脚格。
5. 人工动作完成后再交由 EXEC 或 TASK 决定恢复、重新规划或结束。

## 7. 关键机制

- 指令单槽覆盖，不能同时下发转向与位移。
- 逐段预约，申请与释放必须保持当前格连续。
- 等待不是任务失败。
- 路径既定，不由 UI 每帧重算。
- 取消时应在安全停稳点收尾。

关键顺序：

1. 先申请并取得新段，再释放不再需要的旧格。
2. 先确认 VEH 空闲，再下发新动作。
3. 先完成转向，再下发直线位移。
4. 先以实际位姿确认到达，再发布 `Arrived`。
5. 先停止仍在执行的旧自动动作，再清理旧活动路径与预约，最后接收同车新路径。

非本模块机制：

- 路径如何生成属于 PLAN。
- 哪些格可授予属于 TRAF。
- 相对动作如何积分属于 VEH。
- 任务应暂停、取消还是重派属于 TASK。
- 运行拍何时推进、如何发快照属于 SIM。

## 8. 不变量与失败语义

- 未取得许可不得进入下一格。
- 已下发位移仍在执行时，不得先清空活动路径并释放其支撑预约。
- 活动路径只能有一个所有者。
- 游标不得越过未完成段。
- 到达结果必须基于实际位姿，而非指令已下发。
- EXEC 不得修改任务生命周期状态。

| 编号 | 不变量 | 守护方式 | 证伪判据 |
|---|---|---|---|
| INV-E1 | 每台机器人最多一条活动路径 | 单车控制器唯一实例 | 同车存在两个活动游标即失败 |
| INV-E2 | 未获 TRAF 授予不得下发进入新段的动作 | 段状态机 | 未授予时 VEH 收到新 Move/Turn 即失败 |
| INV-E3 | 同一时刻 VEH 最多执行一条动作 | 空闲检查与单槽 | 连续下发且首条被覆盖即失败 |
| INV-E4 | 一次只执行转向或位移之一 | 段阶段机 | 同 tick 两个增量非零即失败 |
| INV-E5 | 游标单调且不越过未完成段 | 实际位置同步 | 未到段末就移动到后续段即失败 |
| INV-E6 | 取消与失败后释放多余预约 | 清理矩阵 | 持有格残留超过当前落脚格即失败 |
| INV-E7 | `Arrived` 只在目标格且动作空闲时发布 | 到达检查 | 指令下发阶段即发布到达即失败 |
| INV-E8 | EXEC 不反向调用 TASK | 依赖方向 | EXEC 持有 TASK 引用或回调即失败 |
| INV-E9 | 等待时保留当前落脚格 | 拒绝分支单格重占 | 被拒后该车不再持有当前格即失败 |

失败分类：

| 分类 | 含义 | 任务层可采取的处置 |
|---|---|---|
| `PATH_INVALID` | 路径为空、不连续或现场不兼容 | 重新规划或任务失败 |
| `RESERVATION_REJECTED` | 正常交通等待 | 保持任务执行中，等待或取消 |
| `BLOCKED_TIMEOUT` | 同一阻塞长期不变化 | 重规划、人工处置或失败 |
| `MOTION_FAILED` | VEH 无法继续执行动作 | 安全停止并告警 |
| `STATE_INCONSISTENT` | 游标、位姿或权限不一致 | 进入故障态 |
| `CANCELLED` | 明确取消 | TASK 决定终态 |

## 9. 参数、事件与指标

- 当前段、段末、等待 tick、阻塞方、阻塞格。
- 事件：段申请、授予、等待、重试、取消、失败、到达。
- 指标：执行耗时、等待时间、预约拒绝次数。

参数来源：

| 参数 | 用途 | 当前性质 |
|---|---|---|
| 段预约粒度 | 整段或视窗 | ADR-0003 Provisional |
| 等待停滞阈值 | 非环阻塞判定 | 经验值，无标定 |
| 动作完成超时 | VEH 长时间不空闲 | 目标参数，当前无独立实现 |
| 安全停稳点规则 | 取消时停车位置 | 待决策 |

建议事件：

- `PATH_ACCEPTED`
- `SEGMENT_REQUESTED`
- `SEGMENT_GRANTED`
- `SEGMENT_REJECTED`
- `SEGMENT_TURN_STARTED`
- `SEGMENT_MOVE_STARTED`
- `SEGMENT_COMPLETED`
- `EXECUTION_BLOCKED`
- `EXECUTION_CANCELLED`
- `EXECUTION_FAILED`
- `EXECUTION_ARRIVED`

建议指标：

- 活动路径长度、段数和折角数。
- 每段申请次数、拒绝次数和等待 tick。
- 每段转向时长、位移时长和空闲间隙。
- 到达、取消、失败和阻塞超时次数。
- 同一活动路径的重复申请与实际动作序列。

## 10. 当前差距

| 差距 | 性质 |
|---|---|
| 执行、交通、死锁状态集中在 `FleetSimulation` | 职责混合 |
| `RouteCommandBuilder` 与实际执行拆段逻辑重复 | 双实现风险 |
| 活动路径/游标/段末与转向/位移标志已由 `PathExecutionState` 持有 | **第一批状态迁移完成** |
| TASK→EXEC 目前移交阶段目标而非已确认整条路径 | **过渡缺口** |
| 段与动作规划已通过可注入端口独立 | 已实现并接线 |
| 执行结果没有独立端口 | 目标设计未实现 |
| 游标同步与段结算已有独立状态方法与 Core 判据 | **已实现（简单状态机）** |
| 取消时安全停稳点未定义 | 待决策 |
| 人工接管没有任务级暂停状态 | 与 TASK 共同缺口 |
| “请求阻塞”与“任务失败”在事件层未分离 | 可观测性缺口 |

## 11. 测试矩阵

| 判据 | 应验证内容 | 反向实验 | 当前情况 |
|---|---|---|---|
| EXEC-T01 单调执行 | 游标只随完成段前进 | 跳过未完成段 | `PathExecutionStateTests` 覆盖段完成结算、拒绝自动后退和显式恢复后退 |
| EXEC-T02 多折角 | 每折角先停转、再位移 | 同 tick 连发转向与位移 | 引擎行为存在；专项判据需核对 |
| EXEC-T03 通行门禁 | 未授予不下发新段动作 | 去掉授权检查 | 引擎内间接覆盖 |
| EXEC-T04 等待归因 | 每次拒绝有阻塞方与阻塞格 | 只返回布尔失败 | 当前部分实现 |
| EXEC-T05 到达判定 | 实际位姿到达后才发布结果 | 按指令下发判定到达 | 引擎内部分覆盖 |
| EXEC-T06 取消收尾 | 停稳、释放多余预约、保留落脚格 | 取消后残留整条走廊预约 | 当前无独立 EXEC 判据 |
| EXEC-T07 单车唯一路径 | 同车第二路径被拒绝或替换前先取消 | 创建两个游标 | 当前状态结构天然唯一，独立模块目标待建 |
| EXEC-T08 指令序列一致 | `RouteCommandBuilder` 与实际执行产生等价动作 | 两实现继续漂移 | 3 条固定路线已比较动作类型顺序与最终位姿；完整场景/交通上下文未覆盖 |
| EXEC-T09 不回调 TASK | 静态检查依赖方向 | EXEC 持 TASK 回调 | 目标架构判据未建立 |

“引擎内间接覆盖”不等于 EXEC 契约已满足；独立模块落地后需把这些判据迁移到模块边界。

## 12. 待决策与代码索引

- ADR-0005 由 Provisional 升级需执行一致性实验。
- EXEC 是否独立端口见 Q16。
- 人工直连归属见 Q17。
- 取消时的停稳点：本拍末、当前格心或最近安全点。
- 活动路径替换是否允许原子覆盖，还是必须先取消完成。
- 代码位置：`src/RobotSim.Core/Simulation/FleetSimulation.cs` 的 `TryAdvanceDispatch`、`FindStraightSegmentEnd`、`IssueCommandForSegment`、`SyncPathIndexToPosition`、`ShrinkReservationToCurrentCell`、`ArriveFromManualDirect`。
- 指令计划代码位置：`src/RobotSim.Core/Pathfinding/RouteCommandBuilder.cs`。
