# MOD-09 · ADPT · 持久化与外部适配

| 项 | 内容 |
|---|---|
| 文档编号 | MOD-09 |
| 上级设计 | ARCH-01 §3.10、§4.8–§4.10、§5.9、§6.4 |
| 相关 ADR | ADR-0007（**Provisional**，决策端口边界）；ADR-0009（**Accepted**，外部视图不得拥有位姿）；ADR-0010（**Proposed**，WES 接口治理） |
| 所属层 | L4 |
| 成熟度 | 场景文件 v1/v2、实验存储端口和仿真设备端口已实现；真实设备、WES 网络、持久幂等和背压未实现 |

ADPT 隔离“外部形态”与“内核模型”。它接收文件或协议消息，完成准入与转换，产出可追踪命令或只读视图；它不解释业务策略，也不直接修改核心状态。

## 1. 模块速览

| 能力 | ADPT 负责 | ADPT 明确不负责 |
|---|---|---|
| 场景文件 | 版本校验、解析、原子保存 | 站点可达性、任务可执行性 |
| 外部协议 | HTTP/TCP/UDP/gRPC 传输与编解码 | 调度、规划、交通和执行算法 |
| 准入 | 认证、授权、版本、字段、大小、速率和幂等 | 业务优先级解释 |
| 映射 | 外部 DTO ↔ 应用命令/只读视图 | 暴露内部可变对象 |
| 可靠性 | 持久幂等、顺序、重连、有界队列和背压 | 用网络等待阻塞 SIM |
| 设备 | 未来模拟/真机通道端口 | 把设备状态当成业务状态 |

核心边界一句话：**ADPT 决定外部消息能否进入，以及内部数据如何安全离开；它不决定系统下一步怎么做。**

## 2. 职责、边界与信任约定

### 2.1 负责

- 读取并校验版本化场景文件；失败时保留当前场景。
- 解析传输协议，限制消息大小、频率、连接数和处理时间。
- 验证外部调用者身份、作用域和请求版本。
- 将外部任务命令转换为统一应用命令，投递到有界入口。
- 将不可变运行、任务、机器人、指标和事件快照转换为外部 DTO。
- 维护持久的请求幂等记录和可靠事件游标。
- 在外部拥塞、断线或协议错误时返回稳定错误，不阻塞仿真。
- 为未来真实设备提供明确端口；当前不得宣称已支持真机。

### 2.2 明确不负责

- 不分配机器人，不决定任务优先级。
- 不搜索路径，不申请交通资源，不下发底层动作。
- 不直接写位姿、任务、预约、运行状态或指标。
- 不把外部 DTO 传入 L1/L2 核心模块。
- 不在每种协议内复制业务逻辑。
- 不把“收到 HTTP 201”解释为“任务已经完成”。
- 不把网络重试当作业务重试。

### 2.3 上下游

| 方向 | 对端 | 内容 | 约束 |
|---|---|---|---|
| 上游 | WES / 操作者 / 文件 | 场景、任务、取消、查询、订阅 | 先认证与版本校验 |
| 下游 | SIM | 已准入命令 | 有界、下一拍消费 |
| 下游 | TASK 应用服务 | 已校验任务命令 | 由应用层统一裁决 |
| 下游 | MAP | 构造后场景 | 运行期只读 |
| 上游 | SIM/TASK/STAT | 不可变快照和事件 | 只读转换 |
| 下游 | WES | 同步结果、可靠事件、状态广播、查询 | 序列和错误码稳定 |

### 2.4 信任约定

- 协议层认为“字段格式正确”不等于业务层认为“任务合法”。
- 外部输入的 `clientId`、`robotId`、`priority` 均不可信，必须经过认证上下文和业务校验。
- 外部 ID 只做映射键，不作为 RCS 内部主键。
- 时间戳不得作为唯一排序依据；使用 `sequence` 与稳定的 tie-break。
- 任何外部错误都不得泄露堆栈、文件路径、密钥或内部对象图。

## 3. 目标组件

