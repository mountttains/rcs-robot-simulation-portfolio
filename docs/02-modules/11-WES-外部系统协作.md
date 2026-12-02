# MOD-11 · WES · 外部任务与状态协作

| 项 | 内容 |
|---|---|
| 文档编号 | MOD-11 |
| 上级设计 | ARCH-01 §4.10、§5.8、§6.4 |
| 所属子系统 | ADPT |
| 成熟度 | **DevelopmentLoopback HTTP、TCP 拉取/长连接推送/ACK、RCS→WES UDP 观测发布、准入、文件幂等/outbox、错误与容量边界已实现；共享网络安全、gRPC 与生产持久介质未完成** |
| 主要协议 | HTTP、TCP、UDP、gRPC |
| 相关 ADR | ADR-0007（Provisional）、ADR-0009（Accepted）、ADR-0010（**Proposed**） |

WES 是外部任务来源和状态消费者，不是 RCS 内部控制模块。当前仓库已实现本机 HTTP 回环链路、任务 DTO、认证上下文/scope、版本/字段/站点准入、文件幂等与 outbox、稳定错误、容量拒绝和只读查询；状态观测方向固定为 RCS→WES。

2026-12-02 已接入 `DevelopmentLoopback` HTTP：进程启动参数 `--wes-loopback 5199`，只绑定 `127.0.0.1`。匿名身份由服务器侧生成并带全部开发 scope，能力响应明确标注 profile；该模式不得用于共享网络或生产。

同时新增第五个主导航页 `WES`：页面可配置 HTTP/TCP/UDP 端口并通过按钮启动/停止回环，显示运行状态与 UDP 发包数；可通过外部任务编号、上料站、格口和优先级手工创建/查询/取消任务，并执行真实 HTTP 任务链、TCP 事件与临时 UDP 观测的端到端自检。该页面是开发联调工具，不是生产 WES 管理后台。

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
| `priority` | int | 预定义范围；不代表线程优先级 |
| `deadline` | timestamp? | 可选；过期请求拒绝 |
| `requestedAt` | timestamp | 必填；只作审计，不用作排序唯一依据 |
| `metadata` | map<string,string> | 数量、键长和值长均有限制；不参与核心决策 |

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

外部 DTO 不得引用内部可变对象；集合、字符串、metadata 和 payload 均须有上限。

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
| 已存在，仍在处理 | `409 REQUEST_IN_PROGRESS`，带短 `Retry-After` |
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
| `GET` | `/api/v1/metrics/summary` | `tasks:read` 或独立 scope | 查询只读指标摘要 |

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
| `MESSAGE_TOO_LARGE` | 413 | 否 | 消息或集合超限 |
| `UNSUPPORTED_MEDIA_TYPE` | 415 | 否 | Content-Type 不支持 |
| `DUPLICATE_REQUEST_CONFLICT` | 409 | 否 | 同幂等键不同载荷 |
| `REQUEST_IN_PROGRESS` | 409 | 是 | 相同请求正在处理 |
| `STATION_NOT_FOUND` | 422 | 否 | 站点不存在或类型不符 |
| `TASK_NOT_FOUND` | 404 | 否 | 外部任务映射不存在 |
| `TASK_ALREADY_TERMINAL` | 409 | 否 | 任务已终态 |
| `TASK_NOT_CANCELLABLE` | 409 | 否 | 当前业务规则不允许取消 |
| `RCS_NOT_READY` | 503 | 是 | 系统未运行、启动中或故障 |
| `QUEUE_CAPACITY_EXCEEDED` | 429/503 | 是 | 入站容量已满 |
| `RATE_LIMITED` | 429 | 是 | 超过调用配额 |
| `IDEMPOTENCY_STORE_UNAVAILABLE` | 503 | 是 | 无法保证写入幂等 |
| `EVENT_CURSOR_EXPIRED` | 409 | 是 | 事件游标超出保留窗口 |
| `INTERNAL_ERROR` | 500 | 视情况 | 未分类内部错误 |
| `COMMAND_RESULT_UNKNOWN` | 503 | 是 | 结果不确定，必须先按幂等键查询 |

所有 `409` 不表示网络可盲重试；尤其幂等冲突必须先核对原请求。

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
- 重试使用指数退避加抖动，不能无上限轮询。

### 9.2 出站路径

| 通道 | 队列策略 | 满载语义 |
|---|---|---|
| HTTP | 无长队列 | 返回当前快照 |
| UDP | 单槽最新快照 | 覆盖旧快照，计丢弃 |
| gRPC Watch | 每订阅独立有界队列 | 断开订阅并记录 `CLIENT_BACKPRESSURE` |
| TCP 事件 | 每连接有界队列 + 持久事件游标 | 断开连接，由客户端按游标恢复 |

可靠事件不得静默丢弃。事件源保存有界历史；客户端重连时提交最后确认序号：

- 游标仍在保留窗口内：按序重放。
- 游标已过期：返回 `EVENT_CURSOR_EXPIRED`，客户端必须重新获取完整快照再继续。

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
| 单 principal in-flight | 32 | 防止单一调用者占满 |
| HTTP 请求体上限 | 256 KiB | 不含大文件接口 |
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

