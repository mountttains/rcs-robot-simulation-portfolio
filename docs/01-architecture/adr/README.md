# 架构决策记录索引

| 项 | 内容 |
|---|---|
| 目录 | `docs/01-architecture/adr/` |
| 模板 | `ADR-0001-决策记录模板.md` |
| 上级文档 | `docs/01-architecture/RCS系统总体设计方案.md` |
| 最近更新 | 2026-12-15 |

## 最近登记

| 编号 | 标题 | 状态 | 影响模块 | 关联约束 | 决策依据 |
|---|---|---|---|---|---|
| ADR-0014 | WES 联调控制台与 RCS 接入服务的进程边界 | **Superseded** | VIEW、ADPT/WES、SIM、TASK | A1、A7、A8；REQ-035～REQ-040 | 已由 ADR-0021 替代；历史决定保留独立控制台进程 |
| ADR-0015 | 手动底盘命令与真实约束 | **Accepted** | VIEW、EXEC、VEH、ADPT/设备、SIM | A1、A7、A13 | 项目负责人确认真实底盘只接受前进/转向；按下发送长行程或长转角，松开发送零值停止，命令统一经设备端口 |
| ADR-0016 | WES 跨场景幂等重放语义 | **Proposed** | ADPT/WES、TASK、SIM、VIEW | ADR-0010；ARC-030～ARC-035；A8、A9、A10 | 已建立候选与 EXP-0026 未执行矩阵；场景生命周期与全局幂等边界待人工评审 |
| ADR-0017 | 上料站容量准入策略 | **Provisional** | TASK、MAP、VIEW、STAT、SIM | A1、A9、A10；P2、M4、M6 | EXP-0099/0100 显示 20/30/40 车最优容量分别为 2/3/2；应用暂保留容量 3，不固化跨规模结论 |
| ADR-0018 | 上料站显式队列前移策略 | **Provisional** | TASK、MAP、EXEC、TRAF、VIEW、STAT | ADR-0017；A1、A9、A10；P2、M4、M6 | 上料队列前移已验证；EXP-0100 表明队列深度需随车队规模选择，不能以首批绑定数决定 |
| ADR-0019 | 退让后活锁屏障策略 | **Proposed** | TRAF、EXEC、SIM、VIEW、STAT | ADR-0003、ADR-0004；A9、A10；P2、M6 | EXP-0029 改善 2 / 回退 1，已否定用于默认 |
| ADR-0020 | 事件驱动重规划准入 | **Proposed** | PLAN、EXEC、TRAF、SIM、STAT、VIEW | ADR-0002、ADR-0008；Q15 | EXP-0036～0044：冷却、预算、事件类型、组合、目标代价/同伴压力质量门禁及预算均未形成默认替换 |
| ADR-0021 | WES 联调视图并入 RCS 主窗口 | **Accepted** | VIEW、ADPT/WES、SIM、TASK | ADR-0010；REQ-035～REQ-040；A1、A7 | 项目负责人确认日常入口合并；嵌入式视图仍只通过 HTTP/TCP/UDP 协议访问 RCS |
| ADR-0022 | 路口保护区受阻回退预约 | **Provisional** | TRAF、EXEC、SIM、VIEW、STAT | ADR-0003、ADR-0004、ADR-0019；A9、A10；P1、P2；M4、M6 | EXP-0049 分拣中心 10 种子 113→166、失败 8→5；四场地 48 对 349→401，改善/回退/持平 20/5/23；跨场地仍有反例 |
| ADR-0023 | TASK 公平派发策略 | **Provisional** | TASK、SIM、VIEW、STAT | ADR-0007、ADR-0017；A1、A3、A9、A10；M4、M6 | EXP-0050：公平 + 分层三个种子均 20/20 车获派；完成 40，接近仅分层的 41；等待由 87,819 增至 108,863 |
| ADR-0024 | 机器人初始分层投放 | **Provisional** | SIM、TASK、STAT、VIEW | ADR-0023；A3、A9、A10；M6 | EXP-0050：分层固定种子消除局部扎堆并避开服务格；与公平派发组合后全部车辆获派，但只覆盖分拣中心 |
| ADR-0025 | 全局交通调度决策 | **Provisional** | TRAF、EXEC、SIM、STAT、ADPT | ADR-0003、ADR-0004、ADR-0005；A1、A2、A6、A9、A10 | EXP-0051：阻塞后动态选路最佳 24 对改善/回退/持平 4/4/16，完成持平、等待 +9,593；未准入，生产保持逐车顺序 |
| ADR-0026 | 运动时间转向代价与无碰撞路径平滑 | **Provisional** | PLAN、EXEC、SIM、TRAF、STAT | ADR-0002、ADR-0005、ADR-0008；Q6、Q7；A1、A2、A9、A10 | 转向按角速度与直行时间折算；拥堵只取前方 8 格；平滑受地图、硬阻塞和完整目标代价门禁 |
| ADR-0027 | 自动分拣暂不回流 | **Provisional** | TASK、EXEC、TRAF、SIM、VIEW、STAT | ADR-0011、ADR-0017、ADR-0023；A1、A3、A9、A10 | 排序应用卸货后立即完成任务；通用回流策略保留，空车不再为回待命格穿过拥堵区 |
| ADR-0028 | 局部移动预约窗口与短时窗准入 | **Provisional** | TRAF、EXEC、SIM、TASK、STAT | ADR-0003、ADR-0004、ADR-0022、ADR-0025、ADR-0029；A1、A2、A9、A10 | 预约窗口和局部时空准入的上位决策；具体单步预约由 ADR-0029 承载，时空租约仍未准入 |
| ADR-0029 | 单步移动预约 | **Provisional** | TRAF、EXEC、SIM、STAT | ADR-0003、ADR-0004、ADR-0022、ADR-0028；A1、A2、A6、A9、A10 | EXP-0054 四场地 20 车 3 种子：完成 245→455、每完成单等待 1,510→364，但恢复 183→372；最大持有固定 2 格 |
| ADR-0030 | 地图站点编辑与实验版本 | **Proposed** | MAP、VIEW、ADPT、STAT | ADR-0007、ADR-0009；A1、A9、A10；M4、M6 | 停止态格网站点编辑、应用托管不可变 vN 版本、地图族/版本实验分组已实现；设计效率矩阵和版本保留策略未验证 |
| ADR-0031 | 阻塞释放估算与等待绕行比较 | **Proposed** | PLAN、TRAF、EXEC、SIM、STAT | ADR-0003、ADR-0004、ADR-0020、ADR-0022；A1、A2、A6、A9、A10 | 排序应用候选已接入释放 ETA 比较；需要多场地矩阵确认短阻塞等待收益 |
| ADR-0032 | 上料队列物理顺序前移 | **Proposed** | TASK、MAP、EXEC、VIEW、STAT | ADR-0017、ADR-0018；A1、A9、A10；M4、M6 | 队列目标加入车辆物理距离排序以修复窄通道错位死锁；长跑和槽位抖动待验证 |
| ADR-0033 | 瓶颈准入与方向令牌 | **Proposed** | TRAF、TASK、SIM、PLAN、STAT、VIEW | ADR-0003、ADR-0004、ADR-0017、ADR-0023、ADR-0024、ADR-0028、ADR-0029；A1、A2、A6、A9、A10 | EXP-0056 中 30 车开工人数上限显著改善；仅覆盖单地图/单任务流，生产默认不切换 |
| ADR-0034 | 车队级联合交通规划策略 | **Accepted** | PLAN、TRAF、TASK、EXEC、SIM、STAT、VIEW | ADR-0002、ADR-0003、ADR-0004、ADR-0005、ADR-0025、ADR-0028、ADR-0029、ADR-0033；A1、A2、A6、A8、A9、A10 | `AcyclicTrafficScheduler` 为内层生产默认；2026-12-15 ADR-0045 仅在分拣中心20/30车增加固定约束外层，其他规模直接使用Acyclic |
| ADR-0035 | 物理阻塞观测与上料通道约束 | **Provisional** | TASK、PLAN、TRAF、EXEC、SIM、VIEW、STAT | ADR-0003、ADR-0004、ADR-0017、ADR-0018、ADR-0032、ADR-0034；A1、A6、A9、A10；M4、M6 | 调度暂缓方作为独立物理阻塞观测参与死锁检测；卸货/回流避开上料服务与队列区；快释放时先等待一秒 |
| ADR-0036 | 卸货口预占容量与队列准入 | **Provisional** | TASK、MAP、VIEW、STAT、SIM | ADR-0017、ADR-0018、ADR-0023、ADR-0027、ADR-0032、ADR-0035；A1、A3、A9、A10；M4、M6 | 任务绑定机器人时同时预占卸货口容量；内置分拣中心配置 1 服务位 + 1 队列位、容量 2 |
| ADR-0037 | 可配置效率参数边界 | **Provisional** | VIEW、SIM、TASK、PLAN、TRAF、STAT | ADR-0007、ADR-0017、ADR-0018、ADR-0026、ADR-0036；A1、A6、A9、A10 | 上料/格口容量和每车任务深度进入设置页；配置值进入实验记录，安全常量不开放 |
| ADR-0038 | 目标释放后的绕行回切 | **Provisional** | PLAN、TRAF、EXEC、SIM、STAT、TASK | ADR-0008、ADR-0020、ADR-0034、ADR-0035；A1、A6、A9、A10 | 交通避让路径在目标格释放后允许一次严格降代价回切；事件重规划收敛为目标格释放 |
| ADR-0039 | 任务后空闲车离场 | **Provisional** | TASK、EXEC、TRAF、SIM、VIEW、STAT | ADR-0027、ADR-0036、ADR-0037；A1、A3、A6、A9、A10 | EXP-0104：默认 100 tick 宽限离场；四场地消除完成回退，格口空闲峰值下降约 54%–77% |
| ADR-0040 | 路线规划缓存 | **Proposed** | PLAN、TRAF、EXEC、SIM、STAT | ADR-0002、ADR-0008、ADR-0034、ADR-0037；A1、A2、A6、A9、A10 | 有界 LRU 与版本失效能力已实现；命中率不足 0.1%，默认关闭 |
| ADR-0041 | 车队规模策略预设 | **Proposed** | SIM、TASK、PLAN、TRAF、VIEW、STAT | ADR-0034、ADR-0037；A1、A3、A6、A9、A10 | 类型化场地/规模预设与显式覆盖已实现；当前矩阵不优于均衡基线，默认关闭 |
| ADR-0042 | 实时 ETA 只读影子层 | **Provisional** | SIM、PLAN、TRAF、TASK、STAT | ADR-0003、ADR-0004、ADR-0028、ADR-0031；A1、A2、A6、A9、A10 | 带版本、有效期和 P95 上界的短视窗影子预测；不授予租约或资源所有权 |
| ADR-0043 | 跨拍时间窗租约准入 | **Proposed** | PLAN、TRAF、EXEC、SIM、STAT、VIEW | ADR-0003、ADR-0004、ADR-0028、ADR-0029、ADR-0034、ADR-0042；A1、A2、A6、A9、A10 | 令牌/版本/有效期/续签/撤销/抢占已实现；恢复熔断并入显式 Recommended；10种子持续补单总完成上升但有回退，自动默认仍关闭，压力/回滚默认关闭 |
| ADR-0044 | 公平有界的 ETA 追赶派单 | **Proposed** | TASK、SIM、STAT、VIEW | ADR-0023、ADR-0043；A1、A3、A9、A10；M4、M6 | 有界次数领先+显著ETA优势候选已实现；20/30车局部改善，40车等待/恢复恶化、warehouse-c第二种40→38，默认未切换 |
| ADR-0045 | 固定车道与交叉资源地图契约 | **Provisional** | MAP、PLAN、TRAF、EXEC、SIM、STAT | ADR-0003、ADR-0007、ADR-0028、ADR-0029、ADR-0034、ADR-0043；A1、A2、A6、A9、A10 | 旧v3撤销；列交替v5仅分拣中心地图族20车自动启用，30车显式灰度；窗口与时空租约保留灰度但生产关闭 |
| ADR-0046 | 首次受阻受控改道 | **Provisional** | PLAN、EXEC、TRAF、SIM、VIEW、STAT | ADR-0020、ADR-0031、ADR-0034、ADR-0038；A1、A2、A6、A9、A10 | EXP-0111：固定0.05 s步长；20车6种子完成拍数-9.0%、等待-22.6%；30车恢复次数上升且个体回退，排序应用暂定默认开启、可关闭 |