| 组件 | 职责 | 成熟度 |
|---|---|---|
| `MapFileService` | 场景文件解析、版本兼容与原子保存 | 已实现 |
| `ExternalRequestValidator` | 字段、范围、站点、大小和语义前置校验 | 未实现 |
| `ExternalCommandMapper` | 外部 DTO → 应用命令 | 未实现 |
| `StateViewMapper` | 快照 → 外部只读 DTO | 未实现 |
| `IExperimentRecordStore` | STAT 清单/快照 → 持久介质；当前 JSON 文件实现 | **已实现并接入 UI** |
| `IdempotencyStore` | 持久保存请求声明与结果 | 未实现 |
| `OutboxDispatcher` | 幂等记录与内部命令投递的一致性 | 未实现 |
| `BoundedInboundQueue` | 入站准入与背压 | 未实现 |
| `BoundedOutboundQueue` | 可靠事件或最新快照的有界出站 | 未实现 |
| `EventJournal` | 可靠事件序列与断线恢复 | 未实现 |
| `DeviceAdapterPort` | 仿真/真机唯一替换点 | **部分实现**：`IRobotDevicePort` + `SimulationDeviceAdapter`；真实设备未实现 |

## 4. 核心契约

### 4.1 入站命令

```text
AdmittedCommand
├─ commandId
├─ principalId
├─ requestId
├─ commandType
├─ declaredVersions
├─ normalizedPayload
├─ receivedAt
└─ idempotencyRecordRef
```

约束：

- `commandId` 是内部追踪号；`requestId` 是外部幂等键。
- `principalId` 来自认证上下文，不从请求体读取。
- 命令只有在认证、版本、字段和容量准入全部通过后才产生幂等声明。
- 被拒绝命令不得创建任务、占用出站队列或产生业务副作用。

### 4.2 出站视图

```text
OutboundEnvelope
├─ protocolVersion
├─ schemaVersion
├─ messageType
├─ sequence
├─ sampleSimTime
├─ correlationId
└─ payload
```

出站 DTO 只包含值对象、不可变集合和稳定枚举。未知内部类型不得出现在协议工程。

### 4.3 版本

需要分别管理：

| 版本层 | 示例 | 兼容规则 |
|---|---|---|
| 传输协议 | HTTP/TCP 帧/gRPC 方法集 | 主版本不兼容，次版本能力协商 |
| 消息 schema | `ExternalTaskRequest` | 新增可选字段向后兼容；删除/改义提升主版本 |
| 业务语义 | 状态码、失败原因、优先级含义 | 语义变化必须版本化并迁移 |
| 场景文件 | `schemaVersion` | 当前 v1/v2，超范围显式拒绝 |

### 4.4 幂等

幂等键至少包含 `principalId + operation + requestId`。与业务任务相关的映射键为 `principalId + externalTaskId`。

```text
IdempotencyRecord
├─ key
├─ requestHash
├─ state              # InProgress / Accepted / Rejected
├─ resultCode
├─ rcsTaskId?
├─ createdAt
├─ completedAt?
└─ retentionDeadline
```

要求：

- 相同键、相同规范化载荷返回原结果。
- 相同键、不同载荷返回冲突。
- 记录必须持久化；不能仅依赖进程内存。
- 幂等声明与内部命令投递使用事务性 outbox 或等价机制，避免“记录已写、命令丢失”和“命令重复执行”。
- 保留期覆盖最大客户端重试窗口和业务审计要求。

## 5. 核心流程

### 5.1 场景加载

1. 读取原始字节并限制大小。
2. 解析显式 `schemaVersion`。
3. 检查字段存在性、类型、范围、站点和区域约束。
4. 全量成功后构造新场景；任一步失败均保留当前场景。
5. 通过整体替换切换场景，避免半覆盖。

### 5.2 外部任务命令

1. 终止于边界：认证、作用域、版本、大小和速率检查。
2. 规范化 DTO 并计算载荷哈希。
3. 持久幂等声明：已有结果则复用，冲突则拒绝。
4. 同一事务写 outbox 命令。
5. 有界分发器投递到应用/SIM 入口。
6. 同步返回“已受理”或稳定拒绝，不返回“已执行完成”。
7. 后续状态由查询或可靠事件提供。

### 5.3 出站状态与事件

1. 只读消费内核快照/事件。
2. 映射为外部 DTO。
3. UDP 只保留最新快照，按频率广播。
4. TCP/gRPC 可靠事件进入有界出站队列。
5. 慢消费者超过配额时断开，由客户端按游标恢复。
6. 外部断线不停止仿真，不改变任务。

## 6. 错误转换

内部结果到外部错误必须稳定、可分类、无副作用：

