# MOD-05 · TASK · 任务管理与调度

| 项 | 内容 |
|---|---|
| 文档编号 | MOD-05 |
| 上级设计 | ARCH-01 §3.6、§4.4–§4.5、§5.3、§5.6、§7.2 |
| 相关 ADR | ADR-0005（**Provisional**）、ADR-0007（**Provisional**）；任务分配 ADR 尚未建立 |
| 所属层 | L2 |
| 成熟度 | 目标职责已确认；任务分配已有可注入策略端口；回流选址和策略最终选型仍待决策 |

TASK 的目标是把业务意图转换为可执行目标，并独立管理任务生命周期。它决定“任务要做什么、何时结束、终态原因是什么”，不决定机器人怎样走、怎样占用道路或怎样执行动作。

## 1. 模块速览

| 能力 | TASK 负责 | TASK 明确不负责 |
|---|---|---|
| 任务记录 | 标识、站点、优先级、外部引用、关键时间戳 | 地图几何与路径搜索 |
| 生命周期 | 白名单迁移、终态稳定、失败/取消原因 | 活动路径、路径游标、段申请 |
| 分配 | 选择机器人并建立唯一绑定 | 逐段通行仲裁、底层运动 |
| 执行协调 | 在拍内把已确认路径移交给 EXEC，后续读取结果 | 直接调用 TRAF/VEH |
| 收敛 | 停留、超时、回流、重派、释放 | 统计展示和协议解析 |
| 业务事件 | 创建、分配、到达节点、完成、失败、取消 | 指标聚合与外部报文编码 |

核心边界一句话：**TASK 管业务状态，EXEC 管执行状态，TRAF 管交通状态，SIM 管运行状态。**

## 2. 职责、边界与信任约定

### 2.1 负责

- 接收已经完成协议校验和外部身份绑定的任务命令。
- 校验任务创建所需的业务信息；站点存在与类型原则由 MAP/TASK 的边界共同保证。
- 维护任务集合、分配队列和每车最多一个活动任务的不变量。
- 选择机器人；选择规则必须位于可替换端口之后。
- 推进任务状态；任务状态只能依据机器人实际位置、停留完成和执行终态推进。
- 处理取消、失败、超时、回流和重派；保证机器人绑定和任务终态成对释放。
- 向 EXEC 移交已确认活动路径；在后续阶段读取 EXEC 发布的不可变执行结果。
- 发布任务生命周期事件，供 STAT、VIEW 和 ADPT 只读消费。

### 2.2 明确不负责

- 不搜索路径，不保存路径游标，不在移交后继续读写活动路径。
- 不直接向 TRAF 申请格或段，不感知“申请被拒”“等待第几次”等执行状态。
- 不向 VEH 下发 Turn/Move，不修改机器人位姿或运动状态。
- 不直接写运行状态、交通占用表或指标快照。
- 不解析 HTTP/TCP/gRPC，不维护身份凭据或传输队列。
- 不把任务状态和外部协议状态合并为一个枚举。

### 2.3 上下游

| 方向 | 对端 | 交换内容 | 约束 |
|---|---|---|---|
| 上游 | SIM | 拍内任务推进阶段、任务命令投递 | 只有 SIM 决定何时推进 |
| 上游 | ADPT | 已校验的任务创建/取消命令、外部任务引用 | ADPT 不分配、不规划 |
| 下游 | PLAN | 目标格请求 | TASK 只持有目标，不持有搜索结果 |
| 下游 | EXEC | 每任务一次活动路径移交 | 仅限 SIM 驱动的拍内阶段 |
| 只读 | MAP | 站点、区域、几何查询 | 不修改地图 |
| 结果来源 | EXEC | 不可变执行结果 | TASK 主动读取，EXEC 不得回调 |
| 只读消费者 | STAT、VIEW、ADPT | 任务事件与快照 | 不得反向修改任务 |

### 2.4 信任边界

- `externalTaskId` 不是内部任务号；内部 `rcsTaskId` 由系统生成且不因重试变化。
- ADPT 已经完成认证、版本、字段和幂等准入，但 TASK 仍需执行任务级不变量校验。
- PLAN 的路径结果不是通行承诺；EXEC 必须在执行前再次向 TRAF 申请。
- EXEC 的结果只表达执行事实，不直接声明“任务完成”或“任务取消”。