## 编号规则

- 格式：`ADR-NNNN-<简短标题>.md`，NNNN 四位顺序号，从 0002 起。
- **0001 永久保留给模板**，不得分配给实际决策。
- 已废弃编号**不得复用**（避免历史引用指向不同内容）。
- 一次 ADR 只裁决一个决策点；发现需要同时裁决多件事时拆分并互相引用。

## 状态规则

状态定义与升级/降级条件见 `ADR-0001-决策记录模板.md` 的「状态取值」章节。此处只列摘要：

| 状态 | 可作为设计依据引用 | 升级条件 |
|---|---|---|
| Proposed | 否 | 需实验记录 + 判据反向实验 + 场景覆盖 + 重评条件 |
| Provisional | 有条件（仅可写「当前采用」） | 同上，且需完成横向比较 |
| Accepted | 是 | — |
| Deprecated | 否 | — |
| Superseded | 否（引用应指向新 ADR） | — |

## 当前登记表

| 编号 | 标题 | 状态 | 影响模块 | 关联约束 | 决策依据 |
|---|---|---|---|---|---|
| ADR-0001 | 决策记录模板 | 模板 | — | — | — |
| ADR-0002 | 路径规划算法选择 | **Provisional** | PLAN、VEH、TRAF | A1、A10；P1/P2/P3/P5；M1/M4/M5/M6；Q1/Q2/Q6/Q7 | 2026-12-14 暂定 A* 为当前单机路径运行基线；Dijkstra 保留实验对照，时空 A* 与 MAPF 未选型 |
| ADR-0003 | 多机器人交通控制策略 | **Provisional** | TRAF、TASK、SIM、PLAN | A1、A6、A8、A9、A10；P1/P2/P3；M1/M4/M5/M6；Q3/Q9/Q13 | EXP-0006 覆盖非环永久阻塞；EXP-0007 完成有限阈值敏感性；仍待 EXP-0004、EXP-0005 的策略对比 |
| ADR-0004 | 死锁检测与恢复策略 | **Provisional** | TRAF、TASK、SIM、VIEW | A6、A9、A10；P1/P2；M4/M6；Q4/Q5/Q13 | EXP-0006 和 EXP-0007 完成有限恢复/阈值数据；仍缺多场地、多车数、Release 分位与 Q5 失败处置 |
| ADR-0005 | 路径执行职责与状态归属 | **Provisional** | TASK、PLAN、**EXEC**、VEH、TRAF、SIM | A1、A2、A8、A9；P1/P3；M1；Q1/Q2/Q7 | 执行规划、路径状态、等待归因、结果序号与到达消费已接入；完整交通/取消/失败上下文与整条路径 handoff 仍缺 |
| ADR-0006 | 仿真运行状态与故障收敛 | **Provisional** | SIM、TASK、TRAF、VEH、VIEW、STAT | A3、A4、A6、A8、A9、A10；P1/P3；Q5/Q13 | EXP-0010 完成 Core 故障注入、局部失败分层、窗口阻塞和 7 轮监督 P50/P95；后台负载与跨硬件仍缺 |
| ADR-0007 | 决策能力端口契约 | **Provisional** | PLAN、TRAF、TASK、EXEC 及其调用方 | A1、A5、A6、A10；P1–P5；M1–M7；Q1/Q2 | 路径、交通、执行、任务分配、优先级和回流选址均有注入点；EXP-0011 有回退反例，跨实现契约测试仍缺 |
| ADR-0008 | 交通感知首次规划接入 | **Proposed** | PLAN、EXEC、TRAF、SIM | A1、A2、A6、A9、A10；Q3/Q6/Q15 | EXP-0034 的 soft vs hard 为 158/84/238，当前 hard+soft 保留；全局 soft-only 未通过替换门禁 |
| ADR-0009 | 机器人身份与推算位姿所有权 | **Accepted** | SIM、EXEC、VEH、TRAF、PLAN、VIEW、ADPT | A3、A7、A8、A13 | 项目负责人确认真实机器人不具备地图定位能力 |
| ADR-0010 | WES 外部接口治理边界 | **Proposed** | ADPT、TASK、SIM、STAT、VIEW | A1、A7、A8、A9、A10、A13；REQ-035～REQ-040 | DevelopmentLoopback 的崩溃恢复、幂等/outbox、TCP ACK 背压与进程 smoke 有有限证据；生产认证、共享网络压力与生产介质无决策证据 |
| ADR-0011 | TASK 执行失败处置策略 | **Provisional** | TASK、EXEC、TRAF、SIM、VIEW、STAT、ADPT/WES | A9、A10；Q5 | 排序应用暂用取货前改派；取货后保持原车并自动恢复。EXP-0012 仍有 5 个完成回退，通用工厂默认保持等待 |
| ADR-0012 | TASK 任务抢占准入策略 | **Proposed** | TASK、EXEC、TRAF、PLAN | A1、A2、A8、A9、A10；P2、M4、M6 | 默认 `NeverPreempt`；EXP-0023 无界候选回退 50/144，最严格有界候选仍回退 15/144 |
| ADR-0013 | TASK 路径准备前沿策略 | **Provisional** | TASK、EXEC、PLAN、TRAF | A1、A6、A10；P2、M4、M6 | EXP-0045 稳定批量前沿完成 5/2、拒绝 0；EXP-0046 prefix1 改善/回退 3/1、拒绝 106；fixed-first 保持默认 |
| ADR-0014 | WES 联调控制台与 RCS 接入服务的进程边界 | **Superseded** | VIEW、ADPT/WES、SIM、TASK | A1、A7、A8；REQ-035～REQ-040 | 已由 ADR-0021 替代；历史决定保留独立控制台进程 |
| ADR-0015 | 手动底盘命令与真实约束 | **Accepted** | VIEW、EXEC、VEH、ADPT/设备、SIM | A1、A7、A13 | 手动控制只使用前进/转向两条执行命令；设备端口验证按下与零值停止序列 |
| ADR-0016 | WES 跨场景幂等重放语义 | **Proposed** | ADPT/WES、TASK、SIM、VIEW | ADR-0010；ARC-030～ARC-035；A8、A9、A10 | 当前持久键无场景身份；跨场景返回旧结果、场景键隔离、场景不一致拒绝与重置清理均待 EXP-0026 比较 |
| ADR-0017 | 上料站容量准入策略 | **Provisional** | TASK、MAP、VIEW、STAT、SIM | A1、A9、A10；P2、M4、M6 | 应用默认容量 3；EXP-0100 证明最优容量随车队规模变化，跨地图矩阵待补 |
| ADR-0018 | 上料站显式队列前移策略 | **Provisional** | TASK、MAP、EXEC、TRAF、VIEW、STAT | ADR-0017；A1、A9、A10；P2、M4、M6 | 应用默认 2 个队列格；前移机制已验证，队列深度跨规模存在条件差异 |
| ADR-0019 | 退让后活锁屏障策略 | **Proposed** | TRAF、EXEC、SIM、VIEW、STAT | ADR-0003、ADR-0004；A9、A10；P2、M6 | 可配置机制已实现；Default 与 EfficiencyFirst 均关闭 |
| ADR-0020 | 事件驱动重规划准入 | **Proposed** | PLAN、EXEC、TRAF、SIM、STAT、VIEW | ADR-0002、ADR-0008；Q15 | 目标代价门禁 combined-120 回退 5；budget-4 回退 7；同伴压力门禁回退 26，不能替代目标代价 |
| ADR-0021 | WES 联调视图并入 RCS 主窗口 | **Accepted** | VIEW、ADPT/WES、SIM、TASK | ADR-0010；REQ-035～REQ-040；A1、A7 | RCS 默认启动本机回环端点，主窗口复用协议客户端视图；独立控制台保留为自检与跨进程诊断入口 |
| ADR-0022 | 路口保护区受阻回退预约 | **Provisional** | TRAF、EXEC、SIM、VIEW、STAT | ADR-0003、ADR-0004、ADR-0019；A9、A10；P1、P2；M4、M6 | 首选整段，被阻后预约到阻塞前；下一格冲突时立即尝试一次更优换路，否则等待。转弯/真实路口原子保护 |
| ADR-0023 | TASK 公平派发策略 | **Provisional** | TASK、SIM、VIEW、STAT | ADR-0007、ADR-0017；A1、A3、A9、A10；M4、M6 | 应用默认最少派单 + 最近车；通用工厂默认仍保留最近车历史基线 |
| ADR-0024 | 机器人初始分层投放 | **Provisional** | SIM、TASK、STAT、VIEW | ADR-0023；A3、A9、A10；M6 | 应用默认按工作带分层随机；场景装配缺省保持旧投放 |
| ADR-0025 | 全局交通调度决策 | **Provisional** | TRAF、EXEC、SIM、STAT、ADPT | ADR-0003、ADR-0004、ADR-0005；A1、A2、A6、A9、A10 | 生产保持逐车顺序；阻塞后全局选路保留为可切换候选 |
| ADR-0026 | 运动时间转向代价与无碰撞路径平滑 | **Provisional** | PLAN、EXEC、SIM、TRAF、STAT | ADR-0002、ADR-0005、ADR-0008、ADR-0025；Q6、Q7；A1、A2、A9、A10 | 当前默认按运动时间折算转向；平滑目标代价不得变差；跨场地效率标定仍待执行 |
| ADR-0027 | 自动分拣暂不回流 | **Provisional** | TASK、EXEC、TRAF、SIM、VIEW、STAT | ADR-0011、ADR-0017、ADR-0023；A1、A3、A9、A10 | 排序应用采用无回流策略；通用回流与历史实验保留 |
| ADR-0028 | 局部移动预约窗口与短时窗准入 | **Provisional** | TRAF、EXEC、SIM、TASK、STAT | ADR-0003、ADR-0004、ADR-0022、ADR-0025、ADR-0029；A1、A2、A9、A10 | 预约窗口与局部时空准入上位决策；局部时空准入仍为候选 |
| ADR-0029 | 单步移动预约 | **Provisional** | TRAF、EXEC、SIM、STAT | ADR-0003、ADR-0004、ADR-0022、ADR-0028；A1、A2、A6、A9、A10 | 应用暂定每次申请脚下格 + 下一格，最大持有 2 格；保护区超限时拆分 |
| ADR-0030 | 地图站点编辑与实验版本 | **Proposed** | MAP、VIEW、ADPT、STAT | ADR-0007、ADR-0009；A1、A9、A10；M4、M6 | 停止态格网站点编辑、应用托管不可变 vN 版本、地图族/版本实验分组已实现；设计效率矩阵和版本保留策略未验证 |
| ADR-0031 | 阻塞释放估算与等待绕行比较 | **Proposed** | PLAN、TRAF、EXEC、SIM、STAT | ADR-0003、ADR-0004、ADR-0020、ADR-0022；A1、A2、A6、A9、A10 | 排序应用候选已接入释放 ETA 比较；需要多场地矩阵确认短阻塞等待收益 |
| ADR-0032 | 上料队列物理顺序前移 | **Proposed** | TASK、MAP、EXEC、VIEW、STAT | ADR-0017、ADR-0018；A1、A9、A10；M4、M6 | 队列目标加入车辆物理距离排序以修复窄通道错位死锁；长跑和槽位抖动待验证 |
| ADR-0033 | 瓶颈准入与方向令牌 | **Proposed** | TRAF、TASK、SIM、PLAN、STAT、VIEW | ADR-0003、ADR-0004、ADR-0017、ADR-0023、ADR-0024、ADR-0028、ADR-0029；A1、A2、A6、A9、A10 | EXP-0056：30 车开工人数上限完成 215→362、失败 3→0、等待下降 46%；范围仍有限 |
| ADR-0034 | 车队级联合交通规划策略 | **Accepted** | PLAN、TRAF、TASK、EXEC、SIM、STAT、VIEW | ADR-0002、ADR-0003、ADR-0004、ADR-0005、ADR-0025、ADR-0028、ADR-0029、ADR-0033；A1、A2、A6、A8、A9、A10 | `AcyclicTrafficScheduler` 在预约前拒绝闭合等待环并关闭事件重规划；任务配额 5/1/2 仅保留为 EXP-0056 历史实验配置，不再是应用默认 |
| ADR-0035 | 物理阻塞观测与上料通道约束 | **Provisional** | TASK、PLAN、TRAF、EXEC、SIM、VIEW、STAT | ADR-0003、ADR-0004、ADR-0017、ADR-0018、ADR-0032、ADR-0034；A1、A6、A9、A10；M4、M6 | 物理阻塞观测与预约所有权分离；非上料任务绕过上料通道；快释放等待窗已完成定向判据，矩阵待执行 |
| ADR-0036 | 卸货口预占容量与队列准入 | **Provisional** | TASK、MAP、VIEW、STAT、SIM | ADR-0017、ADR-0018、ADR-0023、ADR-0027、ADR-0032、ADR-0035；A1、A3、A9、A10；M4、M6 | 任务在取货前预占目标卸货口容量；容量满的任务保持 Created，队列车辆在服务位释放后前移 |
| ADR-0037 | 可配置效率参数边界 | **Provisional** | VIEW、SIM、TASK、PLAN、TRAF、STAT | ADR-0007、ADR-0017、ADR-0018、ADR-0026、ADR-0036；A1、A6、A9、A10 | `ScenarioTuningOptions` 支持容量和任务深度覆盖；有范围、地图物理容量和实验追溯门禁 |
| ADR-0038 | 目标释放后的绕行回切 | **Provisional** | PLAN、TRAF、EXEC、SIM、STAT、TASK | ADR-0008、ADR-0020、ADR-0034、ADR-0035；A1、A6、A9、A10 | 目标格从他人占用变为释放时，停稳的负载均衡绕行车辆最多检查一次更短路径；每 Tick 重规划关闭 |
| ADR-0039 | 任务后空闲车离场 | **Provisional** | TASK、EXEC、TRAF、SIM、VIEW、STAT | ADR-0027、ADR-0036、ADR-0037；A1、A3、A6、A9、A10 | 任务终态后经配置宽限提交停车目标；停车仍经 EXEC/TRAF，下一任务优先 |
| ADR-0040 | 路线规划缓存 | **Proposed** | PLAN、TRAF、EXEC、SIM、STAT | ADR-0002、ADR-0008、ADR-0034、ADR-0037；A1、A2、A6、A9、A10 | 完整上下文键、有界 LRU、交通/计划版本失效和路径不变跳过均实现；默认关闭 |
| ADR-0041 | 车队规模策略预设 | **Proposed** | SIM、TASK、PLAN、TRAF、VIEW、STAT | ADR-0034、ADR-0037；A1、A3、A6、A9、A10 | 场地/车队密度预设可装配且显式开关优先；当前不设默认 |
| ADR-0042 | 实时 ETA 只读影子层 | **Provisional** | SIM、PLAN、TRAF、TASK、STAT | ADR-0003、ADR-0004、ADR-0028、ADR-0031；A1、A2、A6、A9、A10 | 只读短视窗预测，带版本/有效期/P95 上界；时间窗租约仍待独立决策 |
| ADR-0043 | 跨拍时间窗租约准入 | **Proposed** | PLAN、TRAF、EXEC、SIM、STAT、VIEW | ADR-0003、ADR-0004、ADR-0028、ADR-0029、ADR-0034、ADR-0042；A1、A2、A6、A9、A10 | 租约表拥有未来短视窗条件准入，TRAF仍唯一写入；所有场地推荐区间0-0，默认纯空间；显式租约Recommended含恢复熔断 |
| ADR-0044 | 公平有界的 ETA 追赶派单 | **Proposed** | TASK、SIM、STAT、VIEW | ADR-0023、ADR-0043；A1、A3、A9、A10；M4、M6 | 允许有限累计次数领先的空闲车凭显著ETA优势追赶；跨规模/仓库有反例，默认仍严格次数优先 |
| ADR-0045 | 固定车道与交叉资源地图契约 | **Provisional** | MAP、PLAN、TRAF、EXEC、SIM、STAT | ADR-0003、ADR-0007、ADR-0028、ADR-0029、ADR-0034、ADR-0043；A1、A2、A6、A9、A10 | 列交替v5在20车自动、30车手动灰度；扩展窗口与租约保留为年会后继续调整的灰度能力 |