| 来源 | 外部错误示例 | 重试 |
|---|---|---|
| 身份 | `AUTH_REQUIRED`、`FORBIDDEN` | 换凭据/补权限 |
| 版本 | `PROTOCOL_VERSION_UNSUPPORTED`、`SCHEMA_VERSION_UNSUPPORTED` | 升级或协商 |
| 输入 | `INVALID_REQUEST`、`MESSAGE_TOO_LARGE` | 修正请求 |
| 幂等 | `DUPLICATE_REQUEST_CONFLICT`、`REQUEST_IN_PROGRESS` | 不盲重试 |
| 站点/任务 | `STATION_NOT_FOUND`、`TASK_ALREADY_TERMINAL` | 终止重试 |
| 容量 | `QUEUE_CAPACITY_EXCEEDED`、`RATE_LIMITED` | `Retry-After` 后重试 |
| 依赖 | `RCS_NOT_READY`、`IDEMPOTENCY_STORE_UNAVAILABLE` | 运维恢复后重试 |
| 内部 | `INTERNAL_ERROR`、`COMMAND_RESULT_UNKNOWN` | 先按幂等键查询 |

每个错误响应至少带 `requestId`、`errorCode`、`message`、`retryable` 和 `correlationId`。具体 WES 错误矩阵见 [MOD-11](11-WES-外部系统协作.md)。

## 7. 背压边界

### 7.1 入站

- 每连接、每调用者和全局均有并发与队列上限。
- 队列满时在边界拒绝，不排队等待到超时，不阻塞 SIM。
- 新任务写入可被拒绝；取消、查询和安全相关控制应预留独立容量。
- 限制请求体、帧长、字段长度、集合元素数、metadata 数量和文件大小。

### 7.2 出站

- UDP：最新快照可覆盖，丢旧包。
- gRPC Watch：每个订阅独立有界队列，慢消费者断开并记录。
- TCP：可靠事件使用持久序列和游标；订阅队列满时断开，不静默丢可靠事件。
- HTTP 查询：不建立长队列，按当前快照响应。

### 7.3 过载状态

| 状态 | 允许 | 禁止 |
|---|---|---|
| Normal | 全部已授权操作 | 无界队列 |
| Degraded | 取消、查询、必要运维 | 可能进一步扩大积压的新任务 |
| Draining | 查询、既有任务完成 | 新任务、非必要控制 |
| Faulted | 查询故障证据、人工处置 | 接受业务命令 |

## 8. 不变量与失败语义

| 编号 | 不变量 | 守护方式 | 证伪判据 |
|---|---|---|---|
| INV-A01 | ADPT 不直接写核心状态 | 依赖方向 | 出现 Fleet/Task/Traffic setter 即失败 |
| INV-A02 | 无效输入不产生部分状态 | 全量校验 + 原子提交 | 坏请求创建任务即失败 |
| INV-A03 | 重复请求不重复创建任务 | 持久幂等 | 同键重试产生两单即失败 |
| INV-A04 | 外部连接故障不阻塞 SIM | 有界队列 + 异步边界 | 慢客户端使 tick 延迟即失败 |
| INV-A05 | DTO 不引用内部可变对象 | 类型隔离 | DTO 暴露 `AgvRobot`/Fleet 即失败 |
| INV-A06 | 不支持版本显式拒绝 | 版本协商 | 未来主版本被静默接受即失败 |
| INV-A07 | 可靠事件不得静默丢 | 事件游标 + 背压 | 队列满后序号无提示跳变即失败 |
| INV-A08 | 认证身份不来自请求体 | 认证上下文 | 客户端自报 principal 得权即失败 |

## 9. 参数、事件、指标与日志

参数：

| 参数 | 当前性质 |
|---|---|
| 场景文件最大字节 | 目标参数 |
| 外部消息最大字节/字段长度 | 目标参数 |
| 入站全局/单客户端队列 | 目标参数 |
| 每调用者 in-flight 上限 | 目标参数 |
| 出站事件队列 | 目标参数 |
| 幂等保留期 | 目标建议 24 h，待业务确认 |
| 认证令牌/连接超时 | 由部署安全配置决定 |
| UDP 频率 | 目标初值 10 Hz，未标定 |

事件：

- `ADAPTER_AUTH_FAILED`
- `ADAPTER_VERSION_REJECTED`
- `ADAPTER_REQUEST_REJECTED`
- `ADAPTER_QUEUE_SATURATED`
- `ADAPTER_CLIENT_BACKPRESSURE`
- `ADAPTER_DISCONNECTED`
- `ADAPTER_IDEMPOTENCY_REPLAYED`
- `ADAPTER_IDEMPOTENCY_CONFLICT`

指标：入站速率、拒绝率、队列高水位、排队时间、出站滞后、断线数、重放次数、幂等命中率和事件游标落后量。

日志字段：`timestamp`、`level`、`principalId`、`correlationId`、`requestId`、`externalTaskId`、`protocol`、`direction`、`errorCode`、`queueDepth`。日志不得包含令牌、密钥和完整敏感载荷。

