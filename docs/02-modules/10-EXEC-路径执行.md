# MOD-10 · EXEC · 路径执行

| 项 | 内容 |
|---|---|
| 上级设计 | ARCH-01 §3.5、ADR-0005（Provisional） |
| 成熟度 | 详细设计基线；ADR-0005 Provisional；每车 `PathExecutionController` 组合独立 `PathExecutionState`、执行规划与设备端口，并是设备端口的唯一存储所有者；自动目标重置、活动路径、游标、目标/路径/剩余路径只读查询、显式段生命周期、下一段 TRAF 申请与等待/阻塞计时查询、人工直连目标/执行重试/最近结果只读查询、人工直连与手动前进命令、到达预约收缩、设备提交与接受后阶段推进、失败分类、活动退让计划、不可变执行结果以及单机/全队停止与人工接管清理已迁入 EXEC；拍内调用顺序、交通换约、运行状态映射、失败业务处置与退让策略仍由 FleetSimulation 编排 |
| 所属层 | L2 |

> 代码级细化见 [MOD-CODE-01 §3.5 EXEC](12-模块设计与当前代码映射.md#exec)。

## 1. 模块速览

EXEC 接收已确认的格路径，持有活动路径与游标，逐段申请通行权并向 VEH 下发相对动作。

| 能力 | EXEC 负责 | 明确不负责 |
|---|---|---|
| 活动路径 | 接收、持有、取消和替换 | 搜索路径 |
| 段拆分 | 同向连续格合段、计算段末 | 决定业务优先级 |
| 通行申请 | 向 TRAF 提交段申请并消费结果 | 修改占用规则 |
| 动作规划与下发 | 规划先转向/后轴向位移，交给 VEH；等待动作完成 | 自行推进位姿 |
| 结果发布 | 到达、取消、阻塞、失败 | 更改任务生命周期 |

**执行现场检查点（已开发未验证）**：`PathExecutionController.CaptureCheckpoint` 捕获活动路径、
`Unrequested/Granted/Turning/Moving` 段阶段、段终点、游标、等待/阻塞计时、重试、
最近结果序号和死锁恢复记账。自动转向/位移由 `RobotPhysicalCheckpoint` 同时保存位姿、
执行器内部进度、单槽待执行命令和命令序号；`IRobotDevicePortCheckpoint` 补充仿真设备端口
最近命令结果。`FleetExecutionCheckpoint` 同时携带 `ITrafficPolicyCheckpoint` 的持有格、
等待边和版本，恢复时先校验候选位姿、设备、策略和交通现场，再统一安装。
人工直连目标、手动前进窗口和死锁退让计划也已进入检查点：`ManualDirect` 与 `Recovering`
可恢复；长按前进只有已登记松开请求时才恢复，避免失去键盘输入后自动续约。活动手动转向
保存起点和当前位姿，但恢复时安全停车并清空持续转向意图，不重新建立“键仍按住”的不可见状态。
真实设备只能在适配器实现可原子恢复的检查点端口后参与。
该能力不改变 EXEC→TASK 零依赖，ADR-0005 仍为 **Provisional**。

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
- 当前实现中下一段申请、等待归因、到达预约收缩、设备命令投递、接受后的阶段推进、执行失败清理、单机/全队停止清理和人工接管清理已由 `PathExecutionController` 执行；目标、活动路径/游标和剩余路径通过只读查询提供给快照与编排。Fleet 仍决定拍内调用顺序、设备拒绝后的停机、运行状态映射、失败计数与重试参数，同时编排人工通道与退让策略。

信任边界：

- TASK 移交的是整条已确认路径，不是逐格询问。
- EXEC 不得读写 TASK 的生命周期字段，也不得回调 TASK。
- TRAF 的许可只代表资源可用；EXEC 仍需保证“未获许可不下发进入下一段”。
- VEH 不知道目标格和整条路径，EXEC 必须自行维护段边界和游标。

## 3. 当前实现

当前执行逻辑位于：

- `FleetSimulation.TryAdvanceDispatch`
- `FleetSimulation.IssueCommandForSegment`
- `PathExecutionController` 及其唯一 `PathExecutionState`

已新增 `IPathExecutionPlanner` / `DefaultPathExecutionPlanner`，生产 `FleetSimulation` 通过该端口生成同向段与下一动作。
生产路径中每台机器人由一个 `PathExecutionController` 持有自动目标、不可变活动路径、游标、段末和 `Unrequested/Granted/Turning/Moving` 显式段生命周期；控制器通过 `AdvanceReservedPath` 负责活动路径存在后的单车拍内序列：到达、游标同步、转向/位移段结算、TRAF 申请、等待归因、动作规划、设备投递、接受后阶段推进、到达预约收缩和失败后的执行状态/预约清理。
退让策略和死锁恢复计数仍在 `FleetSimulation` / `DeadlockRecoveryState`；人工通道副作用、停机、运行状态映射、失败计数与业务处置仍由 Fleet 编排，但执行状态、等待状态、设备接受后的阶段、失败清理和到达/取消/失败结果已由 EXEC 持有，C2 尚未全部完成。

当前代码分布：

| 责任 | 当前承载位置 | 性质 |
|---|---|---|
| 活动路径与游标 | `PathExecutionState.ActivePath` / `PathIndex`；控制器 `HasActivePath` / `TryGetActivePath` / `RemainingPathCellCount` / `GetRemainingPathCopy` 提供只读投影；状态入口拒绝负格坐标和非法路径阶段输入 | **已独立并接入生产路径；新增入口校验未验证；Fleet 不再直接读取执行状态字段** |
| 自动目标 | `PathExecutionState.GoalCell` / `AssignGoal` / `ClearGoal`；控制器 `HasGoal` / `TryGetGoal` 提供只读查询 | **已独立并接入生产路径；Fleet 不再直接读取执行状态字段** |
| 当前段生命周期 | `PathExecutionController.CompleteMovingSegment` / `CompleteTurnIfNeeded` + `PathExecutionState.SegmentPhase` | **游标同步与阶段结算由 EXEC 协调，并接入生产路径** |
| 阶段意图与路径准备 | `TaskExecutionHandoff` + `ITaskExecutionCommandPort`；`ConfirmedPathTaskExecutionPort` 在目标 handoff 前向无执行副作用准备端口请求候选路径。默认 fixed-first 只对已停止的首调度位准备，其他机器人保留目标-only。端口先校验任务号/机器人号为非空、最多 128 字符且不含控制字符，并校验阶段，再校验空集合、目标、当前起点、首尾、可通行性、四邻接连续性和非负交通版本，失败不先改目标；准备前沿候选统一校验非空/限长机器人号、非负调度序与等待 tick、重复成员，并以独立只读快照传给注入策略，返回值还必须完整属于该快照候选 | **已实现并接入默认组合；EXP-0024 Debug/Release 144/144 与 direct/leading 持平；新增原子校验、handoff 标识边界与前沿请求快照/门禁未验证** |
| 路径拍内提交 | `PathExecutionController.StagePath/TakeStagedPath`；下一次逐车调度校验起点、目标和交通版本后安装，否则回退 Fleet 重规划；待提交路径在 `StagePath` 入口先复制，再用同一快照校验地图、首尾和四邻接连续性；`InstallExecutablePath` 与状态所有者 `Accept` 同样先复制再验证安装，确认路径始终强制使用交通版本门禁 | **已实现并有单机采用、失配回退、标志绕过和确认路径免规划安装判据；新增入口快照校验未验证** |
| 待提交路径终态清理 | 人工接管、执行失败、普通手动拒绝、死锁恢复失败和取消均同时清除待提交路径；活动路径、结果和交通预约仍按各自既有原子次序处理 | **已开发未验证** |
| 退让重规划候选清理 | `CompleteDeadlockRetreat` 在 `RequiresReplan=true` 时同时清除活动路径、待提交候选与预约收缩状态；无需重规划的路径内退让仍回退游标并保留候选 | **已开发未验证** |
| 退让完成必需条件 | `RequiresReplan=false` 时必须在任何状态清理前确认活动路径存在、目标位于路径中且目标索引不高于当前游标；无路径、路径外目标或向前目标抛出显式异常并保持退让、等待和段状态不变 | **已开发未验证** |
| 退让完成身份 | `CompleteDeadlockRetreat` 要求传入计划与当前 `DeadlockRetreat` 完全一致；缺失、替换或过期计划在状态变更前失败 | **已开发未验证** |
| 规划失败原子收尾 | `InstallPlannedPath` 对失败结果先记录并校验分类，再清除待提交路径和自动目标；分类非法时保持原状态 | **已开发未验证** |
| 路径交通版本值域 | 待提交路径的交通版本始终要求非负；`RequireTrafficRevision=false` 只关闭版本相等比较，不允许携带非法负版本 | **已开发未验证** |
| 下一段预约阶段门禁 | `TryReserveNextSegment` 在 TRAF 调用前要求当前段阶段为 `Unrequested`；已有 Granted/Turning/Moving 段时显式拒绝，避免交通授予后才登记失败 | **已开发未验证** |
| 活动路径与候选互斥 | `InstallExecutablePath` 在活动路径通过校验并被状态接受后立即清除暂存候选，避免控制器同时持有活动路径与旧目标上下文候选 | **已开发未验证** |
| EXEC 状态可见性 | `PathExecutionController.State` 仅 Core 内部及测试程序集可见；生产适配、TASK、TRAF 和 VIEW 只能经控制器命令与查询访问执行状态，不能直接修改路径、游标或等待事实 | **已开发未验证** |
| 失败/拒绝退出恢复 | `FailExecution` 与 `RejectManualCommand` 在发布终态结果前清除活动退让计划；失败/拒绝并终止恢复流程后不得保留恢复意图 | **已开发未验证** |
| 退让开始地图门禁 | `TryBeginDeadlockRetreat` 在写入活动退让前校验目标与可选首步在地图内且可通行；重复开始继续返回 false 并保留原退让 | **已开发未验证** |
| 退让步骤解析 | `TryResolveDeadlockRetreatStep` 先要求当前格在地图内且可通行；目标已等于当前格时直接返回零距离到达步骤且不依赖活动路径；尚未到显式首步时使用首步，到达后继续从活动路径推导下一格，并要求步骤可通行且与当前格距离恰为 1 | **已实现并由 `PathExecutionControllerTests` 验证** |
| 批量路径安装候选 | `FleetSimulation.ApplyBatchPathGoals` 对需要收缩的预约要求交通策略通过 `ITrafficPolicyBatchReservation` 原子提交整批脚下格预约；任何请求失败时持有格、等待边、交通版本、机器人与执行状态均不变，成功后才应用目标。全部机器人都已只持脚下格时无需交通事务。下一拍统一规划，并在逐车预约前一次性检查/安装同版本候选 | **实验实现；减少失配但改变完成结果，不设默认；新增交通事务边界未验证** |
| 活动路径安装 | `PathExecutionController.InstallPlannedPath(PathResult)` / `InstallExecutablePath(cells)`；成功安装只读活动路径并重置预约收缩，失败清除目标并记录分类原因；已准备/确认路径不再由 Fleet 直接调用 `State.Accept`；执行中每拍通过 `MarkExecutionTickStarted` 重置重试计数 | **已实现并接入普通规划、前沿准备路径和批量候选安装；PLAN 搜索仍由 Fleet 发起** |
| 找同向直段 | `DefaultPathExecutionPlanner.PlanSegment`；控制器统一校验非空路径、有效游标、非负窗口和 null 返回，将段格复制为只读快照后校验索引/格数/逐格归属 | **已独立为可注入端口；新增返回值门禁已开发未验证** |
| 执行规划身份 | 可选 `IPathExecutionPlannerIdentity`；默认执行规划器提供稳定 `PolicyId`，实验与故障证据通过 Fleet 缓存标识记录，自定义实现未提供身份时回退类型名 | **已开发未验证** |
| 下一段通行申请 | `PathExecutionController.TryReserveNextSegment` | **段规划、TRAF 申请和等待归因已由 EXEC 执行；Fleet 只决定调用时点并映射运行状态** |
| 交通结果统一验收 | 所有 EXEC 预约调用统一经 `ReserveTraffic`，拒绝畸形结果、地图外/不可通行阻塞格和阻塞方/格主人不一致 | **已开发未验证** |
| 转向前进 | `PathExecutionController.AdvanceReservedPath` → `PlanNextCommand` / `SubmitCommand` | **单车拍内序列、规划、设备投递和接受后阶段应用均由控制器承担；Fleet 只映射返回状态与失败处置** |
| 等待归因 | `PathExecutionState.WaitingForRobotId` / `WaitingSinceTick` / `BlockedCell` / `BlockedSinceTick`；阻塞机器人编号必须非空白、最多 128 字符且不含控制字符；`ObserveWaitForBlockedCell` 统一执行“非等待清除、同格保持、换格重置”，`TryGetWaiting` 区分手动无计时归因与自动等待，`TryGetBlockedCell` 提供持续阻塞投影；Fleet 只消费查询结果并判定阈值；`AgvSnapshot` 同时发布等待起始 tick、阻塞格和阻塞计时 | **已独立并接入生产路径；观察与查询结果均有字段级判据；Fleet 对等待字段直接读取为 0；快照扩展、编号边界与等待元数据监督均为已开发未验证** |
| 执行结果 | `PathExecutionState.LastOutcome` / `PathExecutionOutcome.Sequence`；控制器 `TryGetExecutionOutcome` 提供只读结果；`AgvSnapshot.ExecutionOutcome` 只读暴露；TASK 按消费游标读取到达结果。结果可携带成对可空的 `PathRevision + EventTick`，用于把到达、取消或失败绑定到接受该结果时的活动路径版本；旧记录缺字段时保持 null。自动到达、手动直连、失败、取消和拒绝都在交通收缩/执行状态清理之前预检结果序号容量；达到 `long.MaxValue` 时不产生半提交。结果写入继续校验分类、稳定码、原因、结果格、序号及路径时间身份；自动/人工执行的位置一致性、路径/转向门禁及监督器规则保持 | **执行结果发布前序号预检为已开发未验证；路径时间身份往返与旧字段兼容已由专项测试验证；其余历史执行结果判据沿用验证前证据** |
| 路径身份与实验到达观测 | `PathExecutionState.PathRevision` 在每次接受新活动路径时单调递增；`FleetSimulation.CaptureArrivalPredictionContexts` 在拍末只读发布路径版本、完整活动路径、游标、当前格、位姿、段阶段、等待/退让状态和运动参数。实验观测器用路径版本 + 完整路径 SHA-256 绑定预测，路径替换时将旧预测终止为 `Replanned`；结果带 `PathRevision + EventTick` 时只在目标与版本可比配的情况下绑定最终到达，无法绑定旧路径的历史到达形态归为 `Cleared` | **已实现并用于 EXP-0008；不改变生产推进、默认规划或交通策略** |
| 等待/退让感知实验观测 | `WaitingAwareArrivalPredictionExperimentObserver` 只读消费 EXEC 的实际路径游标、进入 tick、等待和退让观察，在实验内比较固定理想时间线、累计延迟结转、有界衰减和不确定性包络；路径版本变化时旧预测独立失效，未完成路径不形成零误差 | **实验专用并用于 EXP-0047；未接入生产 EXEC，不改变执行结果** |
| 等待前事件预测实验观测 | `PathExecutionController.EventReplanObservation` 只读暴露事件重规划计数和最近记账 tick；Fleet 的 `CaptureEventReplanObservations` 逐车复制该观察。EXP-0048 用事件计数增加 + 实际 `PathRevision` 变化判定成功安装 EventReplan，使用真实记账 tick 建立标签；attempt、无变化和质量拒绝仍分开统计 | **实验专用并验证；不改变事件重规划准入、EXEC 或生产默认** |
| 执行结果值对象契约 | `PathExecutionOutcome` 构造期要求已定义分类、非负序号和格；Arrived 必须有格且不得携带原因/稳定码，Failed/Rejected 必须同时有原因和稳定码，Cancelled 必须有原因且不得携带稳定码；`PathRevision` 与 `EventTick` 必须同时为空或同时存在且非负；原因和码有界且不含控制字符 | **已实现；值对象边界与旧字段兼容有专项判据** |
| 执行结果持久化边界 | `AgvSnapshotJsonConverter` 与任务仓库执行检查点双向保留 `PathRevision` / `EventTick`，读写两端要求结果序号为正，并通过 `PathExecutionOutcome` 构造器重新校验分类、格、原因、稳定码、文本与路径时间身份；旧记录缺字段时按 null 兼容，拒绝畸形实验或故障记录 | **已实现；JSON 与检查点往返及旧记录兼容已通过专项测试** |
| 执行重试与失败分类 | `PathExecutionState.ExecutionRetryCount` / `ExecutionRetryNotBeforeTick` / `LastFailure`；控制器 `TryBeginAutomaticExecutionRetry` 原子校验冷却启用、重试上限和最早重试 tick，通过后清旧结果/阻塞观察并递增计数；`RetryObservation` 只用于只读投影，`RecordFailureReason` 记录分类而不触碰其他字段。Fleet 只提供冷却/上限参数并映射运行状态；死锁冷却使用独立字段 | **已实现并接入生产路径；重置、查询、自动重试转换、分类记录与冷却设置已有历史判据；重试门禁原子迁移未验证** |
| 重试冷却重置 | 自动换目标、人工接管和取消同时重置重试计数与最早重试 tick，丢弃旧冷却门禁；显式开始自动重试仍保留既有冷却观测值，不改变重试判据 | **已开发未验证** |
| 人工直连目标 | `PathExecutionState.ManualDirectTarget` + `ManualRunScanner`；控制器 `BeginManualDirect` 写入目标、`TryGetManualDirectTarget` 提供只读目标；开始由 `TryReserveManualDirectMove` 扫描并预约走廊，手动前进由 `TryReserveManualStep` 续约当前格和前方一格，到达由 `CompleteManualDirectArrival` 释放走廊、保留落点格并发布结果 | **已实现并接入生产路径；Fleet 不直接访问执行状态；清理反向实验可证伪；停机、旧计划清理和调用时点仍在 Fleet** |
| 手动前视运行 | `PathExecutionState.ManualForwardRun` + 控制器 `BeginManualForwardRun` / `RebaseManualForwardRun` / `ClearManualForwardRun` 命令与查询；窗口设置、仅停止续约、重定位、制动清除、被挡归因、成功续约远端更新与预约收缩重置由 EXEC 持有，Fleet 保留调用时点 | **已实现并接入生产路径；Fleet 直接状态访问为 0；窗口、重定位、清除、被挡归因与长按回归通过** |
| 手动长按转向起点 | `PathExecutionState.ManualTurnStartRadians` 唯一持有首次按下朝向；控制器提供记录、查询和清除。重复按下不覆盖原起点，结束、拒绝、停止、自动目标和终态收尾清除 | **已开发未验证** |
| 手动结果成功码一致性 | `ManualCommandExecutionResult` 与 `ManualForwardRunExecutionResult` 均要求 `IsAccepted` 与各自固定成功码双向一致；拒绝结果不得携带受理码，受理结果不得伪造其他稳定码 | **已开发未验证** |
| 活动死锁退让计划 | `PathExecutionState.DeadlockRetreat` + 控制器 `TryBeginDeadlockRetreat` / `TryResolveDeadlockRetreatStep` / `CompleteDeadlockRetreat` / `AbortDeadlockRetreat`；目标、下一小步、重规划要求、活动退让唯一性、步骤解析及完成/放弃状态收尾由 EXEC 持有；显式首步只在尚未到达时优先，到达后沿活动路径继续推导；受害者选择、冷却、交通收缩与命令提交仍由 Fleet/TRAF 执行 | **已实现并接入生产路径；重复开始、连续多步、路径内回退游标、路径外作废路径、部分退让中止回对齐均有可执行判据** |
| 退让完成阻塞证据清理 | `CompleteDeadlockRetreat` 在完成退让后同时清除等待归因和旧阻塞格/计时；部分退让中止使用带当前格的 `AbortDeadlockRetreat` 回对齐路径并清除失效等待元数据，保留现场供下一拍重新决策 | **已实现；长场景实验与控制器回归通过** |
| 死锁退让快照投影 | `AgvSnapshot` 新增可选退让目标格、下一步格、重规划标志和受害者选择原因；原因由 Fleet 记录当前策略、等待起点、剩余路径、调度序和持有预约数。JSON 兼容旧记录并拒绝负格、原因/目标缺失配对或目标存在但状态非 Recovering 的矛盾组合 | **已开发未验证** |
| 停止与接管清理 | `PathExecutionController.ResetForManualTakeover` / `CancelForRobotStop` / `CancelForFleetStop` 统一清除目标、活动路径、等待、人工通道、退让计划、重试计数与预约收缩状态；停止路径先通过幂等单格换约收缩交通预约，成功后才停止机器人、发布取消并清理执行状态 | **已实现并接入生产路径；单机/全队阻塞格计时差异有字段级判据；全队停止落地格监督沿用旧证据；新增原子收缩未验证** |
| 人工接管转向清理 | `ResetForManualTakeover` 同时清除 `ManualTurnStartRadians`；目标、路径、等待、直连、前进、退让、重试与预约收缩继续按原语义清理，不改变交通或机器人位姿 | **已开发未验证** |
| 自动换目标清理 | `PathExecutionController.ResetForAutomaticGoal` 清除待提交路径、活动路径、旧结果、等待、人工通道、退让计划、重试计数与预约收缩状态，写入新目标并保留阻塞格计时；Fleet 在调用前先用一次交通换约把预约原子收缩到当前格，拒绝时保持旧目标、执行状态、机器人动作和预约不变，成功后才停止与清理 | **已实现并接入 `SetGoal`；字段级清理和阻塞计时保留沿用旧证据；新增原子交通预检未验证** |
| TASK Park 清理 | TASK 的 `Park` handoff 在目标切换成功后额外清除旧阻塞观察；普通自动目标切换继续保留阻塞格计时。单车目标、确认路径和批量目标提交均传递该标志，交通预检失败时不产生清理副作用 | **已开发未验证** |
| 批量 Park 唯一性 | 批量 handoff 收集期要求 Park 目标不得与同批其它机器人目标重合，Fleet 批量应用前再次检查；失败发生在交通预约和目标执行副作用之前 | **已开发未验证** |
| 批量 handoff 上下文 | 收集时为每车冻结当前格、原目标、调度状态、交通版本、活动路径存在性/游标和待提交路径存在性；提交前重新采集并要求完全一致，不一致以 `BATCH_HANDOFF_CONTEXT_CHANGED` 拒绝整批。目标应用、交通事务和 TASK 状态提交均尚未发生 | **已开发未验证** |
| 批量目标副作用失败 | 交通事务成功后执行目标副作用，该阶段不调用外部策略。若仍出现不可预期异常，异常包含 `BATCH_GOAL_SIDE_EFFECT_FAILED`、交通已提交、失败机器人、批次位置和已应用数量；不尝试猜测性回滚，由 SIM Host Faulted 保存现场证据 | **已开发未验证** |
| 批量任务绑定门禁 | 批量命令端口强制包含只读 pending handoff 展开；Dispatcher 在 Commit 前按 `ToPickup/ToDrop/Return/Park` 阶段核对任务存在性、RobotId 绑定与当前任务状态，Park 必须处于 AwaitingReassignment 或终态且无绑定。失败码为 `BATCH_TASK_BINDING_CHANGED`，不提交目标或交通事务 | **已开发未验证** |
| 自动目标手动缓存清理 | 单车和批量目标切换统一先停止非空闲机器人，并删除 Fleet 的手动转向起始角缓存；避免自动目标覆盖中途手动转向后，下一次转向沿用旧起始角 | **已开发未验证** |
| 非批量 handoff 绑定门禁 | Dispatcher 在调用同步执行端口前校验任务属于当前调度器、阶段与前置状态匹配、已有绑定与 `_robotToTask` 一致。初始分配/接力可从未绑定任务建立新绑定；ToDrop、Return 和 Park 必须绑定同一机器人。失败返回 `TASK_HANDOFF_BINDING_MISMATCH` 且不调用执行端口 | **已开发未验证** |
| Handoff 迁移预检 | 初始分配额外要求 `Created/AwaitingReassignment→Assigned→ToPickup` 合法，ToDrop 要求 `Picking→ToDrop` 合法，Return 要求 `Dropping→Returning` 合法；接力在目标移交前确认当前任务可进入 Completed。任何迁移不可用时执行目标不提交 | **已开发未验证** |
| 终止处置迁移预检 | 超时收尾在 Park 前预检 Completed/Failed；回流超时要求 Completed，其余超时状态要求 Failed。执行失败策略返回 FailTask 时也在事件与目标副作用前预检 Failed；取消、抢占和改派沿用既有前置门禁 | **已开发未验证** |
| Handoff 事件预检 | 每次同步 handoff 在执行端口前使用 Fleet tick、仿真时刻和任务卸货完成时间调用统一事件上下文校验；动态执行失败码/详情先规范化。Transition 在修改任务状态前也执行该上下文校验 | **已开发未验证** |
| 不可预期异常收敛 | 已知状态、绑定、文本、事件时间和交通约束均在目标副作用前预检；预检后仍发生不可预期异常时不尝试猜测性目标回滚，交由 SIM Host 进入 Faulted 并保留证据 | **已开发未验证** |
| 设备执行失败与恢复 | 自动段、人工直连和退让统一调用 `PathExecutionController.FailExecution` 清理执行状态并发布失败；死锁恢复失败调用 `FailDeadlockRecovery` 作废路径/退让/等待/人工意图并发布稳定失败；普通手动 Move/Turn/长按调用 `RejectManualCommand` 发布 `Rejected`。失败/拒绝稳定码、详情和取消理由在任何预约释放、停机或状态清理前通过同一状态规则校验；失败/拒绝格和重试 tick 也先行校验；交通预约再通过幂等单格换约收缩，失败时不停止机器人或清理执行状态；`AdvanceReservedPath` 在结算游标或段状态前校验机器人号、位姿、预约窗口与 tick，并拒绝无法映射到地图格的真实位姿；退让完成也先校验目标/首步。Fleet 只保留稳定码映射、停机时点、运行状态、计数和业务处置；手动单次拒绝不升级为永久失败；设备失败桌面 5/5 沿用旧证据 | **执行状态、失败/拒绝结果、交通收缩与清理由 EXEC 持有；Fleet 保留运行状态、计数、重试参数与业务处置；新增结果文本前置校验、失败原子收缩未验证；真实设备未验证** |
| 预约收缩 | `PathExecutionController.TryShrinkReservationToCurrentCell` + `PathExecutionState.ReservationShrunk` | **申请动作与幂等状态均已由 EXEC 持有；Fleet 只决定调用时点** |
| 到达收尾 | 自动路径使用 `AdvanceReservedPath → TryShrinkReservationToCurrentCell`；已到目标的空闲无路径状态使用 `TryPublishArrivalAtGoal`；人工直连使用 `CompleteManualDirectArrival` | 到达三条件、结果发布、预约释放/保留均由 EXEC 持有；自动到达按当前格幂等，已有同格 Arrived 时不再递增结果序号；路径到达收尾清空已耗尽活动路径，Fleet 只决定调用时点并映射 `DispatchState` |
| 到达等待归因清理 | 自动路径到达、空闲目标到达和人工直连到达在发布/确认 `Arrived` 后清除等待方、等待起点、阻塞格与阻塞起点，避免已到达车辆继续输出旧等待事实 | **已开发未验证** |
| 状态投影监督 | 不可变机器人快照同时携带 `DispatchState`、人工直连目标和执行结果；监督器要求 `ManualDirect` 与目标存在性一致、`Arrived` 与当前格匹配的 `Arrived` 结果一致 | **已实现只读一致性判据；失败类状态映射暂不纳入监督** |
| 同向段与动作规划 | `Simulation/PathExecutionPlanner.cs`；控制器在 TRAF 申请前校验段与当前游标和活动路径逐格一致；设备提交前校验计划只含转向或位移之一、命令类型与计划标志一致，并要求当前段处于 `Granted`。路径推进计划不得使用零角度转向或零距离位移，`RobotCommand.Turn` 构造期拒绝非有限角度；阶段/命令校验失败均不调用设备端口，设备接受后的状态应用入口重复校验 | **已独立并接入生产；新增段/计划结构校验、非有限转向、零进展计划拒绝与设备副作用前置阶段门禁未验证** |
| 路径动作几何统一 | 段级 `DefaultPathExecutionPlanner` 调用 `RouteCommandBuilder.PlanSegmentAction` 计算转向角、前向距离和预期位姿；逐格 `Build` 继续以当前实到格心为后续格方向来源，保留原诊断语义。两套入口共享最短转角和段方向计算，不再各写一份核心几何公式 | **已开发未验证** |
| 人类可读完整指令计划 | `RouteCommandBuilder` | 有测试；生产段级规划现使用其段级动作入口，完整逐格指令序列仍为诊断/候选能力 |

这组事实说明当前系统具备执行行为，但没有满足目标职责边界。

## 4. 目标设计

| 组件 | 职责 |
|---|---|
| `PathExecutionController` | 单机器人活动路径、待提交路径、下一段申请、设备提交与段生命周期 | **已实现并生产接线**：组合唯一状态、动作规划器、设备端口和带交通版本的候选路径；设备端口只由控制器持有，Fleet 兼容查询委托到执行计划；资源型端口可由 Fleet 在加车失败回滚或撤车后按 `IDisposable` 释放；段规划、TRAF 申请、等待归因、设备投递、接受后阶段推进、失败清理及停止/接管清理由控制器完成；设备拒绝后的运行状态映射仍由 Fleet 完成。端口所有权与释放生命周期为**已开发未验证** |
| Dispatch 状态写入入口 | `RobotPlan.State` 对外只读、setter 私有；Fleet 运行编排统一经 `SetDispatchState` 写入，入口先拒绝未定义枚举。该入口只保证状态值合法，不等于已建立完整迁移白名单；具体状态含义和分支仍由 Fleet 运行编排负责 | **已开发未验证** |
| 执行结果映射与位置 | 自动到达保持 `DispatchState.Arrived`；人工直连完成后按既有语义回到 `Idle`，允许保留 `Idle + Arrived` 结果。失败只允许局部失败态，取消/拒绝必须回 Idle。所有到达结果必须携带格；位姿有效时取消、失败和拒绝也必须携带实际发生格。结果格须与当前格一致，分类枚举保持既有数值编码 | **已开发未验证** |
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
| `MOTION_FAILED` | VEH 无法继续执行动作 | 安全停止并告警；自动段映射为 `ExecutionFailed` 与 `DEVICE_*` 原因 |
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
| 执行推进、设备副作用与退让策略仍由 `FleetSimulation` 编排 | 职责混合 |
| `RouteCommandBuilder` 与实际执行拆段逻辑重复 | 双实现风险 |
| 活动路径/游标/段末与转向/位移标志已由 `PathExecutionState` 持有 | **第一批状态迁移完成** |
| TASK→EXEC 参数仍移交目标；执行适配器在同一 handoff 内准备整条候选路径 | **部分闭环，路径对象尚未直接进入 handoff 参数** |
| 段与动作规划已通过可注入端口独立 | 已实现并接线 |
| `AgvSnapshot.Cell` 仍是非空运行期兼容字段；JSON 边界已由 `AgvSnapshotJsonConverter` 改为新记录 `cell:null`、旧记录接受 `(0,0)` 占位 | **部分迁移：`HasValidCell/ValidCell` 已加入；TASK 到达/失败比较、监督业务格检查和 WES 投影已改用 `ValidCell`；JSON 迁移已开发未验证，底层运行期字段契约尚未改为可空** |
| 执行结果没有独立端口 | 目标设计未实现 |
| `PathExecutionOutcome` 已有可选路径版本和发生 tick；EXP-0008 中 58 条无法绑定旧路径的历史到达形态独立归为 `Cleared`，不再形成最终样本缺口 | **观测身份契约已补齐；不表示时间窗预约已实现** |
| 游标同步与段结算已有独立状态方法与 Core 判据 | **已实现（简单状态机）** |
| 取消时安全停稳点未定义 | 待决策 |
| 人工接管没有任务级暂停状态 | 与 TASK 共同缺口 |
| “请求阻塞”与“任务失败”在事件层未分离 | 可观测性缺口 |

## 11. 测试矩阵

| 判据 | 应验证内容 | 反向实验 | 当前情况 |
|---|---|---|---|
| EXEC-T01 单调执行 | 游标只随完成段前进 | 跳过未完成段 | `PathExecutionStateTests` 覆盖段完成结算、拒绝自动后退和显式恢复后退 |
| EXEC-T02 多折角 | 每折角先停转、再位移 | 同 tick 连发转向与位移 | `PathExecutionStateTests.SegmentLifecycle_TurnsThenMovesThenSettlesAtSegmentEnd` 与控制器转向/位移专项源码存在；本轮未重新执行 |
| EXEC-T03 通行门禁 | 未授予不下发新段动作 | 去掉授权检查 | `TryReserveNextSegment_GrantsWholeSegmentAndBeginsExecution`、`TryReserveNextSegment_BlockedRecordsWaitingAndDoesNotBeginSegment` 判据源码存在；本轮未重新执行 |
| EXEC-T04 等待归因 | 每次拒绝有阻塞方与阻塞格 | 只返回布尔失败 | 直接阻塞方、总等待 tick、阻塞格和持续阻塞计时由 `PathExecutionState` 持有；快照、非环阻塞与死锁专项通过 |
| EXEC-T05 到达判定 | 实际位姿到达后才发布结果 | 按指令下发判定到达 | `TryPublishArrivalAtGoal_RequiresIdleNoPathAndMatchingGoal`、`AdvanceReservedPath_PublishesArrivalAndShrinksReservation` 判据源码存在；本轮未重新执行 |
| EXEC-T06 取消收尾 | 停稳、释放多余预约、保留落脚格 | 取消后残留整条走廊预约 | 单机/全队停止均发布 `Cancelled` 并只保留当前格；全队停止监督器回归通过；精确安全停稳点仍待决策 |
| EXEC-T07 单车唯一路径 | 同车第二路径被拒绝或替换前先取消 | 创建两个游标 | 当前状态结构天然唯一；`Accept` 清除旧结果 |
| EXEC-T08 指令序列一致 | `RouteCommandBuilder` 与实际执行产生等价动作 | 两实现继续漂移 | 3 条固定路线已比较动作类型顺序与最终位姿；完整场景/交通上下文未覆盖 |
| EXEC-T09 不回调 TASK | 反射检查 EXEC 类型成员，源码扫描 TASK/Dispatcher 依赖 | EXEC 持 TASK 回调或引用两类命名空间 | `ExecBoundaryTests` 通过；控制器、状态和扫描器未暴露或引用 TASK/Dispatcher |

专项判据源码存在不等于本轮已执行或通过；禁测期间不得把历史结果外推到当前源码。

## 12. 待决策与代码索引

- ADR-0005 由 Provisional 升级需执行一致性实验。
- EXEC 是否独立端口见 Q16。
- 人工直连归属见 Q17。
- 取消时的停稳点：本拍末、当前格心或最近安全点。
- 活动路径替换是否允许原子覆盖，还是必须先取消完成。
- 代码位置：`src/RobotSim.Core/Simulation/PathExecutionController.cs` 的 `AdvanceReservedPath`、`TryReserveNextSegment`、`CompleteMovingSegment`、`CompleteTurnIfNeeded`、`TryShrinkReservationToCurrentCell`、`SubmitCommand`、`FailExecution`；`FleetSimulation.cs` 的 `TryAdvanceDispatch`、`ShrinkReservationToCurrentCell`、`ArriveFromManualDirect`。
- 指令计划代码位置：`src/RobotSim.Core/Pathfinding/RouteCommandBuilder.cs`。

2026-12-08 EXEC 类别工厂接入：`ExecutionAlgorithmFactory` 通过稳定 ID 创建
`IPathExecutionPlanner`，`ScenarioCompositionRoot` 从统一 Profile 注入。
生产默认仍为 `DefaultPathExecutionPlanner`，执行动作顺序、整段空间预约和等待语义未改变。
Profile 及执行策略身份进入快照、实验、故障证据和 `rcs-task-repository-v5` 恢复门禁。
