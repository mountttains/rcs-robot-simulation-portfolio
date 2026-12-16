# MOD-04 · TRAF · 多机器人交通控制

| 项 | 内容 |
|---|---|
| 文档编号 | MOD-04 |
| 上级文档 | `docs/01-architecture/RCS系统总体设计方案.md` §4.4、§5.5、§5.6、§6.5（ARCH-01） |
| 所属层 | L2 决策层 |
| 状态 | 生效中。一格一主、原子授予、TRAF独占写等结构约束为已确认设计；ADR-0034/0058/0059 在声明范围 Accepted 并进入排序应用生产默认。死锁恢复阈值、多域组合与其它候选仍为Provisional/Proposed/Rejected，引用时必须限定范围 |
| 不在本文范围 | 算法选型比较数据（`adr/`、`04-validation/`）、代码逐项清单（`03-implementation/`）、测试执行结果（`06-testing/`） |

> 代码级细化见 [MOD-CODE-01 §3.4 TRAF](12-模块设计与当前代码映射.md#traf)。

## 1. 模块速览

一句话职责：**仲裁「谁可以占哪几格」，维护占用与等待关系，并对无法自行解开的等待给出可观测的处置信号。**

| 项 | 内容 |
|---|---|
| 模块状态 | 存在运行期生效的实现（`FleetSimulation.Step` 每拍调用），但**职责归属未按目标设计落地**：仲裁之外的恢复编排、安全格判定、看门狗全在引擎内 |
| 主要实现类 | `TrafficController`（裁决 + 占用与等待状态）、`GridReservationTable`（格 → 主人）、`DeadlockRecoveryPolicy`（受害者选择）、`IntersectionMap`（路口识别，零消费者） |
| 恢复与看门狗实现位置 | `FleetSimulation.PlanDeadlockRecovery`、`TryAdvanceRetreat`、`CompleteRetreat`、`FailRobot`、`EnforceBlockedStallWatchdog`、`EnforceCycleStallWatchdog` |
| 主要测试文件 | `TrafficControllerTests`、`DeadlockRecoveryTests`、`DeadlockRecoveryPolicyTests`、`BlockedStallTests`、`ManualCommandArbitrationTests`、`FleetSimulationTests`、`ReservationWindowExperimentTests` |
| 相关 ADR | ADR-0003（**Provisional**）仲裁策略；ADR-0004（**Provisional**）死锁检测与恢复；ADR-0019（**Proposed**）退让后活锁屏障；ADR-0005（**Provisional**）申请方归 EXEC；ADR-0007（**Provisional**）端口形式；ADR-0034/0058/0059（**Accepted**，排序应用受控准入/批次推进/失败收窗）；ADR-0061（**Proposed**）多域组合；ADR-0047/0055/0056/0060 有限豁免相关为 Rejected/Paused |
| 成熟度基线 | 「一格一主」「原子授予」「先落表后释放」等结构性约束可作准入门禁；策略选择、恢复规则、全部阈值不可作为选型依据 |

## 2. 职责与边界

| 负责 | 成熟度 | 明确不负责 | 理由 |
|---|---|---|---|
| 受理通行申请，给出授予或拒绝 | 已确认设计 | 业务任务分配与优先级 | 不知道任务；引入优先级需先解决饥饿（ADR-0003 R3） |
| 拒绝时给出**阻塞方 + 阻塞格**，不得只给「失败」 | 已确认设计（ARCH-01 §6.5、REQ-011） | 移动任何机器人 | 只产出「许可」这一事实，位移由 VEH 在 SIM 编排下完成（ARC-018） |
| 维护占用表：格 → 当前唯一主人 | 已确认设计 | 路径规划或判断路径合理性 | 不感知 PATH 存在（ARC-002） |
| 维护等待关系：等待者 → 直接阻塞者 | 已确认设计 | 决定死锁解除的业务后果 | 只按规则选受害者，不评估延误了哪个任务 |
| 检出等待图中的环并给出环内成员 | 已确认设计（REQ-013） | 决定何时申请下一段 | 属 EXEC（ADR-0005 §8.2，**Provisional**）；TRAF 只回答「这一次给不给」 |
| 对「长时间无法推进」给出判定，不允许静默卡死 | 已确认设计（A9、REQ-016） | — | — |
| 按既定规则选出受害者与退让目标格 | 暂定采用（ADR-0004 §6.2，**Provisional**） | — | — |

**上下游**：主要上游（申请方）为 **EXEC**（逐段申请、报告不再需要的旧格、请求收缩或释放）——暂定采用（ADR-0005，**Provisional**），**当前实现中该职责在引擎内**；SIM 只决定「本拍何时进入仲裁阶段」；VIEW / STAT 只读；下游为 MAP（只读几何）与自身占用表。TASK 与 SIM **都不是**调用方：前者会迫使任务状态机承载「申请被拒」等执行态（与 ARCH-01 §6.3 白名单冲突），后者会迫使引擎理解「段」与「活动路径」（与 ARCH-01 §4.6 冲突）。

**信任边界**：申请内容合法性由申请方保证（按行进顺序、含当前格、格在可通行集合内），TRAF 只做占用冲突判定、不校验几何；只有 TRAF 写占用表，其他模块经快照或只读视图读取（A12）；非法输入（重复格、非连通序列、起点不在持有集合内）**未定义处理规则**（§12.2 U-03）。

> 两个易错边界：（1）TRAF 是**裁决者不是门禁**——「未获许可不得下发位移」由申请方的段生命周期保证（ARCH-01 §6.9），TRAF 无法拦截指令；（2）TRAF 只产出**退让意图**（谁退、退到哪、首步落点），位移必须由实体层真实执行，改成「改标志位」即违反 INV-T8。

## 3. 当前实现组件与代码映射

| 组件 / 成员 | 职责 | 代码位置 | 性质 |
|---|---|---|---|
| `GridReservationTable._owners` | 格 → 主人（`Dictionary<GridPosition,string>`） | `Traffic/GridReservationTable.cs` | 状态存储 |
| `GridReservationTable.GetOwner` / `IsFree` / `OccupiedCount` / `TryReserve` / `Release` / `Clear` / `GetCellsOwnedBy` | 查询；落表（他人占用返回 `false` **不覆盖**，自己重复占用返回 `true`）；按身份校验释放；清空；按主人反查（**无调用点**，D-15） | 同上 | 契约实现 |
| `TrafficController._table` / `_intersections` / `_holds` / `_waitFor` | 占用表、路口句柄、持有集合、等待边 | `Traffic/TrafficController.cs` | 状态存储 |
| `TrafficController.TryReserve(robotId, segment)` / `TryReserve(robotId, segment, recordWaitRelation)` | 仲裁入口（两参重载转三参，默认 `true`）；全量预检 → 全量落表 → 换约释放 → 清等待边；重复格只保存一次持有记录，手动通道被拒时清除旧等待边 | 同上 | 契约实现 + 核心算法 |
| `ITrafficPolicyBatchReservation.TryReserveBatch` | 可选事务入口，供批量目标提交；先检查全部请求的连续性与占用，任一失败不改变持有格、等待边或版本；成功后一次提交全部换约并只推进一次版本 | `Traffic/ITrafficPolicy.cs`、`Traffic/TrafficController.cs` | **已开发未验证；批量候选专用** |
| `ITrafficPolicyCheckpoint` | 可选执行现场检查点端口；保存每台车的持有格、等待者和阻塞方集合、交通版本。默认 `TrafficController` 要求目标策略处于“每车仅持当前格”的新场景，完整预检后原子重建占用表、持有索引和等待边；设备命令与运行中物理进度由独立机器人物理检查点保存，自定义策略未实现本端口时执行检查点回退为重新规划 | `Traffic/ITrafficPolicy.cs`、`Traffic/TrafficController.cs` | **已开发未验证；只负责交通现场** |
| 批量预约结果契约 | 成功结果必须无失败索引和失败原因，恰好推进一次 `Revision`，每个请求持有格收敛到请求集合且请求机器人不再有等待边；拒绝必须指向请求集合内索引、携带对应机器人有效的非 Granted 原因，且不得改变 `Revision`、持有格或完整等待边。Fleet 在消费结果或执行目标副作用前统一验收 | `Traffic/ITrafficPolicy.cs`、`FleetSimulation.ApplyBatchPathGoals` | **已开发未验证** |
| 策略身份 | 可选 `ITrafficPolicyIdentity.PolicyId`；内置控制器提供稳定标识，实验记录和故障证据经 `TrafficPolicyIdentity.Describe` 归一化，未实现端口的策略回退类型名 | `Traffic/ITrafficPolicy.cs`、`SortingScenario` | **已开发未验证** |
| `ReservationOutcome` / `ReservationResult` | 三取值结果 + 阻塞方 + 阻塞格 + `IsGranted`；枚举从 1 开始编号，使值类型 `default` 的零值成为未定义结果，不能被误判为 `Granted` | 同上 | **契约实现；零值门禁已开发未验证** |
| `TrafficController.GetHeldCells` / `GetHeldCellsCopy` / `GetWaitForEdgesCopy` / `Release` / `BreakReservation` / `Reset` / `Table` / `HoldingCount` | 零拷贝持有视图 / 跨线程副本 / 确定性等待边副本；释放并清等待边；转调释放；场景重置；诊断只读属性 | 同上 | 契约实现 + 可观测性 |
| `TrafficController.FindDeadlockCycle` + `WalkForCycle` | 沿等待图走，起点按 `StringComparer.Ordinal` 升序 | 同上 | 算法实现 |
| `IntersectionMap.IsIntersection` / `CountWalkableNeighbors` | 可通行邻格数 ≥ 3 判为路口 | `Traffic/IntersectionMap.cs` | **零消费者**（唯一入口 `TrafficController.RequiresExclusiveReservation` 在 `src/` 无调用点） |
| `IDeadlockVictimPolicy` + `ConfiguredDeadlockVictimPolicy` + `DeadlockVictimRule` | 从 `RecoveryCandidate` 列表选受害者；默认适配器保持既有规则，Fleet 构造注入。请求校验候选编号唯一性、非负上下文、当前 tick 边界、环成员唯一性及候选属于环；注入策略只能返回请求中的原始候选或 null | `Traffic/DeadlockRecoveryPolicy.cs`、`FleetSimulation` | 契约实现 + 默认可替换策略；新增校验为**已开发未验证** |
| 死锁受害者策略身份 | 可选 `IDeadlockVictimPolicyIdentity`；内置配置策略提供稳定标识并附加实际 `VictimRule`，实验与故障证据记录实际实现，自定义策略未提供身份时回退类型名 | `Traffic/DeadlockRecoveryPolicy.cs`、`FleetSimulation` | **已开发未验证** |
| `RobotTaskPriorityLookup` | 只读查询机器人当前非终态任务优先级；默认返回 0，生产场景从 `SortingDispatcher` 接线 | `Traffic/DeadlockRecoveryPolicy.cs`、`SortingDispatcher.GetAssignedTaskPriority` | 决策上下文端口 |
| `RecoveryCandidate` / `DeadlockRetreatState` | 受害者候选；Fleet 填充等待时长、剩余路径、退让风险、任务优先级、当前调度顺序和实际持有预约格数。已选退让的目标格、首步和重规划要求由 EXEC 状态持有 | `Traffic/DeadlockRecoveryPolicy.cs`、`FleetSimulation.PlanDeadlockRecovery`、`Simulation/PathExecutionState.cs` | 契约实现；调度与预约字段为只读实验上下文 |
| `FleetSimulation.PlanDeadlockRecovery` | 检出环 → 筛候选 → 选受害者 → 置退让意图 → 超限转失败；恢复尝试计数耗尽时在任何新退让意图前转局部失败态 | `Simulation/FleetSimulation.cs` | **越界实现；新增计数耗尽边界未验证** |
| `TryFindRetreatTarget` / `IsRetreatCellBlocked` / `IsRetreatCellFree` / `CollectCycleRemainingCells` / `IsOnRouteAhead` / `IsAdjacent`；`TryAdvanceRetreat` / `AbortRetreat` / `FindPreviousCellOnRoute` | 安全格判定（两档优先级）；逐格退让、朝向处理、放弃 | 同上 | 越界实现（目标属 EXEC + VEH） |
| `CompleteRetreat`；`PathExecutionController.TryShrinkReservationToCurrentCell`；`EnforceBlockedStallWatchdog` / `EnforceCycleStallWatchdog` / `FailRobot` | 游标回退；到达/收尾请求收缩单格并维护幂等状态；非环阻塞判停 / 环内淤积判停 / 停机转失败态 | 同上 / `Simulation/PathExecutionController.cs` | 收缩请求已属 EXEC；退让与看门狗仍越界 |
| `DeadlockRecoveryState.PostRetreatBarrier` / `RetreatReentryAvoidance` / `FleetSimulation.TryHoldForPostRetreatBarrier` | 退让时记录原阻塞格与阻塞方，并把环内同伴当前持有格/剩余路径记录为有界重入强代价；退让完成后等待阻塞关系解除，达到上限或阻塞方离开后恢复 | `Simulation/DeadlockRecoveryState.cs`、`FleetSimulation.PlanDeadlockRecovery/PlanPath/TryAdvanceDispatch` | 排序应用暂定启用 60 tick；历史 300 tick 候选有回退，完整组合尚待跨场地实验 |
| `FleetSimulation.TryAdvanceDispatch` → `PathExecutionController.TryReserveNextSegment` | Fleet 决定本拍推进时点并映射运行状态；EXEC 控制器完成段规划、TRAF 申请、等待归因和授予后的段登记 | 同上 / `Simulation/PathExecutionController.cs` | D-01 的申请链已部分迁入 EXEC；设备下发仍由 Fleet 编排 |
| `FleetSimulation.RobotPlan` | 当前只组合 `DispatchState`、`PathExecutionController` 和 `DeadlockRecoveryState`；原执行、等待、人工与恢复字段已迁入各自状态对象 | 同上 | D-02 已显著收敛；Fleet 编排职责仍待继续拆分 |
| `FleetSimulation.Step` | 拍内顺序：非环看门狗 → 恢复决策 → 全部调度（含退让后屏障）→ 续约 → 全部 `Advance` | 同上 | 编排 |
| `PutManualCommand` / `TryReserveManualStep` / `StartManualDirectMove` / `PutManualForwardRun` / `TryExtendManualForward` | 人工通道，全部传 `recordWaitRelation: false` | 同上 | **唯一隔离点** |
| `AgvSnapshot` / `FleetSnapshot` / `DeadlockRecoveryCount` / `DeadlockAutoRetryCount`；`FleetTuningOptions`；`TryReplanAroundBlockage` / `CollectBlockedCells` / `IsDifferentRoute` | 对外快照与累计计数；八个参数 + `Default` / `EfficiencyFirst` / `WithSlidingWindow`；阻塞超阈值后换路（**无调用点**，D-11） | 同上 / `Simulation/FleetTuningOptions.cs` | 可观测性 / 参数 / 死代码 |

TRAF 是交通状态域的唯一写者（A11/A12）：格归属、持有集合、等待边由 TRAF 独占写。等待起始时刻、阻塞格起始时刻、到达/失败结果、人工目标、手动前视和活动退让计划已由 `PathExecutionState` 持有；退让次数、冷却截止、死锁环计时和死锁重试时间由 Fleet 持有的 `DeadlockRecoveryState` 保存。机器人位姿属 VEH，TRAF 不需要它，但当前安全格判定读了位姿（D-05）。

`DeadlockRecoveryState` 已开发（未验证）负 tick、时间倒退、冷却饱和边界校验和自动重试原子入口；自动重试的冷却判断、恢复尝试重置与环清理由状态所有者完成，该加固不改变恢复阈值或受害者选择。
新目标、人工接管、单机停止和全队停止使用 `ResetForNewContext` 完整清除恢复尝试、退让冷却、环起点和失败重试截止；普通环结束仍只清环起点。该边界已开发未验证。

### 3.1 当前生产交通准入层（2026-12-16）

下列策略位于 TRAF 独占所有权之上或其装饰边界内，不改变“一格一主”：

| 组件 | 职责与约束 | 当前资格 |
|---|---|---|
| `DynamicTrafficBatchProgressionTrafficPolicy` | 对受控瓶颈域内的初始与滚动申请先取得批次/方向提案，再调用真实TRAF；拍末以真实位置与owner确认推进；回退只撤销派生合同 | **Accepted**；排序应用分拣中心20–60车默认，范围外回退 |
| `BlockedRequesterTailShrinkTrafficPolicy` | 新段被真实占用拒绝时仅收缩申请者自身未进入尾部到当前格；不授他人、不删当前格/等待边；资格抑制计数进入指标 | **Accepted**；20车原规则、30–50车叶等待者、60车闭合互等阻塞方 |
| 方向/入口 claim | 只有旧方向仍有待推进提案或活动claim时约束相反入口；claim属于准入事实，不增加空间owner | ADR-0058 Accepted 范围：40/50/60车 |
| `CompositeDynamicTrafficBatchProgressionTrafficPolicy` | 多个互不重叠域共享同一TRAF，每域独立合同；跨域申请写入前拒绝；观察/回退/联合检查点覆盖全部域 | ADR-0061 **Proposed**，未生产装配；50车双域试点无效率收益 |
| `ScenarioTuningOptions.FixedLaneExemption` | 硬单向上的有限反向许可实验；当前不进入生产 | **Rejected／用户暂停**，默认关闭 |

生产资格以 [`交通候选生产资格清单.md`](../05-progress/交通候选生产资格清单.md)、ADR-0058/0059及实验CSV为准。TRAF模块文档不复制6000/12000 tick性能数值；旧需求感知窗口、物理交接、前缀释放和其它失败候选仍默认关闭。

## 4. 目标设计组件与依赖

| 组件 | 职责 | 状态 |
|---|---|---|
| 占用表 / 持有索引 / 等待关系 | 格 → 主人映射；申请方 → 持有格段（换约时算可释放旧格）；等待者 → 直接阻塞者（含阻塞格归因） | **当前存在**（`GridReservationTable`、`_holds`、`_waitFor`） |
| 仲裁器（P-04） | 命名接口：受理一次申请，输出授予或拒绝 + 归因；失败语义含被占用 / 已持有 / 越界 | **部分实现**：`ITrafficPolicy` 已可由 `FleetSimulation` 注入；默认 `TrafficController` 中的 `TryReserve` 仍集中实现具体仲裁 |
| 环检测器（P-05） | 命名委托：读等待关系视图，输出一个环或空 | **目标设计（未实现）**：当前是 `TrafficController` 公开方法，无替换点 |
| 恢复决策器（P-06） | 单方法接口：从候选集选出受害者 | **已实现端口与生产注入**：`IDeadlockVictimPolicy` 接收候选与环的只读快照，默认适配器保持既有规则；Fleet 在写执行状态前校验策略返回值为请求内候选。请求与返回契约加固为**已开发未验证**，候选集构造和退让编排仍由 Fleet 负责 |
| 停滞判定组件 | 依「阻塞格是否变化」「是否持续在环内」累计时长并给出判定 | **目标设计（未实现）**：当前为引擎内两个私有方法 |
| 装配注入点 | 由装配根注入仲裁 / 检测 / 恢复实现 | **目标设计（未实现）**（A1/M1 不符合） |

依赖方向（目标）：TRAF → MAP（只读几何）；TRAF **不依赖** PLAN / VEH / TASK / SIM。当前 `PathExecutionController` 依赖 TRAF 端口，`FleetSimulation` 同时依赖 TRAF 与 `Pathfinder`，恢复编排与设备副作用仍耦合在同一类内。

端口共同约束（可直接执行，不待实验）：不得以枚举成员固化实现名（V-1）、不得出现协议 DTO（V-2）、集中落位且不形成 L1 → L2 反向依赖（V-3）、核心库禁止用配置选择实现（V-4）、替换不得改变调用方代码（V-5）、所有实现跑同一组契约测试（V-6）。替换时必须同时重评：换仲裁粒度 → 死锁形态与频率、恢复策略、等待策略五维取值、申请方段粒度；换检测算法 → 「一次只报一个环」是否仍成立、检测开销；换恢复规则 → 退让幅度假设与安全格判据。

当前替换点盘点：交通策略已有 `ITrafficPolicy` 构造注入点，路径规划已有 `IPathPlanner` 构造注入点，死锁受害者选择已有 `IDeadlockVictimPolicy` 与只读任务优先级、当前调度顺序和持有预约格上下文。受控瓶颈与失败收窗已在声明范围达到生产效率资格；其它死锁/调度候选和历史豁免仍保留各自反例。所有策略共享同一 TRAF 独占真值，不以策略数量替代跨场景正确性证明。

## 5. 核心数据结构与契约

| 契约 | 内容与约束 | 成熟度 |
|---|---|---|
| 通行申请 | 申请方标识；格序列按行进顺序且**必须含当前所站格**（否则换约会短暂失去立足点，ARCH-01 §6.5）；是否记录等待关系必须显式给出（自动 `true`，人工 `false`）；空序列视为无占用需求、直接授予、零状态变更；新增负格坐标显式拒绝（已开发未验证），重复格仍按既有语义只保存一次。批量候选使用独立可选事务端口，要求请求机器人唯一且失败全批零副作用 | 已确认设计 + 已开发未验证的畸形输入拒绝与批量事务边界 |
| 仲裁结果 | `Granted`（每格已归申请方）/ `BlockedByOccupancy`（至少一格归他人，结果**一格未拿**，附 `BlockingRobotId` + `BlockingCell`）；已删除无产出路径的 `AlreadyHolding`（D-04）。`ReservationResult` 是 `readonly record struct` + 只读 `IsGranted`；接受枚举从 1 开始编号，`default` 不再等于授予。EXEC/Fleet 已开发（未验证）结果结构校验：未知枚举、占位拒绝缺少非自身阻塞方/格、Fleet 未知阻塞机器人、越界或不可通行阻塞格、阻塞方/格主人不一致、非占位结果携带阻塞归因均拒绝。硬要求：拒绝必须**原子**、必须**可归因**、结果**不可变**（REQ-003） | 前两者已确认；替换策略返回值与零值门禁已开发未验证 |
| 占用查询 | `GetHeldCells` 返回内部引用，**只能在仿真线程内立即消费**；`GetHeldCellsCopy` 返回拷贝，用于对外快照（`AgvSnapshot.ReservedPath`）；Fleet 在消费两种视图前统一拒绝 null、越界、不可通行或重复格，但不改变零拷贝/跨线程副本分工。预约版本在授予、释放和清空副作用前检查耗尽，达到 `long.MaxValue` 时保持原交通状态并失败。`Table.GetOwner` / `IsFree` 是每拍多次调用的 O(1) 热路径。两者并存是刻意的（ARC-019）：合并成「安全版」每拍多 N 次分配，合并成「视图版」界面随机抛 `InvalidOperationException` | 已确认设计；新增查询结果验收与版本耗尽边界已开发未验证 |
| 释放结果 | `Release` 成功或本来无预约返回 true；Fleet/EXEC 只在返回 true 后继续目标、运行或机器人状态清理，失败显式报错 | **已开发未验证** |
| 等待关系 | 等待者 → **全部直接**阻塞者；被拒且声明记录时整组写入（每次覆盖前值），授予或释放时清除；`ReservationResult` 为兼容现有调用方只返回首个阻塞方/格，`GetWaitForEdgesCopy` 暴露完整确定性副本；阻塞格必须可得，否则「为什么卡住」无法诊断 | 已确认设计 |
| 环检出结果 | 一个环的成员序列，按等待方向排列；无环返回空；起点取 `Ordinal` 升序最小未访问节点（否则同场景每次返回不同环）；**一次只返回一个**环 | 已确认设计（起点取法属实现选择） |
| 恢复意图 | 受害者 / 退让目标格 / 首步落点（不跳格）/ 是否需重规划；选择请求还可携带任务优先级、当前调度顺序与持有预约格数。这些字段只读，必须由 Fleet 在候选构造时快照。候选为空时返回 null；未定义规则、空/重复编号、负值或超出当前 tick 的上下文、候选不属于环均拒绝；返回值必须与输入候选逐字段相同。契约到此为止：「怎么退、退多久、退完怎么回原路」全部属申请方 | 暂定采用（ADR-0004，**Provisional**）；上下文策略与等待保护门限已被 EXP-0019–0021 否定用于默认。新增请求/返回校验为**已开发未验证** |
| 端口形式 | P-04、P-06 命名接口；P-05 命名委托 | 暂定采用（ADR-0007 §8.1，**Provisional**；P-06 已完成有限试点） |

等待图本身可保存多点阻塞，环检测会按确定性顺序遍历全部出边；`ReservationResult.BlockingRobotId/BlockingCell` 只保留首个证据，用于兼容申请方现有接口。完整等待边通过 `GetWaitForEdgesCopy` 读取。「一次只报一个环」是刻意的：`PlanDeadlockRecovery` 一次只安排一台受害者，同拍让环内多台互相退让会互相抵消（多环顺序属 U-04）。恢复意图这条边界当前未切干净——安全格判定需读位姿与路径（D-05）。

## 6. 申请、授予、换约与释放流程

### 6.1 一次申请的编号步骤

申请方负责「申请什么」，TRAF 负责「给不给」。下表按真实执行顺序展开。

| # | 调用方 | 方法 | 状态变化 | 失败返回 |
|---|---|---|---|---|
| ① | 申请方（当前 `FleetSimulation.TryAdvanceDispatch`） | `FindStraightSegmentEnd(route, plan.PathIndex)` 求直线段末端 | 无 | 无 |
| ② | 申请方 | 按 `FleetTuningOptions.SegmentReservationCells` 裁剪：0 取整段，正值取 `PathIndex + N`；再按 `MaxReservationCells` 施加实验用硬上限，0 表示不限制 | 无 | 无 |
| ③ | 申请方 | 首选整段失败后，若阻塞格不在下一格且 `BlockedSegmentFallbackCells > 0`，改为申请到阻塞格前一格 | 无 | 无 |
| ④ | 执行规划 | 回退窗口遇到转弯或 `ProtectedIntersectionCells` 时，扩展为入口、控制点、出口的原子保护区 | 无 | 无 |
| ③ | 申请方 | 生成 `segmentCells`（含当前格） | 无 | 无 |
| ④ | 申请方 → TRAF | `TrafficController.TryReserve(robotId, segmentCells)`（两参重载，内部转 `recordWaitRelation: true`） | 无 | 无 |
| ⑤ | TRAF | `segment.Count == 0` 判定 | 无 | **授予**，零状态变更 |
| ⑥ | TRAF | 把 `_holds[robotId]` 复制为 `previous` 集合 | 无 | 无 |
| ⑦ | TRAF | 全量预检：逐格 `_table.GetOwner(cell)`，`owner != robotId` 即冲突 | 冲突且 `recordWaitRelation` 为真时写 `_waitFor[robotId] = owner` | **`BlockedByOccupancy`** + 阻塞方 + 阻塞格（一格未拿） |
| ⑧ | TRAF | 全量落表：逐格 `_table.TryReserve(cell, robotId)`，重复格跳过 | 占用表新增格；持有列表无重复 | 无（预检已保证成功） |
| ⑨ | TRAF | 换约释放：遍历 `previous`，不在新段内的调 `_table.Release(cell, robotId)` | 占用表减少格 | 无 |
| ⑩ | TRAF | `_holds[robotId] = granted`；`_waitFor.Remove(robotId)` | 持有集合整体替换；等待边清除 | 无 |
| ⑪ | 申请方 | 授予分支：记 `LegEndIndex`、清 `WaitingFor` / `WaitingSinceTick` / `BlockedCell` / `BlockedSinceTick`，`IssueCommandForSegment` | `DispatchState.Executing` | 无 |
| ⑫ | 申请方 | 拒绝分支：置 `Waiting`，记 `WaitingFor`；首次等待记 `WaitingSinceTick`；阻塞格变化则重置 `BlockedSinceTick` | `DispatchState.Waiting` | 返回 `false`，本拍不运动 |

### 6.2 四个顺序约束

| 编号 | 顺序 | 反序的后果 | 成熟度 |
|---|---|---|---|
| S-1 | **先全量预检，后落表** | 检查一格落一格会在第 k 格失败时留下前 k−1 格已落表，即增量授予 | 已确认设计（ARCH-01 §5.5） |
| S-2 | **先落新格，后释旧格** | 反序产生「放开旧格 → 他人抢走 → 新格也拿不到」的中间态，车凭空失去立足点 | 已确认设计（ARCH-01 §5.5） |
| S-3 | 替换持有集合在释放之后 | 提前写会出现「仍持有但表里没有」的窗口 | 当前实现 |
| S-4 | 清除等待边在授予之后 | 预检前清除会让一次失败申请擦掉已有等待边，环检测失去输入 | 当前实现 |

> S-1 / S-2 是已确认设计，但其最常被引用的理由「增量授予是死锁的直接来源」属**未验证论断**（ADR-0003 §9，**Provisional**）。约束照守，论证不冒充。

### 6.3 申请方侧的消费规则（属 EXEC，写在这里仅为闭环）

| 结果 | 申请方应做 | 不应做 |
|---|---|---|
| 授予 | 进入「已授予待下发」；本拍内可下发首条指令 | 不得把授予当作「已经到达」 |
| 被占用而拒绝 | 进入等待态、记录归因（阻塞方 + 阻塞格 + 进入等待时刻）；**保留脚下这一格**；下一拍重试 | 不得擅自改路绕行（重规划准入属 Q15，当前默认关闭） |
| 已持有而拒绝（若将来启用） | 先完成或放弃现有租约 | 不得叠加两个租约 |

> 「保留脚下这一格」是**已确认设计**（ARCH-01 §5.5 第三条约束）。不保留会产生「不占位的车」，被他人合法开入——同格冲突的唯一已知可实现路径。

### 6.4 整段独占与换约语义

| 项 | 当前采用（暂定） |
|---|---|
| 仲裁单位 / 依据 | **段**：一次申请提交一段按行进顺序的格序列，全量检查后整体授予或整体拒绝。ADR-0003（**Provisional**） |
| 换约判定 | 持有时再次申请，重叠部分视为**自己已持有**（不算冲突）；通过后旧持有中不再需要的格被释放，持有集合整体替换 |
| 换约必要性 / 约束 | 机器人只能持有一格或一段，走一步就要申请下一格；旧格在新申请**通过之前不得释放**（S-2） |

换约的三个隐含性质：**P-a** 使「持有并等待」成为常规状态而非异常，直接削弱「整段独占破坏部分持有并等待」的论证（ADR-0004 P-2）；**P-b** 只改变占用分布，不改变总量上限；**P-c** 幂等可重试，同一格序列重复申请不产生额外副作用。

组合后的真实持有效应：长直线段一次锁满整段，后车等待与实际距离线性相关（ADR-0003 R1）；折线路径每段换约，段末格是冲突热点；到达目标收缩为仅占当前格，否则最后一段永久占住整条走廊；退让中保留「当前格 + 落点」（§7.3）；失败态释放全部、仅重占当前格。

> **2026-12-10 滚动续约修正**：`SegmentReservationCells > 0` 只限制交通持有窗口，不再把每个窗口末端当作必须刹停的运动终点。车辆在进入当前窗口末端的刹车触发距离前，从实际当前格重新申请前 N 格；成功则调用 `AgvRobot.ExtendCurrentMove` 延长当前 `Move`，失败则沿现有目标自然减速。转弯和路口保护区仍需正常停车、转向和重新申请，因此不会被跨段延长绕过。

> **2026-12-10 全局准入与提前分流（历史阶段）**：排序应用当时暂用 `BottleneckAwareTrafficScheduler`，同一拍内按累计等待、任务优先级、剩余路径和编号裁决新增预约冲突，重叠的后续申请暂缓。车辆处于 `AwaitingReservation` 时还会检查前方 5 格是否出现其它车辆持有格：若阻塞车有任务、任务优先级不高于请求车、已停稳、保留活动路径且相邻格可安全侧移，则优先安排阻塞车一格协同侧让；否则由当前车使用 2/4 格分级预算提前重规划；仍无替代路径时才进入正常预约等待。该排序应用默认已于 2026-12-11 由 `AcyclicTrafficScheduler` 取代；通用 `AlgorithmProfile.Default` 仍保留顺序调度基线。

> **2026-12-10 预约宽度参数化**：`MaxReservationCells` 已从规划到执行链路贯通，默认 0 保持既有行为不变。连续保护区超过显式上限时，在上限边界截断并拆成后续申请；逐格独占仍保证同格安全，但超限段不再承诺完整保护区一次原子锁定。运行指标 `STAT-TRAF-RESERVED-MAX-001` 记录全程单台机器人实际持有的最大预约格数。

整段独占的收益与代价**全部没有量化**（ADR-0003 §7.2 定量表无任何有效数据，C1–C8 候选比较全空）。「整段独占 → 同格安全」是结构性推论，可以接受；「整段独占 → 可证明无死锁」是**未验证断言**，与「系统同时具备检测与恢复」这一事实矛盾（ADR-0004 §9）。

### 6.5 释放与收缩

`Release(robotId)` 在存在持有格时先检查预约版本是否可推进，再清等待边、逐格 `Release` 并移除持有集合；本来无预约时只清理可能残留的等待边且不推进版本。因此版本耗尽不会出现“等待边已删除、持有格仍保留”的半提交。`BreakReservation(robotId)` 直接转调前者，保留为恢复侧的显式入口。单格申请（`new[] { cell }`）产生换约收缩效果，`ShrinkReservationToCurrentCell`、`CompleteRetreat`、`FailRobot`、`SetGoal` 均用此手法。批量候选仅在存在待收缩预约时改用 `TryReserveBatch` 预检整批、一次提交，避免前序目标已切换而后续交通策略失败；全部已持脚下单格时不触碰交通版本。`Reset()` 清占用表、持有集合、等待关系。该释放失败原子性为**已开发未验证**；批量事务尚无执行判据。

## 7. 等待图、死锁检测与恢复流程

### 7.1 等待图构建

节点是参与过申请的申请方标识；边 `A → B` 表示 A 最近一次被拒时阻塞它的是 B；每点出度 ≤ 1，因此图是一组**链与环的并集**——这个结构性质决定了检测复杂度（线性）与一个盲区（同时被两处阻塞时只记一处）。

| 情形 | 是否建边 | 理由 | 成熟度 |
|---|---|---|---|
| 自动调度通道被拒 | **建边** | 这是「真在等」 | 已确认设计 |
| 人工直连 / 手动前进被拒 | **不建边** | 人工操作不存在「正在等」，调用方当场把「被挡」返回操作者；建边会让环检测把人工车当成一环并替它安排退让 | 暂定采用（Q17 未决） |
| 申请方放弃 / 取消 | 由 `Release` 清边 | 不再等 | 已确认设计 |
| 申请方转入失败态 | 清边 | 不再参与 | 暂定采用 |

隔离点唯一：`TryReserveManualStep`、`StartManualDirectMove`、`PutManualForwardRun`、`TryExtendManualForward` 等处的 `recordWaitRelation: false`。删掉该参数，人工车就会被死锁恢复当作受害者（§12.4）。

### 7.2 环检测

```mermaid
flowchart TD
    A(["本拍检测"]) --> B["按 Ordinal 升序取未访问起点"]
    B --> C{"还有未访问节点？"}
    C -->|否| D(["返回空：未检出环"])
    C -->|是| E["沿出边走并记录路径"]
    E --> F{"当前节点已在本次路径中？"}
    F -->|是| G["截取环入口至末尾<br/>返回成员序列"]
    F -->|否| H{"已 visited 或无出边？"}
    H -->|是| I["路径标 visited，取下一起点"]
    H -->|否| E
    I --> C
```

复杂度 O(V log V)（起点排序 + 线性走图，V = 等待关系规模 ≤ 在场车数）；**每拍一次**（`PlanDeadlockRecovery` 首行），不是定时采样；起点取 `Ordinal` 升序最小节点以保证同场景返回同一个环；环从「本次路径里首次出现该节点」处截到末尾，路径外的前缀是链不是环；多环时只报起点最小者所在环。

### 7.3 盲区、候选、安全格、退让、收尾、失败与三类「不动」

| 主题 | 内容 |
|---|---|
| 已知盲区 + 兜底 | 非环单向阻塞（`A → B`，B 无出边）→ `EnforceBlockedStallWatchdog`；同时被多处阻塞只记第一处 → 无兜底（U-01）；等待边是「最近一次」，对方释放后仍指向它直到下次申请 → 仅影响诊断措辞；失败态车占走廊 → 非环看门狗；环存在但无人可退 → `EnforceCycleStallWatchdog`；人工车刻意不入图 |
| 候选筛选 | 逐条淘汰：`DeadlockRecoveryFailed` / `Arrived`；仍在冷却（`Deadlock.IsRetreatCoolingDown`）；未停稳（`robot.IsIdle` 为假）；`TryFindRetreatTarget` 返回 `false`；环内无其计划记录。已有车 `Execution.State.DeadlockRetreat is not null` 时直接返回等它退完 |
| 受害者规则 | `LongestWaiting`（默认：等待最早 → 剩余路径少 → `Ordinal` 升序）/ `ShortestRemaining`（可选）/ `Random`（仅实验，无随机源时退化为确定性首元素）。规则本身是**假设**；`Random` 是实验工具而非能力（用它跑一遍会让同种子判据失败，反证判据可失败）；**无任何数据支持 `LongestWaiting` 优于其他规则**（ADR-0004 §7.2，**Provisional**） |
| 安全格两档 | 严格档（默认，`RetreatIntoPeersPath = false`）：无他人预约 **且** 不在环内其他车未走完的路径上——**一格宽走廊里恒无解**；宽松档（`EfficiencyFirst`）：只要求「对方还没走到」。搜索顺序：① 路径上已走过的格（`RequiresReplan = false`）；② 四邻接且路径外的格（`= true`）。退让格必须四邻接（跨格会穿过未预约中间格，属**假设**）；退到自己路径前方等于没退（`IsOnRouteAhead`）；严格档下取不到对方路径（`blocked.Count == 0`）按无解处理 |
| 退让执行 | 见下表 |
| 收尾与冷却 | 清执行状态中的退让计划 → 需重规划则作废路径与游标，否则 `PathIndex` 退回目标格下标 → 单格重申请收缩到落点 → `Deadlock.BeginRetreatCooldown` → `State = Recovering`。冷却拍数是**经验值、无标定**（U-05） |
| 放弃与失败 | `AbortRetreat`（落点被抢 / 无目标、路径、当前格）→ 回 `Waiting`，**不做失败判定**；`Deadlock.RecoveryAttempts > MaxRecoveryAttempts` 或持续在环内 ≥ `DeadlockStallTicks` → `FailRobot`；无安全格可退不立即失败，交淤积判定 |
| 三类「不动」 | 正常排队（链式，阻塞者在动，不处置）／环状死锁（出边成环，`FindDeadlockCycle`，选受害者退让，锚在 `DeadlockRecoveryState.DeadlockSinceTick`）／非环永久阻塞（链末端无出边且长期不动，`EnforceBlockedStallWatchdog`，转失败态，锚在 EXEC 的 `BlockedCell`） |

计时锚点必须锚在格上：锚在「车」上会把「前车正常行驶、后车一路跟着」误判成阻塞；锚在格上则阻塞格一变就重新计时。改锚点会让「正常排队不误判」这条判据**静默失效**。三条判定必须分开：判据不同；误判代价不对称（把排队判成阻塞会误杀好车，把阻塞判成排队会永久卡死无告警）；恢复手段不同（非环阻塞退让无用：对方不等任何人）；归因呈现必须区分。失败对外表达：环状 + 次数超限 / 淤积超时 → 恢复无解；非环阻塞 → 永久受阻，但归因被写成 `PathFailureReason.Unreachable`（D-07 已知表达缺陷）。

**退让执行（`TryAdvanceRetreat`）**：
|---|---|---|
| 1 | 置 `State = Recovering`；未停稳则本拍不动 | `false` |
| 2 | 无 `Execution.State.DeadlockRetreat` / `Path` 或取不到当前格 → `AbortRetreat` | `false` |
| 3 | 当前位置等于目标 → `CompleteRetreat` | `false` |
| 4 | `step = RetreatStep ?? FindPreviousCellOnRoute(route, currentCell) ?? target` | — |
| 5 | **以「当前格 + 落点」两格申请**（两参重载，会写等待边） | 被拒 → `AbortRetreat` |
| 6 | 朝向差 ≤ 1° → `Move(沿轴投影, ≥ 0)`；其他角度（含正后方）→ 只下发 `Turn` 掉头 | `Turn` 分支返回 `false` |
| 7 | `_deadlockRecoveryCount++` | `false` |

两条关键约束：申请**两格而不是一格**（单格申请在换约语义下会释放当前格，车在移动中失去立足点）；退让中不保留前方整段——申请成功后持有集合被替换为这两格；若先释放再申请，阻塞方可能抢走落点。

## 8. 不变量、失败语义与资源释放

### 8.1 不变量

| 编号 | 不变量 | 守护方式 | 能证伪它的判据 | 证据强度 |
|---|---|---|---|---|
| INV-T1 | 任一时刻一格至多归一台车 | 占用表结构本身 | 逐拍扫描全部持有集合，同格出现两次即 FAIL | 有单测，无独立反向实验 |
| INV-T2 | 授予原子：全拿或一格不拿 | S-1 全量预检 | 跨多个被占格的申请，占用总量在拒绝前后不变 | 有单测 |
| INV-T3 | 旧格在新格落表之后才释放 | S-2 步骤顺序 | 换约瞬间采样，持有集合任意时刻非空且连续 | 有单测；中间态窗口未被直接观测 |
| INV-T4 | 被拒申请方仍持有脚下格 | 拒绝分支保留单格 | 拒绝后查该格主人仍是自己 | 手动通道有单测；自动通道不完整 |
| INV-T5 | 等待边只指直接阻塞者，授予即清除 | 拒绝写入 / 授予与释放清除 | 授予后等待关系为空，环随之消失 | 有单测 |
| INV-T6 | 环检出结果稳定 | 起点排序 + 行进方向排序 | 同输入重复调用 N 次，成员序列逐项一致 | 有单测（同种子轨迹），环序列无直接断言 |
| INV-T7 | 仲裁只产出许可，不产出位移 | 组件内无位姿写操作 | 静态检查：TRAF 不引用位姿与指令类型 | 代码事实支持，**无静态判据** |
| INV-T8 | 退让必须产生真实位移 | 位移由实体层执行 | 退让期间累计位移 > 0 | 有专项单测 |
| INV-T9 | 退让完成后预约收缩到单格 | `CompleteRetreat` 单格申请 | 退让完成瞬间持有格数恰为 1 | 有专项单测 |
| INV-T10 | 同一时刻至多一台车处于退让中 | `Any(p => p.Execution.State.DeadlockRetreat is not null)` 守卫 | 逐拍统计退让中车数 > 1 即 FAIL | **无判据** |
| INV-T11 | 失败态车仍占用脚下格 | `FailRobot` 释放全部后重占 | 失败态车持有格数恰为 1 且为当前格 | 有专项单测 |
| INV-T12 | 人工通道不进入等待图 | 显式传 `recordWaitRelation: false` | 人工被挡后检出的环不含该车 | 有单测，「不入环」无直接断言 |
| **INV-T13a** | **同一规范申请顺序下结果可重复** | 逐格线性预检，裁决不遍历哈希集合，同一调用内无随机 | 同输入重复调用 N 次，结果与阻塞方 / 阻塞格逐项一致 | 间接证据，**无专门判据** |
| **INV-T13b** | **仲裁不依赖 `Dictionary` / `HashSet` 内部遍历顺序** | 预检与落表都遍历调用方传入的 `IReadOnlyList`；换约释放只做「不在新段则释放」；环检测起点显式排序 | 替换集合实现或改变插入顺序后重跑，结果不变 | **无判据**（结构性事实，未断言） |
| **INV-T13c** | **冲突申请的优先顺序必须由显式规则决定，而非偶然调用顺序** | **无**：当前按调用顺序逐个裁决，先申请者获胜；无统一批量仲裁入口 | 打乱同一组冲突申请的提交顺序，检查授予集合是否按规则而非提交序变化 | **未实现**（U-04；ADR-0003 C7/C8 前置） |
| INV-T14 | 交通状态不与其他状态域合并表达 | 五状态域分离（A11） | 静态检查：交通状态不出现在其他域枚举中 | **当前违反**（D-02） |
| INV-T15 | 在场且未失败的机器人至少持有一格 | 拒绝保留脚下格 + `FailRobot` 重占 + `SetGoal` 重占 | 逐拍扫描未失败车持有格数 ≥ 1 | **无独立判据** |

> **INV-T13 修正说明**：本条此前写作「打乱申请顺序，结果集合不变」，与实现不符。当前 `TryReserve` **按调用顺序逐个裁决**，冲突申请天然存在先申请者获胜；不存在统一批量仲裁入口，因此**不得声称「请求顺序无关」已经实现**。该性质已拆为可重复（T13a）、不依赖集合遍历序（T13b）、优先顺序由显式规则决定（T13c，未实现）三条。

### 8.2 失败语义

TRAF 自身**没有失败态**，只有授予与拒绝两种结果；失败语义全部落在申请方。一次申请被拒不是失败而是等待；退让作废（落点被抢）不是失败而是回到 `Waiting`；等待超时（同一阻塞格不变）、退让次数超限、环内淤积超时转入 `DeadlockRecoveryFailed`；无安全格可退不立即失败，交淤积判定；释放后无法重新获得落脚格**未定义**（U-03）。

**失败态的业务处置空缺**：任务不转派、车不移出、界面无处置入口（Q5 未决，ADR-0004 R5）。默认配置（`FailedRetryCooldownTicks = 0`）下失败态**永久生效**；显式启用后，死锁失败与带自动目标的执行失败会按冷却重试，执行失败同时受 `MaxExecutionRetryAttempts` 连续次数上限约束。不得表述为「系统可自愈」。取消语义：释放全部租约后重占脚下格；时序上应在下一格心停稳后生效，不得在格中急停（ARCH-01 §6.9）；必须清等待边，否则环检测会看到幽灵节点；退让中取消的语义**未定义**（U-06）。

### 8.3 资源释放矩阵

| 时机 | 释放范围 | 释放后是否重占 | 顺序要求 |
|---|---|---|---|
| 正常前进换约 | 本次不再需要的旧格 | 已含在新申请中 | 先落表后释放 |
| 到达目标 | 除当前格以外全部 | 单格申请收缩（幂等） | — |
| 取消 / 停止（`StopAll`、`StopRobot`） | 全部 | 重占脚下格 | 先释放后重占 |
| 换目标（`SetGoal`） | 全部 | 立刻重占脚下格 | 先停止仍在执行的旧位移，再释放后重占；禁止边跑旧位移边清预约 |
| 转入失败态 | 全部 | 重占脚下格 | 先释放后重占 |
| 退让执行 | 前方整段 | 保留「当前格 + 落点」两格 | 先申请后替换 |
| 退让收尾 | 除落点格以外全部 | 单格申请收缩 | — |
| 删除机器人 / 场景重置 | 全部 / 全部 + 等待关系 | 不适用 | — |

共同不变量：任意时刻，一台在场且未失败的机器人**至少持有一格**（INV-T15）。

## 9. 参数、事件、指标与日志

### 9.1 参数（全部来自 `FleetTuningOptions`）

| 参数 | 默认 | `EfficiencyFirst` | 语义 | 来源 |
|---|---|---|---|---|
| `MaxRecoveryAttempts` | 3 | 8 | 连续退让次数上限，超过转失败态；在重新下发前进位移时归零 | **经验值、无标定** |
| `RetreatCooldownTicks` | 80 | 20 | 退让后冷却拍数（@20Hz：4 s / 1 s） | **经验值、无标定** |
| `DeadlockStallTicks` | 600 | 300 | 环内淤积判定阈值 | **经验值、无标定** |
| `BlockedStallTicks` | 1200 | 300 | 非环阻塞阈值；默认取环判定的两倍（这条路径没有退让，一触发就是停车退出服务） | **经验值、无标定** |
| `SegmentReservationCells` | 0（整段） | 0；排序应用 1 | > 0 时改为滑动视窗；排序应用单步预约，每次申请脚下格和下一格 | EXP-0054 |
| `MaxReservationCells` | 0（不限制） | 0；排序应用 2 | 单次预约最大格数，含脚下格；超过时在硬边界截断，下一段重新申请 | EXP-0054 |
| `PlannedRoutePenaltyHorizonCells` | 8 | 8 | 其他车辆既定路线进入软拥堵代价的前视格数 | ADR-0026；待跨场地多种子标定 |
| `BlockedSegmentFallbackCells` | 0（关闭） | 0 | 整段被阻后改预约前方 N 格或到阻塞前一格；0 关闭，正值最小 1，`int.MaxValue` 表示到阻塞前；ADR-0022 候选取后者 | ADR-0022、EXP-0049 |
| `BlockedSegmentFallbackMinDistanceCells` | 0 | 0 | 阻塞格距当前游标至少 N 格才允许回退；ADR-0022 候选取 2，即下一格阻塞时不回退 | ADR-0022、EXP-0049 |
| `RetreatIntoPeersPath` | `false`（严格档） | `true` | 退让落点是否允许落在「对方还没走到」的格 | 见 §9.3 |
| `PostRetreatBarrierTicks` | 0（通用默认关闭） | 0（保持关闭） | 退让后等待原阻塞方离开原阻塞格的最长 tick；超时恢复普通调度。排序应用候选暂定为 60 tick | ADR-0019、EXP-0029；300 tick 候选出现回退，60 tick 组合尚待实验 |
| `FailedRetryCooldownTicks` | 0（不自动重试） | 60 | 失败态停放多久后重新投入调度；0 或负 = 永久生效 | 经验值、无标定 |
| `CooperativeEvacuation` | false | true | 等待链中的无任务静态车先移到相邻低冲突格 | 当前应用暂定；默认保留历史判据 |
| `ResetRecoveryBudgetAfterFailure` | false | true | 冷却重试时开启新恢复周期；排序应用候选现改为 false，避免同一目标上下文无限清零恢复预算 | 2026-12-10 应用暂定调整 |
| `MaxExecutionRetryAttempts` | 3 | 3 | 连续执行失败最多自动重试次数；仅冷却为正时生效 | 安全边界，无实验标定 |

> **2026-12-10 排序应用暂定调整**：新增 `AvoidDeadlockReentry`（通用默认关闭、排序应用启用）。启用后退让目标先执行“完全避开环内其它车辆当前持有格和剩余路径”的安全搜索；只有找不到时才进入 `RetreatIntoPeersPath` 放宽分支。首次退让不加入强重入惩罚；重复退让才把原环相关格作为每格 2 格等效的强代价，降低立即重返同一环的概率。阻塞事件现在每个自动目标只保留一次重规划尝试，候选最多额外 2 格；原第二次额外 4 格候选在 30 车场景中造成 R04 折返，已从应用暂定配置移除。应用候选同时启用 60 tick 退让后屏障，并关闭失败后的恢复预算自动清零。该组合尚未完成跨场地、多随机种子实验，不能作为稳定算法结论。

交通控制器额外暴露单调 `Revision`，在成功预约、释放和重置时递增。EXEC 以该版本判断 handoff 阶段准备的完整路径是否仍与当前占用上下文一致；等待图变化本身不改变该版本。

`Default` 与历史常量完全一致，不传参数时行为不变；`Validate` 校验失败抛 `ArgumentOutOfRangeException`。引用阈值时必须指明是常量默认值还是运行期配置实例值——两套值并存，混引会得出相反结论（D-10）。

### 9.2 现有可观测手段与缺口

| 手段 / 缺口 | 内容 | 性质 |
|---|---|---|
| `DeadlockRecoveryCount` | 累计退让动作次数 | 进程内累计，无时间分布 |
| `DeadlockAutoRetryCount` | 失败态被自动清除次数 | 与上一项必须分开看（主动让路 vs 卡死后重试） |
| `DeadlockRecoveryEpisodeTracker` | 记录开始、完成、放弃、失败、P50/P95/Max 和恢复上下文重入率 | 已接入 `FleetRuntimeMetrics` 与 STAT；不参与决策 |

2026-12-14 阻塞观测补充：全局交通调度返回 `DeferReservation` 时同时报告实际持有
阻塞格的机器人编号；Fleet 将这批关系作为本拍瞬时物理阻塞观测，仅参与死锁环检测，
不写入 `TrafficController` 预约表。实际预约等待与物理阻塞因此保持分离：前者约束
资源所有权，后者只描述当前现场。若阻塞方预计在退让冷却窗内解除，恢复策略先保持
有界等待，再按原规则选择受害者。

候选路线选择同时比较现有活动路径的相向同边冲突。每条候选都存在相向冲突时，
调度结果必须返回带阻塞机器人编号的 `DeferReservation`，不得先返回 `Proceed`
再由计划内容门禁拒绝。安装某条候选失败时，Fleet 继续尝试其余候选；全部失败才
暂缓，避免车辆长期停在 `AwaitingReservation`。

2026-12-14 目标释放回切补充：全局交通选路安装的 `load-balanced` 路径会记录绕行状态；
当目标格从他人持有变为释放、车辆已停稳时，最多重新比较一次。新路径必须从当前格到
完整目标且完整目标代价严格下降，并仍通过统一计划门禁与 TRAF 原子预约。排序应用同时
将事件重规划收敛为 `TargetGoalCellCleared`、每目标最多一次；任意等待解除和持续阻塞
重规划继续关闭，详见 ADR-0038。
| `AgvSnapshot` / `FleetSnapshot` | `WaitingForRobotId`、`RecoveryAttempts`（投影自 `DeadlockRecoveryState`）、`ReservedPath`（已获授予的格段，界面只应画这个）；`DeadlockCycle`、`StuckRobotIds` | 每拍快照，无历史 |
| 界面差量日志 | 状态转为 `Recovering` / `DeadlockRecoveryFailed` 时写文字告警 | 纯 UI 侧差量，核心无感知 |
| 缺：无「申请被拒」/「阻塞格变化」事件 | 无法统计拒绝率、单次等待时长分布；无法区分正常排队与永久阻塞的发生频率 | 全部需新增机制，不是「接一下已有事件」 |
| 部分解决：恢复开始/结束已有 episode tracker | 可统计恢复耗时和“路径未取得进展前再次成为受害者”；仍缺规范化等待环签名和恢复等待分解 |
| 缺：无租约占用率采样 | 无法量化整段独占的利用率代价（ADR-0003 P-1 核心指标） | 同上 |

指标口径沿用 ARCH-01：NF-14 同格冲突次数**必须恒为 0**；NF-15 / NF-16 / NF-17 待实验标定；恢复 episode 的开始、终止、P50/P95/Max 和重入率已实现。当前重入率不是完整环身份相等，只表示同一恢复上下文内的重复受害者选择。

**观测陷阱**：`DeadlockRecoveryCount` 在**每下发一条退让位移时**自增，不是每完成一次退让自增。它不能当「恢复次数」汇报；做阈值敏感性横轴会引入「一次退让含几步」这个混淆变量；两套配置下的同一数字不可直接比较。

### 9.3 结构代价、规模敏感性与已有实测观测

| 项 | 复杂度 | 说明 |
|---|---|---|
| 单次申请 | O(段长) | 全量预检 + 全量落表 + 全量旧格比对 |
| 每拍总仲裁 / 换约释放 | O(N × 段长) / O(旧持有格数 × 新段长) | N = 在场车数；整段预约时段长可到地图边长量级；释放每格一次 `List.Contains` |
| 环检测 / 占用查询 | O(V log V) / O(1) 哈希 | 排序起点 + 线性走图；查询是每拍多次的热路径 |
| 恢复候选筛选 | O(环长 × 邻居数 × 对方路径长) | 最贵一环：收集对方剩余格集合需遍历其路径 |
| 取持有格 | O(1) 引用 / O(k) 拷贝 | 拷贝版本每拍每车一次（快照用） |

规模敏感性（推理，非数据）：车数 ↑ → 拒绝率与等待图规模线性上升、环出现概率上升；直线段长 ↑ → 队头阻塞放大，后车等待与实际距离线性相关（ADR-0003 R1）；一格宽走廊 → 严格档恒无解，恢复退化为「等判停」；折点密度 ↑ → 换约频次上升。上述全部**未测量**：单拍仲裁耗时分布、拒绝率随车数变化、等待时长分布、格占用率、死锁发生率、恢复成功率与代价、阈值敏感性曲线。

代码注释中另登记了两次**实测观测**（未登记 EXP，无种子与环境记录）：分拣中心 20 台车 12000 拍下，整段预约退让 15 次；视窗 3 格 2373 次、完成 0 单；视窗 5 格 2383 次、完成 4 单；视窗 8 格 4765 次、完成 1 单。`EfficiencyFirst` 同场景 20/20 完成、0 失败、退让 110 次；历史默认 7/20 完成、13 失败。注释同时指出：历史「开启重规划后死锁恢复 8 → 2374」与「视窗 3 = 2373」量级重合，**归因未经复核**。这些数字只支持「该场景该配置下视窗表现更差」，**不能**支持「整段独占优于逐格预约」的一般性结论。
2026-12-04 EXP-0029 在容量 1、20 车、40 单、3 个固定种子下比较退让后屏障关闭/300 tick：退让 106→75，但完成数 35→36 且出现 14→8 的种子回退，不能设为默认；同格冲突为 0。
2026-12-08 EXP-0047 在固定路径上测量等待/退让感知 ETA。累计延迟结转把全局格入口 P95 降到 1 tick、最终到达 P95 降到 63 tick，但等待/退让关键队列 P95 仍为 299/1,071 tick；不确定性包络平均宽度 400.530 tick 且有 88 个上界漏出。该实验仍只消费 TRAF 已经产生的等待/退让观察，不创建时间区间预约，也不改变 C1；C4 继续为候选。
2026-12-08 EXP-0048 在默认和 PersistentBlock60 两臂各跑 144 次，检验等待发生前事件预测。120 tick 主门禁下 Waiting、目标格 Waiting、Retreat 和成功 ConflictReplan 均无模型达到 Precision≥90% / Recall≥70% / lead≥60 tick。当前 C4 时间窗预约及固定路径影子实现序列终止，C4 仅保留为未准入候选；生产继续使用 C1。

## 10. 当前实现与目标设计差距

| 编号 | 差距 | 性质 | 处置建议 |
|---|---|---|---|
| D-01 | 下一段申请已迁入 `PathExecutionController.TryReserveNextSegment`；Fleet 仍决定拍内调用时点、映射 `DispatchState` 并编排设备动作 | 结构性（部分处置） | 继续按 ADR-0005（**Provisional**）收口拍内协调与设备副作用 |
| D-02 | 一个 `DispatchState` 枚举同时表达执行、交通等待、死锁恢复 | 结构性（违反 A11） | 拆分后交通侧只保留「持有 / 等待 / 阻塞」 |
| D-03 | ~~`TrafficController` 由引擎构造内直接 `new`，无注入点~~ | **部分处置（2026-12-02）** | 已引入 `ITrafficPolicy` 构造注入及端口契约测试；第二种生产策略仍待实现，不改变 ADR-0007 状态 |
| D-04 | `ReservationOutcome.AlreadyHolding` 无产出路径 | **已处置（2026-12-01）** | 已删除该无产出枚举值；持有中换约由连续重叠规则约束 |
| D-05 | 安全格判定需读位姿与路径，属越界读实体状态 | 结构性（轻度） | 需明确「谁提供候选的几何上下文」；只读，与 ARC-018 不冲突但增加耦合 |
| D-06 | 路口识别存在但零消费者 | **未验证** | 待 Q9；**不得**表述为「路口已被特殊处理」（ADR-0003 R5） |
| D-07 | 非环阻塞的失败原因写成 `Unreachable`，与规划失败混同 | 表达缺陷 | 随失败语义统一处理 |
| D-08 | 停滞判定与退让编排全在引擎内，未成分离组件 | 结构性 | 与 D-01 同批处理 |
| D-09 | 同边相向交换无独立判据 | **未验证**（ADR-0003 R6） | 未核实前**不得**声称已保证无相向穿越 |
| D-10 | 四个阈值存在常量默认值与配置实例值两套 | 文档陷阱 | 引用时必须注明来源 |
| D-11 | `ReplanAfterBlockedTicks` 的唯一读取点在无调用者的方法内 | **已处置（2026-12-01）** | 已删除死开关与 `TryReplanAroundBlockage`；负优化实验记录保留。若未来重开，必须新建实验与决策 |
| D-12 | 无契约测试，无「两实现跑同一组判据」的能力 | 结构性 | 与 ADR-0007 试点同步 |
| D-13 | 检测每拍执行，无「检测频率」可配维度 | 设计空白 | 属 U-07；每拍执行是结构事实，非比较结论 |
| D-14 | 核心层无任何交通事件流 | 可观测性缺口 | 见 §9.2 |
| D-15 | `GridReservationTable.GetCellsOwnedBy` 无调用点 | **已处置（2026-12-01）** | 已删除；持有格统一从 `TrafficController.GetHeldCells` 读取 |

> 本表只做设计视角对照，不构成本模块「已实现 / 未实现」的最终判定（该判定属 `03-implementation/当前实现基线.md`）。差异集中在**归属**（谁申请、谁持有状态）而非**逻辑**：§5 的契约形状大部分已由当前实现满足。D-06、D-09 仍属「有代码但无有效判据 / 未验证」，不得写成「已实现」。

## 11. 测试矩阵

| 不变量 | 判据设计 | 反向实验（判据须失败） | 当前是否存在 |
|---|---|---|---|
| INV-T1 | 逐拍扫描全部持有集合，同格出现两次即 FAIL | 破坏占用表使两车共格 | 存在（`TwoRobotsOppositeDirections_NeverOccupySameCell` 等） |
| INV-T2 | 跨多个被占格的申请，占用总量在拒绝前后不变 | 改成逐格增量授予 | 存在（`TryReserve_Conflict_RejectsWholeSegmentAtomically`、`TrafficPolicyContractTests`） |
| INV-T3 | 换约瞬间持有集合非空且连续 | 改成先释放后落表 | 专项判据源码存在（`TryReserve_HoldingAndRequestingNewCell_SwapsReservation`）；本轮未重新执行 |
| INV-T4 | 拒绝后查该格主人仍是自己 | 拒绝时不重占 | 部分（`ManualMove_AfterBlocked_KeepsOwnCellReserved`、`TrafficPolicyContractTests`，仍限手动/调用方恢复路径） |
| INV-T5 | 授予后等待关系为空，环随之消失 | 授予时不清边 | 存在（`TryReserve_AfterGrant_ClearsWaitRelation`） |
| INV-T6 | 同输入重复调用，成员序列逐项一致 | 起点改为遍历首元素 | 部分（`FindDeadlockCycle_MutualWait_DetectsCycle`，无重复调用断言） |
| INV-T7 | 静态检查：TRAF 不引用位姿与指令类型 | 加一个写位姿的方法 | **不存在** |
| INV-T8 | 退让期间累计位移 > 0 | 只改标志位不下发位移 | 存在（`…Recovery_RetreatProducesRealDisplacement`） |
| INV-T9 | 退让完成瞬间持有格数恰为 1 | 收尾不做单格申请 | 存在（`…HoldsAtMostTwoCellsWhileRetreating`） |
| INV-T10 | 逐拍统计退让中车数 ≤ 1 | 去掉「已有退让者则返回」守卫 | **不存在** |
| INV-T11 | 失败态车持有格数恰为 1 且为当前格 | 失败时释放全部不重占 | 存在（`BlockedStall_ReleasesItsCellsForOthers`、`…EntersObservableFailedState`） |
| INV-T12 | 人工被挡后检出的环不含该车 | 人工通道改为记录等待边 | **不存在** |
| INV-T13a | 同输入重复调用结果逐项一致 | 引入随机或哈希遍历决定裁决 | **不存在**（间接由同种子轨迹支撑） |
| INV-T13b | 替换集合实现后结果不变 | 让裁决依赖哈希遍历序 | **不存在** |
| INV-T13c | 打乱冲突申请提交顺序，结果按显式规则而非提交序变化 | 保持调用序裁决 | **不存在**（当前实现必然失败——U-04 的输入） |
| INV-T14 | 静态检查：交通状态不出现在其他域枚举中 | 合并枚举 | **不存在**（当前违反） |
| INV-T15 | 逐拍扫描，未失败车持有格数 ≥ 1 | 拒绝后不重占 | **不存在** |

现有测试另覆盖：`TrafficControllerTests` 空段、释放、未知机器人释放无害、`Reset`、路口边界格非路口、障碍永非路口；`TrafficPolicyContractTests` 通过 `ITrafficPolicy` 验证原子预约、显式阻塞归因、版本推进和只读副本隔离；`DeadlockRecoveryPolicyTests` 三条规则选择结果、平手处理、无随机源退化、同种子序列一致、不同种子确实不同；`TrafficPolicyContractTests` 通过 `IDeadlockVictimPolicy` 验证候选归属、确定性和请求不变性；`BlockedStallTests` 单向阻塞判停、判停释放格、**正常排队不误判**、停放不占站点格；`DeadlockRecoveryTests` 真实环检出、全部到达、无瞬移、真实位移、至多两格、同种子轨迹一致、无解进失败态；`ReservationWindowExperimentTests` 视窗持有格数、全部到达、默认值与历史常量一致、非法值拒绝；`IntersectionAwareReservationTests` 十格外受阻前缀、下一格门限、保护区原子范围和空旷场保护区排除；`EventReplanTriggerPolicyTests` 新增首次阻塞立即触发、关系解除不触发；`IntersectionAwareFallbackExperimentTests` EXP-0049 长场景与全场地矩阵；`FleetSimulationTests` 起始格立即预约、重复编号拒绝、多车无同格、可复现、等待必有阻塞者。

最该补的四条：INV-T13a/b/c（REQ-010 的全部内容，当前零判据，T13c 还会直接暴露「先到先得」这一未决策事实）；INV-T3 换约中间态；INV-T10 至多一台退让；INV-T7 静态检查（成本极低，可永久防边界腐化）。判据必须同时断言「场景确实产生了冲突压力」（拒绝次数 > 0、退让次数 > 0），否则车没动起来时判据会毫无意义地通过；「反向实验仍通过」应首先怀疑判据缺陷。

## 12. 待决策事项与代码位置索引

### 12.1 阻塞本模块的决策

| 编号 | 事项 | 现状 | 承载 |
|---|---|---|---|
| Q3 | 通行仲裁策略（整段 / 逐格 / 时间窗 / 分区管制） | 整段独占（暂定），无比较数据 | ADR-0003（**Provisional**） |
| Q4 | 死锁应对（预防 / 检测后恢复 / 超时降级） | 检测 + 恢复（暂定） | ADR-0004（**Provisional**） |
| Q5 | 恢复失败后的降级（人工 / 转派 / 隔离） | 排序应用取货前改派、取货后原车恢复；通用默认仍保持等待 | ADR-0011 Provisional，跨场地实验仍缺 |
| Q9 | 路口 / 保护区是否独立概念 | 有识别无消费者 | 待立 ADR |
| Q13 | 是否要求确定性为强约束 | 未决 | 待立 ADR |
| Q15 | 重规划准入（何时允许换路、限频、是否串行化） | 默认关闭，有实测负优化 | 待立 ADR |
| Q16 | TRAF 三类端口的具体形式与试点 | 形式已定（暂定），试点未开始 | ADR-0007（**Provisional**） |

### 12.2 本模块特有、尚未登记编号

| 编号 | 事项 | 影响 |
|---|---|---|
| U-01 | 等待图「每点至多一条出边」是否足够；同时被多处阻塞时丢失的信息如何看待 | 检测完整性无法评估 |
| U-02 | 是否需要「禁止持有中申请」模式（决定 `AlreadyHolding` 去留） | 契约完整性 |
| U-03 | 非法申请（重复格、非连通序列、起点不在持有集合内、释放后无法获得落脚格）如何处置 | 信任边界当前未定义 |
| U-04 | 多环同时成立的处理顺序；**冲突申请是否需要显式优先规则与批量仲裁入口** | INV-T13c 的前置 |
| U-05 | 四个恢复阈值的取值依据 | 全部经验值 |
| U-06 | 退让中收到取消请求的确切语义 | 未定义 |
| U-07 | 检测频率是否应可配 | 开销与响应性权衡无依据 |
| U-08 | 交通事件流的形态与落点（新建事件机制 vs 复用快照差量） | 可观测性缺口的前置 |
| U-09 | 停滞判定的「阻塞格不变」是否应扩展为「阻塞格集合不变」 | 多格交替阻塞可能绕过计时重置 |

### 12.3 ADR 引用

| ADR | 状态 | 本文引用点 |
|---|---|---|
| ADR-0003 多机器人交通控制策略 | **Provisional** | §6 整段独占与换约、§7.3 三类不动、§4 仲裁端口 |
| ADR-0004 死锁检测与恢复策略 | **Provisional** | §7 检测与恢复、§8.2 失败语义 |
| ADR-0005 路径执行职责与状态归属 | **Provisional** | §2 申请方为 EXEC、§5 恢复意图边界 |
| ADR-0007 决策能力端口契约 | **Provisional** | §4 三类端口形式与试点顺序 |
| ADR-0002 路径规划算法选择 | Provisional | A* 为当前运行基线；仅涉 ARC-002「PLAN 与 TRAF 互不依赖」，不是多机联合规划选型 |

> 以上五份**全部不是 Accepted**。引用本文档的任何材料都不得把这些结论写成「已定方案」。
>
> **约定**：正文中的 `ADR-xxxx Rn / Pn / §x` 形式是在指向该 ADR 内的风险项、问题项与章节，状态以本表为准，不逐处重复；凡将某一 ADR 的结论当作方案描述处（§2.3、§4、§5、§6.4 等）均已就地标注状态。

### 12.4 代码位置索引（待决策与风险指向）

| 指向 | 代码位置 | 性质 |
|---|---|---|
| §7.1 人工通道不建边 | `FleetSimulation.cs` 中 `recordWaitRelation: false` 的全部传参点（`TryReserveManualStep`、`StartManualDirectMove`、`PutManualForwardRun`、`TryExtendManualForward`） | **唯一隔离点** |
| D-02 状态混存 | `RobotPlan` 已收敛到 `State` + EXEC 控制器 + `DeadlockRecoveryState`；Fleet 仍负责通道编排与副作用 | **大部分收敛，未完全解决** |
| D-04 / D-06 / D-11 / D-15 | `TrafficController.ReservationOutcome.AlreadyHolding`；`IntersectionMap.cs` + `RequiresExclusiveReservation`；`TryReplanAroundBlockage` + `ReplanAfterBlockedTicks`；`GridReservationTable.GetCellsOwnedBy` | 无产出路径 / 零消费者 / 无调用点 / 无调用点 |
| §7 恢复编排 | `FleetSimulation.PlanDeadlockRecovery` / `TryAdvanceRetreat` / `CompleteRetreat` / `FailRobot` | 越界实现 |
| §7.3 看门狗 | `FleetSimulation.EnforceBlockedStallWatchdog` / `EnforceCycleStallWatchdog` | 越界实现 |
| §9.2 计数口径 | `FleetSimulation._deadlockRecoveryCount`（在 `TryAdvanceRetreat` 每次下发位移时自增） | 同名不同义 |
| §8.1 INV-T15 写入点 | `SetGoal`、`FailRobot`、拒绝分支中的单格重占 | 三处，未被断言 |

2026-12-04 静态开发补充：`IntersectionMap.Intersections` 返回缓存只读包装，调用方不能向下转型修改路口候选集合。该边界已开发未验证。

2026-12-08 TRAF Profile 接入：`TrafficAlgorithmFactory` 与
`DeadlockAlgorithmFactory` 分别登记 `ITrafficPolicy` 和 `IDeadlockVictimPolicy`
稳定 ID、成熟度及工厂；`ScenarioCompositionRoot` 从统一 Profile 创建并注入。
当前目录只有默认 `TrafficController` 和 `ConfiguredDeadlockVictimPolicy`，
整段空间预约、等待关系和死者选择规则均未改变。Profile 与策略身份已进入
快照、实验、故障证据和 `rcs-task-repository-v6` 恢复校验；不兼容身份恢复拒绝。

## 13. 全局交通调度层（2026-12-09）

TRAF 新增 `ITrafficScheduler`，在每拍交通仲裁前读取全车队上下文并返回：

- 本拍车辆处理顺序；
- 单台机器人是否允许新增预约；
- 确定性暂缓原因。

调度器只做跨车决策，不拥有格子、不修改位姿。`TrafficController` 仍是原子预约和
等待关系的唯一真值；`PathExecutionController` 负责消费“允许/暂缓”结果并保持单车
段状态；VEH 继续执行真实转向和位移。

| 实现 | 状态 | 行为 |
|---|---|---|
| `SequentialTrafficScheduler` | 通用对照基线 | 按编号逐车处理，保留历史行为 |
| `AcyclicTrafficScheduler` | 排序应用生产默认 | 预约前预测完成等待图；会闭合成环的申请本拍暂缓，其余申请进入 TRAF |
| `BottleneckAwareTrafficScheduler` | 历史应用候选 | 冲突组按累计等待、任务优先级、剩余路径和编号裁决，重叠新增申请暂缓 |
| `PriorityOrderTrafficScheduler` | 实验候选 | 只改变全局申请顺序，不额外暂缓 |
| `TemporalWindowTrafficScheduler` | 实验候选 | 对运行中/待申请车辆最近 2 格建立局部预计时间区间，重叠时暂缓较低优先级新增申请 |

暂缓时，已有转向/移动和到达收尾仍可完成；仅新增预约被阻止。若机器人原本处于
`Waiting`，暂缓后保留原等待归因和计时，防止状态与证据分叉。调度器连续暂缓起点
由 `PathExecutionState` 保存，用于公平性和饥饿分析。

EXP-0051 对 4 场地、8/20 车、3 个固定种子共 24 对场景进行比较。初版在任务开始
时统一分配路线，完成数少 15，被否定。将路线分配移动到车辆真实阻塞后的重规划，
并按短视窗未来重叠、预计时间和额外绕行门限选择。初版数据混入了调度阶段
额外一 tick 的延迟；移除该差异后，最佳配置为
改善/回退/持平 4/4/16、完成数持平、等待 +9,593 车·tick，因此不设为生产默认。
ADR-0025 保持 Provisional；全局调度策略 ID 已进入 Algorithm Profile、
故障重放上下文和 `rcs-task-repository-v6` 恢复门禁。

2026-12-11 生产收敛：`AcyclicTrafficScheduler` 读取请求中的完整等待边和当前持有格，
在新增预约进入 `TrafficController` 前预测新增等待关系；只有在加入后让等待图成环的
申请被暂缓，其他申请继续交给 TRAF 原子裁决。排序应用生产 Profile 同时关闭事件驱动
重规划，并按地图容量分级限制同时非终态任务数。EXP-0056 的 48 次生产矩阵完成 2,141、
失败 0、死锁恢复 0、监督违例 0；ADR-0034 升级为 Accepted。

### 13.1 局部移动窗口与短时窗准入

排序应用当前暂定使用单步预约：每次只申请脚下格和下一格，硬上限 2 格。
EXP-0052 在同一 20 车、4000 tick 场景中观察到：

- 整段预约完成 12、等待 27,665 tick、死锁恢复 26；
- 2 格窗口完成 18、等待 20,591 tick、死锁恢复 9；
- 4 格窗口完成 17、等待 25,649 tick、死锁恢复 22。

EXP-0054 随后在四个命名场地、20 车、4000 tick、3 个种子下比较两格窗口与单步预约：

- 完成 245→455；
- 失败 7→1；
- 等待车·tick 369,900→165,837；
- 每完成单等待 1,510→364；
- 每完成单里程 42.1→41.0 m；
- 最大实际预约从 23–72 格降至固定 2 格；
- 死锁恢复 183→372，说明收益伴随更多换约和恢复。

局部时空准入在 2 格窗口上使完成数由 18 降到 16、等待由 20,591 增到 23,483，
并出现 1 个失败和 912 次暂缓，因此只保留为实验候选且当前不支持默认化。该实现不是持久 `(cell, time)` 所有权，不能宣称已实现
完整的时空 A* 或可提前授权未来格子。

### 13.2 显式走廊方向准入候选

`CorridorAdmissionTrafficScheduler` 通过构造参数接收一个有序纵向控制域和在途配额。
它只暂缓将要进入该控制域的新增预约：域外横向通道继续放行；控制域内已有车辆不撤销
既有动作；一个方向获得令牌后，反向新增申请等待；控制域清空后令牌释放并要求下一批
重新决定方向。该策略不修改地图、不拥有格子，也不替代 `ITrafficPolicy` 的原子预约。

当前只在测试与显式实验装配中使用，未加入算法工厂的默认 Profile，也没有 30 车效果
数据。定向判据覆盖域外隔离、方向拒绝、清空后换向和同拍在途配额。ADR-0033 为
Proposed，效果矩阵见 EXP-0055。

### 13.3 联合交通规划中的 TRAF 边界

ADR-0034 将“事前联合路线和资源协调”与 TRAF 的“当前资源仲裁”区分开：

- 联合规划协调器只读取交通版本、持有格、等待边和容量，不直接写占用表；
- 联合计划结果必须携带交通版本，版本失效后不得提交；
- TRAF 对已提交前缀再次执行原子预约，不能因为存在联合计划就跳过占用检查；
- 计划一旦会使“当前持有 + 计划持有”的等待图成环，该计划必须被拒绝；
- 联合规划失败时，不得静默回退为全部车辆独立抢路；应保持任务待派、安全等待或停止。

该层尚未实现。当前 `ITrafficScheduler` 仍是每拍局部协调端口，不承担完整路线联合规划。

2026-12-11 G0/G1：`TrafficSchedulingRequest` 新增地图指纹与交通版本；
`JointRouteSelectionTrafficScheduler` 以 `AllocatesRoutes=true` 消费候选路线，
用短时窗联合计划安全门禁筛选同格、同边、容量和无进展条件。不安全候选只暂缓新增预约，
不会中断已有动作。该策略仅登记为实验候选，不改变 `SortingApplicationDefault`。

G3 补充：联合调度器通过 `IJointRouteCommitPolicy` 声明最大提交前缀；Fleet 只把该
前缀安装给 EXEC。EXEC 在未到任务目标的前缀末端返回 `PrefixReached`，先收缩预约，
保留目标并清除活动路径；下一拍重新走候选生成和交通安全门禁。该实现仍为实验候选。

全局计划所有权切片：Fleet 每个仿真拍建立唯一计划版本，所有成功路径安装统一经过
`InstallFleetExecutablePath` 授权；低于计划起始交通版本的安装拒绝，人工接管与撤车
清除单机计划授权。源级判据要求 Fleet 仅保留一个实际路径安装调用点。
## 2026-12-14 效率运行时增强的交通边界

- 空闲车离场只向 EXEC 提交停车目标，实际通行仍由 TRAF 原子预约。
- 路线规划缓存只复用规划结果，不缓存或继承交通持有权；交通/计划版本变化会使旧键失效。
- 路径不变跳过发生在计划安装前，不改变 TRAF 当前所有权。
- 实时 ETA 影子层是 TRAF 之外的只读信号，不成为第四套资源所有权；预测快照不能替代预约。
- 跨拍时间窗租约、令牌、版本、有效期、续签、撤销和优先级抢占由 ADR-0043
  的实验候选实现；默认关闭，TRAF 仍是空间资源唯一写入者。

## 跨拍时间窗租约（实验候选）

- `PersistentTimeWindowTrafficScheduler` 包装现有全局调度器，并为自动车辆
  生成未来短视窗 `(格, 时间区间)` 租约。
- 租约表按格和时间区间互斥；同组租约整批提交，任一同格重叠则整批拒绝。
- 每拍为稳定路径续签并递增租约版本；路径版本变化、不再需要的格、过期或
  高优先级抢占会撤销旧租约。
- 自动车辆未取得整组租约时得到 `DeferReservation`，不提交当前段 TRAF 预约。
- 人工键控、退让和失败恢复不伪造租约，仍遵循原有即时安全路径。
- EXP-0105 四场地全部完成、冲突 0，但分拣中心吞吐下降约 12%，因此默认关闭。

## 固定车道与交叉资源（ADR-0045 Provisional）

- `MapTrafficLayout` 是 MAP 侧不可变公开契约，声明固定方向车道和容量交叉资源；
  `FixedLaneTrafficScheduler` 是调用内层调度器的约束外层，只收紧内层已允许的
  决定，不覆盖内层拒绝或路线选择，也不改变方向或写回地图。
- 新路线按固定方向过滤，跨拍计划约束拒绝反向路径；活动指令不被撤销。
- 需要新增预约的车辆进入交叉资源前，按唯一持有资源格的机器人计数，并计入
  同拍已获准进入者；已经持有资源格的车辆可继续离开，不重复占用名额。
- 同拍名额是准入保守估计，不是持有关系。TRAF 的原子预约失败后，下一拍从真实
  持有格重建占用；TRAF 始终是空间所有权的唯一写入者。
- 时间窗租约可包在固定车道外层之外，并把固定车道路线代价透传给规划器；
  `SortingScenario` 可识别嵌套 Acyclic。滑动空间窗口仍由独立调参控制，不与租约
  合并成同一状态。
- Fleet 从最外层读取完整布局指纹并写入调度请求；外层包装器必须向内透传。固定
  车道层在调用内层前拒绝缺失或不匹配的指纹，避免同一几何地图下隐藏布局分叉。
- 固定布局可随地图文件/版本保存回读，也可在内存显式构造并注入实验；实验执行档案
  记录布局指纹。ADR-0045 现为 Provisional：分拣中心地图族20车由场景装配自动
  启用列交替v5外层；30车默认Acyclic但可显式开启灰度，其他车数和其他场地继续Acyclic，显式关闭可回退。窗口、租约
  和三层组合长跑未通过，不随固定预设开启；布局编辑/选择 UI 仍未实现。
- 仓库 A 已有顺时针外环固定布局候选并通过全图强连通与站点服务格规划测试，但未进入
  默认或效果矩阵；其他地图不能直接复用分拣中心方向。