## 10. 当前实现（静态核对）

| 能力 | 当前代码事实 | 状态 |
|---|---|---|
| 场景 JSON 序列化 | `Persistence/MapFileService.cs`，DTO 与运行类型分离 | **已实现** |
| 场景版本 v1/v2 | 缺少/过低/过高版本显式拒绝 | **已实现** |
| 坏文件全量拒绝 | 返回问题列表，不半覆盖 | **已实现** |
| 原子保存 | 临时文件后替换 | **已实现** |
| 地图 UI 入口 | 设置页提供打开/保存；路径对话框支持直接输入与系统文件选择器；成功加载后整体重建场景，失败保留旧场景 | **已实现** |
| 实验记录保存 | `IExperimentRecordStore` 隔离保存介质；`JsonExperimentRecordStore` 做原子 JSON 写入；MainForm 经由接口保存 | **已实现** |
| 外部 DTO 工程 | 无 | **未实现** |
| HTTP/TCP/UDP/gRPC | HTTP、回环 TCP 拉取和 UDP 观测已有实现；gRPC 无依赖与实现 | **部分实现（DevelopmentLoopback）** |
| 认证与版本协商 | 无 | **未实现** |
| 持久幂等与 outbox | 无 | **未实现** |
| 外部背压 | 无 | **未实现** |
| 仿真设备端口 | `IRobotDevicePort` 只接收 `RobotCommand` 并返回值快照；`SimulationDeviceAdapter` 包装 `AgvRobot`；`FleetSimulation` 通过可注入工厂使用端口 | **已实现并接入仿真生产路径（不代表真机支持）** |
| 设备故障隔离 | 测试适配器覆盖 Rejected / TimedOut / Disconnected / Unresponsive；宿主 tick 继续推进 | **已实现契约判据；真实网络超时未验证** |

不得因场景文件已经支持版本校验，就推断 WES 已具备版本协商。实现状态以 [当前实现基线](../03-implementation/当前实现基线.md) 为准。

## 11. 测试矩阵

以下登记判据；2026-12-02 已执行 ADPT-T01/T02/T10 相关 Core 与窗口证据。

| 编号 | 应验证内容 | 反向实验 |
|---|---|---|
| ADPT-T01 | 场景坏文件不覆盖当前场景 | 改成半解析应用，判据必须失败 |
| ADPT-T02 | 场景主版本超范围显式拒绝 | 静默接受未来版本，判据必须失败 |
| ADPT-T03 | 相同外部请求只投递一次内部命令 | 删除幂等记录，判据必须失败 |
| ADPT-T04 | 幂等记录与命令投递无丢失窗口 | 在两者之间强制崩溃，判据必须失败 |
| ADPT-T05 | 入站队列满快速拒绝 | 改为无限队列，判据必须失败 |
| ADPT-T06 | 慢客户端不影响 tick | 让发送同步阻塞 tick，判据必须失败 |
| ADPT-T07 | 凭据错误不泄露内部信息 | 把堆栈写进响应，判据必须失败 |
| ADPT-T08 | 外部 DTO 无内部可写引用 | 暴露 Fleet 句柄，判据必须失败 |
| ADPT-T09 | 可靠事件断线后按序恢复 | 静默丢事件，判据必须失败 |
| ADPT-T10 | 场景 UI 打开/保存失败不改运行状态 | 失败时清空场景，判据必须失败。2026-12-02 窗口脚本验证坏 JSON 拒绝后保留当前场景 |
| ADPT-T11 | 实验导出内容生成与文件介质分离 | 让 STAT 直接持有文件实现，静态依赖判据必须失败 |
| ADPT-T12 | 设备端口只暴露命令入口和值快照 | DTO 暴露 `AgvRobot` 即失败 |
| ADPT-T13 | 设备失败/超时/断连/无响应不停止 SIM tick | 把设备 I/O 同步阻塞在 tick 内，判据必须失败 |

## 12. 待决策与代码索引

待决策：

- WES 认证 profile 的最终选择见 ADR-0010（**Proposed**）。
- 幂等存储介质、事务边界和保留期。
- 可靠事件日志的保留窗口与回放方式。
- 外部优先级是否直接映射业务优先级。
- 真实设备端口是否需要与 WES 适配器共用错误模型。
- 场景文件长期兼容策略（Q12）。

代码索引：

- `src/RobotSim.Core/Persistence/MapFileService.cs`
- `src/RobotSim.Core/Map/GridMap.cs`
- WES 外部目标设计：[11-WES-外部系统协作](11-WES-外部系统协作.md)
