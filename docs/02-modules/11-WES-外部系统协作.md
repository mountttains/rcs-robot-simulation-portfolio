# MOD-11 · WES · 外部任务与状态协作

| 项 | 内容 |
|---|---|
| 文档编号 | MOD-11 |
| 上级设计 | ARCH-01 §4.10、§5.8、§6.4 |
| 所属子系统 | ADPT |
| 成熟度 | **DevelopmentLoopback HTTP、TCP 拉取/长连接推送/ACK、RCS→WES UDP 观测发布、准入、文件幂等/outbox、错误与容量边界已实现；共享网络安全、gRPC 与生产持久介质未完成** |
| 主要协议 | HTTP、TCP、UDP、gRPC |
| 相关 ADR | ADR-0007（Provisional）、ADR-0009（Accepted）、ADR-0010（**Proposed**） |

> 代码级细化见 [MOD-CODE-01 §3.11 WES](12-模块设计与当前代码映射.md#wes)。

WES 是外部任务来源和状态消费者，不是 RCS 内部控制模块。当前仓库已实现本机 HTTP 回环链路、任务 DTO、认证上下文/scope、版本/字段/站点准入、文件幂等与 outbox、稳定错误、容量拒绝和只读查询；状态观测方向固定为 RCS→WES。

2026-12-02 已接入 `DevelopmentLoopback` HTTP：进程启动参数 `--wes-loopback 5199`，只绑定 `127.0.0.1`。匿名身份由服务器侧生成并带全部开发 scope，能力响应明确标注 profile；该模式不得用于共享网络或生产。

WES 接入服务保留在 RCS 宿主中，联调界面拆为可复用 `WesConsoleView` 并嵌入 RCS 主窗口的 `WES` 页面。视图通过 HTTP/TCP/UDP 连接 RCS，可创建/查询/取消任务、读取 TCP 事件、抽查 UDP 观测并执行端到端自检；它不引用 `RobotSim.Core` 或 `RobotSim.WinForms`，也不直接持有仿真状态。独立 `RobotSim.WesConsole` 可执行入口继续保留，用于无窗口自检和真实跨进程诊断，但不再是日常联调必需步骤。二者边界见 ADR-0021。

## 1. 模块速览

| 能力 | WES 负责 | WES 明确不负责 |
|---|---|---|
| 任务写入 | HTTP 创建、取消、查询任务 | 直接分配车辆或规划路径 |
| 状态读取 | HTTP 查询、UDP 广播、gRPC 查询/订阅 | 修改位姿、预约表或任务状态 |
| 可靠事件 | TCP 或 gRPC 推送任务/机器人/系统事件 | 把“已接收”当成“已执行” |
| 身份 | 每个请求带可验证调用者身份 | 信任请求体自报的调用者 ID |
| 版本 | 协议、schema、能力和场景版本显式协商 | 静默接受未知主版本 |
| 可靠性 | 持久幂等、结果重放、事件游标 | 依赖内存记录跨越进程重启 |
| 过载保护 | 入站/出站有界队列、限速、快速拒绝 | 让慢客户端阻塞 SIM tick |

核心关系：

```text
WES
  |-- HTTP 任务命令 ---------> ADPT -> 应用层/TASK
  |-- TCP/gRPC 可靠事件 <----- ADPT <- SIM/TASK/STAT
  |-- UDP 状态观测 <---------- ADPT <- SIM
  `-- gRPC/HTTP 查询 <-------- ADPT <- 不可变快照
```

## 2. 目标边界

### 2.1 通道职责

| 通道 | 用途 | 业务写能力 | 可靠性 | 关键约束 |
|---|---|---|---|---|
| HTTP | 唯一任务写入口；取消和同步查询 | 创建、取消 | 请求/响应 | 必须认证、幂等、版本校验 |
| TCP | 可靠事件；可选运行控制 | 不创建/取消任务 | 有序、可恢复 | 帧有版本与序号；断线只影响该连接 |
| UDP | 高频机器人状态观测 | **无** | 可丢包/乱序 | 只用于观测，不作故障或任务判据 |
| gRPC | 结构化查询和流式订阅 | 不创建/取消任务 | 可靠 | 只读快照/事件；元数据带版本与身份 |

传输方式不定义业务语义。所有任务写入在 ADPT 转换为统一应用命令后进入 TASK；所有外部读取只消费不可变快照。

### 2.2 安全边界

默认部署 profile：`DevelopmentLoopback`

- 只绑定 `127.0.0.1` / `::1`。
- 只允许本机开发客户端。
- 可以显式关闭认证，但运行日志和启动状态必须明确显示“开发模式”。
- 该 profile **不得**用于共享主机、局域网或生产部署。

共享部署 profile：`ControlledNetwork`（建议基线，ADR-0010 Proposed）

- HTTP 与 gRPC 必须使用 TLS 1.2+；TCP 帧通道必须使用 TLS。
- 身份候选为 OIDC Client Credentials Bearer Token 或双向 TLS；最终选型待 ADR。无论选哪种，都不得使用 URL query 中的静态密钥。
- 身份必须映射到稳定 `principalId`，并携带至少一个部署范围（如仓库/场地）。
- 授权采用显式 scope：

  | Scope | 能力 |
  |---|---|
  | `tasks:write` | 创建、取消任务 |
  | `tasks:read` | 查询任务 |
  | `robots:read` | 查询机器人状态 |
  | `events:read` | 订阅可靠事件 |
  | `runtime:control` | 可选运行控制；WES 默认不授予 |

- `requestId`、`externalTaskId`、`clientId` 不得替代认证身份。
- 令牌需校验 issuer、audience、`exp`、`nbf`、签名和部署范围；需要时校验 `jti` 防重放。
- 凭据只从受控密钥配置读取，支持轮换；日志不得输出完整令牌或密钥。

UDP 边界：

- UDP 不承载任务写入或运行控制。
- 默认只允许部署在受控观测网段。
- 可选的报文签名只用于完整性诊断，不把 UDP 升级成可信控制通道。
- 没有认证时，接收方不得根据 UDP 内容触发任务、故障或资源变更。

## 3. 协议与数据版本

### 3.1 四个版本层

| 层 | 字段/入口 | 说明 |
|---|---|---|
| 传输协议 | `protocolVersion` | 消息帧和传输语义；例如 `1.0` |
| 数据 schema | `schemaVersion` | DTO 字段结构；例如 `1` |
| 能力集 | `features` | 可选功能列表，不可用功能必须显式不返回 |
| 场景文件 | `schemaVersion` | 现有 v1/v2；与 WES DTO 版本独立 |

### 3.2 协商接口

HTTP 目标接口：

```text
GET /api/v1/system/capabilities
```

响应至少包含：

```text
Capabilities
├─ minProtocolVersion
├─ maxProtocolVersion
├─ supportedSchemaVersions
├─ features
├─ authenticationProfiles
└─ serverInstanceId
```

TCP/gRPC：

1. 连接后先发送 `HELLO` 或携带等价 metadata。
2. 客户端提交支持的协议主/次版本、schema 版本和期望功能。
3. 服务端返回选中的版本、可用功能和拒绝原因。
4. 协商失败只关闭当前连接，不修改任何 RCS 状态。

UDP：

- 每个报文头带 `protocolVersion` 和 `schemaVersion`。
- 接收方遇到不支持的版本只能丢弃该观测报文并计数，不得推断机器人故障。

### 3.3 兼容规则

- 主版本不同：拒绝。
- 次版本不同：选择双方共同支持的最高次版本。
- 新增可选字段：保持向后兼容；旧客户端忽略未知可选字段。
- 删除字段、改变字段含义、收紧必填性：提升主版本。
- 未知必选字段、未知状态枚举：拒绝，除非能力集明确声明前向兼容。
- 服务端不得因为客户端版本低而伪造默认业务状态；只能返回“不支持”。

版本错误码：

- `PROTOCOL_VERSION_UNSUPPORTED`
- `SCHEMA_VERSION_UNSUPPORTED`
- `CAPABILITY_NOT_SUPPORTED`
- `VERSION_NEGOTIATION_REQUIRED`

## 4. 认证、授权与审计不变量

| 编号 | 不变量 | 证伪判据 |
|---|---|---|
| INV-W01 | 非回环连接不得匿名访问任务写接口 | 未带凭据仍可创建任务即失败 |
| INV-W02 | `principalId` 只来自认证上下文 | 修改请求体字段即可切换身份即失败 |
| INV-W03 | 无 `tasks:write` 的调用者不能创建/取消任务 | 只读令牌可取消任务即失败 |
| INV-W04 | 认证失败不产生业务副作用 | 401/403 后出现新任务即失败 |
| INV-W05 | 凭据和敏感载荷不进入普通日志 | 日志可检索到完整令牌即失败 |
| INV-W06 | 共享 UDP 观测不能改变业务状态 | 注入伪造 UDP 包可导致任务变化即失败 |

审计日志至少包含 `principalId`、`operation`、`targetExternalTaskId`、`requestId`、结果、来源 IP、协议、版本和 `correlationId`。认证失败也要审计，但不得记录秘密材料。

## 5. 核心 DTO

### 5.1 ExternalTaskRequest

| 字段 | 类型 | 约束 |
|---|---|---|
| `requestId` | string | 必填；调用者作用域内唯一；命令幂等键 |
| `externalTaskId` | string | 必填；调用者作用域内唯一；业务映射键 |
| `pickupStationId` | string | 必填；存在且为上货站 |
| `dropStationId` | string | 必填；存在且为卸货站 |
| `priority` | int | 业务优先级；原样保留到 `SortingTask.Priority`，任务查询和快照返回该字段；默认 TASK 优先级策略仍为 FIFO，不代表线程优先级 |
| `failureCode` / `failureDetail` | string / string? | 只读 TASK 失败投影；来自任务的结构化失败事实，不改变任务状态或处置策略 |
| `executionFailureCode` / `executionFailureDetail` | string / string? | 已分配机器人的只读 EXEC 失败投影；任务可仍为非失败状态，不触发重派或终态迁移 |
| `deadline` | timestamp? | 可选；过期请求拒绝 |
| `requestedAt` | timestamp | 必填；默认时间视为缺少必填字段，只作审计，不用作排序唯一依据 |
| `metadata` | map<string,string> | 数量、键长和值长均有限制；null 值拒绝；不参与核心决策；准入命令复制并用只读字典包装，调用方不能通过接口下转修改。全协议标识统一要求无首尾空白；principal、request、外部任务、站点及 metadata key 因此不会通过空白别名形成不同幂等键或页面关联 |

`Failed` 与 `Cancelled` 终态必须携带成对 `failureCode` / `failureDetail`；非失败状态可以保留最近一次失败事实。执行失败字段独立成对存在，不替代任务终态失败原因。

当取货前失败任务进入 `AwaitingReassignment` 并释放原机器人后，执行失败字段仍从任务保留的最近 EXEC 失败事实返回；该状态表示等待新机器人，不是失败终态。

执行失败字段还必须具有可见绑定上下文：任务处于终态、
`AwaitingReassignment`，或仍绑定机器人时方可携带。活动任务若已失去机器人绑定，
不得继续返回孤立的 `executionFailureCode/executionFailureDetail`；服务器在只读视图
校验阶段拒绝该矛盾组合。该规则不改变任务终态、不触发改派，也不把执行失败提升为
TASK 失败。

### 5.2 ExternalCommandResult

```text
ExternalCommandResult
├─ accepted
├─ code
├─ message
├─ retryable
├─ requestId
├─ rcsTaskId?
├─ receivedAt
└─ correlationId
```

### 5.3 状态与事件

```text
RobotStateView
├─ robotId
├─ pose
├─ cell
├─ robotState
├─ currentTaskId?
├─ sceneGeneration?   # WinForms 场景代次；旧/固定车队服务可为空
├─ blockingRobotId?   # 当前直接阻塞方
├─ waitingSinceTick?  # 自动等待起点；手动被挡可为空
├─ blockedCell?       # 当前持续阻塞格
├─ blockedSinceTick?  # 阻塞格持续计时起点
├─ sampleTick?        # 等待 tick 对应的仿真拍
├─ sampleSimTime
└─ sequence

RcsEvent
├─ sequence
├─ eventType
├─ severity
├─ robotId?
├─ rcsTaskId?
├─ sampleSimTime
└─ payload
```

任务查询投影同样可携带可选 `sceneGeneration`。同一次 HTTP 快照内，任务集合与机器人集合各自不得只对部分元素提供该字段；两者都提供时必须一致。旧服务可以省略该字段。

WinForms DevelopmentLoopback 在能力声明中增加 `scene:generation`。声明该能力后，任务、机器人和指标响应都必须提供场景代次；未声明的固定车队或旧服务继续允许字段缺失。

能力响应中的 `serverInstanceId` 是随机 GUID，只标识当前 HTTP 监听器生命周期，不包含主机名、路径或进程信息；重启监听器或进程后允许变化。

服务器同时声明 `observation:atomic`。控制台在声明该能力时使用 `/api/v1/observations/snapshot`，从同一应用快照读取任务、机器人和场景代次，不再依赖两个独立 HTTP 请求之间的稳定窗口；服务端对当前主体不可见的任务关联清空机器人 `currentTaskId`，控制台再双向校验全部活动任务与机器人绑定。旧服务未声明时保留稳定性回退。

服务器同时声明 `robots:waiting`。声明后机器人 HTTP 视图和 UDP `robotObservation` 可携带可选的直接阻塞方、等待起点、阻塞格、阻塞计时和对应 `sampleTick`；旧服务或旧消费者可忽略这些加法字段。携带任一等待/阻塞字段时必须提供 `sampleTick`；自动等待有起点时必须同时提供阻塞格和阻塞计时，阻塞格必须与阻塞计时成对，阻塞计时不得早于等待起点，等待/阻塞起点不得晚于 `sampleTick`；同一次 HTTP 机器人集合不得只对部分机器人提供 `sampleTick`。

控制台能力检查成功但未发现 `robots:waiting` 时，应将其报告为“旧服务兼容”，不得进入失败分类；能力请求本身失败仍按能力检查失败处理。

联调控制台应保留最近一次服务实例 ID。首次连接标记当前实例；连接检查或自检发现变化时插入实例分隔线并提示服务器已重启、能力已从新实例重新加载。旧日志和任务号保留但标记为上一实例历史，成功创建/查询/取消后恢复当前实例状态。

控制台日志保留最近 1000 行并报告淘汰数量；单条消息将换行扁平化并限制 4096 字符。服务实例分隔线只在实例真正变化时生成；日志区常驻当前实例标签，按字体实测高度设置，窄宽度省略显示但无障碍描述保留完整实例 ID。日志正文至少保留 120px 高度并使用垂直滚动。

任务下发组使用四列字段行、整行可换行操作区和独立提示行，保证最小窗口下创建、查询和取消操作不被窄列裁切。

观测与自检区按两行按钮预留高度，键盘 Tab 顺序固定为机器人快照、TCP 事件、UDP 观测、端到端自检。

控制台按当前 DPI 换算布局尺寸。可用宽度不小于 980 设计像素时，接入端点与任务下发并排显示；更窄时自动改为上下排列，运行日志始终占用剩余高度。字段标签行高按字体实测，输入框不再使用固定 20px 标签加绝对顶部边距的组合。

连接检查是任务与观测操作的授权门禁。初始状态以及连接失败后，仅“检查连接”可用；创建、查询、取消、机器人快照、TCP 事件、UDP 抽查和端到端自检保持禁用。成功检查后按当前 HTTP/TCP/UDP 端点组合解锁；任一端点字段变化都会使已有连接失效并要求重新检查。取消任务按钮使用警示描边，避免与查询操作混淆。

连接状态在窄窗口下使用省略显示和 Tooltip；可见文本只显示服务实例短 ID，完整状态保留在无障碍描述中。

连接状态区分成功、警示和失败：服务器重启或自检包含可重试项时使用警示色，普通连接/操作失败使用错误色，无障碍描述包含语义前缀。

自检同时包含不可重试失败和可重试项时，整体按失败处理；只有全部未通过项都可重试时才使用警示色。状态文本分别报告不可重试失败数和可重试数。

窗口和 headless 自检报告按不可重试失败、RETRY、PASS 分组显示，组内保持执行顺序；该展示排序不改变固定 9 项结构或退出码。

Headless 报告头应输出 `ServerInstanceId` 与 `SceneGeneration`；无法取得时写 `unknown`，便于跨报告追溯同一服务实例和场景。

Headless 报告路径不可解析、目录不可创建或文件不可写时，进程使用稳定退出码 3，并向 stderr 输出目标路径、RCS/TCP/UDP 上下文和异常；自检启动异常时仍尝试写入含端点及 unknown 追溯字段的回退报告。

正常报告先写同目录唯一临时文件，再以独占移动发布；若目标在检查后被另一写入者创建，则使用 `File.Replace` 原子替换并保留目标文件的权限/所有权元数据。目标路径为目录时提前拒绝。只读、被锁定或 ACL 拒绝时保留旧报告、清理临时文件并稳定退出 3。参数错误或自检启动异常时，如果请求路径已有文件/目录，则生成唯一 `failure` 后缀报告，不覆盖既有有效结果。

命令行不得静默忽略未知/重复/缺值参数。`--url` 只接受 HTTP(S) 绝对 URI，TCP/UDP 端口只接受 1-65535 的 invariant 整数；参数错误输出用法并退出 3。

`--window` 显式选择窗口模式，且不得与 `--self-test` 或 `--report` 同时使用。

参数解析失败时仍应预扫描已显式给出的 `--self-test/--report` 路径；路径可识别时写入参数错误回退报告，并在 stderr 说明是否写入成功。

外部 DTO 不得引用内部可变对象；集合、字符串、metadata 和 payload 均须有上限。

### 5.4 MetricsSummary

`GET /api/v1/metrics/summary` 从 STAT 的不可变 `rcs-metrics-v1` 快照单向转换，不由 WES 适配层重新聚合、推算或回写：

```text
MetricsSnapshot
├─ schemaVersion
├─ sampleSequence
├─ sampleTick
├─ sampleSimTime
├─ sceneGeneration?   # WinForms 场景代次；旧/固定车队服务可为空
├─ metrics[21]
│  └─ definition
│     ├─ metricId / displayName / unit
│     ├─ timeBasis / aggregation / source / maturity  # 字符串枚举
│     ├─ numerator? / denominator?
│     └─ description
│     ├─ value?
│     └─ sampleCount
└─ throughputBuckets[]
```

HTTP 使用 WES 专用 `WesMetricsSummaryView`，不直接序列化 STAT 的内部 `MetricsSnapshot`。当前快照包含 26 个唯一指标。路径准备归因的两个新增 ID 为：

- `STAT-PLAN-FRONTIER-001`：逐车执行阶段尚无活动路径时即时规划的次数。
- `STAT-EXEC-FRONTIER-ACCEPTED-001`：上述即时规划成功并形成活动路径的次数。

无有效样本的平均值仍可返回 `value: null` 且 `sampleCount: 0`；适配层不得把它改写为 0。指标查询只读快照，不调用应用命令，也不改变任务、交通或运行状态。

`timeBasis`、`aggregation`、`source`、`maturity` 固定输出字符串枚举，例如 `Count / Cumulative / Planning / Implemented`。内部枚举变化不会静默改变 HTTP 数值编码；未知字符串仍应由客户端按版本兼容规则处理。此文本编码修正发生在生产 WES 契约建立前，ADR-0010 仍为 Proposed。

## 6. 持久幂等

### 6.1 键与作用域

- 命令幂等键：`(principalId, operation, requestId)`。
- 业务映射键：`(principalId, externalTaskId)`。
- 规范化载荷哈希：UTF-8 canonical JSON 的 SHA-256；认证头、传输头、trace ID 不参与哈希。

### 6.2 持久记录

```text
IdempotencyRecord
├─ commandKey
├─ requestHash
├─ state              # InProgress / Accepted / Rejected
├─ resultCode
├─ rcsTaskId?
├─ responsePayload
├─ acceptedAt
├─ completedAt?
└─ retentionDeadline
```

处理规则：

| 场景 | 行为 |
|---|---|
| 新键 | 原子声明为 `InProgress` |
| 已存在，相同哈希 | 返回持久化的原结果 |
| 已存在，不同哈希 | `409 DUPLICATE_REQUEST_CONFLICT` |
| 已存在，仍在处理 | `503 REQUEST_IN_PROGRESS`，带正 `Retry-After` |
| 记录已过期 | 按新请求处理，但业务任务仍需按 `externalTaskId` 保持唯一 |
| 存储不可用 | 拒绝写入并返回 `503 IDEMPOTENCY_STORE_UNAVAILABLE`，不得无幂等放行 |

以下错误属于**未获准入的瞬时拒绝**，不得生成持久 `Rejected` 结果：

- 认证或 scope 失败；
- 协议/schema/能力协商失败；
- 消息大小、格式或站点前置校验失败；
- 限速或容量不足；
- 幂等存储暂时不可用。

客户端修正输入或等待 `Retry-After` 后，可以使用相同 `requestId` 重试。只有请求通过准入并进入业务受理后产生的稳定业务拒绝（例如任务规则不允许取消）才持久化为可重放结果。

### 6.3 防崩溃窗口

正确性不能依赖“先写幂等、再入队”或“先入队、再写幂等”的二选一。目标实现必须使用：

1. 持久幂等记录；
2. 同一事务内的持久 outbox；
3. 分发器读取 outbox 投递内部命令；
4. 内部消费者按 `requestId`/记录引用再幂等一次；
5. 结果写回幂等记录。

这样即使进程在任意一步崩溃，也能恢复且不重复产生业务任务。

### 6.4 HTTP 语义

- 首次创建任务成功：`201 Created`，返回不可变受理结果。
- 相同请求重放：返回与原结果相同的 HTTP 状态、`code` 和 `rcsTaskId`。
- 载荷冲突：`409`。
- “受理”只表示持久声明和 outbox 已提交，不表示车辆已开始执行。

## 7. HTTP 接口

| 方法 | 路径 | 必需 scope | 语义 |
|---|---|---|---|
| `GET` | `/api/v1/system/capabilities` | 可配置公开或认证 | 版本与能力协商 |
| `POST` | `/api/v1/tasks` | `tasks:write` | 创建分拣任务，幂等 |
| `DELETE` | `/api/v1/tasks/{externalTaskId}` | `tasks:write` | 取消尚未终态的任务 |
| `GET` | `/api/v1/tasks/{externalTaskId}` | `tasks:read` | 查询任务状态 |
| `GET` | `/api/v1/robots` | `robots:read` | 查询机器人快照 |
| `GET` | `/api/v1/observations/snapshot` | `tasks:read` + `robots:read` | 从同一应用快照查询任务、机器人和场景代次；能力名 `observation:atomic` |
| `GET` | `/api/v1/metrics/summary` | `metrics:read` | 查询 26 个指标的只读 `rcs-metrics-v1` 快照 |

每个请求至少携带：

```text
Authorization: Bearer ...
X-Protocol-Version: 1.0
X-Schema-Version: 1
X-Correlation-Id: ...
Idempotency-Key: ...        # 写操作；与 requestId 的绑定规则固定
```

实现必须把 `Idempotency-Key` 与 DTO `requestId` 的绑定规则固定下来：二者不一致直接 `INVALID_REQUEST`，不得二选一猜测。

## 8. 错误码契约

错误响应格式：

```text
ErrorResponse
├─ errorCode
├─ message
├─ retryable
├─ requestId?
├─ correlationId
└─ retryAfterMs?
```

### 8.1 错误目录

| errorCode | HTTP | 可重试 | 含义 |
|---|---:|---|---|
| `AUTH_REQUIRED` | 401 | 否 | 缺少或无效凭据 |
| `FORBIDDEN` | 403 | 否 | 身份有效但 scope 不足 |
| `AUTH_TOKEN_EXPIRED` | 401 | 是 | 令牌过期，需换新令牌 |
| `REPLAY_DETECTED` | 401 | 否 | 令牌或请求重放被拒绝 |
| `PROTOCOL_VERSION_UNSUPPORTED` | 426 | 否 | 协议主版本不支持 |
| `SCHEMA_VERSION_UNSUPPORTED` | 415 | 否 | DTO schema 不支持 |
| `CAPABILITY_NOT_SUPPORTED` | 422 | 否 | 请求功能未启用 |
| `VERSION_NEGOTIATION_REQUIRED` | 400 | 是 | 尚未完成协商 |
| `INVALID_REQUEST` | 400 | 否 | 字段、格式或范围非法 |
| `DEADLINE_EXPIRED` | 422 | 否 | 请求截止时间已过，不能以同一业务含义重试 |
| `MESSAGE_TOO_LARGE` | 413 | 否 | 消息或集合超限 |
| `UNSUPPORTED_MEDIA_TYPE` | 415 | 否 | Content-Type 不支持 |
| `DUPLICATE_REQUEST_CONFLICT` | 409 | 否 | 同幂等键不同载荷 |
| `REQUEST_IN_PROGRESS` | 503 | 是 | 相同请求正在处理，稍后按同一幂等键查询 |
| `STATION_NOT_FOUND` | 422 | 否 | 站点不存在或类型不符 |
| `TASK_NOT_FOUND` | 404 | 否 | 外部任务映射不存在 |
| `TASK_ALREADY_TERMINAL` | 409 | 否 | 任务已终态 |
| `TASK_NOT_CANCELLABLE` | 409 | 否 | 当前业务规则不允许取消 |
| `RCS_NOT_READY` | 503 | 是 | 系统未运行、启动中或故障 |
| `QUEUE_CAPACITY_EXCEEDED` | 429 | 是 | 入站容量已满，按 `Retry-After` 退避 |
| `RATE_LIMITED` | 429 | 是 | 超过调用配额 |
| `IDEMPOTENCY_STORE_UNAVAILABLE` | 503 | 是 | 无法保证写入幂等 |
| `EVENT_CURSOR_EXPIRED` | 409 | 是 | 事件游标超出保留窗口 |
| `INTERNAL_ERROR` | 500 | 视情况 | 已分类的未预期内部错误；目录外错误码不得映射为该值，而应在状态映射前显式拒绝 |
| `COMMAND_RESULT_UNKNOWN` | 503 | 是 | 结果不确定，必须先按幂等键查询 |

所有 `409` 不表示网络可盲重试；尤其幂等冲突必须先核对原请求。错误码必须来自上表；持久记录、应用结果和错误响应中的目录外错误码视为证据或契约损坏，不得降级成 `INTERNAL_ERROR`、400 或其他默认 HTTP 状态。

## 9. 背压与过载边界

### 9.1 入站路径

```text
连接/请求准入
  -> 认证与限速
  -> 消息大小/版本/字段校验
  -> 容量预留
  -> 持久幂等声明 + bounded outbox（同一事务）
  -> 有界应用入口
  -> SIM 下一拍消费
```

规则：

- 认证、解析和持久化在应用入口之外完成；SIM 不等待网络。
- 全局队列、单 principal 队列、单连接 in-flight 全部有界。
- 持久 outbox 也必须有容量上限。满队列快速返回 `QUEUE_CAPACITY_EXCEEDED` 或 `RATE_LIMITED`，附 `Retry-After`；不得无限等待，也不得把该瞬时拒绝写成不可重试的幂等终态。
- 取消和查询保留独立配额，避免新任务洪峰阻塞恢复操作。
- 所有字符串、集合、metadata 和 payload 有数量/长度上限。
- `Content-Type` 只接受媒体类型 `application/json`；参数如 `charset=utf-8` 可附带，但前缀相似的伪媒体类型拒绝。`X-Correlation-Id` 最长 128 字符且不得含控制字符，否则服务端生成本地关联号。
- 协议与 schema 版本头只接受 invariant 数字字符串，不接受正负号；请求体读取响应服务停止取消。
- 重试使用指数退避加抖动，不能无上限轮询。

### 9.2 出站路径

| 通道 | 队列策略 | 满载语义 |
|---|---|---|
| HTTP | 无长队列 | 返回当前快照 |
| UDP | 每机器人单槽最新快照，最多 10,000 台机器人 | 只接受更新序号；完全相同重放忽略；旧序号、同序号冲突或超量新机器人计入拒绝 |
| gRPC Watch | 每订阅独立有界队列 | 断开订阅并记录 `CLIENT_BACKPRESSURE` |
| TCP 事件 | 每连接有界队列 + 持久事件游标 | 断开连接，由客户端按游标恢复 |

可靠事件不得静默丢弃。事件源保存有界历史；客户端重连时提交最后确认序号：

- 游标仍在保留窗口内：按序重放。
- 游标已过期：返回 `EVENT_CURSOR_EXPIRED`，客户端必须重新获取完整快照再继续。
- 当前实现也把负数或超前游标视为过期；消费者必须重新获取快照，不得等待一个不存在的未来序号。

### 9.3 过载状态

| 状态 | 新任务 | 取消/查询 | 事件 | 说明 |
|---|---|---|---|---|
| Normal | 允许 | 允许 | 正常 | 未超过水位 |
| Degraded | 可拒绝 | 允许 | 允许但限速 | 保护取消和观测能力 |
| Draining | 拒绝 | 允许到超时 | 允许 | 关闭前完成安全收尾 |
| Faulted | 拒绝 | 故障查询 | 故障事件优先 | 只暴露证据与人工处置 |

过载处置不得改变已有任务状态；被拒绝的创建请求不产生 RCS 任务。

## 10. 核心时序

### 10.1 创建任务

```mermaid
sequenceDiagram
    participant W as WES
    participant I as ADPT Ingress
    participant D as Idempotency/Outbox
    participant S as SIM/TASK
    W->>I: TLS + auth + version + request
    I->>I: rate/size/schema/station checks
    I->>D: atomic claim + enqueue
    D-->>I: persisted result
    I-->>W: 201 accepted + rcsTaskId
    D->>S: next-tick command
    S-->>I: task events/snapshot
    I-->>W: query/event/state channels
```

### 10.2 重试

1. WES 因超时不确定结果，使用相同 `requestId` 和完全相同载荷重试。
2. ADPT 查持久记录并返回原结果。
3. 若记录为 `REQUEST_IN_PROGRESS`，WES 按 `Retry-After` 稍后查询。
4. WES 不得生成新 `requestId` 来重复同一业务任务。

### 10.3 取消

1. 按 `externalTaskId` 查询映射。
2. 不存在返回 `TASK_NOT_FOUND`。
3. 已终态返回 `TASK_ALREADY_TERMINAL`。
4. 未终态则走与创建同样的持久幂等和 outbox 边界。
5. 返回受理，不直接修改任务或机器人；终态由 TASK 决定。

## 11. 参数基线

以下为设计初值，尚未通过容量实验：

| 参数 | 建议初值 | 约束 |
|---|---:|---|
| HTTP 请求超时 | 5 s | 不包含 SIM 下拍等待 |
| TCP/gRPC 心跳 | 5 s | 超时大于心跳 |
| UDP 广播频率 | 10 Hz | 1–50 Hz 待验证 |
| 全局入站队列 | 256 | 有界 |
| 单 principal 分类 in-flight | 32/类 | DevelopmentLoopback 已按 principal 分开“新建/取消/读取”三类信号量，每类 32；取消和查询不会与新任务洪峰共享同一配额。全局请求上限仍为 256，跨分类总量可高于 32 |
| HTTP 请求体上限 | 256 KiB | 不含大文件接口；Content-Length 与实际累计字节均校验，随后严格 UTF-8 解码 |
| HTTP 响应体上限 | 8 MiB | 服务端写出前校验；联调控制台流式读取，Content-Length 与累计字节均受限 |
| TCP 响应行上限 | 1,048,576 字符 | 控制台分块读取；超过上限只结束当前客户端请求，不修改 RCS 状态 |
| 应用快照集合上限 | 任务 200,000；机器人 10,000 | 所有 HTTP 投影在 `WesApplicationSnapshot` 构造时校验，客户端原子观测解析采用相同上限 |
| metadata 条目数 | 32 | 键/值另有长度上限 |
| 每连接可靠事件队列 | 1024 | 满即断开 |
| 事件历史保留 | 24 h 或可配置 | 与断线恢复 SLA 一致 |
| 幂等记录保留 | 24 h | 覆盖最大重试窗口 |

所有参数必须可通过配置调整，并在启动日志中输出非敏感值。

## 12. 不变量与失败语义

| 编号 | 不变量 | 守护方式 | 证伪判据 |
|---|---|---|---|
| INV-W07 | 一个 `(principalId, operation, requestId)` 只产生一次内部副作用 | 持久幂等 + outbox + 消费端去重 | 重试创建两单即失败 |
| INV-W08 | 同一 `(principalId, externalTaskId)` 不得对应两个活动 RCS 任务 | 业务映射唯一 | 两活动任务共享外部键即失败 |
| INV-W09 | “已受理”不等于“已完成” | 响应与事件分层 | 创建响应直接携带 Completed 即失败 |
| INV-W10 | 慢客户端不阻塞 SIM | 异步边界和有界队列 | tick 延迟随客户端停滞增长即失败 |
| INV-W11 | 可靠事件不得静默跳过序号 | 持久事件游标 | 客户端未收到也无错误即失败 |
| INV-W12 | 版本不兼容不产生业务状态 | 协商前置 | 错误版本仍创建任务即失败 |
| INV-W13 | 所有错误都带稳定 code 和 retryable | 统一错误包络 | 空响应或纯自然语言即失败 |
| INV-W14 | 外部关闭先停止接收新任务 | Draining 状态 | 关闭期间仍创建新任务即失败 |
| INV-W15 | 同一 active outbox 项不得同时租给两个消费者 | 持久化 owner/token/到期时间 + 跨进程事务锁 | 租约未到期时第二消费者取得同一项即失败 |

## 13. 测试矩阵

以下只登记判据，不代表本轮已执行。

| 编号 | 应验证内容 | 反向实验 |
|---|---|---|
| WES-T01 | 重复 HTTP 创建只产生一个任务 | 去掉持久幂等，判据必须失败 |
| WES-T02 | 相同键不同载荷返回冲突 | 返回原成功结果，判据必须失败 |
| WES-T03 | 进程在幂等声明与投递之间崩溃可恢复 | 仅内存幂等，判据必须失败 |
| WES-T04 | 非法凭据/scope 无副作用 | 让匿名写成功，判据必须失败 |
| WES-T05 | 协议主版本不兼容被拒绝 | 静默接受未来版本，判据必须失败 |
| WES-T06 | 能力协商不虚构未启用功能 | 返回伪 capability，判据必须失败 |
| WES-T07 | TCP 断线后按游标恢复且无重复业务处置 | 新连接重放导致二次处理，判据必须失败 |
| WES-T08 | UDP 丢包/乱序/重复只影响观测 | UDP 包可触发任务变化，判据必须失败 |
| WES-T09 | 入站队列满快速拒绝 | 改为无界阻塞，判据必须失败 |
| WES-T10 | 慢客户端不影响 SIM tick | 同步推送卡住 tick，判据必须失败 |
| WES-T11 | 可靠事件队列满时断开并可恢复 | 静默丢事件，判据必须失败 |
| WES-T12 | 错误目录与 HTTP 状态稳定 | 未知异常泄露堆栈，判据必须失败 |
| WES-T13 | 关闭进入 Draining 后拒绝新任务 | 关闭中仍接收任务，判据必须失败 |
| WES-T14 | HTTP、TCP、UDP、gRPC 共享同一业务服务 | 每种协议各写一套调度，判据必须失败 |
| WES-T15 | 容量/限速瞬时拒绝不固化幂等终态，恢复后同键可受理 | 把 `QUEUE_CAPACITY_EXCEEDED` 持久为永久拒绝，判据必须失败 |
| WES-T16 | 消费租约阻止并发重复获取，旧 token 不能完成新租约 | 允许两个消费者同时执行同一 outbox 项，判据必须失败 |

## 14. 当前实现与差距

| 能力 | 当前代码 | 状态 |
|---|---|---|
| WES 可靠性键与租约标识 | 持久状态加载要求每个幂等记录键恰为 `principalId + US + operation + US + requestId`，主体/请求号符合协议标识规则，操作使用已定义规范枚举名；outbox、外部任务、站点、metadata key、租约 owner/token 等存储标识统一拒绝首尾空白；ingress 对自定义 store 返回的新 outbox ID、记录请求哈希和声明记录再执行同一文本边界 | **已开发未验证** |
| TCP 客户端停止屏障 | TCP accept loop 不再以未跟踪的 fire-and-forget 方式启动连接；每个已接受连接任务用 CAS 单调序号登记到生命周期集合，序号耗尽时关闭新客户端并显式失败，不发生回绕复用。Stop/Dispose 先停止 accept，再等待全部已登记客户端退出，之后清空集合并释放停止令牌。并发客户端固定上限为 256，超额连接立即关闭并写入有界最后客户端错误；accept loop 已 faulted 时仍先完成客户端清理，再重抛首个生命周期异常 | **已开发未验证** |
| HTTP 请求停止屏障 | HTTP accept loop 接受的每个请求任务使用 CAS 单调序号登记到生命周期集合，`long` 耗尽时中止新请求并显式失败，不发生回绕复用；Stop/Dispose 在停止 listener 后等待 accept loop 和全部已登记请求退出。并发请求固定上限为 256，超额请求快速关闭并写入有界最后请求错误；accept loop 已 faulted 时仍先完成请求清理，再重抛首个生命周期异常 | **已开发未验证** |
| HTTP 服务端/客户端 | `WesLoopbackHttpServer` 提供本机回环任务、机器人、指标和能力接口，并采用显式单次生命周期；准入拒绝只回显合法 requestId，超长或含控制字符的请求号在错误响应中置空，避免响应 DTO 二次失败；受理后的同步派发会读取 Dispatcher 批次结果，失败时对外仍返回安全的通用处理中/未知状态，但把有界数量和逐条脱敏诊断写入 `LastRequestError`，供网关状态与事件流显示；尚无共享网络客户端/服务端 profile | **已实现 DevelopmentLoopback；生产未实现；生命周期加固、非法请求号回显与派发失败诊断未验证** |
| 协议无关任务 DTO | `WesExternalTaskRequest` / `AdmittedWesCreateTaskCommand` | **已实现（纯契约）** |
| TCP 帧协议 | `WesLoopbackTcpEventServer` 支持 cursor 补发、`Follow=true` 推送和显式 `ackCursor` 窗口；ACK 不得超前于已发送序号；请求/ACK 文本行有独立长度上限；补发响应、事件帧和读取结果除状态、错误码、事件存在性、序号连续/升序与上界外，还复用 journal 事件正文校验，拒绝缺号、非法事件类型、严重级别、任务引用、载荷和仿真时间；响应状态和帧类型先规范化再判断，`OK` 不得携带错误码，`CursorExpired` 只能携带 `EVENT_CURSOR_EXPIRED`；ACK 状态拒绝非法初始/发送/窗口参数；每个客户端任务另有统一兜底，未知异常只记录有界连接错误，不影响监听循环；重复 Start 幂等，Stop 后重启动显式失败，重复 Stop/Dispose 幂等；`IsListening` 仅在已启动、未停止、未释放且 accept 循环仍运行时为真 | **已实现 DevelopmentLoopback；新增规范化状态/错误码、ACK/读取结果/事件正文与连续序号/行限制、帧投影、连接任务兜底、单次生命周期与生命周期状态投影未验证；共享网络未实现** |
| TCP 响应状态目录 | 补发响应状态仅允许 `OK`、`CursorExpired`、`Rejected` 三选一；`OK` 不得携带错误码，`CursorExpired` 固定 `EVENT_CURSOR_EXPIRED`，`Rejected` 必须使用已知错误目录。未知状态、组合状态或目录外错误码在响应构造期拒绝，不得发送给客户端 | **已开发未验证** |
| WES 任务路径解码 | GET/DELETE 任务路径统一经安全百分号解码；畸形编码返回 `INVALID_REQUEST` 400 并保留底层 `UriFormatException`，不再落入通用 500。解码后的任务号仍继续经过协议标识准入 | **已开发未验证** |
| WES 能力版本一致性 | 能力响应的最小/最大协议版本必须使用 `major.minor`，major 至少为 1、minor 非负，且最小版本不得高于最大版本；服务端 DTO 与独立控制台各自执行同一结构与顺序校验，防止发布不可协商能力集 | **已开发未验证** |
| WES 协议版本 DTO | 能力和系统状态响应共用 `WesProtocolText.RequireVersion`；协议文本必须为 `major.minor`、major 至少为 1、minor 非负，状态 DTO 不再只按普通标识接受协议版本 | **已开发未验证** |
| WES 能力 schema 集合 | 服务端要求 schema 版本集合非空、均为正整数且无重复，只对合法集合排序输出；不再静默去重，与控制台拒绝重复 schema 的客户端规则一致 | **已开发未验证** |
| WES 能力列表非空 | `WesCapabilitiesResponse.features` 必须非空且唯一，控制台继续要求至少一项能力；认证 profile 允许空集合以表示 DevelopmentLoopback 无认证。服务端 DTO 不再允许构造控制台必然拒绝的能力响应 | **已开发未验证** |
| WES 关联号来源 | `X-Correlation-Id` 仅接受单值头；缺失、多值、非法字符或超过 128 字符时由服务端生成本地 GUID，不把底层合并后的歧义字符串写入审计关联号 | **已开发未验证** |
| WES 媒体类型单值 | `Content-Type` 经同一单值头入口读取；重复头返回 `INVALID_REQUEST`，缺失或媒体类型不受支持继续返回 `UNSUPPORTED_MEDIA_TYPE`，不再对合并后的伪媒体类型作二次猜测 | **已开发未验证** |
| UDP 状态广播 | `WesLoopbackUdpObservationPublisher` 按 RCS→WES 方向逐车发布 `robotObservation`；只读快照、无应用端口引用；载荷携带 `hasValidCell` 和可选的等待/阻塞元数据，无效位姿必须对应局部失败态；发送前检查序列化包不超过 4 KiB，机器人标识、状态、坐标、速度、时间、序号、阻塞方、阻塞格和 tick 均受限，缺失字段不得默认为合法值，机器人/阻塞方标识无首尾空白，状态必须与已定义 `DispatchState` 的规范名称完全一致，不接受数值或组合文本别名；Core 与独立控制台使用同一状态名集合但控制台仍不引用 Core；接收服务按机器人编号保存独立最新槽，最多 10,000 台机器人，只接受更大序号，相同序号完全相同重放忽略，旧序号、同序号冲突或超量新机器人计入拒绝；失败计入饱和发布计数、保存去控制字符且限长 512 的最后错误并继续周期；HTTP/TCP accept 循环、HTTP 单请求异常意外退出时保留同类有界诊断；网关状态分别报告任一端点存活与全部端点健康，启动后、场景重建时及 UI 刷新中按状态签名去重写入各端点错误诊断，网关启动/停止异常会展开最多 8 个内层异常并保存去控制字符且限长 512 的摘要；HTTP、TCP、UDP 均以独立生命周期状态判断后台循环存活，HTTP 同时要求 listener 与 accept task 健康；网关 Stop 仅在全部端点释放成功后清空引用，清理失败时保留引用供后续 StopAsync 重试；DisposeAsync 只有在 Stop 成功后才释放内部信号量，失败时恢复门禁；网关重复启动只在全部已创建端点健康时幂等，部分或全部端点退出后必须先显式停止，禁止覆盖旧对象；接收/发布端均采用显式单次生命周期 | **已实现 DevelopmentLoopback 发布；新增按机器人有界单槽、等待元数据、发送前载荷门禁、观测/解码一致性/有效性字段/计数/各端点有界最后错误/HTTP 请求错误/网关生命周期错误/启动与运行期诊断/部分故障状态/停止与释放重试/真实运行状态/失败后重启门禁/循环容错与生命周期未验证；生产组播/签名未实现** |
| gRPC Proto 与服务 | 无 | **未实现** |
| 认证上下文与 scope 校验 | principal 独立参数；写操作要求 `tasks:write`，任务、机器人、指标读取分别要求 `tasks:read`、`robots:read`、`metrics:read`；主体标识限长且拒绝控制字符，创建准入拒绝默认当前时刻 | **部分实现（纯准入，无传输认证；新增主体/时刻/读 scope 校验已开发未验证）** |
| 协议/schema 版本前置拒绝 | protocol 1.0 / schema 1；能力声明 DTO 校验非空协议、正整数 schema 和非空去重能力/认证列表 | **部分实现（无协商/握手服务；DTO 防御校验未验证）** |
| 外部 DTO | 协议无关不可变任务 DTO 已存在 | **部分实现（无协议绑定）** |
| 回环服务与控制台 | RCS 可通过启动参数组合启动 HTTP、TCP 事件和 UDP 观测发布；未显式给端口时默认使用 `127.0.0.1:5199/5200/5201`，由 `WesGatewayHost` 管理生命周期；持久事件日志读取成功后才挂接应用，应用挂接后的 dispatcher 构造和全部端点启动共用失败清理。全部端点清理成功时才解绑应用；任一端点清理失败则保留端点引用、端口和应用，供状态显示与后续 `StopAsync` 重试。`WesConsoleView` 同时嵌入 RCS 主窗口 `WES` 导航页，并由独立 `RobotSim.WesConsole` 窗口和无窗口模式复用；所有入口都通过协议端点执行任务操作、手动机器人快照查询、TCP/UDP 观测和固定 9 项端到端自检。视图程序集不引用 `RobotSim.Core` 或 `RobotSim.WinForms`；按钮事件使用受观察的 `Task` 接线，关闭取消、生命周期检查和忙碌状态 `try/finally` 保持不变。headless 报告临时文件使用独占流写入并 flush-to-disk 后才独家移动或替换发布。HTTP 请求处理任务对断开/停止竞态采用 best-effort 错误写回和关闭，不形成未观察任务故障。任务查询校验站点、优先级、创建/完成时刻、状态阶段绑定、任务失败字段与执行失败字段；机器人快照独立校验数组、唯一编号、位姿/格/速度/时间/序号、已定义调度状态、`currentTaskId` 与等待/阻塞元数据并显示；连接能力和自检详情识别 `robots:waiting`，当前无等待只报告有证据台数而不判失败；日志不自动换行并提供水平/垂直滚动。TCP 事件逐条校验事件类型、严重级别、任务号、仿真时间、payload 和序号。任务与机器人是独立请求，只有机器人查询前后两次任务观测的 RCS 号、状态与绑定均稳定时才交叉核对活动机器人 | **已实现 DevelopmentLoopback 协议联调入口与 RCS 内嵌页面；等待元数据、长日志布局、事件异常边界自检收敛、任务/机器人结构校验、TCP 事件正文校验、人工查询入口、启动失败清理、关闭竞态与报告落盘待专项重验** |
| WES 自检项身份 | 9 个自检名称使用单一常量，并供期望集合及成功/失败/阻断分支复用；单项构造期校验名称、详情、重试元数据、实例号和场景代次，批量终检要求名称唯一且精确匹配 | **已开发未验证** |
| WES 机器人查询主体隔离 | `GET /api/v1/robots` 复用原子观测的主体投影，只保留请求主体可见任务关联；其他主体任务对应的 `currentTaskId` 置空，避免机器人列表绕过任务查询隔离泄露 RCS 任务号 | **已开发未验证** |
| 生产 WinForms 查询投影 | `SortingScenarioWesApplication` 只消费宿主的不可变运行快照；每次捕获使用 CAS 单调 WES 序号，并同步指标与机器人视图；序号耗尽时显式失败；机器人视图携带 `hasValidCell` 与可选等待/阻塞元数据，无效位姿的兼容格不得被解释为真实当前格；旧控制台可忽略新增字段，新控制台显示“位姿无效”和等待/阻塞信息；外部任务故障关联按当前任务集合过滤，避免返回已失效映射；关联采集失败时故障证据导出降级为原证据并提示操作者 | **已开发未验证** |
| WES 执行重试耗尽快照 | `WesRobotView` 新增可选 `executionRetryExhausted`；WinForms/Core 适配器从 `AgvSnapshot` 投影，服务端拒绝 true 与非 `ExecutionFailed` 组合。服务器基础能力声明 `robots:executionRetry`，声明后自检要求每台机器人字段都存在并报告覆盖数；旧服务缺字段按 false，旧客户端忽略新增字段。WES 控制台机器人查询显示“执行重试已耗尽”和连接能力状态。UDP 观测协议本轮不扩展 | **已开发未验证** |
| WES 死锁退让观测 | `WesRobotView` 新增可选 `deadlockRetreatTarget/Step/deadlockVictimReason`，Core 与 WinForms 从机器人快照投影；服务端声明 `robots:deadlock` 并校验非负格、目标/step/原因配对、原因有界可打印及目标存在时状态为 `Recovering`。控制台检查字段覆盖并显示退让目标、下一步和原因；旧服务缺字段兼容，UDP 不扩展 | **已开发未验证** |
| WES 原子快照场景代次 | `WesApplicationSnapshot` 构造时从任务/机器人视图推导整体场景代次；显式 `SceneGeneration` 必须与该值一致，拒绝整体和元素代次不一致的快照 | **已开发未验证** |
| WES 观测 DTO 协议边界 | `WesObservationSnapshotView` 的直接构造与 JSON 反序列化入口校验序号/tick、有限非负采样时间、集合及元素非空、任务/机器人数量上限，并复用应用快照的任务/机器人/绑定/场景代次校验。`OwnerPrincipalId` 不进入 JSON：应用快照必须提供，观测协议快照允许缺省并只按外部任务号检查单主体唯一性。空任务/机器人仍允许保留整体代次；查询主体使用正式 WES 协议边界 | **已开发未验证** |
| WES 指标定义协议边界 | 指标摘要 schema 版本及指标 ID、单位、时间基准、聚合、来源、成熟度、可选分子/分母复用有界协议标识规则；显示名和说明复用有界可打印消息规则，防止自定义应用端口输出控制字符或无限长定义 | **已开发未验证** |
| WES 指标原子值对象 | `WesMetricSampleView` 构造期要求定义非空、值有限、样本数非负；`WesThroughputBucketView` 要求起点非负有限、宽度正有限且终点不溢出、完成数非负；全部字段标记 `JsonRequired`，缺字段不能被默认值静默接受 | **已开发未验证** |
| WES 指标定义枚举名 | `WesMetricDefinitionView` 的 `timeBasis`、`aggregation`、`source`、`maturity` 必须精确匹配 STAT 已定义枚举名称；未知文本或近似别名在定义构造期拒绝，摘要及其主要字段同时要求 JSON 显式存在 | **已开发未验证** |
| WES 控制台指标契约 | 指标自检要求 `rcs-metrics-v1`、固定 26 个稳定 metricId 且无缺失/重复；逐项校验定义标识与文本、四个枚举名称、有限 nullable value 和非负 sampleCount；分时桶校验非负有限起点、正有限宽度、非负完成数、严格递增、不重叠且不晚于采样时间 | **定向 HTTP 集成已通过** |
| WES TCP 请求必填字段 | `WesTcpEventRequest` 的协议版本、schema 和 cursor 必须显式存在，`WesTcpAckRequest.ackCursor` 同样必填；缺失 cursor/ACK 游标不再由值类型零值伪装成合法请求 | **已开发未验证** |
| WES outbox 批次结果 | `WesDispatchBatchResult` 构造期拒绝负 processed/failed、失败原因数量与 failed 不一致、空值或非规范可打印原因，并冻结失败原因集合 | **已开发未验证** |
| WES 认证主体快照 | `WesAuthenticatedPrincipal` 保留原始主体 ID 供准入层返回稳定认证错误，并在构造期把 scope 集合复制为 frozen set；认证结果交给准入后不能由调用方继续修改权限 | **已开发未验证** |
| WES claim/ingress 原子结果 | `WesClaimResult` 构造期绑定状态与 record/entry 存在性；`WesIngressResult` 绑定 admitted、固定成功/错误码、retryable 和 claim 状态。自定义存储返回的矛盾对象在执行派发或 HTTP 映射前即失败 | **已开发未验证** |
| 场景切换失效边界 | `MainForm` 通过网关执行原子宿主切换：应用映射锁内先替换 `_host`，随后立即绑定新宿主并清空外部任务映射、进程内已受理缓存和绑定代次，外部命令不能观察到“新宿主已替换、WES 尚未清零”的窗口。创建/取消命令在 `Submit` 入队前于同一映射锁内再次复核宿主引用与绑定代次，使重置不能插入“检查通过但旧宿主尚未入队”的窗口，重置完成后旧宿主不再接收新的 WES 写命令。已在旧队列中的跨代结果返回可重试 `COMMAND_RESULT_UNKNOWN`，且不得写回外部映射、受理缓存或新场景。网关和应用均拒绝代次耗尽；任一重置失败时，主窗口恢复旧宿主并释放候选宿主。场景事件流展示运行状态、场景代次、UDP 累计和最后错误；持久可靠性存储中的幂等记录不随场景重置删除，跨场景重放语义仍需评审 | **已开发未验证** |
| WES 场景清理故障投影 | 新场景完成原子切换后，旧场景宿主/Fleet 的端口撤销或资源清理失败通过 `WesGatewayHost.ReportSceneCleanupFailure` 写入 `WesGatewayStatus.LastError`；诊断以 `SCENE_CLEANUP_FAILED` 为顶层原因，复用最多 8 个内层异常、去控制字符和 512 字符上限的网关错误摘要。主窗口在事件流直接报告同一诊断一次，周期 WES 诊断跳过该已直接显示值；端点错误签名仍独立变化，不掩盖后续 HTTP/TCP/UDP 错误。该状态只表示旧场景清理遗留故障，不把新场景端点判为不健康 | **已开发未验证** |
| WES 重启代次连续性 | 网关停止后重新启动时，持久事件日志读取成功后才在状态锁内创建应用，并以当前场景代次绑定当前宿主；新适配器不从 0 重开场景号。场景重置继续同时推进网关与应用绑定代次，使状态投影和查询快照使用同一代次语义 | **已开发未验证** |
| WES 重复启动配置一致性 | 重复 `StartAsync` 只有在 HTTP/TCP/UDP 端口配置完全一致且全部端点健康时才幂等返回；配置不同必须显式停止后重新启动，禁止静默复用旧端点并让界面误判新配置已生效 | **已开发未验证** |
| WES 网关端口入口校验 | RCS 网关对每个已提供的 HTTP/TCP/UDP 端口统一要求 1–65535，非法值在创建监听前拒绝；该规则与控制台命令行端口校验一致 | **已开发未验证** |
| WES 启动取消收敛 | `StartAsync` 在取得启动门禁、应用挂接后以及每个端点启动后检查取消令牌；观察到取消后进入统一失败清理，不继续创建后续端点 | **已开发未验证** |
| WES 启动健康投影 | HTTP/TCP/UDP 端点 `StartAsync` 返回后分别要求真实 `IsRunning` / `IsListening` / `IsPublishing`；后台循环立即退出时进入统一失败清理，不把网关标记为启动成功 | **已开发未验证** |
| 持久幂等与 outbox | 文件/内存可注入 store；原子 claim + outbox、结果完成后出队、重启恢复；文件候选以同路径独占锁文件串行化跨进程存储事务，锁等待响应取消并在 5 秒后显式超时；锁持有期内完成状态读取、跨对象验证、临时正文写入、flush-to-disk 与同目录原子发布；保存前再次执行完整状态验证，内存实现同样拒绝保存畸形状态。`IWesOutboxLeaseStore` 持久化消费租约，活跃租约不可重复获取，完成时必须匹配 owner/token 且租约未到期；未来创建条目不会提前出租，完成时刻不得早于创建时间；Dispatcher 租约时长可配置，默认 30 秒，并在租约返回后重新取样，以请求时刻与观察时刻的较大值判断到期，在调用应用端口前拒绝已过期租约批次；非租约消费路径同样拒绝携带 owner/token/expiry 的 pending 条目，避免先调用应用再由普通完成入口失败；派发取消时立即放弃确定尚未发生的当前/后续条目租约，已进入应用调用的当前条目保守等待租约到期，清理失败与取消异常聚合；命令主体/操作/请求号必须与键参数一致，metadata 在入队和加载时复制为只读快照；创建任务 deadline 为 null 表示无期限，只有实际存在的时间才拒绝 default，取消任务要求 null；`requestedAt` 不得晚于准入/claim 时刻，非 null deadline 必须晚于该时刻；文件读写共享 16 MiB 上限；加载时拒绝畸形幂等记录文本、RCS 任务号和 outboxId，并要求 InProgress 记录更新时间等于 pending 创建时间、租约到期晚于创建时间、非空事件窗口内部序号连续且最后序号等于持久高水位；无租约 pending 条目的到期时间为 null 属合法状态；消费前校验 pending 集合、上限、重复 ID、幂等键与命令字段归属，并复用入队命令结构校验生成只读 pending 命令快照，随后才调用应用端口；入站 claim 记录键必须匹配当前请求三元组，非 Conflict 哈希必须匹配请求，Conflict 必须为同键不同哈希；`Retryable=true` 的应用失败不得完成 outbox，四个完成入口均要求可重试结果保持 pending；持久状态和入站声明同时拒绝 `Rejected + Retryable=true` 记录；事件投影启用时完成入口必须返回事件，未启用时不得返回事件；若持久事件已提交但内存 journal 无法按预期追加，Dispatcher 从权威持久 journal 重建投影。快照先复制冻结，窗口内部必须连续且非空窗口最后序号等于高水位；等高水位也会重建，只有本地高水位严格领先时才保留；已持久事件除正序号外必须与本命令结果生成的事件类型、严重级别、任务引用和载荷逐字段一致，直接返回和恢复 journal 两条路径执行同一校验；事件类型、严重级别、任务引用等标识拒绝首尾空白，载荷有上限且序号耗尽显式失败 | **已实现（文件介质候选；新增事务锁/租约到期拒绝/无租约恢复/可选 deadline/命令与租约完成时间线/pending 命令快照/claim 记录归属/暂时失败终态门禁/跨对象时间与高水位一致性/保存前验证与落盘/事件存在性与正文一致性/journal 等高水位重建与本地投影复核/结果/命令/容量/采样点/状态与标识/声明/幂等键归属校验未验证；生产介质与 exactly-once 语义未选型）** |
| outbox 后台派发 | `WesOutboxPump` 只在 HTTP/TCP/UDP 全部启动并健康后开始按 1 秒基线批量消费 pending，避免部分端点启动失败时已经产生业务副作用；暂时失败或异常按指数退避扩展至 30 秒并加入抖动。HTTP 同步派发仍可触发同一 Dispatcher，单消费者门禁负责串行化；Dispatcher 与 pump 的单批数量统一限制为 1–4096。待处理批次同时拒绝重复 `outboxId` 和重复幂等键，防止同一请求在畸形自定义存储中被重复消费。成功批清空最后错误，失败批保留有界可打印诊断并继续下一次尝试；网关停止时先取消并等待 pump，之后才释放 Dispatcher/应用/存储；重复 Start 仅在端点配置一致、全部端点健康且 pump 仍运行时幂等返回。网关构造 HTTP 服务时注入实际 pump 实例并声明 `outbox:background`，服务要求 pump 绑定同一 Dispatcher；`GET /api/v1/system/status` 返回 profile、协议/schema、实例号、pump 支持/运行状态和最后错误，作为 `system:status` 能力。独立控制台连接检查和自检消费该状态，只有 pump 支持、运行且无最后错误才算健康；未运行或运行但持错误时显示警示。附加能力在监听启动前校验数量、文本、彼此重复及基础能力冲突，并复制为只读快照；`outbox:background` 不能通过普通附加能力声明，不做静默去重 | **已开发未验证** |
| 持久事件窗口守恒 | 持久状态与内存 journal 替换都要求事件窗口长度等于 `min(高水位, 容量)`，且窗口内部连续、最后序号等于高水位；网关恢复 journal 时显式复用 store 的 `EventCapacity`，避免默认值漂移导致窗口被错误截断；高水位大于 0 时丢失整个窗口或尾部事件会显式拒绝 | `Adapters/Wes/WesReliabilityStore.cs`、`WesOutboxDispatcher.BoundedWesEventJournal`、`WesGatewayHost.StartAsync` | **已开发未验证；无当前执行判据** |
| WES claim 记录文本边界 | 入站 claim 消费要求记录 Code 为有效协议标识、Message 为有界可打印消息、可选 RcsTaskId 为有效标识；畸形持久记录在 HTTP 状态映射和重放前拒绝 | **已开发未验证** |
| WES New claim 命令完整性 | New claim 在 HTTP 受理响应前复用 `ValidateClaimArguments`，要求 outbox 主体/操作/请求号与键一致，命令字段、时间和 metadata 满足完整持久入队契约 | **已开发未验证** |
| WES New claim 未租用状态 | New claim 的新 outbox 必须无 owner/token/expiry；已租用或部分租约字段的条目在 HTTP 受理响应前拒绝 | **已开发未验证** |
| WES New claim 时间一致性 | New claim 的幂等记录 `UpdatedAt` 必须等于 outbox `CreatedAt`，拒绝同一次新受理返回不同创建时间的自定义存储结果 | **已开发未验证** |
| WES 请求哈希边界 | 持久 claim 入队要求请求哈希非空、最多 1024 字符且不含控制字符，与可靠性文件加载校验一致，避免保存后无法恢复 | **已开发未验证** |
| 稳定外部错误目录 | HTTP 已有稳定错误包络；准入阶段覆盖 AUTH_REQUIRED、FORBIDDEN、版本和输入错误码；响应码、关联号、任务号和消息统一限长并拒绝非法控制字符；应用结果码和 RCS 任务号还要求无首尾空白；命令响应 `accepted` 与 `ACCEPTED` 码双向一致，已受理响应必须有有效请求号、不可重试且有规范 RCS 任务号，非受理响应不得携带任务号 | **部分实现（TCP/gRPC 未统一错误包络；新增响应 DTO/规范结果码校验未验证）** |
| WES 持久枚举缺字段门禁 | `WesOutboxCommand.Operation`、`WesIdempotencyRecord.State` 与 `WesClaimResult.Status` 标记 `JsonRequired`；数值枚举编码保持不变以兼容已有可靠性文件，但缺字段不再默认成 `CreateTask/InProgress/New`。已有合法文件仍可读取，非法缺失字段在反序列化阶段显式失败 | **已开发未验证** |
| WES 持久状态根字段门禁 | `WesPersistentState.Records`、`Outbox`、`Events` 与 `EventSequenceHighWater` 标记 `JsonRequired`；空对象或截断文件不得由默认初始化器伪装成“全新空状态”并静默丢失既有 outbox/幂等记录，正常旧文件仍包含这些字段并继续兼容 | **已开发未验证** |
| WES 端点释放失败重试 | HTTP、TCP 事件、UDP 观测接收和 UDP 发布四个端点的 `DisposeAsync` 均改为 `StopAsync` 成功并完成监听器/客户端与停止令牌释放后才标记 disposed。Stop 或资源关闭失败时异常上抛、端点保持未完成状态，网关保留的引用不会因端点自身抢先标记而变成不可重试空操作 | **已开发未验证** |
| WES HTTP 停止异常收敛 | 停止 token 取消失败或 listener `Stop` 失败时记录异常，`Stop` 失败后 best-effort `Abort` 以解除 accept 阻塞，并继续等待 accept 循环和已登记请求任务；所有异常在任务收尾后聚合上抛，避免在请求任务尚未收敛时提前退出 | **已开发未验证** |
| WES TCP/UDP 停止异常收敛 | TCP 事件服务、UDP 观测接收器和 UDP 发布器均先捕获 token 取消与监听/客户端释放异常，再等待 accept/publish/receive 循环退出，最后统一聚合失败。TCP listener Stop 失败时 best-effort 释放底层 Socket；UDP 接收器只在客户端成功释放后设置标记。两者失败时均保留后续 Stop 重试入口 | **已开发未验证** |
| UDP 接收错误归属 | UDP 观测接收器拥有独立的 `LastReceiveError`、`RecordReceiveError` 和 `IsReceiving`；后台接收循环异常实时写入接收边界，发布器继续使用 `LastPublishError`。接收失败不再跨类调用发布器的私有方法 | **已开发未验证** |
| 持久存储继承契约 | `WesReliabilityStoreBase.IsValidIdempotencyKey` 为派生文件存储提供的统一校验成员，使用 `protected static`；内存与文件存储共享同一幂等键结构规则 | **已开发未验证** |
| UDP 发布错误恢复 | 发布器每轮分别跟踪载荷超限、Socket 发送异常和快照/序列化异常；整轮无失败时清除 `LastPublishError`，累计失败计数保持不变，使主窗口可区分历史失败与当前仍未恢复的失败 | **已开发未验证** |
| WES outbox pump 停止异常收敛 | pump 停止时先捕获 token 取消异常，再等待后台消费循环退出并释放 token；等待调用方取消时保留 pump 状态供重试，其余失败在状态清理后聚合上抛 | **已开发未验证** |
| UDP 发布器客户端释放重试 | UDP 发布器把“停止循环”和“UdpClient 已释放”拆成独立状态；客户端释放失败时停止状态仍保持，但后续 Stop/Dispose 会再次尝试释放客户端。发布循环停止时的非取消异常写入有界最后错误而不是阻止端点收尾 | **已开发未验证** |
| WES 文件恢复错误上下文 | 文件可靠性状态反序列化失败时统一包装为带“WES 可靠性状态文件”语义的 `InvalidDataException`，保留原始 `JsonException`；坏 JSON、字段类型错误和缺少 `JsonRequired` 字段不再只暴露通用序列化异常 | **已开发未验证** |
| WES 可靠性文件版本 | `WesPersistentState.schemaVersion` 新写入固定为 1；无版本旧文件若只有 `records/outbox`，加载时补齐空事件窗口和零高水位后按 v1 严格反序列化，并保留既有幂等记录与 outbox；已声明未知版本仍显式拒绝 | **已实现并通过旧文件迁移定向测试；全历史文件兼容范围待持续抽样** |
| WES 端点清理归属 | 网关启动回滚和停止清理对 HTTP、TCP、UDP 端点分别包装角色标签；单个端点失败继续清理其余端点，聚合异常可直接识别失败协议层，不改变保留引用与重试语义 | **已开发未验证** |
| WES 场景清理恢复 | 网关独立记录最近场景清理错误；延迟宿主清理全部成功后只清除仍等于该场景错误的 `LastError`，若之后已产生端点错误则保留端点错误，不把恢复误报成新故障或覆盖真实故障 | **已开发未验证** |
| WES JSON 字段严格性 | HTTP 任务写入、TCP 事件/ACK、UDP 观测、可靠性文件和独立控制台均设置 `AllowDuplicateProperties=false`，重复属性声明不再由后者静默覆盖前者；服务端与持久状态进一步设置 `UnmappedMemberHandling=Disallow`，schema 1 中未知字段显式失败。独立控制台仍允许服务端加法字段，保持客户端向后兼容 | **已开发未验证** |
| WES HTTP 配额释放 | HTTP 服务 Stop 成功且全部请求任务退出后，释放并清空每个 principal 的新建/取消/读取三个并发配额信号量。停止失败时保留配额供后续重试，不在仍有请求或未收敛端点时销毁计数资源 | **已开发未验证** |
| WES 应用适配器释放 | `SortingScenarioWesApplication` 实现幂等 `IDisposable`；网关只在全部 HTTP/TCP/UDP 端点成功停止后释放其命令互斥量。端点失败时保留应用引用，应用 Dispose 失败则恢复可重试状态并在网关聚合异常中显示 | **已开发未验证** |
| WES 释放后应用入口门禁 | `SortingScenarioWesApplication` 的创建、取消、场景重置、快照和故障关联读取入口均先检查 disposed；应用释放后的直接调用统一抛出 `ObjectDisposedException`，不得继续读取或修改宿主 | **已开发未验证** |
| WES outbox 调度器释放 | `WesOutboxDispatcher` 实现幂等 `IDisposable` 并在入口检查 disposed；网关注入的 dispatcher 由网关在端点/应用收敛链中释放，HTTP 服务自行创建的 dispatcher 由服务在 Stop 成功后释放。释放失败保留可重试状态 | **已开发未验证** |
| WES HTTP 构造失败清理 | `WesLoopbackHttpServer` 在 `HttpListener.Prefixes.Add` 失败时释放自建 dispatcher 并关闭 listener；注入的 dispatcher 不归服务所有。清理失败与原始构造异常聚合，避免构造未返回时丢失资源句柄 | **已开发未验证** |
| WES 可靠性 store 释放 | `WesReliabilityStoreBase` 实现幂等 `IDisposable`，公开事务入口先检查 disposed；网关保存并通过启动回滚/停止链释放其 `FileWesReliabilityStore`。store 只在端点、dispatcher 和应用收敛后释放，失败保留引用供后续重试 | **已开发未验证** |
| WES 控制台取消源释放 | 独立 WES 控制台的 lifetime cancellation 使用 active/canceled/disposed 三态门禁；窗口空闲时取消并立即释放，忙碌时只取消，待单实例操作 finally 返回后再释放，避免异步任务仍读取已销毁 token source | **已开发未验证** |
| WES Core 应用适配器释放 | `SortingWesApplicationAdapter` 实现幂等 `IDisposable`，创建、取消、快照和故障关联读取入口检查 disposed；释放命令互斥量后不得继续访问舰队/调度器，所有权归直接宿主调用方 | **已开发未验证** |
| WES 单值请求头 | `Idempotency-Key`、`X-Protocol-Version`、`X-Schema-Version` 统一经单值读取入口；缺失沿用各自既有错误语义，出现多个同名头则统一 `INVALID_REQUEST`。写请求的幂等键只读取一次并同时用于 requestId 绑定，避免重复头合并歧义 | **已开发未验证** |
| WES 错误码目录契约 | `WesErrorCatalog.IsKnownError` 成为应用结果、自定义 store claim、持久记录回读和 HTTP 映射的共同门禁；目录外错误码显式拒绝，HTTP 不再把未知业务码默认映射成 500 | **已开发未验证** |
| WES 错误响应包络 | `WesErrorResponse` 构造期要求 `errorCode` 属于已知错误目录，并与应用结果、claim、持久记录和 HTTP 映射共用同一门禁；错误正文无法绕过目录校验 | **已开发未验证** |
| WES 错误重试策略 | 错误目录同时规定错误码的可重试语义；应用拒绝结果和 HTTP 错误包络必须与目录一致，只有 `INTERNAL_ERROR` 允许由具体上下文决定。相同稳定错误码不得在不同入口给出不同重试建议 | **已开发未验证** |
| WES 释放后场景重置门禁 | `WesGatewayHost.ResetForNewScene` 在进入状态锁前检查 Dispose 状态；释放开始后新的场景重置显式抛出 `ObjectDisposedException`，不得继续推进网关场景代次或绑定宿主 | **已开发未验证** |
| WES 场景重置并发门禁 | `ResetForNewScene` 与 Start/Stop/Dispose 共用异步门禁，但采用非阻塞获取；网关正在启动或停止时显式拒绝本次场景切换，不再在端点生命周期变更中替换宿主 | **已开发未验证** |
| WES 故障关联读取门禁 | `CaptureExternalTaskReferences` 非阻塞获取网关生命周期门禁；网关启动/停止/释放期间返回空关联，应用已释放时同样安全降级，避免故障证据导出因生命周期竞态失败 | **已开发未验证** |
| WES 释放后启动门禁 | `WesGatewayHost.StartAsync` 在等待门禁前后都检查 Dispose 状态；Dispose 开始后排队中的新启动显式失败，已在 Dispose 前取得门禁的启动由 Dispose 顺序等待并停止，避免释放后重新创建端点 | **已开发未验证** |
| WES 事件读取状态门禁 | 非持久化的 `WesEventReadStatus` 合法值从 1 开始，显式 `default` 不再被当作 `Success`；`WesEventReadResult` 构造期仍要求已定义状态。TCP 对外状态继续使用显式字符串映射，历史持久文件不受影响 | **已开发未验证** |
| 协议消息文本 | `WesProtocolText.RequireMessage` 统一要求非空、最多 4096 字符且不含控制字符；HTTP/TCP DTO 的错误与状态消息、任务失败详情及可靠事件 payload 使用同一规则 | **已开发未验证** |
| 稳定 HTTP 错误包络 | 错误/受理/指标响应做构造期校验；快照校验唯一 ID/引用/时间/数值；指标定义校验必需元数据，摘要校验样本唯一性和分时桶顺序 | **已实现（HTTP 回环）；新增防御校验为后续开发未验证** |
| 入站/出站背压 | 持久 outbox 有容量上限并快速返回 `QUEUE_CAPACITY_EXCEEDED`；HTTP 查询不建立长队列；有界事件日志显式 cursor expired；TCP 未确认窗口阻止继续推送，超前 ACK 终止连接 | **部分实现（共享网络压力未测）** |
| outbox 失败诊断与暂时失败 | 单条异常按条目隔离，诊断文本包含 outbox ID/异常类型并限制 4096 字符、扁平化控制字符。应用结果消息在进入 outbox/事件前必须满足同一有界可打印文本规则。应用返回 `retryable=true` 时只记录本批失败，不写最终拒绝、不移除 outbox；租约存储通过 `AbandonLeasedAsync` 清除匹配 owner/token/expiry，使下一次派发可立即重试，放弃失败时以租约到期兜底 | **已开发未验证** |
| 事件游标/重放 | `BoundedWesEventJournal` 序号单调、容量有界并直接暴露最新序号；负数和超前游标显式过期；TCP 支持首次补发、`Follow=true` 推送和显式 `ackCursor` 窗口 | **已实现回环 TCP 拉取、长连接和 ACK 背压；新增游标边界未验证** |
| UDP 只读约束 | 生产发布器只向本机目标端口发送观测且不读取/定义控制命令；测试接收端只保存较新 `robotObservation`，拒绝控制消息和乱序旧包。负向测试把伪造 `createTask` 回灌到发布器来源端口，进程 smoke 进一步回灌 `createTask`/`cancelTask`：应用零命令、新任务 404、既有任务不变且观测持续 | **已实现 RCS→WES 回环发布与只读约束；新增乱序/数值校验未验证；共享网络压力未测** |
| 实际分拣应用适配 | `SortingWesApplicationAdapter` 和 WinForms `SortingScenarioWesApplication` 经命令/宿主边界接入；两个适配器先使用统一协议文本边界校验创建/取消命令形状，主体、请求号、外部任务号、站点与 metadata key 均拒绝首尾空白，取消区分不存在/终态/不可取消，并把同一舰队快照用于任务取消和机器人驻车；两个适配器的同一外部任务号重放都核对现存任务的上料站、卸货站和优先级，变化返回 `DUPLICATE_REQUEST_CONFLICT`，缺失任务清理双向映射后按新请求创建；共用 `WesAcceptedRequestCache` 原子保存结果、规范化命令身份和 LRU 节点，入口复用统一结果校验并只接受成功受理结果；只有身份匹配重放才刷新使用位置，身份冲突不改变 LRU 次序且不返回旧结果，满容量淘汰最久未命中请求；两个适配器的快照与故障关联导出共用双向映射校验入口，并校验正反集合大小、反向值与 RCS 任务唯一性；WinForms 适配器按不可变运行快照投影并生成独立 WES 序号，场景宿主替换时清空映射和整个已受理缓存并阻止跨代命令写回；进程 smoke 11/11 验证 HTTP、TCP 事件和外部 UDP 监听收包 | **已实现（DevelopmentLoopback；成功结果门禁、取消语义、双向映射、LRU 隔离、场景切换与投影过滤未验证）** |
| gRPC 依赖阻塞 | BCL 无法低成本提供完整 gRPC 服务；仓库无 gRPC 包。目标 DTO/权限/版本契约可复用，但未新增依赖或伪造服务 | **阻塞：需人工批准第三方依赖** |

当前已具备本机 HTTP 端到端链路，但不能据此推断共享网络、TLS 身份或生产持久化已完成。

历史与当前验证：2026-12-03 曾按 ADR-0014 完成进程边界拆分，控制台 headless 与窗口级自检当时均为 9/9。2026-12-08 按 ADR-0021 将同一协议客户端视图嵌入 RCS 主窗口；独立控制台 9/9、内嵌页面连接/创建/查询/取消/9 项自检均实测通过。上述结果仍只覆盖 DevelopmentLoopback，不代表生产 WES 或共享网络安全已完成。

网关启动失败或停止时必须对 HTTP、TCP、UDP 全部端点逐个 best-effort 清理；单个端点释放失败不得阻止其余端点收尾，最终以聚合异常保留原始失败和全部清理失败。网关 `DisposeAsync` 必须幂等；只有全部端点停止成功后才释放内部信号量并进入终态。停止失败时保留端点引用、状态门禁和信号量，恢复一次性 Dispose 标志，使后续 `StopAsync`/`DisposeAsync` 能继续收敛失败项，而不是在资源尚未释放时销毁重试入口。

WES outbox 调度器必须是单消费者：并发请求只能有一个调用读取和处理 pending 批次，避免同一持久命令被并发应用。批内单条失败仍逐条隔离并汇总，门禁在取消和异常路径都必须释放。

HTTP 成功与错误 JSON 响应必须把请求取消令牌传入流式写出；Stop、客户端断开或请求取消不得无限等待慢客户端。正文写出一旦取消或异常，当前响应连接必须显式中止，不能让客户端把截断正文误认为带完整 `Content-Length` 的成功响应。

2026-12-03 后续静态开发（未验证）：WES 主体、应用结果、pending 批次、outbox 命令一致性、metadata 只读快照、文件写入上限和事件边界已加固。不代表生产认证、持久介质或共享网络能力完成，ADR-0010 仍为 Proposed。

场景重建会清空应用适配器内的映射和已受理缓存，但不会删除持久可靠性存储中的幂等记录。相同 `(principalId, operation, requestId)` 跨场景重放是返回旧场景原结果、按场景隔离、场景不一致拒绝还是重置清理，已由 ADR-0016（Proposed）承载；EXP-0026 尚未执行，当前不得把任一语义写成最终结论。

禁用验证前历史（2026-12-02/03）：WES 专项曾覆盖准入负向、幂等重放/冲突、outbox 重启恢复、容量拒绝、HTTP/TCP/UDP 回环与进程 smoke，并修复 stop/accept disposed 竞态；目标单测当时连续 30/30。该记录不代表当前工作区；gRPC、生产 UDP 压力和共享网络认证仍未执行。

## 15. 实施前决策与目标落位

实施前必须解决的问题：

- ADR-0010 中认证 profile 的最终选择与部署方式。
- 持久幂等/outbox 使用何种存储介质及事务能力。
- 可靠事件历史保留窗口和断线恢复 SLA。
- 外部优先级范围与 TASK 调度语义。
- 多仓库/多场地是否需要 principal 级隔离。

目标代码落位建议：

```text
src/RobotSim.Adapters/
├─ Http/
├─ Tcp/
├─ Udp/
├─ Grpc/
├─ Contracts/
├─ Security/
├─ Idempotency/
├─ Outbox/
└─ Backpressure/
```

该工程当前不存在，目录只是目标结构。任何实现完成前都不得把 WES 标记为“已接入”。

控制台读取 `system:status` 后，除服务实例一致性外还要求 profile 相同、协议版本落在能力响应范围内、
schema 属于能力支持集合，并且能力响应中的 `outbox:background` 与状态响应的 pump 支持标志一致。
任一矛盾均使连接检查或自检失败，不按旧服务兼容路径降级。该门禁已开发未验证。

### 15.1 gRPC 文档契约（未编译）

[`contracts/rcs-wes-v1.proto`](contracts/rcs-wes-v1.proto) 记录了与现有 HTTP/领域模型对应的 gRPC 目标形状。
该文件**不参与构建**，仓库未新增 gRPC 包。实现前需人工批准第三方依赖，并复用同一认证、版本、错误、
幂等和只读快照边界；不得在 proto 服务中复制调度或交通业务逻辑。