> **现有 Provisional 只表示当前采用，不表示最终最优。** ADR-0002 已把 A* 定为当前运行基线，但 Dijkstra 仍无替换收益、转向感知 A* 仍有反例，不能升级为最终选型。ADR-0003/0004/0007 仍缺可支持最终选择的对照实验；ADR-0005 只有有限动作一致性判据，ADR-0006 只有有限故障注入与开销数据，ADR-0010 只有 DevelopmentLoopback 证据，ADR-0011 的 EXP-0012 仍有 5 个完成数回退，ADR-0012 的 EXP-0023 最严格有界候选仍有 15 个总完成回退。ADR-0008 的 EXP-0009 存在完成数回退反例，已触发降级。ADR-0009 记录的是项目负责人确认的系统事实，不是算法效果实验。ADR-0034 已由 48 次生产矩阵和运行默认切换升级为 Accepted。ADR-0036 已完成定向 50/50 与 Core Fast 1122/1122，尚无吞吐与周期矩阵。
>
> **0005 / 0006 / 0007 的状态含义**：Provisional 表示当前按该决策实现，但决策依据仍不足以升级为 Accepted。实现事实应写入实现基线与测试报告，并同时标注 ADR 状态；不得把“代码已实现”写成“算法或机制已验证更优”。ADR-0005 已接通可注入执行规划端口，ADR-0006 已接通六态与只读监督器；两者仍需补齐各自实验。

