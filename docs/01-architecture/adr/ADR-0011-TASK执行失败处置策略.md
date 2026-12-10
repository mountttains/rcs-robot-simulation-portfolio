# ADR-0011 · TASK 执行失败处置策略

| 项 | 内容 |
|---|---|
| ADR 编号 | ADR-0011 |
| 标题 | TASK 执行失败处置策略 |
| 状态 | **Provisional（暂定）** |
| 日期 | 2026-12-02 |
| 影响模块 | TASK、EXEC、TRAF、SIM、VIEW、STAT、ADPT/WES |
| 关联决策 | ADR-0004（Provisional）、ADR-0005（Provisional）、ADR-0006（Provisional）、ADR-0007（Provisional） |
| 关联问题 | Q5：执行失败后的重派、隔离或人工处理 |

## 1. 背景

机器人进入 `ExecutionFailed` 后，任务原先继续绑定该失败机器人，直到无进展超时。
此前“首次 EXEC `Failed` 立即终止任务”的候选造成 20 车场景失败态由要求 `≤ 2`
恶化到 12，并使接力吞吐从 14 降到 13，已经回退。

当前需要可注入的 TASK 处置策略，使“保持等待”“失败”“取货前改派”等候选可比较，
同时不把任何未经验证的策略设为默认。

## 2. 决策驱动因素

- 失败后的任务不能静默挂起到超时，也不能因单台机器人故障误伤整个场景。
- 取货前后具有不同业务含义：未取货时货物仍在站点，可安全改派；已取货时货物位于原机器人上。
- 任务状态机必须显式表达“等待改派”，不得通过回迁到 `Created` 掩盖状态历史。
- 默认行为必须保持历史等价，直到多场景、多种子、Release 实验支持新策略。

## 3. 候选方案

| 编号 | 策略 | 行为 | 当前结论 |
|---|---|---|---|
| C1 | 保持等待 | 维持原绑定，由无进展超时决定终态 | **当前默认**；保持历史行为 |
| C2 | 立即失败 | 首次执行失败立即使任务失败 | **已有反例**：20 车失败态与接力吞吐稳定回退 |
| C3 | 取货前改派 | 仅在 `ToPickup` 时释放失败机器人，任务进入 `AwaitingReassignment`；取货后保持等待 | **候选**；双机故障场景完成 1 单，默认策略超时失败 |

## 4. 当前决策

> **2026-12-09 应用范围**：排序仿真应用当前选择 C3 `ReassignBeforePickupExecutionFailurePolicy`，
> 作为应用暂定默认；通用 `SortingDispatcher` 工厂默认仍为 C1，历史实验与回放保持兼容。
> 取货后任务不会自动转给另一台空车，因为货物仍在原机器人上；排序应用同时启用失败后
> 自动恢复新周期，机器人冷却后从当前目标重新规划。

- 默认继续采用 C1 `PreserveTaskExecutionFailurePolicy`。
- 提供 C3 `ReassignBeforePickupExecutionFailurePolicy` 作为显式注入候选。
- 新增 `TaskState.AwaitingReassignment`，只允许：
  - `ToPickup → AwaitingReassignment`
  - `AwaitingReassignment → Assigned`
  - 以及任意非终态到 `Failed/Cancelled` 的既有异常迁移。
