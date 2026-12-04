# EXP-0010 · SIM 故障注入与监督开销

| 项 | 内容 |
|---|---|
| 实验编号 | EXP-0010 |
| 实验标题 | SIM 故障注入与不变量监督开销 |
| 状态 | 已完成（有限场景） |
| 实验日期 | 2026-12-02 |
| 执行人 | Codex（自动测试探针） |
| 关联 ADR | ADR-0006（Provisional） |
| 是否足以支持 ADR 决策 | **否** |

## 1. 假设与范围

**实验假设**：系统级同格冲突应使 `SimulationHost` 停止推进并保留证据；后台异常应进入 `Faulted`；
非法运行命令应被拒绝但不升级故障；UI/观察线程阻塞不应停止宿主 tick；单台机器人局部失败不应升级为全局故障。

范围：

- Core `SimulationHost` 与 `SimulationRunControl`。
- 2、5、20 台机器人的只读不变量检查耗时。
- 测试代码中通过反射折叠/移动 `RobotTrack.TrackedPose`，人为构造同格冲突与当前格预约脱节。
- `verify-ui-blocked-host.ps1` 在真实 WinForms 消息泵阻塞 1100 ms 期间验证宿主继续推进。
- 不对应生产协议、真实设备或长时间稳定性。

## 2. 实验目的

| 问题 | 待回答问题 | ADR-0006 驱动因素 |
|---|---|---|
| E-1 | 同格冲突是否进入 `Faulted`、停止 tick 并保留故障快照？ | 不变量可监督、失败分层 |
| E-2 | 后台命令异常是否显式暴露并停止宿主？ | 故障可观测 |
| E-3 | 非法运行命令是否只拒绝、不改变状态或升级故障？ | 状态可判定性 |
| E-4 | 观察线程阻塞 500 ms 时宿主是否继续推进？ | 与刷新解耦 |
| E-5 | 单台 `DeadlockRecoveryFailed` 是否不升级为全局 `Faulted`？ | 失败分层 |
| E-6 | 2/5/20 台机器人下监督器单次检查耗时和分配是多少？ | 不变量监督成本 |
| E-7 | 运行迁移事件是否有界、有序并记录故障原因？ | 故障可审计 |
| E-8 | 实际所在格未由自己持有时是否立即进入 `Faulted`？ | 预约所有权可监督 |

## 3. 版本与环境

| 项 | 值 |
|---|---|
| 代码版本 | 当前工作区；未创建提交，不能给出提交哈希 |
| 被测类型 | `SimulationHost`、`SimulationRunControl`、`InvariantSupervisor` |
| 构建配置 | 正确性：Debug；性能：Release |
| 操作系统 | Windows 11 家庭版 10.0.26300 |
| CPU | Intel(R) Core(TM) Ultra 5 225H |
| 内存 | 约 32 GiB |
| .NET SDK | 11.0.100 |
| 计时 | `Stopwatch`，只统计 `InvariantSupervisor.Check` 循环 |
| 预热 | 每个车数 200 次 |
| 重复次数 | 每个车数 7 轮 × 2000 次检查 |

## 4. 注入方法

| 场景 | 注入方式 |
|---|---|
| 同格冲突 | 测试代码通过反射把 R02 的 `RobotTrack.TrackedPose` 设为 R01 的位姿 |
| 当前格预约脱节 | 测试代码通过反射把 R01 的推算位姿移动到未预约的相邻格 |
| 后台异常 | 在宿主命令中抛出 `InvalidOperationException` |
| 非法运行命令 | Running 状态下调用 `TryResume` 与 `TryStep` |
| 观察线程阻塞 | 宿主运行期间在测试线程执行 `Thread.Sleep(500)` |
| 局部机器人失败 | 固定非环阻塞场景推进到 R02 进入 `DeadlockRecoveryFailed` 后再启动宿主 |

同格冲突注入只存在于测试项目；`src/` 未新增绕过交通预约的生产入口。

## 5. 评价指标

| 指标 | 定义 | 单位 |
|---|---|---|
| 故障收敛状态 | 注入后最终运行状态 | 状态枚举 |
| 故障证据 | `Fault`、`InvariantViolation` 和最后快照 | 是否存在/内容 |
| tick 冻结 | `Faulted` 后等待 120 ms 的 `TotalSteps` 差值 | tick |
| 阻塞期间推进 | 观察线程阻塞 500 ms 内新增 tick | tick |
| 监督耗时 | 单次 `Check(snapshot)` 平均真实耗时 | µs/次 |
| 监督分配 | 7 轮检查的当前线程累计分配 | byte |
| 事件完整性 | 成功迁移是否按序记录，拒绝是否不记录 | 条数/序号 |

性能数据只用于当前机器上的量级判断，不是生产 SLA。

## 6. 结果

### 6.1 故障收敛