> **ADR-0013 的 Provisional 含义**：当前生产默认仅为固定的第一调度位准备完整候选路径，其余机器人执行时即时规划。EXP-0025 已否定动态等待/任务优先级前沿的当前收益；该暂定默认不代表完整路径 handoff 已覆盖所有机器人。

> **ADR-0017 的 Provisional 含义**：当前地图未建模显式站外队列，因此默认只允许一个机器人处于同一上料站的 `ToPickup/Picking` 活动阶段。EXP-0027 支持“当前采用”，不支持把容量 1 外推为所有场地的最终最优值。

> **ADR-0018 的 Proposed 含义**：显式队列和槽位前移是可选地图能力，不是默认方案。当前内置地图继续使用单服务格；EXP-0028 的临时队列布局下，容量 2/3 完成数低于容量 1。

> **ADR-0019 的 Proposed 含义**：退让后 300 tick 有界屏障只作为实验候选；EXP-0029 出现 14→8 的完成数回退，不得描述为已验证优化。

> **ADR-0020 的 Proposed 含义**：事件驱动重规划不是默认策略。EXP-0036～0041 已否定冷却、预算、当前等待事件和组合的稳定默认化。EXP-0042 的目标代价门禁把 all-wait 完成回退从 29 降到 6、combined-120 降到 5，但平均规划增加 86.194；EXP-0043 budget-4 降低成本却使回退回升到 7；EXP-0044 同伴路径压力仍有 26 个回退，且 OR 组合相对目标代价门禁回退 35。当前关闭并停止默认化研究，重新开启需要新的业务事件或更强的全局质量模型。