- 改派不会复制或假定已取货物的位置，因此 `Picking` 及之后状态不由 C3 自动改派。
- 无空闲替代车时，`AwaitingReassignment` 复用仿真时间无进展阈值，以 `TASK_REASSIGNMENT_TIMEOUT` 收敛。
- 执行失败策略选择取货前改派时，TASK 先确认 `ToPickup → AwaitingReassignment` 状态迁移允许，再通过 `ITaskExecutionGoalReleasePort` 清除旧机器人的执行目标；旧机器人必须已停稳且处于 `ExecutionFailed` 或 `DeadlockRecoveryFailed`，保留失败状态和最近失败结果，不被伪装成 Idle。只有目标释放成功后才迁移 `AwaitingReassignment` 并释放绑定。端口不支持释放、状态不符或机器人未停稳时任务显式失败，不得保留“任务已改派、旧车仍驶向旧站点”的状态。该修正为已开发未验证。
- 目标释放结果与普通 handoff 共用稳定码、详情、受理状态和规划修订号验收；结果在校验通过前不得写入“失败已处理”游标或失败事件。端口返回畸形结果属于执行端口契约违例，任务不得静默消费该失败结果。该边界为已开发未验证。
- 批量路径端口在收集本拍目标期间拒绝执行目标释放，因为 Fleet 目标变化无法随 TASK 批次快照回滚；拒绝使用稳定 `BATCH_GOAL_RELEASE_UNSUPPORTED`，批次外仍允许正常释放。该边界为已开发未验证。
- 取货前改派的目标释放被拒绝时，TASK 先尝试 Park handoff 到安全驻车目标；Park 成功后才把任务显式失败，Park 也失败则本拍不消费执行失败、保留原绑定并下一拍重试。这样不得用“任务失败”掩盖旧机器人目标仍存在的状态。该边界为已开发未验证。
- 执行失败处置所需的两条 TASK 事件预算必须在目标释放、Park handoff 或其他执行副作用之前检查；序号耗尽时不得先改变机器人目标或消费执行失败。该边界为已开发未验证。
- 任务每次建立新的机器人执行绑定时，重置“已处理执行失败”和“已消费到达结果”的机器人/序号高水位，但保留最近失败码和详情作为历史事实。机器人撤除后以同一编号重新加入、新 EXEC 序号从低位开始时，真实新结果不会被旧任务游标抑制。该修正为已开发未验证，不改变 C1 默认。
- TASK 批次回滚快照要求两类执行结果游标成对：机器人编号为 null 时序号必须为 0，机器人编号存在时序号必须为正；孤立高水位不得通过恢复入口写回。该边界为已开发未验证。
- 已知失败/超时路径在完成预检和必要 Park handoff 后使用 required 终止语义：若状态机意外拒绝 Failed/Cancelled/Completed，TASK 不再静默返回，而是抛出异常并由 SIM Host 转入 Faulted、保留现场证据。该收敛边界为已开发未验证，不改变 ADR-0011 的 Proposed 状态与默认策略。

## 5. 实验证据

### 5.1 双机定向判据

- 30×30 空地图；R01 恒拒绝设备命令，R02 正常。
- 单任务 P1(5,5) → D1(5,15)；无进展超时 3 秒，最多 5000 tick。

| 策略 | 结果 |
|---|---|
| C1 保持等待 | `Failed`，`TASK_NO_PROGRESS_TIMEOUT`，改派 0 次 |
| C3 取货前改派 | `Completed`，改派 1 次，最终机器人 R02 |
| C3 无替代车 | `Failed`，`TASK_REASSIGNMENT_TIMEOUT`，不无限等待 |

### 5.2 四场地扩展（EXP-0012）

- sorting-center、gateway、rack-aisle、loop。
- 2/5/8/20 车，3 个固定种子，48 对。
- R01 恒返回 `DEVICE_REJECTED`，其他设备正常。
- 完成数改善 39、回退 5、持平 4。
- 平均完成数 5.917 → 7.146，总改派 213，同格冲突 0。
- 5 个明确完成数反例已保留在 EXP-0012。

扩展证据支持候选在多数有限场景中减少失败机器人造成的任务损失，但反例和多车失败/公平性缺口仍不足以更改默认。

## 6. 风险与限制

- 单次双机实验不能证明多车吞吐、公平性或失败风暴下的收益。
- 改派会增加任务在队时间，可能改变高优先级任务的等待分布。
- 已取货任务若机器人不可恢复，仍需人工卸货、现场恢复或明确失败策略。
- 当前已有 `rcs-task-flow-v1` 快照和本地历史目录候选，但没有保留期、查询 UI 或进程重启恢复仓库；改派状态仍不能自动恢复。

## 7. 验证计划与重新评估条件

- 扩展固定场景到 2/5/8/20 车、多个种子、多处设备故障和 Release 分位。
- 同时记录完成数、失败数、任务 P95、改派次数、空驶里程和同格冲突。
- 至少覆盖：取货前失败、取货后失败、无空闲替代车、替代车再次失败、WES 查询与人工取消。
- 只有实验证明稳定收益且不造成吞吐/公平性回退后，才能考虑改为默认或升级为 Provisional。
- 出现货权不清、重复执行风险或显著吞吐回退时，保持 C1 并重新评估 C3。

## 8. 相关实现

- `src/RobotSim.Core/Dispatch/TaskExecutionFailurePolicy.cs`
- `src/RobotSim.Core/Dispatch/SortingDispatcher.cs`
- `src/RobotSim.Core/Tasks/SortingTask.cs`
- `src/RobotSim.Core/Tasks/TaskStateMachine.cs`
- `tests/RobotSim.Core.Tests/TaskExecutionFailurePolicyTests.cs`