| 场景 | 最终状态 | 证据 | 观察结果 |
|---|---|---|---|
| 同格冲突 | `Faulted` | `INV-S8`，R01/R02，冲突快照保留 | Faulted 后 120 ms 内新增 0 tick |
| 当前格预约脱节 | `Faulted` | `INV-SIM-CURRENT-CELL-RESERVED`，R01 | 故障证据保留，停止继续推进 |
| 后台异常 | `Faulted` | `Fault.Message=注入故障` | 后台循环退出 |
| 非法运行命令 | `Running` | 拒绝原因可读 | 拒绝后仍继续新增 tick |
| 观察线程阻塞 500 ms | `Running` | `Fault=null`、`InvariantViolation=null` | 新增 tick ≥ 3 |
| 真实 UI 消息泵阻塞 1100 ms | `Running` | 窗口状态可读 | 宿主继续推进，进程存活；窗口脚本 3/3 |
| 局部机器人失败 | `Running` | R02 保持 `DeadlockRecoveryFailed` | 宿主继续推进，未升级全局故障 |

### 6.2 人工复位

同格冲突进入 `Faulted` 后：

- 开始、继续、单步均被拒绝。
- `TryResetFromFault` 后才进入 `Stopped`。
- 复位仍要求重建场景；重建前不能开始新运行。

### 6.3 监督开销（Release）

| 机器人数量 | 平均耗时 µs/检查 | P50 µs/检查 | P95 µs/检查 | 7 轮累计分配 bytes | 平均分配 bytes/检查 |
|---:|---:|---:|---:|---:|---:|
| 2 | 2.830 | 2.135 | 7.935 | 34,272,280 | 2,448.0 |
| 5 | 2.638 | 2.660 | 2.829 | 58,688,280 | 4,192.0 |
| 20 | 8.308 | 8.361 | 8.793 | 193,872,280 | 13,848.0 |

### 6.4 运行事件

- 成功迁移记录单调序号、源状态、目标状态和可选原因。
- `Faulted` 事件保留故障原因。
- 被拒绝迁移不新增事件。
- 事件日志容量为 128，超过后淘汰最旧事件。

## 7. 反向实验

| 判据 | 反向修改 | 预期 | 实际 |
|---|---|---|---|
| 同格冲突必须使宿主 Faulted | 临时令 `InvariantSupervisor.Check` 返回空 | 判据 FAIL | FAIL，2 秒内未进入 Faulted |
| 本地失败不得升级 | 临时把 `DeadlockRecoveryFailed` 判为系统不变量违反 | 本地失败测试 FAIL | FAIL；恢复监督器后通过 |
| UI/观察阻塞不影响 tick | 使推进回到阻塞线程 | 阻塞期间无 tick | **未构造**（当前结构不允许测试直接切换） |
| 事件缺失必须可发现 | 删除事件追加 | 事件序列判据 FAIL | 由新增正向事件测试覆盖，本轮未单独删除验证 |

## 8. 异常与限制

| 编号 | 现象/限制 | 影响 |
|---|---|---|
| F-1 | Core 观察线程阻塞与真实 WinForms 阻塞是两类证据 | 二者均通过；窗口级证据只覆盖 1100 ms，不代表所有卡顿形态 |
| F-2 | 已补局部失败升级反向实验 | 临时错误升级后判据 FAIL，保护缺失可被发现 |
| F-3 | 新增预约所有权检查后单次分配约 2.4/4.2/13.8 KB（2/5/20 车） | 20 车 P50/P95 约 8.36/8.79 µs/检查；长期频率和 GC 影响未测 |
| F-4 | 性能只在本机 Release 多轮测量 | 已有 7 轮 P50/P95，但无后台负载、不同硬件和 GC 压力对照 |
| F-5 | 无生产协议/真实设备故障 | 不得解释为真机失效安全验证 |

## 9. 结论

| 编号 | 结论 | 档位 | 支撑数据 |
|---|---|---|---|
| R-1 | 在本机 Core 场景中，同格冲突进入 `Faulted`、停止 tick 并保留证据 | 已证实（有限场景） | 冲突注入 + `INV-S8` + 120 ms 冻结 |
| R-2 | 后台异常与非法运行命令在状态层级上被正确区分 | 已证实（有限场景） | 异常 Faulted；非法命令保持 Running |
| R-3 | 单台阻塞失败未升级为全局 Faulted | 已证实（有限场景，含反向实验） | R02 局部失败宿主继续；错误升级时判据 FAIL |
| R-4 | 观察线程阻塞 500 ms 不阻止宿主 tick | 已证实（测试线程层面） | 新增 tick ≥ 3 |
| R-5 | 2/5/20 车监督耗时 P50 约 2.14/2.66/8.36 µs，P95 约 7.94/2.83/8.79 µs | 倾向（本机多轮性能样本） | Release 7 轮 × 2000 次/车数 |
| R-6 | 当前格未自持时宿主以显式 code 进入 `Faulted` | 已证实（有限场景） | 推算位姿移动到未预约格 + `INV-SIM-CURRENT-CELL-RESERVED` |

## 10. 是否足以支持 ADR

**不足以支持 ADR-0006 状态升级。**

缺少：

- 事件日志删除/越界保护的反向实验。
- 后台负载、跨硬件、长期 GC 和超大规模压力。
- 与停稳点语义的联合评审。

ADR-0006 继续保持 **Provisional**。

## 11. 复现

```powershell
dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --filter FullyQualifiedName~SimulationFaultExperimentsTests
dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj --no-restore --filter FullyQualifiedName~SimulationRunControlTests
dotnet test tests/RobotSim.Core.Tests/RobotSim.Core.Tests.csproj -c Release --no-restore --filter FullyQualifiedName~InvariantSupervisor_MeasureCostAt2_5_20Robots --logger "console;verbosity=detailed"
```