> **ADR-0022 的 Provisional 含义**：排序演示当前暂用受阻回退预约，但该配置不是普遍已验证最优。EXP-0049 的分拣中心长场景 10/10 种子改善，四场地矩阵仍出现 5 个完成回退；任何跨场地结论必须同时写明反例。`EfficiencyFirst` 是明确回滚基线。

> **ADR-0023 / ADR-0024 的 Provisional 含义**：排序应用当前采用最少派单 + 最近车和分层初始投放。严格编号轮转已被 EXP-0050 否定为应用默认；公平组合增加了等待，且目前只验证分拣中心、20 车、Debug 300 秒窗口。

> **ADR-0026 的 Provisional 含义**：代码已经按机器人角速度计算转向权重，并启用无碰撞、
> 不变差门禁的阶梯路径平滑；这只代表当前采用，不代表 8 格拥堵视窗、L 形平滑或运动权重
> 已在跨场地效率上优于其他候选。A*/Dijkstra 最终选型仍由 ADR-0002 约束。

## 待立 ADR

以下决策点已在总体设计第 11 章登记为待决策，但尚未建立 ADR。建立时按顺序分配编号。

| 优先级 | 主题 | 对应总体设计条目 | 说明 |
|---|---|---|---|
| ~~高~~ | ~~算法可替换的覆盖范围~~ | Q1 | **已由 ADR-0007 给出暂定结论（C3）**；仍缺「比较需求」判定标准与试点实验 |
| ~~高~~ | ~~契约的表达形式~~ | Q2 | **已由 ADR-0007 给出暂定结论（F1+F2 混合）**；仍缺试点验证 |
| ~~高~~ | ~~路径代价是否计入转向~~ | Q6 | **已由 ADR-0026 给出暂定实现**；仍需跨场地运动权重对照实验 |
| 中 | 死锁恢复失败后的降级（失败态业务处置） | Q5 | ADR-0004 的升级前置条件。排序应用已暂用取货前改派，通用默认仍保持等待，跨场地多车实验仍缺 |
| ~~中~~ | ~~路径平滑是否独立环节~~ | Q7 | **已由 ADR-0026 给出搜索后独立后处理**；最终端口化与任意角候选仍待评估 |
| 中 | 是否要求确定性 | Q13 | ADR-0003 / ADR-0004 / ADR-0006 的比较基准前提 |
| 中 | 路口/保护区是否需要独立概念 | Q9 | 影响 ADR-0003 的候选 C5 |
| 中 | 区域语义 | Q8 | 影响代价模型与统计归属 |
| 中 | 非功能指标的测量方法与记录要求 | 无对应编号（总体设计 §1.2 G1–G6 缺「可测量判据」列） | 指标本身未定义，Q14 无法评审 |
| 低 | 仿真时间基准统一 | Q10 | 影响任务超时与停留时长的口径 |
| 低 | 场景文件长期兼容策略 | Q12 | 影响 ADPT 的版本演进 |
| 低 | 指标集合最终清单 | Q14 | 影响 STAT，需先采基线 |
| 低 | 需求与测试编号体系（REQ-xxx / TEST-xxx） | AGENTS.md §5.2 追溯链要求 | 当前只落了 ARC/A/P/M，追溯链中间两环缺失 |

