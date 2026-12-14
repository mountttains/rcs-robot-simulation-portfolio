# MOD-09 · ADPT · 持久化与外部适配

| 项 | 内容 |
|---|---|
| 文档编号 | MOD-09 |
| 上级设计 | ARCH-01 §3.10、§4.8–§4.10、§5.9、§6.4 |
| 相关 ADR | ADR-0007（**Provisional**，决策端口边界）；ADR-0009（**Accepted**，外部视图不得拥有位姿）；ADR-0010（**Proposed**，WES 接口治理） |
| 所属层 | L4 |
| 成熟度 | 场景文件 v1/v2、实验与比较存储、任务流/故障证据/重放审计历史、TASK 所有者仓库受限恢复、自动任务/人工直连/安全手动前进/死锁退让仿真现场恢复、活动手动转向安全停车收敛、仿真设备端口和 WES DevelopmentLoopback 已实现；真实设备现场、历史保留策略、共享网络安全与生产介质未实现 |

> 代码级细化见 [MOD-CODE-01 §3.10 ADPT](12-模块设计与当前代码映射.md#adpt)。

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
| `ExternalRequestValidator` | 字段、范围、站点、大小和语义前置校验 | **DevelopmentLoopback 已实现**：WES 准入、协议文本与错误目录 |
| `ExternalCommandMapper` | 外部 DTO → 应用命令 | **DevelopmentLoopback 已实现**：Core/WinForms WES 应用适配器 |
| `StateViewMapper` | 快照 → 外部只读 DTO | **DevelopmentLoopback 已实现**：WES 应用/指标/UDP 只读视图 |
| `IExperimentRecordStore` | STAT 清单/快照 → 持久介质；当前 JSON 文件实现 | **已实现并接入 UI** |
| `ITaskFlowStore` | TASK 任务状态与有界事件窗口 → 持久介质；当前 JSON 快照实现，任务页提供导出入口 | **已开发未验证；不含位姿/预约恢复** |
| `ITaskFlowHistoryStore` | 本地任务流历史目录保存、有界分页列出、读取最新或按场景+版本读取；任务页提供只读分页摘要与详情，设置页可启用终态自动归档 | **候选实现；保留期未定** |
| `ISimulationFaultEvidenceHistoryStore` | 故障证据本地历史目录保存、分页列出和读取；“更多”菜单提供当前证据手动归档及分页浏览/预检，设置页可启用后续故障自动归档 | **候选实现；保留期未定** |
| `ITaskRepositoryStore` | 完整 TASK 所有者状态、事件窗口、产能、绑定、抢占计数、机器人布局、调度/策略配置、急停保持集合及可选交通/EXEC/机器人物理与人工意图检查点 → 版本化 JSON；支持停止场景重建候选宿主后受限恢复 | **候选实现；自动任务、Picking/Dropping dwell、人工直连、安全手动前进和死锁退让可恢复；活动手动转向恢复为停止但保留位姿；真实设备现场仍缺失** |
| `IdempotencyStore` | 持久保存请求声明与结果 | **已实现（内存/文件候选）**：`WesReliabilityStore` |
| `OutboxDispatcher` | 幂等记录与内部命令投递的一致性 | **已实现（DevelopmentLoopback）**：同步派发与后台 pump 共用单消费者门禁 |
| `BoundedInboundQueue` | 入站准入与背压 | **部分实现**：outbox 容量、单批 1–4096、HTTP 并发上限与按主体重试率限制 |
| `BoundedOutboundQueue` | 可靠事件或最新快照的有界出站 | **部分实现**：有界事件 journal、TCP ACK 窗口、UDP 独立单槽观测 |
| `EventJournal` | 可靠事件序列与断线恢复 | **已实现（文件候选）**：`BoundedWesEventJournal` 与 reliability store 重启恢复 |
| `DeviceAdapterPort` | 仿真/真机唯一替换点与设备拒绝稳定码 | **部分实现**：`IRobotDevicePort`、`SimulationDeviceAdapter`、`DeviceFailureCodes`；真实设备未实现 |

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
| 比较批次相对路径范围 | 批次清单相对路径以清单目录为根，词法 `..` 和目录内符号链接最终目标逃逸均拒绝；保存端写出的显式绝对路径继续兼容 | **已开发未验证** |
| 场景 JSON 序列化 | `MapFileService` 分离 DTO 与运行类型；限制文件、站点、区域、障碍和总格数；区域矩形展开前校验边界与格数；加载使用单句柄持续字节上限，保存临时回读同路径；提供异步读取/保存入口，生产 UI 不等待同步文件 I/O | **已实现；新增限制、异步入口与有界读取未验证** |
| 地图变体目录 | `JsonMapVariantStore` 在 LocalApplicationData 的 `RcsRobotSimulation/map-variants` 下以 `rcs-map-variant-v1` 单文件保存地图族、版本号、来源版本、工作范围和内嵌正式地图 DTO；保存前回读校验，加载按文件名校验 variant ID，并跳过坏文件保留其余版本。变体不可覆盖基准图，当前没有删除/保留期 | **已实现；Core 往返、不可变拒绝和坏文件隔离已验证，窗口生成已检查；版本保留策略未验证** |
| 场景版本 v1/v2 | 缺少/过低/过高版本显式拒绝 | **已实现** |
| 坏文件全量拒绝 | 返回问题列表，不半覆盖；数组中的 `null` 元素同样按格式失败处理 | **已实现；新增空元素防护未验证** |
| 原子保存、文本读取与目录发现 | 地图同步/异步保存都使用同目录唯一临时文件，通过统一入口独占写入并 flush-to-disk，完整回读成功后再发布；实验记录、比较结果、故障证据和批次清单写前校验回读上限；Core 统一通过 `AtomicFilePublisher` 发布并保留既有目标元数据，发布前要求临时文件存在且与目标同目录；异步文本先以独占流写入并 flush-to-disk，WES 可靠性文件同样落盘成功后才发布，异步文本与 WES 可靠性文件在发布前再次检查取消令牌。所有有界文本读取使用严格 UTF-8 并剥离可选 BOM，非法字节返回带文档名称的读取错误；实验记录、比较结果和故障证据中由 reader 直接验收的标识字段最多 128 字符、不含控制字符且没有首尾空白，消息最多 4096 字符且不含控制字符；批次清单保存后的 UI 回读也通过 1 MiB 有界异步入口。实验记录发现和批次扫描跳过隐藏、系统、重解析点，但不可访问目录和根目录枚举失败显式返回扫描错误；单文件并发删除不替换整体成功结果 | **已开发未验证；统一发布器、落盘、发布前取消、并发创建、元数据保留、严格 UTF-8、故障证据文本边界、UI 有界回读和目录枚举容错尚无执行判据** |
| 持久化 JSON 重复字段 | 地图、实验记录、比较结果、比较清单和故障证据 reader 均关闭 `AllowDuplicateProperties`；故障证据仍拒绝未知字段。重复属性在反序列化阶段失败，避免存在性/预算扫描看到多份而最终 DTO 只保留一份 | **已开发未验证** |
| 地图 UI 入口 | 设置页提供打开/保存；路径对话框支持直接输入与系统文件选择器；文件操作单实例运行，成功加载后整体重建场景，失败保留旧场景；异步完成时按窗口生命周期与场景代次决定是否回写 UI | **已实现；异步与场景竞态门禁未验证** |
| 实验记录保存/回读 | 保存经 `IExperimentRecordStore` 原子写入；实验记录序列化结果先由 `ExperimentRecordReader` 完整回读校验，实验比较批次文档也先由 `ExperimentComparisonDocumentReader` 校验，故障证据序列化前先调用独立 reader 校验，拒绝后才原子写入；实验记录格式版本、比较身份、备注、评估说明和环境元数据以及比较文档都执行有界可打印文本规则，三个 reader 直接验收的标识字段还拒绝首尾空白，构造器已有的实验/ADR/比较身份规范化语义保持不变；实验记录回读调用只读系统不变量监督，并重算 `rcs-metrics-v1` 校验任务终态计数、tick、时间、样本与分时桶；违规、快照机器人、外部任务、机器人配置、活动任务、TASK 绑定与 TASK 事件集合拒绝 null 项，并校验快照/重放跨对象一致性；机器人故障证据可携带可选 `hasValidCell`，无效位姿的兼容格必须为 `(0,0)`、调度状态必须为局部失败且执行结果必须为 `EXEC_POSE_OUT_OF_MAP`；等待起始 tick、阻塞格和阻塞计时新增为可选故障证据字段，旧证据三项全缺兼容，部分缺失或关系矛盾拒绝回读；故障证据新增可选有界 `EvidenceCaptureError`、`taskBindings` 和 `taskEvents`，旧文件缺字段兼容；文件、批次清单和目录探测经单句柄有界读取；批次清单可携带双方 SHA-256 并在加载前校验；体积、集合和扫描数量均有上限 | **已实现；新增三文档导出前回读、实验/比较文本边界、不变量/统计/跨对象/位姿有效性/等待元数据/TASK绑定与事件/证据采集错误/目录探测校验为后续开发未验证** |
| HostException 输入轨迹文件 | 故障证据可选携带 `hostInputTrace`：失败阶段、失败时运行状态、失败 tick/时间、最多 128 条状态/推进/命令记录和淘汰计数。reader 拒绝非 HostException 轨迹、未知枚举、非连续序号、越界时间、负命令号和不可打印文本；轨迹采集错误必须汇总到 `evidenceCaptureError`。旧证据缺字段兼容，该轨迹不代表可自动重放 | `SimulationFaultEvidenceExporter.cs`、`SimulationFaultEvidenceReader.cs`、`SimulationHostInputTrace.cs` | **已开发未验证** |
| 故障证据集合预算 | 严格 DTO 反序列化前检查已知数组结构。单集合限制故障机器人、不变量违反项、快照/重放机器人、机器人路径、重放任务/外部任务、TASK 绑定与事件，以及可选执行检查点的交通持有/等待边和活动路径；全部已知数组项累计最多 500,000。累计和用 `long` 饱和加法，重复或大小写变体属性全部计数；程序化校验复用相同限制。故障证据中的调度状态、执行结果分类、TASK 状态、任务事件类型和事件状态要求解析结果已定义且与规范枚举名称完全一致，拒绝数值或组合文本别名 | **已开发未验证** |
| 故障证据等待元数据回读 | 无等待归因但保留阻塞格/计时的全队停止证据可正常回读；等待起点存在时仍要求阻塞格和阻塞计时且顺序合法。`Arrived` 携带等待方或任何等待/阻塞元数据均拒绝，与实时 `INV-SIM-WAITING-METADATA` 对齐；已报告该不变量违反的原始证据继续保留现场 | **已开发未验证** |
| 故障证据死锁退让元数据 | 机器人证据新增可选退让目标、下一步、重规划标志和选择原因；旧证据缺字段兼容。reader 拒绝负格、目标缺失时残留 step/replan/原因、目标存在但状态非 Recovering；检查摘要按有界行数列出退让现场与原因 | **已开发未验证** |
| 故障证据历史与自动归档 | 历史目录以保存时刻、故障 tick 和随机 ID 命名，支持有界分页、最新读取和按条目读取；加载复用完整故障证据 reader，并要求文件名 tick、来源、故障码、时间、机器人数和迁移序号与正文一致。当前证据可从“更多 → 归档故障证据”手动写目录；设置页开启后，新故障也先补 WES 外部任务关联再由单写者原子上传。顶部“更多 → 故障历史”可浏览记录，异步采集当前场景配置并复用 `SimulationFaultReplayPlanner` 生成兼容差异/六步预检；仿真停止且候选可以构造后可显式恢复，不变量来源还可显式恢复并重放，关联审计按 `AuditId` 回读 | **已开发未验证；生产保留期未定** |
| 任务仓库文件与恢复 | `rcs-task-repository-v5` 限制 32 MiB，拒绝未知/重复字段并校验场景、SHA-256 地图指纹与规模摘要、机器人编号/位姿/格/运动配置、调度参数/待命格、TASK/PLAN/TRAF/EXEC 策略身份、任务字段、事件窗口、机器人映射、抢占计数关系、急停保持集合、产能终态覆盖、下一任务序号、固定步长时钟及可选执行检查点。检查点保存活动路径、`Unrequested/Granted/Turning/Moving` 段阶段、段终点、游标、等待/阻塞计时、重试、最近结果、结果序号和死锁恢复记账；自动转向/位移另保存位姿、直线/转向执行器进度、单槽待执行命令与序号，以及仿真设备端口最近命令结果。人工直连保存世界坐标目标，手动前进保存方向/远端/前视/停止/松开状态，活动手动转向保存起点与位姿，死锁退让保存目标/下一步/重规划和选择原因；`ManualDirect` 与 `Recovering` 可继续恢复，手动转向恢复时安全停车并清空转向意图，未松开的长按前进仍拒绝。实现 `ITrafficPolicyCheckpoint` 的交通策略同时保存持有格、等待边和版本；非仿真设备端口或未实现检查点的交通策略仍回退重新规划。恢复前由 `TaskRepositoryInspectionFormatter`/`TaskRepositoryInspectionDialog` 展示有界只读检查结果，确认后才进入场景重建。新 Fleet 先验证候选布局、物理位姿、设备端口、策略身份、人工/退让意图与只持当前格，再原子恢复交通、机器人执行器和设备状态，最后安装 EXEC 段现场。TASK 恢复会为 ToPickup/ToDrop/Returning 重设目标；Picking/Dropping 要求绑定机器人位于对应服务格并恢复剩余 dwell，Assigned 瞬态仍拒绝。急停保持机器人不恢复自动目标；真实站点设备仍不建模 | **已开发未验证；支持自动任务、人工直连、安全手动前进、死锁退让和手动转向安全收敛；真实设备和真实站点设备现场未实现** |
| 故障重放执行检查点 | `SimulationFaultReplayContextDocument` 可携带与任务仓库共享的 `TaskRepositoryExecutionCheckpoint` 及完整 `TaskRepositoryState`、调度队列参数、待命格和各自排除原因。旧证据缺少物理字段仍兼容；存在状态时由 `SimulationFaultReplayTaskRepositoryFactory` 结合实时故障快照构造并复用 `TaskRepositoryDocumentReader` 校验，覆盖 TASK 内部字段、事件窗口、产能、绑定、抢占、急停、交通/EXEC 与自动任务物理现场；缺少实时快照或无法对齐时导出端省略状态并记录原因。执行检查点另校验时间不晚于故障证据、机器人集合、地图格、路径连续性、位移段内当前格、物理位姿/速度以及故障快照现场一致性。任务仓库与故障证据共享格式，不维护第二套 DTO | `SimulationFaultEvidenceExporter.cs`、`SimulationFaultEvidenceReader.cs`、`SimulationFaultReplayPlan.cs`、`SimulationFaultReplayTaskRepositoryFactory.cs`、`TaskRepositoryExecutionCheckpoint.cs` | **已开发未验证** |
| 故障候选场景恢复 | `SimulationFaultReplayCandidateFactory` 在计划 Ready 后要求显式实时快照和完整 TASK 仓库，再构造可恢复的任务仓库文档。候选时间优先采用执行检查点，没有检查点时采用故障快照，避免把包含较晚 TASK 事件的证据头部时间误当成执行现场时间。故障证据检查与历史详情在仿真停止时提供恢复入口；恢复复用任务仓库候选宿主，交换成功后保持 Stopped，失败时当前宿主不变；自动推进由下一行的重放执行器显式启动 | `SimulationFaultReplayCandidate.cs`、`SimulationFaultReplayTaskRepositoryFactory.cs`、`FaultEvidenceInspectionDialog.cs`、`FaultEvidenceHistoryDialog.cs`、`MainForm.cs` | **已开发未验证；自动任务、人工直连、安全手动前进、活动手动转向和死锁退让的仿真现场可恢复，真实设备现场不支持** |
| 故障重放执行 | `SimulationFaultReplayExecution` 是不持有场景的受限观察器，只接受 `InvariantViolation` 来源，记录目标码、候选起始 tick、用户选择且不超过 1,000,000 的附加 tick 上限和终态，默认 10,000。命中同码成功；不同码、Faulted 无证据、超时、Stopped 或 `ObservationFailed` 明确收敛；超时和观察异常由 UI 请求停止。观察失败保存有界原因并进入审计。重放禁用自动补单；候选可恢复自动任务仿真位姿、执行器进度、待执行命令、人工直连、安全手动前进、死锁退让和交通现场；活动手动转向以安全停车收敛，不会重放 `HostException` 的命令轨迹、真实设备现场或未支持的交通策略 | `SimulationFaultReplayExecution.cs`、`FaultEvidenceInspectionDialog.cs`、`FaultEvidenceHistoryDialog.cs`、`MainForm.cs` | **已开发未验证；有限逻辑/仿真物理故障重放** |
| 故障重放审计文件 | `rcs-fault-replay-audit-v1` 把原始证据身份、候选仓库时间、目标来源/码、执行 tick 窗口、终态和实际观察故障绑定为不可变记录。每条记录具有规范 32 位 `AuditId`；自动写入 LocalApplicationData 下的 `RcsRobotSimulation/fault-replay-audits`；文件名使用 UTC ticks、观察 tick 与正文 `AuditId`。读取限制 256 KiB，严格拒绝未知/重复字段并校验终态内部一致性；写入前先校验同一契约，使用同目录临时文件原子替换。目录枚举上限 100,000，分页上限 10,000，条目打开时重读并交叉核对全部摘要字段。该记录不计算新 SHA；保留期未定义 | `SimulationFaultReplayAudit.cs`、`MainForm.PersistFaultReplayAuditAsync` / `BrowseFaultReplayAuditHistoryAsync`、`FaultReplayAuditHistoryDialog.cs` | **已开发未验证；分页浏览已接线，保留期待决策** |
| 故障证据审计引用 | `SimulationFaultEvidenceDocument` 可选携带 `replayAuditReference`，将当前实际故障反向关联到成功或不同故障审计的 `AuditId`、保存时刻和观察字段。引用作为 v1 可选加法字段，旧文件缺字段兼容；reader 拒绝引用与当前证据来源/码/tick/迁移不一致、未知 schema 或非命中终态。审计文件写入期间 UI 不导出故障证据，确保正常路径不会生成缺少引用的新证据。审计存储提供按规范化 `AuditId` 查找，目录内缺失或重复 ID 均显式失败 | `SimulationFaultEvidenceExporter.cs`、`SimulationFaultEvidenceReader.cs`、`SimulationFaultEvidenceInspectionFormatter.cs`、`SimulationFaultReplayAudit.cs`、`MainForm.EnrichFaultEvidence` / `ShowFaultReplayAuditByIdAsync` | **已开发未验证；双向追溯与直接导航已接线** |
| 实验记录集合预算 | 严格 DTO 反序列化前检查清单 ADR、任务、机器人、死锁环、指标样本与分时桶；全部已知数组项累计最多 250,000。写入端在序列化前复用同一预算。重复或大小写变体属性全部累计，局部上限沿用 200,000 任务、10,000 机器人、512 指标样本和 1,024 分时桶 | **已开发未验证** |
| 任务流快照与历史 | `rcs-task-flow-v1` 保存快照版本、场景号、tick、仿真时间、五类策略身份、全部任务投影、有界事件窗口及淘汰数；构造期拒绝重复任务、未知事件任务、非单调/未来事件、非法状态迁移、终态后事件、创建时间/末状态不一致和不守恒事件窗口。`JsonTaskFlowStore` 保存前调用独立 reader，文件读取限制 16 MiB，写出复用原子发布器；`JsonTaskFlowHistoryStore` 以保存时刻、20 位版本和随机 ID 命名，支持有界分页列出、读取最新或按场景+版本读取，不自动删除旧文件；`MainForm`/`TaskFlowHistoryDialog` 只读展示分页摘要和选中记录详情；终态任务计数增加时由一个后台 UI 异步序列自动归档，场景代次变化后丢弃旧结果 | **已开发未验证；历史保留期未定；不包含 Fleet 位姿、交通预约或运行状态，不能单独重启恢复** |
| 实验比较集合预算 | 严格 DTO 反序列化前检查报告、汇总场景/种子/局限、逐报告 ADR/配置差异/阻断差异/局限以及双侧评估局限；全部已知数组项累计最多 500,000。写入端在序列化前复用同一预算，两侧评估局限统一为每份最多 1,000 条，重复或大小写变体属性全部累计 | **已开发未验证** |
| 批次清单集合预算 | 严格构造器反序列化前累计全部同名 `pairs` 数组；重复或大小写变体属性同样计入，超过 10,000 对立即拒绝。单路径 4,096 字符、备注 8,192 字符和路径对唯一性仍由构造/加载阶段校验 | **已开发未验证** |
| 外部 DTO 工程 | WES 协议与场景/实验文件已有版本化 DTO；应用快照拒绝重复 ID、非法数值、未来任务/机器人采样时间与失效机器人引用；真机设备协议 DTO 无 | **部分实现；新增时间上界校验未验证** |
| HTTP/TCP/UDP/gRPC | HTTP、回环 TCP 拉取和 UDP 观测已有实现；gRPC 无依赖与实现 | **部分实现（DevelopmentLoopback）** |
| 认证与版本协商 | DevelopmentLoopback 校验回环边界、principal/scope、协议和 schema 版本；生产 TLS/OIDC/mTLS 无实现 | **部分实现（仅开发回环）** |
| 持久幂等与 outbox | 内存/文件可靠性存储、请求指纹冲突、原子 claim、outbox 和消费端去重已实现；文件存储使用唯一临时文件替换并允许读取期间原子换文件，读写共享 16 MiB 上限；加载与入队校验集合、容量、幂等引用、键一致性、命令结构和 metadata 上限，并复制只读 metadata | **已实现（生产介质未选定；新增并发替换、写入上限与状态校验未验证）** |
| WES 失败投影 | 任务查询分别投影 TASK `FailureCode/FailureDetail` 与已分配机器人 EXEC `ExecutionFailureCode/ExecutionFailureDetail`；执行失败必须成对，并且只允许终态、`AwaitingReassignment` 或仍有机器人绑定的任务携带；真实 HTTP 历史上验证过 `EXEC_REJECTED` 和任务非终态下的 `DEVICE_REJECTED` | **基础 DevelopmentLoopback 只读投影已验证（禁测前）；执行失败绑定约束已开发未验证** |
| WES 错误状态映射 | `WesErrorCatalog` 将非法请求和版本协商缺失映射为 400、过大大报文映射为 413、截止/业务语义错误映射为 422、重复与游标过期映射为 409，未知码收敛为 500；具体服务内显式拒绝仍保留更精确状态 | **目录映射已开发未验证；基础 WES 链路沿用禁用验证前结果** |
| 外部背压 | outbox 容量拒绝、有界事件日志、显式 cursor expired 和 TCP 未确认窗口已实现 | **部分实现（共享网络压力未测）** |
| 仿真设备端口 | `IRobotDevicePort` 只接收 `RobotCommand` 并返回值快照；`SimulationDeviceAdapter` 包装 `AgvRobot`；`FleetSimulation` 通过可注入工厂使用端口。工厂返回的端口所有权交给 Fleet/EXEC，需要资源释放的实现可选实现 `IDisposable`；加车失败、撤车和整场景关闭统一经待释放队列，失败使用稳定 `DEVICE_PORT_RELEASE_FAILED` 前缀并保留端口引用供后续重试。`SimulationDeviceAdapter.Dispose` 幂等撤销端口：旧引用再投递命令返回 `Disconnected`，状态读取仍返回带断开标志的值快照，禁止继续驱动已移出 Fleet 的机器人。释放必须非阻塞，真实 I/O 关闭只能交给后台通道 | **已实现并接入仿真生产路径（不代表真机支持）；端口释放失败延迟重试已开发未验证** |
| 故障注入仿真端口 | `FaultInjectingSimulationDeviceAdapter` 默认永久返回指定 `Rejected`/`TimedOut`/`Disconnected`/`Unresponsive`，也可配置有限故障次数；次数耗尽后转交 `SimulationDeviceAdapter` 接受后续命令，便于覆盖失败恢复。适配器自身维护 `LastCommandStatus`，释放后返回 `Disconnected`。`RejectingSimulationDeviceAdapter` 是永久拒绝便捷包装；Windows 入口支持 `--test-device-failure <mode>`，并保留 `--test-device-reject` 兼容 | **已开发未验证；仅用于开发联调，不代表真实设备故障语义** |
| 整场景端口释放 | `SortingScenarioHost.Dispose` 先停止/释放 `SimulationHost`，再释放 `SortingScenario` 与 `FleetSimulation`；Fleet 对仍存在机器人的全部端口及此前撤车/回滚遗留端口执行撤销，继续尝试其余端口并为每个失败包装稳定 `DEVICE_PORT_RELEASE_FAILED`、机器人编号和内层异常后聚合。窗口最终释放及场景切换使用有界单行异常链摘要，保留最多 8 个内层原因 | **已开发未验证** |
| 整场景释放失败重试 | `FleetSimulation.Dispose` 使用并发门禁串行化释放；只有全部端口撤销成功后才标记释放完成。成功的端口按对象引用记入已释放集，后续重试不再重复调用；失败端口保留在待释放队列。首次释放进行期间的其他调用等待同一结果，不并发重复释放 | **已开发未验证** |
| 场景释放失败重试 | `SortingScenario.Dispose` 在同一释放门禁内调用 Fleet，只有 Fleet 全部端口撤销成功后才标记场景已释放。Fleet 失败时异常原样上抛且场景保持可重试；场景宿主的重复释放继续经过幂等后台宿主与可重试场景链 | **已开发未验证** |
| 设备故障隔离 | 测试适配器覆盖 Rejected / TimedOut / Disconnected / Unresponsive；`DeviceCommandResult` 公开构造器拒绝未定义接受状态且字段只读；`DeviceCommandAcceptance` 从 1 开始编号，使 `default`/零值成为未定义状态，不能再被误判为 `Accepted`；`DeviceFailureCodes.From` 只接受四种明确失败状态，`Accepted`/未定义值显式失败而不再落入泛化码；`DeviceRobotState` 要求有效机器人编号、有限位姿、非负有限速度、已定义命令状态，并拒绝空闲状态携带非零速度；`SimulationDeviceAdapter` 只把参数、操作状态和不支持命令异常收敛为 `Rejected`，其他异常交给 EXEC 统一归一为非响应；自动段、人工直连与退让失败进入 `ExecutionFailed`，普通手动命令发布 `Rejected` 并保持可重试；EXEC 将端口异常或未定义结果归一为非响应，并把原因扁平化、移除控制字符、限制 4096 字符；运行时加车在提交 Fleet 前验证端口工厂结果和机器人编号，拒绝时不保留部分登记 | **已实现现有执行通道的设备结果消费与桌面展示；Debug 注入拒绝窗口 5/5；零值非法、失败码入口收紧、命令结果/状态值对象、空闲速度一致性、异常过滤和端口异常/原因边界为已开发未验证；指数退避和真实设备未验证** |
| 设备失败收敛分层 | 自动路径、人工直连和死锁退让收到 Rejected/TimedOut/Disconnected/Unresponsive 后均进入单机器人 `ExecutionFailed`；仅当冷却大于 0 且 `ExecutionRetryCount < MaxExecutionRetryAttempts` 时自动重试，重试耗尽后继续保持局部失败，不升级全局 `Faulted`。普通手动 Move/Turn/前进收到同类结果时发布 Idle 下的 `Rejected`，不进入永久失败，也不消耗自动重试预算。TASK 默认保留任务直到无进展超时；重派等处置必须由显式策略决策 | **已开发未验证；现有源码测试覆盖部分组合** |
| 执行重试耗尽投影 | 快照新增 `executionRetryExhausted`；旧 JSON 缺字段按 false 兼容。true 只允许与 `ExecutionFailed` 共存，诊断界面显示结果码和已消耗重试次数。即使无进展超时配置为 null/+∞，操作者仍能区分“等待下一次重试”和“已无自动重试机会”；TASK 是否失败仍由显式配置/策略决定 | **已开发未验证** |

WES DevelopmentLoopback 已具备协议/schema 版本校验，但这不等于生产认证与部署治理已完成。实现状态以 [当前实现基线](../03-implementation/当前实现基线.md) 为准。

## 11. 测试矩阵

以下登记判据；2026-12-02 的 ADPT-T01/T02/T10 Core 与窗口证据属于禁测前历史，不代表当前工作区。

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

2026-12-08 算法 Profile 持久化：任务仓库升级为 `rcs-task-repository-v5`，
`fleetPolicies.algorithmProfileId` 为必填字段。该 ID 由 PathPlanner、TRAF、
EXEC、路径准备前沿、死锁和 TASK 策略稳定 ID 确定性派生；恢复时与各策略身份
一起进行只读兼容检查，不兼容则拒绝。故障证据 `replayContext.algorithmProfileId`
同样为必填并参与重放关键兼容比较。