## 3. 目标组件

| 组件 | 单一职责 | 成熟度 |
|---|---|---|
| `TaskRepository` | 保存任务记录、索引和外部任务映射 | 目标设计 |
| `TaskStateMachine` | 纯函数迁移白名单与终态保护 | 当前已有实现 |
| `TaskAssignmentPolicy` | 从候选任务和机器人中选择绑定 | **已实现最小端口**：默认最近空闲车；策略最终选型未决策 |
| `TaskExecutionCoordinator` | 生成目标、请求 PLAN、向 EXEC 移交、读取结果 | 目标设计 |
| `TaskCommandService` | 接收应用层创建/取消命令并返回稳定结果 | **部分实现**：`SortingCommandService` 已覆盖创建/取消与失败分类；尚无命令编号、有界队列和持久幂等 |
| `TaskEventPublisher` | 发布不可变生命周期事件 | 目标设计 |
| `TaskMetricsSource` | 提供去重后的终态事实给 STAT | 当前由 `ThroughputMetrics` 部分承担 |

组件关系：

```text
ADPT 已校验命令
      |
      v
TaskCommandService -> TaskRepository -> TaskStateMachine
                              |
                              v
                   TaskExecutionCoordinator
                       |              ^
                       v              |
                     PLAN            EXEC
                       |              |
                       +--> 活动路径 --+
                                      |
                                  不可变结果
```

`TaskAssignmentPolicy` 与 `TaskExecutionCoordinator` 不应合并。前者回答“谁来执行”，后者回答“如何把业务目标交给执行层并在后续读取结果”。

## 4. 核心数据契约

### 4.1 任务记录

| 字段 | 必填 | 语义 |
|---|---|---|
| `rcsTaskId` | 是 | RCS 内部稳定标识，创建后不变 |
| `taskType` | 是 | 任务类型；当前只支持分拣，不把类型列表固化进状态枚举 |
| `pickupStationId` / `dropStationId` | 是 | 业务站点，不直接写坐标 |
| `priority` | 是 | 业务优先级；默认值与范围待决策 |
| `createdAt` | 是 | 仿真时间 |
| `assignedRobotId` | 否 | 最多一个活动绑定 |
| `state` | 是 | 十态白名单中的一个 |
| `externalRef` | 否 | `(principalId, externalTaskId)`，只用于追踪，不参与调度算法 |
| `progressAt` | 是 | 最近一次可观察进展的仿真时间 |
| `finishedAt` | 否 | 进入终态的仿真时间 |
| `failureCode` / `failureDetail` | 否 | 失败或取消原因；终态必须有可读原因 |

`externalRef` 由 ADPT 的持久幂等存储负责唯一性；TASK 保存映射用于查询和事件关联，不承担协议认证。

### 4.2 命令与结果

| 契约 | 输入 | 输出 | 失败语义 |
|---|---|---|---|
| 创建任务 | 已校验的任务意图 | `rcsTaskId` + 受理结果 | 无效站点、重复映射、容量不足均不创建部分记录 |
| 取消任务 | `rcsTaskId` 或已解析外部引用 | 受理/拒绝 + 原因 | 不存在、已终态、不可取消时状态不变 |
| 移交执行 | 目标、已确认活动路径、机器人编号 | 移交受理结果 | 同车已有活动路径时拒绝或先完成受控取消 |
| 读取结果 | 任务关联执行结果游标 | 不可变结果 | 无新结果不改变任务状态 |

执行结果至少包含：

```text
ExecutionResult
├─ robotId
├─ rcsTaskId
├─ outcome          # Arrived / Cancelled / PlanFailed / ExecutionFailed
├─ reasonCode
├─ sourceTick
└─ immutablePayload
```

## 5. 任务状态机

状态白名单与总体设计 §5.3 一致：

```text
Created -> Assigned -> ToPickup -> Picking -> ToDrop -> Dropping
                                                   |-> Returning -> Completed
                                                   `-> Completed