> 「优先级」为**建议**，未经验证。判据是「它是否阻塞了其他 ADR 的升级」。
>
> 新增两行为 2026-11-30 评审发现：**指标测量方法**已在 ADR-0006 与 ADR-0007 中被引用为阻塞项，但**没有独立 ADR 承载**；**编号体系缺失**使「需求 → 架构 → 模块 → ADR → 代码 → 测试」链条无法闭合。
>
> **重规划准入策略（2026-12-01 处置）**：保留既有负优化实测记录（开启后死锁恢复 8 → 2374 次、失败态车 0 → 4、完成单数无改善）。由于该入口从未接入运行路径，已删除无调用方方法和死配置；未来若重新实现，必须新建实验记录与 ADR，明确串行化准入和失败判据。
>
> 运行状态机与路径执行归属此前同样既无 ADR 也无 Q 编号，现已分别由 ADR-0006、ADR-0005 承接；它们的 Q 编号仍待补。

## ADR 之间的既有耦合

```mermaid
flowchart TD
    A2["ADR-0002<br/>路径规划<br/>Provisional"]
    A3["ADR-0003<br/>交通控制<br/>Provisional"]
    A4["ADR-0004<br/>死锁<br/>Provisional"]
    A5["ADR-0005<br/>路径执行<br/>**Provisional**"]
    A6["ADR-0006<br/>运行状态<br/>**Provisional**"]
    A7["ADR-0007<br/>端口契约<br/>**Provisional**"]
    A26["ADR-0026<br/>运动时间转向与平滑<br/>Provisional"]
    Q6["Q6 转向代价"]
    Q13["Q13 确定性"]
    Q5["Q5 失败降级"]

    A7 -->|"契约形式<br/>决定选型实验可行性"| A2
    A7 -->|"契约形式"| A3
    A7 -->|"端口清单"| A5
    Q6 --> A2
    A26 --> Q6
    A26 -->|"限制为搜索后<br/>无碰撞后处理"| A2
    A2 <-->|"协同规划边界<br/>互相牵制"| A3
    A3 <-->|"仲裁粒度决定<br/>死锁形态"| A4
    A5 -->|"停稳点语义"| A6
    A5 -->|"执行是否需要端口"| A7
    A6 -->|"状态查询契约"| A7
    A6 -->|"失败分层"| Q5
    Q13 --> A3
    Q13 --> A4
    Q13 --> A6
    Q5 --> A4
```

