# RCS Robot Simulation

面向仓储机器人集群的仿真与调度验证平台，用可重复、可观测、可干预的软件环境验证任务调度、路径规划、多机器人交通控制、路径执行和连续运动仿真。

> 项目目标不是“把机器人画出来”，而是让一组调度决策在可控条件下跑出可比较、可归因的结果。

![RCS 调度仿真界面](docs/07-assets/verify-industrial-final-20261203.png)

## 展示重点

- 30×30 栅格地图、障碍校验、站点和工作区域编辑
- 连续位姿机器人、梯形加减速、匀速、减速停车和恒角速度转向
- 前进与转向两类底盘执行指令和手动控制
- A* / Dijkstra 可替换规划实现、路径代价模型和路径平滑
- 多机器人交通原子授予、换约、移动预约、方向令牌和死锁恢复
- 分拣任务创建、自动补单、公平派发、上料与卸货容量准入
- 六态仿真运行控制、故障证据、受限故障重放和人工复位
- 吞吐量、任务周期、分时产能和死锁恢复统计
- 地图文件、实验记录、实验比较和历史快照
- Visual Studio WinForms + SkiaSharp 桌面界面
- .NET 单元测试覆盖运动、规划、交通、调度、持久化和实验分析

## 系统结构

```mermaid
flowchart TD
    VIEW[UI 展示与交互] --> SIM[仿真引擎与时间管理]
    VIEW --> ADPT[持久化与外部适配]
    SIM --> TASK[任务管理与调度]
    SIM --> EXEC[路径执行]
    SIM --> TRAF[多机器人交通控制]
    SIM --> VEH[机器人模型与运动仿真]
    TASK --> PLAN[路径规划]
    EXEC --> TRAF
    EXEC --> VEH
    TRAF --> MAP[地图与场景管理]
    PLAN --> MAP
    VEH --> MAP
```

依赖方向固定：调度表达目的地，规划只负责路径，交通只授予通行，执行持有路径与游标，运动层负责真实连续位姿。UI 不直接修改仿真核心状态。

## 算法验证

仓库保留了关键 ADR 和实验记录，重点展示“先定义指标，再比较策略”的过程。例如交通感知规划、死锁恢复、局部移动预约、全局交通调度、车队级联合规划和上下料容量准入，都记录了改善、回退和未采用的原因。

入口：

- [系统总体设计](docs/01-architecture/RCS系统总体设计方案.md)
- [ADR 索引](docs/01-architecture/adr/README.md)
- [算法实验总览](docs/04-validation/算法实验/算法候选对比总览.md)
- [车队级联合交通规划](docs/04-validation/算法实验/EXP-0056-车队级联合交通规划策略.md)
- [当前实现基线](docs/03-implementation/当前实现基线.md)

## 环境与运行

要求 Windows 10/11 64 位、.NET 10 或更高版本，以及支持 Windows Desktop 的 SDK。

```powershell
dotnet build RcsRobotSimulation.sln -c Debug
dotnet test tests\RobotSim.Core.Tests\RobotSim.Core.Tests.csproj
dotnet run --project src\RobotSim.WinForms\RobotSim.WinForms.csproj
```

也可以直接打开 `RcsRobotSimulation.sln`，将 `RobotSim.WinForms` 设为启动项目后运行。

## 项目边界

这是调度算法与仿真验证平台，不是真实机器人控制系统，也不驱动物理设备。它不承诺生产级实时性、SLA、多租户或设备厂商协议兼容；页面和文档中的指标均来自指定场景与实验条件，不能直接外推为真实现场产能。

公开展示版保留源码、测试、核心设计文档、关键算法实验和少量界面截图；已排除个人学习记录、旧归档、构建产物与重复截图。

> 本次公开版未包含仍在迭代中的“同一格双侧上料口比较”实验测试；该实验与当前站点唯一性约束仍存在冲突，相关能力不作为完成能力展示。
