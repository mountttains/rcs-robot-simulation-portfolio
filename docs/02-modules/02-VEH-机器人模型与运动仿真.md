# MOD-02 · VEH · 机器人模型与运动仿真

| 项 | 内容 |
|---|---|
| 上级设计 | ARCH-01 §3.3、§5.2、ADR-0009 |
| 成熟度 | 详细设计基线；执行模型已存在，身份与位姿所有权迁移中 |
| 所属层 | L1 |

> 代码级细化见 [MOD-CODE-01 §3.2 VEH](12-模块设计与当前代码映射.md#veh)。

## 1. 模块速览

VEH 执行相对位移和转角指令，维护速度、剩余距离、剩余转角和执行阶段，并向操作层返回运动增量。

VEH 的能力上限是“任意相对角度的原地转向”和“沿当前真实朝向相对前进”；15°、30°、45°、90°
只是人工输入与路径几何常用的角度档位，不是机器人转向能力上限。

| 能力 | 语义 |
|---|---|
| 有符号角度转向 | 接收带符号相对角，按给定方向匀速执行；自动执行层负责选择最短角 |
| 手动长按转向 | 按下发送长转角，松手发送 Turn(0)，停在真实角度 |
| 相对位移 | 前进非负距离；不支持倒车 |
| 梯形直线运动 | 加速、匀速、减速和自然停车 |
| 运行参数调整 | 速度、加速度和角速度可在线调整，不要求停车生效 |

## 2. 职责与边界

负责：
- 梯形速度曲线和匀速转向；
- 单槽覆盖指令语义；
- 指令执行进度与空闲判定；
- 输出 `RobotMotionDelta`。

不负责：
- 地图坐标、机器人编号和网格位置；
- 路径、目标格和交通预约；
- 任务状态；
- 操作层推算位姿。

上游：

- EXEC 下发自动路径段产生的 `Turn` 或 `Move`。
- VIEW 将键盘动作转换为手动命令并投递到指挥层。
- SIM 在每个固定 tick 调用 VEH 推进。

下游：

- SIM 将 `RobotMotionDelta` 应用于 `RobotTrack.TrackedPose`。
- EXEC 和 TRAF 通过操作层位姿读取实际所在格与朝向。

信任边界：

- VEH 接收的是已经过业务与交通层允许的相对动作，不校验地图或预约。
- VEH 不知道机器人编号的业务含义，也不知道目标格。
- 单槽覆盖是硬件能力约束，上层必须负责“等完成再下发下一条”。

## 3. 当前实现组件与代码映射

| 组件 | 代码位置 | 状态 |
|---|---|---|
| `AgvRobot` | `src/RobotSim.Core/Robots/AgvRobot.cs` | 当前执行模型 |
| `LinearMotionProfile` | `Robots/LinearMotionProfile.cs` | 已实现 |
| `RotationMotion` | `Robots/RotationMotion.cs` | 已实现 |
| `RobotMotionDelta` | `Robots/RobotCommand.cs` | 已实现；新增构造与本拍阶段边界已开发未验证 |
| `RobotPhysicalCheckpoint` | `Robots/RobotPhysicalCheckpoint.cs` | **已开发未验证**：保存位姿、动作阶段、直线/转向内部进度、待执行命令和命令槽序号 |
| `RobotTrack` | `Simulation/RobotTrack.cs` | 已实现 |

`AgvRobot.RobotId/Pose/Advance` 仍保留为兼容镜像，Fleet 运行链使用
`AdvanceMotion + RobotTrack`。

自动任务的转向或位移检查点现由 `RobotPhysicalCheckpoint` 与 EXEC 段阶段共同表达。
恢复时 `AgvRobot` 执行器、命令槽和 `RobotTrack.TrackedPose` 必须一致；手动机器人、
人工直连和死锁退让仍不进入该检查点。仿真设备端口的最近命令结果由可选
`IRobotDevicePortCheckpoint` 保存，真实设备只有在能够原子恢复对应现场时才应实现本端口。
本切片未构建、未测试，不表示真机恢复能力。

代码事实：

| 事实 | 证据 | 性质 |
|---|---|---|
| `RobotCommand` 只有 `Move`、`Turn` 两类执行指令 | `Robots/RobotCommand.cs` | 当前指令契约 |
| 单槽覆盖会清空旧速度、旧剩余距离和旧转向 | `AgvRobot.PutCommand` | 当前执行语义 |
| 直线运动按速度对时间积分，不按格数瞬移 | `LinearMotionProfile.Advance` | 当前运动学 |
| 转向按给定有符号角匀速执行 | `RotationMotion.Start` / `Advance` | 当前运动学 |
| 手动长按转向可停在任意真实角度 | `Turn(HOLD_ANGLE)` / `Turn(0)` | 当前手动能力 |
| 手动前进可沿非格方向执行 | `FleetSimulation.PutManualForwardRun` | 当前指挥层接入 |
| 手动前进松键发送 Move(0) | `AgvRobot.PutCommand` 零值分支 / `FleetSimulation.SubmitManualForwardStop` | 当前自由朝向模式接入 |
| 人工直连目标进入快照 | `AgvSnapshot.ManualDirectTarget` | 当前 UI 直线轨迹契约 |
| Fleet 快照位姿来自 `RobotTrack.TrackedPose` | `FleetSimulation.GetSnapshot` | ADR-0009 已落地部分 |
| `AgvRobot.Pose` 仍存在并可被兼容入口更新 | `Advance` / `ApplyMotionDelta` | 待清理镜像 |

## 4. 目标设计组件

| 组件 | 职责 |
|---|---|
| `RobotMotionUnit` | 只执行相对动作 |
| `LinearMotionProfile` | 直行加减速 |
| `RotationMotion` | 原地转向 |
| `RobotMotionDelta` | 每拍向操作层报告执行结果 |

目标设计还要求：

| 组件 | 要求 | 状态 |
|---|---|---|
| `MotionCommandPort` | 接收底层相对指令 | 当前由 `PutCommand` 等价提供，命名未统一 |
| `MotionStateView` | 只读速度、阶段、进度和空闲 | 当前由属性和 `GetSnapshot` 分散提供 |
| `MotionProfilePolicy` | 可替换运动学模型 | 目标设计；当前是直接组合，不建端口 |
| `MotionDeltaApplier` | 只由操作层应用运动增量 | `RobotTrack` 已承担 |

## 5. 核心契约

```text
RobotCommand
├─ Move(非负距离)
└─ Turn(带符号角度)

RobotMotionDelta
├─ ForwardMeters
├─ TurnRadians
├─ SpeedMps
└─ MotionPhase
```

### 5.1 `RobotCommand` 契约

| 指令 | 参数约束 | 语义 | 失败 |
|---|---|---|---|
| `Move(distanceMeters)` | 有限非负数 | 沿当前朝向前进指定距离 | 负数或非有限值在构造期拒绝 |
| `Turn(angleDegrees)` | 有限值 | 按符号方向执行给定相对转角 | 非有限值拒绝 |

零值 `Move` / `Turn` 是停止命令：直线按可实现减速度停车，转向停在当前真实角度。

`CommandSlot.Put` 在指令序号耗尽时于任何状态写入前失败，不改变当前指令、指令序号或覆盖计数；覆盖计数达到 `int.MaxValue` 后保持上限。该失败原子性已开发，尚未验证。

`Move.DistanceMeters` 和 `Turn.AngleDegrees` 构造后只读；`with` 或对象初始化器不能绕过有限性、非负距离等构造校验。该边界已开发，尚未验证。

`RobotMotionDelta` 的构造入口要求前进距离、转角、速度均为有限值，前进距离和速度非负，阶段为已定义枚举，并保证 `Moving` 只含前进、`Turning` 只含转角、`None` 不含前进/转角/速度。增量阶段表示本拍实际执行的轴，因此在运动恰好完成的拍仍为 `Moving`/`Turning`，不会因执行器下一拍已空闲而丢失本拍位移。该边界已开发，尚未验证。

`Pose2D.Advance` / `ApplyMotion` 要求当前位姿和推进结果均为有限坐标/朝向；极大有限距离或损坏位姿在应用前拒绝，不生成 Infinity/NaN 快照。该边界已开发，尚未验证。

`AgvRobot` 构造期要求机器人编号非空、最多 128 字符、无控制字符和首尾空白，初始位姿有限。`RobotTrack` 还要求跟踪编号与执行器编号一致。该边界已开发，尚未验证。

Fleet 的全队停止、单机停止、普通手动拒绝、死锁恢复失败和执行失败收尾现从 `RobotTrack.TrackedPose` 读取当前格，不再从兼容镜像 `AgvRobot.Pose` 读取。该迁移保持当前每拍同步写入双位姿的行为，状态为**已开发未验证**。

Fleet 的运行期位姿读取已完成收口：路径准备/确认、handoff、批量路径、自动换目标、正常调度与手动控制、死锁退让、运动指标均读取 `RobotTrack.TrackedPose`。只有加车初始化在创建 `RobotTrack` 前读取实体初始位姿；兼容镜像仍保留并每拍同步更新，但已退出 Fleet 运行决策链。该状态为**已开发未验证**。

手动前进状态对外声明的方向为单位向量，但调用方可能提供任意非零有限向量。扫描和续约投影入口现先做安全归一化，避免非单位向量改变格边界时间、可达距离和预约窗口；状态中保存的原向量保持不变。该边界已开发，尚未验证。

`LinearMotionProfile.Advance` 和 `AdvanceAtConstantSpeed` 都要求目标总位移为非负有限值、时间步长为正有限值，防止 NaN/Infinity 进入速度、距离和位姿计算。该边界已开发，尚未验证。

### 5.2 `RobotMotionDelta` 契约

| 字段 | 单位 | 约束 |
|---|---|---|
| `ForwardMeters` | m | 单 tick 非负，且不得超过速度与加速度约束 |
| `TurnRadians` | rad | 带符号；有限角度转向到点后为零 |
| `SpeedMps` | m/s | 非负且不超过当前最大速度 |
| `Phase` | 枚举 | `None`、`Moving` 或 `Turning`；表示本拍实际执行轴，`None` 时前进、转角与速度均为零 |

一个 tick 只允许产生直行增量或转向增量之一，不支持边走边转。

### 5.3 运动参数

| 参数 | 作用 | 调整时机 | 工程意义 |
|---|---|---|---|
| 最大线速度 | 限制直线运动峰值 | 可在运行中调整 | 影响行程时间、转弯前制动距离和交通压力 |
| 加速度 | 加速与减速绝对值 | 可在运行中调整 | 影响起步/停车时长和速度曲线形状 |
| 角速度 | 原地转向速率 | 可在运行中调整 | 影响每个折角的固定时间成本 |

参数调整解决两个问题：

1. 运行实验：比较不同运动参数对吞吐、等待和恢复次数的影响。
2. 操作控制：根据现场演示、慢速调试或批量运行选择不同效率档位。

参数不是“每帧都要改”的业务状态。正式评价应以固定参数组合运行完整场景，避免在同一组实验样本中混入多组参数。

## 6. 核心流程

### 6.1 有限动作执行

1. EXEC 确认当前动作为空闲，并已取得所需通行许可。
2. 指挥层调用 `PutCommand` 投递一条相对指令。
3. 下一 tick 的 `AdvanceMotion` 取出指令并进入 `Moving` 或 `Turning`。
4. VEH 按固定步长积分本 tick 增量。
5. 指挥层把增量应用到 `RobotTrack.TrackedPose`。
6. EXEC 在下一次决策时读取空闲状态。
7. 动作完成后由 EXEC 结算当前段并决定下一段。

### 6.2 手动长按转向执行

1. VIEW 将按住转向键转换为一次 `Turn(±HOLD_ANGLE)` 命令。
2. 指挥层经 `IRobotDevicePort` 下发该命令并清理旧动作和目标。
3. VEH 每个 tick 按固定角速度返回带符号转角增量。
4. 松键或失焦后发送 `Turn(0)`。
5. VEH 停止在当前真实角度，不吸附到 15°、30°、45° 或 90°。

### 6.3 指令覆盖

1. 新指令到达时检查槽内是否已有未执行完成指令。
2. 有旧指令则计数一次覆盖。
3. 清空旧速度、旧剩余距离和旧转向状态。
4. 新指令在下一 tick 开始。
5. 上层通过覆盖计数识别“下发过密”或调度状态错误。

## 7. 关键机制

- 新指令覆盖旧指令，速度与未完成动作重置。
- 直行采用加速、匀速、减速的梯形曲线。
- 转向按恒定角速度执行。
- 手动长按转向使用大角度表示按压期间持续执行，零值命令停止。
- VEH 不进行位置纠偏和地图吸附。

直线运动核心约束为刹车距离：

```text
v_brake(s) = sqrt(2 × a × s)
```

其中 `s` 为剩余距离，`a` 为加速度绝对值。每 tick 的新速度不得超过该刹车速度，
以保证在目标点前自然停车。若单 tick 位移将越过目标，则只返回剩余距离并把速度归零。

转向核心约束为：

```text
max_step_angle = angular_speed × delta_time
actual_step = min(max_step_angle, abs(remaining_angle))
```

自动执行层负责把目标朝向换算成最短有符号角；VEH 忠实执行收到的符号与幅度。
因此手动长转角不会被折成最短角，零值停止也仍是同一条 `Turn` 命令。

速度、加速度和角速度参数的业务价值：

- 固定参数下比较算法：避免参数变化污染路径和交通结论。
- 参数扫描：评估不同运动能力下的系统吞吐和交通稳定性。
- 人工调试：低速便于观察，高速用于演示完整流程。
- 多机器人效率：角速度越高，折角成本越低；最大速度越高，长直线段收益越明显。

人工键盘输入应支持“档位”和“连续量”两类方案：

- 档位：15°、30°、45°、90°有限转角，适合精确摆正和可复现操作。
- 连续量：按住时按角速度旋转，适合任意角度调整。
- 参数快捷键：用数字键循环速度、加速度和角速度档位，避免把功能分散到相似按键。

当前实现把两类方案显式分离为操控模式：

- **格网朝向（默认）**：A/D 按住发送长转角，短按最少 15°，松开发送 Turn(0) 后吸附到最近的 15°
  朝向；W 沿当前 15° 朝向量化方向按住连续跨格；
  松键按制动力收束。
- **自由朝向**：A/D 按住发送长转角，W 发送长行程；松键发送零值停止命令，
  仿真底盘按 `s = v² / (2a)` 自然停车。

角度档位与速度档位是输入策略，不得写入 `RobotCommand.Turn` 的能力限制。

## 8. 不变量与失败语义

| 编号 | 不变量 | 守护方式 | 证伪判据 |
|---|---|---|---|
| INV-V1 | 单 tick 位移符合速度与加速度约束 | 运动曲线积分 | 出现超速或不可能加速度即失败 |
| INV-V2 | 单 tick 转角不超过角速度乘步长 | 转向积分 | 转向步长超限即失败 |
| INV-V3 | 自动转向命令传入最短有符号角，VEH 不改写方向 | `Pose2D.ShortestDeltaRadians`（EXEC）+ `RotationMotion.Start` | 自动规划应取最短角；VEH 对手动长转角保持符号 |
| INV-V4 | **自由模式**手动转向停止时不吸附整角 | `Turn(0)` + `StopPreservingCurrent` | 自由模式松开后角度被改为 15° 倍数即失败 |
| INV-V5 | 一 tick 不产生直行与转向双重增量 | 单一 `ActiveMotion` | 两个增量同时非零即失败 |
| INV-V6 | 指令覆盖会丢弃旧动作而不叠加 | `PutCommand` 重置 | 覆盖后旧剩余距离继续执行即失败 |
| INV-V7 | 空闲判定同时考虑待执行指令和活动动作 | `IsIdle` | 已有待执行指令却报告空闲即失败 |
| INV-V8 | 执行器不读取地图、目标格或交通资源 | 依赖方向 | VEH 源码出现 MAP/TRAF 业务调用即失败 |

失败语义：

| 情况 | 处理 |
|---|---|
| 参数非有限或非正 | 构造或重配置时拒绝 |
| 负位移 | `RobotCommand.Move` 构造期拒绝 |
| 无当前直线动作时延长位移 | `ExtendCurrentMove` 返回 false |
| 零值停止时已没有活动动作 | 停止命令为幂等无操作 |
| 外部坐标丢失 | VEH 不处理，由操作层恢复或使系统进入故障态 |

兼容迁移约束：

- `AgvRobot.RobotId` 和 `AgvRobot.Pose` 是迁移镜像，不是运行链真相。
- Fleet 运行链不得读取 `AgvRobot.Pose` 做路径或交通决策。
- 最终目标是从执行器移除编号和地图位姿字段。

## 9. 参数、事件、指标与日志

- 最大速度、加速度、角速度。
- 当前速度、动作阶段、指令覆盖计数。
- 记录指令开始、完成、覆盖和异常。

| 参数 | 单位 | 默认来源 | 状态 |
|---|---|---|---|
| 最大速度 | m/s | 现有配置 | 运行期可调 |
| 加速度 | m/s² | 调用方显式给定 | 无统一默认值 |
| 角速度 | °/s | 机器人配置 | 运行期可调 |
| 仿真步长 | s | SIM 配置 | VEH 只消费，不自行决定 |

建议事件：

- `MOTION_COMMAND_ACCEPTED`
- `MOTION_COMMAND_OVERWRITTEN`
- `MOTION_STARTED`
- `MOTION_COMPLETED`
- `MOTION_PARAMETERS_CHANGED`
- `CONTINUOUS_TURN_STARTED`
- `CONTINUOUS_TURN_STOPPED`
- `MOTION_REJECTED`

建议指标：

- 实际行驶距离。
- 有符号转角累计与绝对转角累计。
- 速度采样和动作阶段时长。
- 指令覆盖次数。
- 参数变更次数与生效时刻。

## 10. 当前差距

| 差距 | 性质 |
|---|---|
| `AgvRobot` 仍保存编号和位姿镜像 | 兼容迁移中 |
| 独立 `Advance` 仍会更新自身位姿 | 兼容入口，Fleet 不使用 |
| 位姿双状态/打滑模型不存在 | 当前不采用 |
| 有限动作与持续动作由同一可变对象承载 | 可接受；需补状态视图 |
| 运动参数只有具体实现，无策略端口 | 目标设计；依据 ADR-0007，当前无可替换需求 |
| 运动事件仍主要依赖 UI 差量推断 | 可观测性缺口 |

## 11. 测试矩阵

| 判据 | 应验证内容 | 反向实验 | 当前情况 |
|---|---|---|---|
| VEH-T01 梯形曲线 | 加速、匀速、减速、自然停车 | 改为每 tick 恒定速度 | 已有单元测试 |
| VEH-T02 参数边界 | 非正或非有限参数拒绝 | 接受零加速度 | 已有单元测试 |
| VEH-T03 有符号转角 | VEH 忠实执行给定方向和幅度；自动执行层生成最短角 | 把正转角强制改成负角 | `RotationMotionTests`、`PathExecutionPlannerTests` |
| VEH-T04 手动长按转向 | 长转角、反向、Turn(0) 均保持真实角度 | 松开时吸附到整角 | `ManualRealCommandConstraintTests`、`RotationMotionTests` |
| VEH-T05 单槽覆盖 | 新指令清空旧动作并计数 | 保留旧速度叠加新位移 | 已有单元测试 |
| VEH-T06 空闲判定 | 待执行和正在执行均非空闲 | 只看活动动作判断 | 已有单元测试，需核对 |
| VEH-T07 运行参数调整 | 新参数生效且不产生位置跳变 | 重配置时直接改速度 | 已有单元测试，需核对 |
| VEH-T08 增量驱动位姿 | `RobotMotionDelta` 与 `RobotTrack` 组合结果等于独立运动模型 | 让 Fleet 改读 `AgvRobot.Pose` | 当前缺少独立端到端判据 |
| VEH-T09 依赖隔离 | VEH 不引用 MAP/TRAF/EXEC | 在 VEH 内加入地图查询 | 当前需静态检查 |
| VEH-T10 事件与覆盖诊断 | 覆盖次数与动作事件可追溯 | 只在 UI 侧计算差值 | 未建立 |

“已有单元测试”只表示仓库中存在相应测试代码，不表示本轮或当前构建已执行通过。

## 12. 待决策与代码索引

- 是否彻底删除 `AgvRobot.RobotId/Pose`。
- 未来是否引入真实位姿与估计位姿双状态。
- 差速、全向和挂载模型不在当前范围。
- 人工角度档位采用哪些值、是否配置化，待 VIEW 交互设计确定。
- 速度、加速度和角速度是否共享一套“效率档位”，待实验与界面评审。
- 代码位置：`src/RobotSim.Core/Robots/AgvRobot.cs`、`RobotCommand.cs`、`LinearMotionProfile.cs`、`RotationMotion.cs`、`Pose2D.cs`；`RobotTrack.cs` 仍归 SIM 编排层。

2026-12-04 静态开发补充：`FleetSimulation.Robots` 返回缓存只读包装，保留实时机器人视图并阻断向下转型增删内部列表。该边界已开发未验证。