> **Q1 / Q2 的位置变化**：两者此前作为 ADR 之外的开放问题存在，现由 ADR-0007 承接（两个子结论仍在 §8 未决）。图中不再单列 Q1/Q2 节点，改为把 ADR-0007 指向受其约束的算法 ADR。

**必须在评审时一并处理的耦合组**：

| 耦合组 | 成员 | 为何不能分别评审 |
|---|---|---|
| 规划与仲裁 | ADR-0002 §6.3（协同规划族）、ADR-0003 | 若协同规划吸收仲裁职责，ADR-0003 的候选集将大幅改变 |
| 仲裁与死锁 | ADR-0003、ADR-0004 | 仲裁粒度直接决定死锁形态与频率；两者实验须共用场景 |
| 契约与全部选型 | ADR-0007、ADR-0002、ADR-0003、ADR-0004 | 无契约则横向比较实验**无法执行**（已证实的代码事实），因此 ADR-0007 是所有选型 ADR 的物理前置 |
| 执行与状态机 | ADR-0005、ADR-0006 | 状态机需回答「暂停落在哪个停稳点」，该语义由执行职责定义 |
| 执行与契约 | ADR-0005、ADR-0007 | ADR-0005 需定「执行是否需要端口」；ADR-0007 需知端口清单。**互为输入，须联合评审** |
| 状态机与失败降级 | ADR-0006、Q5 | `Faulted` 的退出条件直接取决于失败降级策略 |

## 引用规则

1. ADR 引用总体设计时，引用**章节号与约束编号**（如「满足 §2.5.1 P5 / §2.4 A1」），不复制条文。
2. ADR 引用实验时，编号必须在 `docs/04-validation/算法实验/README.md` 登记。
3. 模块设计引用 ADR 时，只能引用状态为 Accepted 的 ADR 作为选型依据；引用 Proposed/Provisional 时必须同时标注状态。
4. ADR 被取代时，旧文件保留，状态改为 Superseded 并在页首注明新编号。