任意非终态 -> Failed
任意非终态 -> Cancelled
Completed / Failed / Cancelled -> 任意状态      禁止
```

| 当前态 | 允许目标态 | 主要判据 |
|---|---|---|
| `Created` | `Assigned`、`Failed`、`Cancelled` | 已绑定机器人 / 明确失败或取消 |
| `Assigned` | `ToPickup`、`Failed`、`Cancelled` | 已移交执行 / 失败或取消 |
| `ToPickup` | `Picking`、`Failed`、`Cancelled` | 实际位置到达上货站 |
| `Picking` | `ToDrop`、`Failed`、`Cancelled` | 停留计时完成 |
| `ToDrop` | `Dropping`、`Failed`、`Cancelled` | 实际位置到达卸货站 |
| `Dropping` | `Returning`、`Completed`、`Failed`、`Cancelled` | 停留完成且有回流 / 无回流 / 异常 |
| `Returning` | `Completed`、`Failed`、`Cancelled` | 实际到达待命点 / 异常 |
| 三个终态 | 无 | 终态绝对稳定 |

状态语义约束：

- `Assigned` 表示任务已有唯一活动机器人，不表示机器人已经开始运动。
- `ToPickup` / `ToDrop` 表示业务行进阶段，不表示执行层已获通行许可。
- `Returning` 是任务回流，不是交通返航或路径执行段。
- “等待交通”“申请被拒”“转向中”不得进入任务状态。
- 终态写入后，取消、完成、失败计数均不得再次增加。

## 6. 核心流程

### 6.1 创建、分配与首次执行

1. SIM 在下一拍任务阶段消费已准入的创建命令。
2. TASK 校验内部任务不变量并创建 `Created` 记录。
3. 分配策略从未终结任务和可分配机器人中选择绑定；策略通过 `ITaskAssignmentPolicy` 注入。
4. 状态迁移为 `Assigned`，随后进入 `ToPickup`。
5. TASK 生成上货目标，请求 PLAN；路径只作为临时只读结果。
6. 在同一拍任务推进阶段，将目标与完整活动路径一次性移交 EXEC。
7. TASK 不再持有活动路径或游标。

分配成功和移交失败必须显式收场：任务不得停在“已分配但从未向执行层提交”的静默状态。

### 6.2 执行推进与结果读取

1. EXEC 在 SIM 后续拍内执行活动路径。
2. EXEC 发布不可变结果，不调用 TASK。
3. TASK 在后续任务推进阶段读取新结果。
4. `Arrived` 与实际位置共同满足时，推进到装货或卸货状态。
5. 非到达结果按错误分类转为等待处置、重派或失败。
6. 人工接管前，TASK 必须被明确暂停、取消或拒绝接管；不得让 EXEC 单方面清空路径而任务仍假设正在执行。

### 6.3 完成、回流与下一单

1. 卸货停留结束后，根据回流策略决定 `Returning` 或直接 `Completed`。
2. `Returning` 的完成判据是机器人实际到达目标待命点；没有可用待命点时可显式就地完成。
3. 终态写入后释放机器人绑定。
4. 任务终态事实只发布一次。
5. 只有机器人已释放且无活动任务时才可参与下一轮分配。

### 6.4 取消、失败与超时

1. 取消命令先检查任务是否存在、是否终态、是否允许取消。
2. 允许取消时，TASK 记录取消意图并通知执行层受控停止。
3. 收到执行层停止结果后，TASK 进入 `Cancelled` 并释放绑定。
4. 无进展超时依据仿真时间与 `progressAt`，不依据墙钟。
5. 失败处置候选包括重派、隔离、人工处理；具体规则仍为 Q5。
6. 不存在无限重试：重试次数、冷却和最终失败条件必须显式配置。

## 7. 关键机制与判定顺序

- 任务状态只能由 TASK 写入；其他模块读快照或事件。
- 任务推进只依据实际位置或 EXEC 的不可变结果，不依据“指令已下发”。
- 同一任务同一时刻最多一个活动机器人。
- 同一机器人同一时刻最多一个活动任务；该上限是当前暂定规则。
- 创建、分配、目标移交、执行结果读取和终态发布均发生在 SIM 驱动阶段。
- 所有队列和任务列表按稳定任务序号遍历，不依赖字典偶然顺序。
- 任务分配策略通过端口注入；默认 `NearestIdleRobotAssignmentPolicy` 保持 FIFO 任务顺序 + 曼哈顿距离最近候选，属历史兼容候选实现。

## 8. 不变量与失败语义

| 编号 | 不变量 | 守护方式 | 证伪判据 |
|---|---|---|---|
| INV-T01 | 任一任务任一时刻只有一个状态 | 单一状态字段与纯函数迁移 | 两处状态同时为真即失败 |
| INV-T02 | 终态不可回迁 | `TaskStateMachine` 终态短路 | 终态再次接受迁移即失败 |
| INV-T03 | 同一任务最多一个活动机器人 | 分配前查询未终结绑定 | 两车绑定同一任务即失败 |
| INV-T04 | 同一机器人最多一个活动任务 | 分配队列过滤 | 一车同时执行两单即失败 |
| INV-T05 | 任务状态不得出现执行态 | 白名单类型约束 | 出现 Waiting/Reserved/Turning 即失败 |
| INV-T06 | TASK 不持有活动路径和游标 | 类型与写入点检查 | TASK 类型出现 path/cursor 写字段即失败 |
| INV-T07 | 任务完成必须有实际位置或执行终态证据 | 推进条件 | 仅按指令下发进入下一阶段即失败 |
| INV-T08 | 终态只计一次 | 去重键 `rcsTaskId` | 重复完成使计数增加即失败 |
| INV-T09 | 任务释放与机器人解绑成对 | 终态处置 | 机器人无任务但绑定未释放即失败 |
| INV-T10 | 外部任务映射不得产生两个活动 RCS 任务 | ADPT 持久幂等 + TASK 映射 | 同 `(principalId, externalTaskId)` 出现两个活动单即失败 |

失败分类：

| 内部类别 | 含义 | 默认处置候选 |
|---|---|---|
| `TASK_INPUT_INVALID` | 站点、类型或参数不满足业务约束 | 拒绝，不创建任务 |
| `TASK_CAPACITY_EXCEEDED` | 任务或分配容量达到上限 | 拒绝或保留在输入层，禁止无界堆积 |
| `TASK_NO_ELIGIBLE_ROBOT` | 当前无机器人满足分配条件 | 短暂等待；超过策略阈值后告警或失败 |
| `TASK_PLAN_FAILED` | 目标不可达或规划输入无效 | 重新规划、换车或失败，按策略 |
| `TASK_EXECUTION_FAILED` | EXEC 明确失败 | 隔离车辆、重派或人工处理 |
| `TASK_NO_PROGRESS_TIMEOUT` | 在仿真时间窗口内无进展 | 记录最后状态与阻塞证据后处置 |
| `TASK_CANCELLED_BY_OPERATOR` | 人工取消 | 进入稳定终态并释放资源 |

## 9. 参数、事件、指标与日志

建议参数：

| 参数 | 当前性质 |
|---|---|
| 每车活动任务上限 | 当前演示固定为 1；是否可配置待决策 |
| 任务队列上限 | 目标参数；必须与 ADPT 入站背压共同设计 |
| 无进展超时 | 当前 120 s，**假设值，未标定** |
| 分配公平性窗口 | 未实现 |
| 失败重试次数与冷却 | 目标参数，规则待 Q5 |
| 回流策略与待命点集合 | 当前固定待命格优先；策略未决策 |

事件：

- `TASK_CREATED`
- `TASK_ASSIGNED`
- `TASK_STAGE_CHANGED`
- `TASK_EXECUTION_HANDED_OFF`
- `TASK_COMPLETED`
- `TASK_FAILED`
- `TASK_CANCELLED`
- `TASK_REASSIGNED`

指标事实：

- 创建数、排队数、活动数、完成数、失败数、取消数。
- 创建到开始、创建到终态、队列等待、回流时长、重派次数。
- 所有时间指标注明仿真时间基准。

日志至少包含 `correlationId`、`requestId`（外部命令时）、`externalTaskId`、`rcsTaskId`、`robotId`、迁移前后状态和原因码。日志不得含凭据。

## 10. 当前实现（静态核对）

| 能力 | 当前代码事实 | 状态 |
|---|---|---|
| 任务记录 | `Tasks/SortingTask.cs` 保存站点、机器人编号、时间戳和周期 | **已实现** |
| 白名单状态机 | `Tasks/TaskStateMachine.cs` 为静态纯函数，十态迁移，终态拒绝 | **已实现** |
| 分拣调度 | `Dispatch/SortingDispatcher.cs` 完成创建、分配、推进、回流、超时和取消 | **已实现** |
| 任务应用命令 | `Dispatch/SortingCommandService.cs` 返回创建/取消受理结果与稳定失败分类；站点缺失、任务不存在和终态取消不再依赖异常控制流 | **部分实现；5 项专项判据** |
| 分配规则 | 按创建顺序 + 到上货格曼哈顿距离最近；默认实现可替换 | **已实现（端口级）** |
| 接力 | `TryHandOffToNextTask` 存在，演示配置默认关闭 | **候选能力** |
| Task UI | `MainForm` 使用真实 `SortingScenario`、`TaskTable`、吞吐栏和统计页 | **已接入运行路径，无 UI 自动化判据** |
| 人工接管守卫 | `ManualTakeoverPolicy` 判定活动任务；`ManualControlCommandService` 在人工目标、直连、前进、转向和全停进入 Fleet 前拒绝 | **已实现；8 项 Core 判据与窗口级全停拒绝通过** |
| 持久任务仓库 | 无 | **未实现** |
| 外部任务映射 | 无 | **未实现** |
| EXEC 协调端口 | 无；当前调度器直接调用 `FleetSimulation.SetGoal` | **未实现** |
| 失败原因结构化 | 记录可读事件，无稳定原因码 | **部分实现** |

当前代码中，`SortingDispatcher` 不拥有活动路径，但 `FleetSimulation` 同时承担执行与交通消费；这是模块边界差距，不等于 TASK 已违反“不得持有路径”的反向约束。实现状态以 [当前实现基线](../03-implementation/当前实现基线.md) 为准。

## 11. 测试矩阵

以下只登记判据，不代表本轮已执行。

| 编号 | 应验证内容 | 反向实验 |
|---|---|---|
| TASK-T01 | 十态合法迁移逐条接受 | 加入一条白名单外迁移，判据必须失败 |
| TASK-T02 | 三个终态全部拒绝回迁 | 放开任一终态边，判据必须失败 |
| TASK-T03 | 分配后目标移交失败会显式收场 | 遗留“已分配但无目标”任务，判据必须失败 |
| TASK-T04 | 一车最多一个活动任务 | 人为再分配第二单，判据必须失败 |
| TASK-T05 | TASK 不持有路径游标 | 在 TASK 写游标，静态判据必须抓出 |
| TASK-T06 | 取消后机器人绑定释放 | 取消后仍用于分配，判据必须失败 |
| TASK-T07 | 无进展超时只用仿真时间 | 暂停墙钟推进后误超时，判据必须失败 |
| TASK-T08 | 终态指标去重 | 重复发布完成事件导致计数增加，判据必须失败 |
| TASK-T09 | 外部任务映射唯一 | 同外部引用创建两活动单，判据必须失败 |
| TASK-T10 | 同输入分配结果稳定 | 让结果依赖哈希遍历顺序，判据必须失败 |
| TASK-T11 | 任务执行中人工控制命令被拒绝，取消后恢复受理 | 让人工命令绕过应用命令服务直接清空 Fleet 目标，判据必须失败 |

2026-12-02 已执行 TASK-T10 相关默认策略/注入策略判据，并纳入 Core 全量。

## 12. 待决策与代码索引

待决策：

- Q5：失败后的重派、隔离或人工处理。
- 任务分配端口的最终形式（ADR-0007 P-03）。
- 业务优先级范围、抢占和公平性老化。
- 回流/待命选址端口（ADR-0007 P-07）。
- 接力调度是否采用，需独立实验与 ADR。
- 任务队列容量与 ADPT 入站背压的联合阈值。

代码索引：

- `src/RobotSim.Core/Tasks/SortingTask.cs`
- `src/RobotSim.Core/Tasks/TaskStateMachine.cs`
- `src/RobotSim.Core/Dispatch/SortingDispatcher.cs`
- `src/RobotSim.Core/Metrics/ThroughputMetrics.cs`
- `src/RobotSim.WinForms/Simulation/SortingScenario.cs`
- `src/RobotSim.WinForms/Forms/MainForm.cs`
