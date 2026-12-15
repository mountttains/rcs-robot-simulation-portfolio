# RCS Robot Simulation

面向仓储机器人集群的仿真与调度验证平台，用可重复、可观测、可干预的软件环境验证任务调度、路径规划、多机器人交通控制、路径执行和连续运动仿真。

> 项目目标不是“把机器人画出来”，而是让一组调度决策在可控条件下跑出可比较、可归因的结果。

![运行中的分拣中心 v3 多机器人仿真](docs/screenshots/monitor-running-v3.jpg)

以上界面均来自最新 WinForms 程序的**分拣中心 v3**地图：20 台机器人运行 6 秒，任务看板、路径保留、车辆状态和实时吞吐同时可见。v3 地图快照见 [sorting-center-v3.json](docs/maps/sorting-center-v3.json)。

### 界面预览

| 设置总览：地图版本、规划算法与车队参数 | 交通控制：预约、租约、ETA 与固定车道 |
| --- | --- |
| ![设置总览](docs/screenshots/settings-overview-v3.jpg) | ![交通控制参数](docs/screenshots/settings-traffic-controls-v3.jpg) |

## 展示重点

- 30×30 栅格地图、障碍校验、站点与工作区域批量编辑
- 地图版本保存、站点容量设置、固定车道与交叉资源编辑
- 连续位姿机器人、梯形加减速、匀速、减速停车和恒角速度转向
- 前进与转向两类底盘执行指令和手动控制
- A* / Dijkstra 可替换规划实现、路径代价模型、平滑模式与路线规划缓存
- 多机器人交通原子授予、换约、移动预约、方向令牌和死锁恢复
- 固定车道守卫、跨拍时间窗租约、方向令牌与安全释放边界
- 实时 ETA 只读影子层、公平有界追赶派单与车队规模策略预设
- 首次受阻受控改道、持续阻塞重规划与目标释放后的绕行回切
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

仓库保留了关键 ADR 和实验记录，重点展示“先定义指标，再比较策略”的过程。例如交通感知规划、死锁恢复、局部移动预约、全局交通调度、车队级联合规划、上下料容量准入、固定车道、时间窗租约、ETA 影子层与路线缓存，都记录了改善、回退和未采用的原因。

入口：

- [系统总体设计](docs/01-architecture/RCS系统总体设计方案.md)
- [ADR 索引](docs/01-architecture/adr/README.md)
- [算法实验总览](docs/04-validation/算法实验/算法候选对比总览.md)
- [车队级联合交通规划](docs/04-validation/算法实验/EXP-0056-车队级联合交通规划策略.md)
- [当前实现基线](docs/03-implementation/当前实现基线.md)
- [地图与固定车道契约](docs/01-architecture/固定车道地图兼容与基线适配.md)
- [ADR-0043 跨拍时间窗租约准入](docs/01-architecture/adr/ADR-0043-跨拍时间窗租约准入.md)
- [ADR-0045 固定车道与交叉资源地图契约](docs/01-architecture/adr/ADR-0045-固定车道与交叉资源地图契约.md)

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

公开展示版保留 2026-12-15 的最新源码、测试、核心设计文档、关键算法实验和重新截取的界面；已排除个人学习记录、旧归档、构建产物、重复截图与包含本机路径的截图内容。

> 本次公开版未包含仍在迭代中的“同一格双侧上料口比较”实验测试；该实验与当前站点唯一性约束仍存在冲突，相关能力不作为完成能力展示。