## 14. 当前实现与差距

| 能力 | 当前代码 | 状态 |
|---|---|---|
| HTTP 服务端/客户端 | `WesLoopbackHttpServer` 提供本机回环任务、机器人、指标和能力接口；尚无共享网络客户端/服务端 profile | **已实现 DevelopmentLoopback；生产未实现** |
| 协议无关任务 DTO | `WesExternalTaskRequest` / `AdmittedWesCreateTaskCommand` | **已实现（纯契约）** |
| TCP 帧协议 | `WesLoopbackTcpEventServer` 支持 cursor 补发、`Follow=true` 推送和显式 `ackCursor` 窗口 | **已实现 DevelopmentLoopback；共享网络未实现** |
| UDP 状态广播 | `WesLoopbackUdpObservationPublisher` 按 RCS→WES 方向逐车发布 `robotObservation`；只读快照、无应用端口引用 | **已实现 DevelopmentLoopback 发布；生产组播/签名未实现** |
| gRPC Proto 与服务 | 无 | **未实现** |
| 认证上下文与 scope 校验 | principal 独立参数；`tasks:write` 必需 | **部分实现（纯准入，无传输认证）** |
| 协议/schema 版本前置拒绝 | protocol 1.0 / schema 1；不兼容返回稳定错误码 | **部分实现（无协商/握手服务）** |
| 外部 DTO | 协议无关不可变任务 DTO 已存在 | **部分实现（无协议绑定）** |
| 回环服务启动与 UI | WinForms 可通过启动参数或第五个 `WES` 导航页独立/组合启动 HTTP、TCP 事件和 UDP 观测发布；页面提供端口配置、状态、启停、手工任务操作、TCP 事件读取和 12 项正向/负向交互自检 | **已实现 DevelopmentLoopback 页面化联调入口** |
| 持久幂等与 outbox | 文件/内存可注入 store；原子 claim + outbox、结果完成后出队、重启恢复 | **已实现（文件介质可用；生产介质未选型）** |
| 稳定外部错误目录 | HTTP 已有稳定错误包络；准入阶段覆盖 AUTH_REQUIRED、FORBIDDEN、版本和输入错误码 | **部分实现（TCP/gRPC 未统一错误包络）** |
| 稳定 HTTP 错误包络 | `errorCode/message/retryable/requestId/correlationId/retryAfterMs`，未知异常不返回堆栈 | **已实现（HTTP 回环）** |
| 入站/出站背压 | 持久 outbox 有容量上限并快速返回 `QUEUE_CAPACITY_EXCEEDED`；HTTP 查询不建立长队列；有界事件日志显式 cursor expired；TCP 未确认窗口阻止继续推送 | **部分实现（共享网络压力未测）** |
| 事件游标/重放 | `BoundedWesEventJournal` 序号单调、容量有界；TCP 支持首次补发、`Follow=true` 推送和显式 `ackCursor` 窗口 | **已实现回环 TCP 拉取、长连接和 ACK 背压** |
| UDP 只读约束 | 生产发布器只向本机目标端口发送观测且不读取/定义控制命令；测试接收端只保存最新 `robotObservation` 并拒绝控制消息。负向测试把伪造 `createTask` 回灌到发布器来源端口，进程 smoke 进一步回灌 `createTask`/`cancelTask`：应用零命令、新任务 404、既有任务不变且观测持续 | **已实现 RCS→WES 回环发布与只读约束；共享网络丢包/乱序/重复压力未测** |
| 实际分拣应用适配 | `SortingWesApplicationAdapter` 和 WinForms `SortingScenarioWesApplication` 经命令/宿主边界接入；进程 smoke 11/11 验证 HTTP、TCP 事件和外部 UDP 监听收包 | **已实现（DevelopmentLoopback）** |
| gRPC 依赖阻塞 | BCL 无法低成本提供完整 gRPC 服务；仓库无 gRPC 包。目标 DTO/权限/版本契约可复用，但未新增依赖或伪造服务 | **阻塞：需人工批准第三方依赖** |

当前已具备本机 HTTP 端到端链路，但不能据此推断共享网络、TLS 身份或生产持久化已完成。

2026-12-02 已执行的 WES 专项覆盖准入负向、幂等重放/冲突、文件 outbox 重启恢复、容量拒绝、HTTP 创建/取消/查询、客户端断开、慢请求不阻塞 tick、版本缺失、UDP 控制消息拒绝、发布器回灌控制无副作用和 HTTP/TCP/UDP 组合进程 smoke。TCP 长连接/ACK 有 Core 测试；gRPC、生产 UDP 压力与共享网络认证仍未执行。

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

### 15.1 gRPC 文档契约（未编译）

[`contracts/rcs-wes-v1.proto`](contracts/rcs-wes-v1.proto) 记录了与现有 HTTP/领域模型对应的 gRPC 目标形状。
该文件**不参与构建**，仓库未新增 gRPC 包。实现前需人工批准第三方依赖，并复用同一认证、版本、错误、
幂等和只读快照边界；不得在 proto 服务中复制调度或交通业务逻辑。
