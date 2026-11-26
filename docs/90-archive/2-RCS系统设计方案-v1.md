> ## ⚠ 历史文档 · 非当前设计依据
>
> 本文原为 `docs/2-RCS系统设计方案-v1.md`，2026-11-26 随文档体系重构归档至 `docs/90-archive/`。
> **它记录的是 2026-11-23 的初稿设想，不是当前设计依据。**
>
> 现行文档职责划分：
> - **目标架构** → `docs/01-architecture/RCS系统总体设计方案.md`
> - **架构决策** → `docs/01-architecture/adr/`
> - **源码事实** → `docs/03-implementation/当前实现基线.md`
> - **验证结果** → `docs/06-testing/TEST_REPORT.md`
> - **当前进展** → `docs/05-progress/DEVELOPMENT_PROGRESS.md`
>
> 本文中「A\* 为重点算法」「Dijkstra 为固定对照」等表述属当时课题要求，已不作为系统选型结论。
> 保留本文的理由：可对照课题原始拆解，追溯需求演变。

# RCS 机器人网格仿真与调度系统：整体方案手册

> **留档说明（2026-11-26 补注）**：本文是 2026-11-23 初稿的原始全文，取自 Git 提交
> `ee45981`（当时文件名 `docs/RCS整体方案手册.md`），正文一字未改，仅在本说明块中补充来源。
> 本文按「13 项课题」顺序组织，与 `2-RCS系统设计方案-v2.md` 起的工程文档结构阅读顺序不同，
> 供追溯「需求当初怎么拆」时使用。**内容已并入 v2 附录 A**，现行事实源见 `2-RCS系统设计方案-v4.md`。

> 版本：V1.0（设计稿）  
> 项目定位：面向学习与阶段验收的仓储机器人网格仿真系统  
> 技术边界：C# / WinForms / GDI+ → SkiaSharp / 路径规划 / 多机器人交通控制 / WES-RCS 通信  
> 说明：本文是通用工程设计，不代表立镖机器人内部真实 RCS/WES 架构、协议或设备参数；涉及内部规范的内容均需导师确认。

## 目录

- [0. 项目结论与 MVP](#0-项目结论与-mvp)
- [1. 里程碑与依赖关系](#1-里程碑与依赖关系)
- [2. 13 项子任务卡](#2-13-项子任务卡)
- [3. 整体架构与线程模型](#3-整体架构与线程模型)
- [4. 数据模型与关键约定](#4-数据模型与关键约定)
- [5. 路径规划与交通调度](#5-路径规划与交通调度)
- [6. WES/RCS 通信设计](#6-wesrcs-通信设计)
- [7. C# 学习路径与 MVP-0 操作清单](#7-c-学习路径与-mvp-0-操作清单)
- [8. 排期、验收与风险](#8-排期验收与风险)
- [附录 A：待导师确认事项](#附录-a待导师确认事项)
- [附录 B：项目目录建议](#附录-b项目目录建议)

---

# 0. 项目结论与 MVP

## 0.1 整体理解

这 13 项不是 13 个独立 Demo，而是一套从二维地图仿真逐步演进到简易仓储控制系统的工程。前 10 项建立地图、机器人运动、路径规划、多机器人交通控制和分拣任务能力；第 11～13 项把已有仿真能力封装成 RCS 服务，再由 WES 通过不同协议提交任务、读取机器人状态。系统最终形成“地图与机器人模型 → 仿真执行 → 路径与交通调度 → 任务管理 → WES/RCS 通信”的闭环，但不模拟真实底盘控制、SLAM、传感器定位或工业现场设备协议。

## 0.2 MVP 定义

**MVP-0：在 WinForms 中绘制 30×30 网格，支持缩放和平移，使用 GDI+ 持续重绘。**

MVP-0 的完成标准是：程序可启动；网格始终完整显示；窗口遮挡、缩放、拖动后画面不残影；任意缩放比例下网格间距和坐标命中测试一致。

暂不做：机器人、动画、多线程、寻路、多机器人、地图文件、分拣、网络通信、SkiaSharp。原因是先验证绘图坐标与视口模型，避免后续机器人位置、地图坐标和屏幕坐标混用。

## 0.3 最终系统边界

| 范围 | 本项目实现 | 明确不实现 |
|---|---|---|
| 地图 | 30×30 网格、障碍物、缩放平移、JSON 读写 | SLAM、地图自动构建、真实激光雷达 |
| 机器人 | 单格占用、朝向、速度/加速度、路径跟随 | 真实底盘动力学、轮速闭环、定位融合 |
| 调度 | A*/Dijkstra、多机器人预约避让、简易分拣/回流 | 工业级全局最优调度、复杂多层交通控制 |
| WES/RCS | 本地仿真任务提交、任务状态、机器人状态查询 | 对接立镖生产环境、真实仓库数据库和设备 |
| 通信 | HTTP、TCP、UDP、gRPC 教学实现 | 未公开的公司内部协议、安全认证与生产部署规范 |

## 0.4 默认假设清单

| 编号 | 默认假设 | 用途 / 影响 | 状态 |
|---|---|---|---|
| A1 | 原文“Graphic”按 `System.Drawing.Graphics` 理解 | 课题 1 用 GDI+，课题 4 才换 SkiaSharp | 需确认术语 |
| A2 | Windows 桌面环境，WinForms | 决定 UI 与绘图实现 | 需确认公司环境 |
| A3 | .NET 目标版本、Visual Studio、CPU 架构跟随导师环境 | 避免包/API 不兼容 | 必须确认 |
| A4 | 地图 30 行 × 30 列，每格 0.55m | 坐标与物理尺寸 | 原题明确 |
| A5 | 网格原点在左上；列向右增加、行向下增加 | 坐标转换 | 暂定 |
| A6 | 机器人占用一个网格，位置用世界坐标连续表示 | 简化运动与碰撞 | 暂定，需导师确认真实占格 |
| A7 | 路径规划使用四邻接；不允许对角穿角 | 简化 A*/Dijkstra 与交通检查 | 暂定 |
| A8 | 左/右转各 90°；前进命令移动至前方相邻格中心 | 键盘控制语义 | 暂定 |
| A9 | 1.5m/s 是默认最大/目标线速度；加速度另设参数，不擅自设为 1.5 | 运动模型 | 速度原题明确，加速度值待定 |
| A10 | 仿真固定步长先取 50ms，UI 约 30FPS | 作为可调初始值 | 暂定，需压测 |
| A11 | 多机器人第一版使用确定性优先级 + 下一格预约 + 等待重规划 | 避免引入复杂工业算法 | 暂定 |
| A12 | WES 与 RCS 在本机回环地址联调，端口可配置 | 降低网络与安全变量 | 暂定 |
| A13 | HTTP/TCP/UDP 均提交任务；gRPC 用于查询机器人状态 | 对应课题 11～13 | 原题意图的工程化解释，需导师确认 |
| A14 | 分拣用可配置站点/回流点模拟，不连接真实输送线 | 完成流程闭环 | 需导师确认站点模型 |

---

# 1. 里程碑与依赖关系

## 1.1 里程碑总表

| 编号 | 里程碑 | 覆盖课题 | 阶段目标 | 可演示效果 | 前置依赖 | 估算工时 |
|---|---|---:|---|---|---|---:|
| M0 | 网格视口 MVP | 1 | GDI+ 网格与视口变换 | 30×30 网格可缩放、平移 | 环境确认 | 12–18h |
| M1 | 单机器人运动与键控 | 2、3 | 建立仿真循环、单机器人运动与转向 | 自动移动；键盘前进/左转/右转 | M0 | 26–38h |
| M2 | 渲染引擎替换 | 4 | 用 SkiaSharp 替换 GDI+，保持显示行为一致 | 同一地图与机器人由 SkiaSharp 绘制 | M0、M1 | 10–16h |
| M3 | 寻路与单机任务 | 5、6 | Dijkstra、A*、设终点、路径跟随 | 点击目的地后机器人沿路径到达 | M1、地图模型 | 32–46h |
| M4 | 多机器人与管理 | 7、8 | 多机器人随机任务、冲突检测、管理 UI、产能 | 多机器人运行、状态列表、启停/增删/产能 | M3 | 36–54h |
| M5 | 地图持久化 | 9 | 地图 JSON 读写与加载校验 | 保存地图、重启加载、错误文件提示 | M0、地图模型 | 8–14h |
| M6 | 分拣和回流 | 10 | 分拣任务、站点与回流流程 | 机器人取任务、到站分拣、异常回流 | M4、M5 | 14–22h |
| M7 | HTTP WES/RCS | 11 | WES 独立提交任务，RCS 接收执行 | WES 提交任务，RCS 仿真端执行并可查询任务 | M6 | 18–28h |
| M8 | TCP/UDP 扩展 | 12 | 增加两类任务传输方式，复用同一任务入口 | 选择 HTTP/TCP/UDP 均可提交同类任务 | M7 | 18–28h |
| M9 | gRPC 状态查询 | 13 | WES 调用 gRPC 获取机器人状态列表 | WES 输出/展示机器人实时状态 | M7、状态快照 | 10–16h |

**估算说明：**以上是有其他语言基础、但首次接触 C#/WinForms 的学习型估算，包含学习、编码与基本调试，不包含导师环境差异、内部接口变更和不可预见的返工。总量约 184–280 小时；再留出集成与回归缓冲，整体建议按 200–300 小时规划。

## 1.2 拆解依据

- M0→M1 必须串行：机器人绘制、鼠标命中和运动都依赖统一的地图/视口坐标。
- M1→M2：先有稳定的绘制行为，再替换渲染实现；替换后对照相同验收用例。
- M3 必须建立在统一网格可通行规则上；Dijkstra 与 A* 共用地图与路径结果类型，但算法实现分开。
- M4 必须建立在单机器人路径执行之上，否则多机器人冲突没有可观察的路径意图。
- M5 可与 M3/M4 并行开发，但建议在 M6 前完成，因为分拣站点和障碍布局要持久化。
- M7 必须等任务模型稳定后再增加网络入口；HTTP/TCP/UDP 不得重复编写任务执行逻辑。
- M8、M9 可在 M7 的任务/机器人状态契约稳定后并行开发，但验收集成时逐项合入。

## 1.3 并行与串行建议

| 可并行工作 | 条件 | 不可并行的原因 |
|---|---|---|
| M3 算法单元测试与 M5 JSON 解析 | 两者使用已冻结的 `GridMap` 结构 | 地图字段未定前不应同时改模型 |
| M8 TCP 与 UDP 客户端/服务端实验 | 共用消息样例与任务处理入口 | 不得各自创建不同任务业务逻辑 |
| M9 proto 契约与 M8 协议实验 | `RobotSnapshot` 字段已稳定 | 状态字段频繁改动会导致生成代码反复更新 |
| 界面美化与算法实现 | 功能接口稳定后 | 视觉打磨不能阻塞核心闭环 |

每个里程碑结束都要保留一份可运行标签/提交，并执行：启动检查、地图回归、已有机器人操作回归、路径/调度回归（按阶段）、异常边界回归。

---

# 2. 13 项子任务卡

> 原始课题文字按任务单原样保留。下方任务解释是本方案的工程化落地，不改变原题含义。

## 课题 1：GDI+ 网格绘制

**原文：**`1、 用Graphic绘制图形，30×30网格，每个网格对应的真实物理尺寸是0.55米，可缩放，可移动 知识点：Windows GDI+ 绘图机制`

**目标与验收：**在 WinForms 窗体绘制 30×30 网格；鼠标滚轮缩放、按住中键或空格+左键平移；窗口遮挡/恢复后无残影；缩放后点击网格能返回正确 row/col。此阶段不画机器人。

**依赖：**Windows、WinForms 项目、目标框架确认。

**知识点：**GDI+ 是 Windows 的二维绘图 API；本项目在 `MainForm.OnPaint(PaintEventArgs e)` 中调用 `Graphics.DrawLine/DrawRectangle`；设备坐标与世界坐标通过 `ViewTransform` 转换。最小验证：

```csharp
protected override void OnPaint(PaintEventArgs e)
{
    base.OnPaint(e);
    using var pen = new Pen(Color.LightGray, 1);
    for (int i = 0; i <= 30; i++)
    {
        float p = i * 20;
        e.Graphics.DrawLine(pen, p, 0, p, 600);
        e.Graphics.DrawLine(pen, 0, p, 600, p);
    }
}
```

**实现要点/坑：**禁止用 `CreateGraphics()` 做持久绘制；网格物理尺寸 0.55m 不等于屏幕像素，必须通过比例尺转换；缩放围绕鼠标所在世界点进行，平移只修改视口偏移；绘制资源及时释放。

**验收演示：**启动→显示 30×30 网格→滚轮放大/缩小→拖动地图→最小化恢复→网格仍完整且无残影；随机点选格子，状态栏显示正确行列。

**工时/难度：**12–18h；难度 2/5；主要风险是坐标变换和 WinForms 重绘时机。

## 课题 2：单机器人运动

**原文：**`2、 在网格的基础上，加入单个机器人，机器人沿着网格移动，机器人的速度和加速度可调，默认为1.5米/秒 知识点：多线程，动画实现原理，定时器`

**目标与验收：**加入单个机器人图形和运动状态；机器人沿预设测试路线移动；速度、加速度可调整；默认目标/最大线速度为 1.5m/s。加速度具体默认值不从题目臆造，先做配置项。

**依赖：**课题 1 的世界坐标与视口变换。

**知识点：**工作线程负责推进仿真状态；固定步长更新位置；UI 定时刷新只读快照。类/方法：`SimulationEngine.RunLoop()`、`RobotMotion.Update(deltaSeconds)`、`MainForm.RefreshTimer_Tick()`。最小验证：

```csharp
public static double Advance(double position, double speed, double dt)
{
    if (dt <= 0) throw new ArgumentOutOfRangeException(nameof(dt));
    return position + speed * dt;
}
// 1.5 m/s × 0.5 s = 0.75 m
Debug.Assert(Math.Abs(Advance(0, 1.5, 0.5) - 0.75) < 1e-9);
```

**实现要点/坑：**使用真实 `deltaSeconds`，不能假设线程每次准时唤醒；运动到路径节点时限制单步位移，避免越过终点；仿真线程不得直接改控件；暂停/停止要支持取消和资源释放。

**验收演示：**开始→机器人沿测试直线移动→调整速度后速度变化→调整加速度后加速过程变化→暂停/恢复；显示当前位置、速度和仿真步数。

**工时/难度：**18–26h；难度 3/5；主要风险是线程边界、时间步长和动画抖动。

## 课题 3：键盘控制

**原文：**`3、 使用键盘控制机器人在地图上的移动，三种控制方式：前进，左转和右转 知识点：多线程，人机交互，Winform事件`

**目标与验收：**键盘控制选中机器人：前进、左转、右转；不增加四向平移键。默认左/右转 90°，前进到朝向上的相邻网格中心；遇边界或障碍时拒绝移动并提示。

**依赖：**课题 2 的机器人位置、朝向和仿真命令通道。

**知识点：**WinForms 事件接收键盘输入；事件处理器只投递命令；仿真线程处理命令。类/方法：`MainForm.OnKeyDown()`、`ConcurrentQueue<SimulationCommand>`、`Robot.ApplyCommand()`。最小验证：

```csharp
public enum Heading { North, East, South, West }
public static Heading TurnLeft(Heading heading) =>
    (Heading)(((int)heading + 3) % 4);
public static Heading TurnRight(Heading heading) =>
    (Heading)(((int)heading + 1) % 4);
Debug.Assert(TurnLeft(Heading.East) == Heading.North);
```

**实现要点/坑：**窗体必须获得键盘焦点；长按是否连续前进需明确，第一版按键按下触发一次；输入频率高时可合并重复前进命令；转向和移动统一由仿真线程串行执行。

**验收演示：**选中机器人→按前进→移动一格；按左转/右转→朝向改变 90°；面向墙体前进→位置不变并收到阻挡反馈。

**工时/难度：**8–12h；难度 2/5；主要风险是键盘焦点和 UI/仿真线程竞争。

## 课题 4：SkiaSharp 替换 GDI+

**原文：**`4、 用SkiaSharp替换Graphic 知识点：SkiaSharp`

**目标与验收：**保留原有网格、机器人、缩放、平移和命中测试行为，用 SkiaSharp 完成渲染；GDI+ 实现保留在历史版本或可切换测试分支，不把课题 1 直接跳过。

**依赖：**课题 1～3 已有稳定渲染输入和画面基准。

**知识点：**SkiaSharp 是 Skia 图形库的 .NET 绑定；本项目由 `SkiaRenderer.DrawScene()` 绘制地图和机器人；仅在出现第二种渲染实现时引入 `IMapRenderer`。最小验证：

```csharp
using var bitmap = new SKBitmap(300, 300);
using var canvas = new SKCanvas(bitmap);
using var paint = new SKPaint { Color = SKColors.Gray, StrokeWidth = 1 };
canvas.DrawLine(0, 0, 300, 300, paint);
canvas.Flush();
```

**实现要点/坑：**选择与目标框架匹配的 WinForms SkiaSharp 控件/包版本；统一复用世界坐标与视口矩阵；`SKPaint/SKBitmap/SKSurface` 等资源按生命周期释放；对比两套渲染的像素尺寸、线宽和 DPI 行为。

**验收演示：**启动 SkiaSharp 版本→重复 M0/M1 的缩放、平移、机器人运动用例→结果与 GDI+ 行为一致。

**工时/难度：**10–16h；难度 3/5；主要风险是控件包兼容、资源释放和坐标矩阵差异。

## 课题 5：Dijkstra 与 A* 寻路

**原文：**`5、 实现迪杰斯特拉寻路算法和A*寻路算法，重点理解和实现A*算法，迪杰斯特拉算法只是A*的基础版本。知识点  ：寻路算法`

**目标与验收：**分别实现 Dijkstra 和 A*；相同地图、起点、终点、代价规则下均能返回合法最短路径；记录扩展节点数和耗时，展示差异。

**依赖：**地图障碍模型、网格坐标和通行性判断。

**知识点：**Dijkstra 按已知路径代价扩展；A* 使用 `f=g+h` 排序；四方向单位代价时曼哈顿距离是可采纳启发函数。方法：`Dijkstra.FindPath()`、`AStar.FindPath()`、`GridMap.GetNeighbors()`。最小验证：

```csharp
static int Manhattan(int row, int col, int goalRow, int goalCol) =>
    Math.Abs(row - goalRow) + Math.Abs(col - goalCol);
Debug.Assert(Manhattan(1, 2, 4, 6) == 7);
// 四方向、每步代价 1 时，曼哈顿距离不会高估真实最短距离。
```

**实现要点/坑：**不可通行起点/终点直接返回失败；优先队列需考虑目标框架是否内置 `PriorityQueue`，不支持时实现小型二叉堆；不能只比较耗时，要记录扩展节点和路径代价；相同代价可能有多条最短路径。

**验收演示：**选择起终点→分别运行两算法→显示路径、总代价、扩展节点数；增加障碍后重新运行；断言两算法路径总代价一致。

**工时/难度：**20–28h；难度 4/5；主要风险是优先队列、父节点回溯和边界条件。

## 课题 6：单机器人目的地与路径执行

**原文：**`6、 手动给单个机器人设置目的地，通过算法计算路径，并移动 知识点：高级人机交互，物理仿真`

**目标与验收：**鼠标点选可通行目标格；调用路径算法；路径可视化；机器人沿路径节点移动，到达后状态变为 Idle/Completed。

**依赖：**课题 2 的运动模型、课题 5 的路径算法、课题 1 的屏幕/网格坐标映射。

**知识点：**命中测试将屏幕点转换为网格坐标；路径跟随将相邻网格中心转换为世界坐标位移。方法：`ViewTransform.ScreenToCell()`、`Robot.SetPath()`、`RobotMotion.FollowPath()`。最小验证：

```csharp
public static double Distance(double x1, double y1, double x2, double y2)
{
    double dx = x2 - x1, dy = y2 - y1;
    return Math.Sqrt(dx * dx + dy * dy);
}
Debug.Assert(Math.Abs(Distance(0, 0, 3, 4) - 5) < 1e-9);
```

**实现要点/坑：**点击到障碍或边界外要拒绝；规划失败不清空上一条有效路径（除非用户主动取消）；运动途中目标改变时取消旧路径并重新规划；到达判定使用距离阈值，不用浮点数直接相等。

**验收演示：**点击可达目标→出现路径→机器人沿路径移动并到达；点击障碍格→提示不可达；增加障碍→重算路径或明确报告无路。

**工时/难度：**12–18h；难度 3/5；主要风险是连续坐标与离散路径切换。

## 课题 7：多机器人随机运行

**原文：**`7、 多个机器人随机跑 知识点：交通控制，碰撞检测`

**目标与验收：**同时运行多台机器人，随机生成可达目的地；任何时刻不允许两台机器人占据同一格或发生对向交换；冲突时等待或重规划。

**依赖：**课题 5～6 的寻路和路径执行。

**知识点：**碰撞检测检查下一步目标格与边交换；交通控制通过预约表协调移动。方法：`TrafficCoordinator.ResolveIntents()`、`ReservationTable.TryReserve()`。最小验证：

```csharp
static bool IsSwap((int r, int c) a, (int r, int c) b,
                   (int r, int c) nextA, (int r, int c) nextB) =>
    a == nextB && b == nextA;
Debug.Assert(IsSwap((0, 0), (0, 1), (0, 1), (0, 0)));
```

**实现要点/坑：**先收集所有移动意图，再统一裁决；不能遍历机器人时直接边更新边判断；随机种子固定以便复现；无可达目标要跳过并计数；等待优先级要避免饥饿。

**验收演示：**添加多台机器人→启动随机任务→运行指定时长→显示冲突拦截、等待、重规划计数；日志中无非法占格/边交换。

**工时/难度：**24–36h；难度 5/5；主要风险是同时移动决策和死锁恢复。

## 课题 8：机器人管理 UI

**原文：**`8、 多机器人的管理：删除和添加、加入机器人的状态列表。加入启动和停止。加入产能显示 知识点：Winform各个主要控件的使用`

**目标与验收：**支持添加、删除、选择、启动、暂停/停止机器人；状态列表显示 ID、位置、朝向、状态、当前任务；展示产能。

**依赖：**课题 7 的多机器人集合与状态快照。

**知识点：**WinForms DataGridView/按钮/ComboBox 等控件；UI 事件提交命令，状态快照更新列表。方法：`AddRobotButton_Click()`、`BindRobotRows(snapshot)`。最小验证：

```csharp
var table = new DataTable();
table.Columns.Add("RobotId", typeof(string));
table.Columns.Add("State", typeof(string));
table.Rows.Add("R001", "Idle");
Debug.Assert(table.Rows.Count == 1);
```

**实现要点/坑：**列表只展示快照，不直接持有可变 Robot 对象；删除运行中机器人先走安全停止/移除流程；0 台机器人时启停和产能显示有定义；产能口径固定为单位仿真时间内完成的任务数。

**验收演示：**添加两台→状态列表出现→启动→暂停单台/全局→删除空闲机器人→查看完成任务数和 tasks/min。

**工时/难度：**12–18h；难度 3/5；主要风险是列表刷新频率和选中项失效。

## 课题 9：地图 JSON 文件

**原文：**`9、 设计地图文件，实现读取和地图载入 知识点：JSON，文件读写，数据结构`

**目标与验收：**支持地图保存、打开、加载；保存障碍物、尺寸、单格物理尺寸、站点和机器人初始位置；非法文件给出可读错误。

**依赖：**稳定的 `GridMap`、障碍物、站点模型。

**知识点：**JSON 将对象序列化为文本；方法：`MapFileService.Save()`、`Load()`、`Validate()`。最小验证：

```csharp
var json = "{\"rows\":30,\"columns\":30}";
using var doc = JsonDocument.Parse(json);
int rows = doc.RootElement.GetProperty("rows").GetInt32();
Debug.Assert(rows == 30);
```

**实现要点/坑：**文件需带 `schemaVersion`；先反序列化到数据对象，再集中校验；加载失败不得覆盖当前有效地图；机器人初始位置不能重叠或落在障碍上；路径和运行时状态不写入地图文件。

**验收演示：**编辑障碍/站点→保存→关闭重开→加载→布局一致；手动破坏 JSON 或写入越界坐标→展示错误并保留当前地图。

**工时/难度：**8–14h；难度 2/5；主要风险是数据校验和版本兼容。

## 课题 10：简单分拣与回流

**原文：**`10、 实现简单的分拣 知识点：回流，分拣任务`

**目标与验收：**生成带类别/目标站点的分拣任务；机器人执行取货点→分拣站；模拟站点成功或拒收；拒收任务进入回流点后按规则重试或失败。

**依赖：**地图站点、路径规划、多机器人调度、地图加载。

**知识点：**任务状态机管理分拣生命周期；回流是任务状态和目标点的变化，不是无限循环。方法：`SortingTaskService.Assign()`、`CompleteAtStation()`、`ReturnToBuffer()`。最小验证：

```csharp
enum SortState { Created, Assigned, Executing, Returning, Completed, Failed }
static bool CanReturn(SortState state) =>
    state == SortState.Executing;
Debug.Assert(CanReturn(SortState.Executing));
Debug.Assert(!CanReturn(SortState.Completed));
```

**实现要点/坑：**每个任务有唯一 TaskId；回流次数设置上限；分拣站类别匹配规则可配置；任务完成与产能计数只能记一次；站点布局属于教学假设，需导师确认。

**验收演示：**创建任务→分配机器人→送达正确站点→完成计数增加；模拟拒收→转回流点→重试或达到上限后失败。

**工时/难度：**14–22h；难度 4/5；主要风险是任务状态重复推进和机器人/任务关联。

## 课题 11：HTTP 仿真 WES/RCS

**原文：**`11、 制作一个仿真WES，通过HTTP给简易RCS发送任务并执行 知识点：HTTP服务端和客户端`

**目标与验收：**WES 作为独立进程提交分拣任务；RCS 接收请求并调用既有任务应用服务，分配机器人执行。RCS 端可查询任务状态。

**依赖：**课题 10 的任务模型和统一任务入口。

**知识点：**HTTP 请求/响应通过方法、路径、状态码和 JSON 契约交互；方法：`TaskController.Submit()`、`TaskApplicationService.SubmitTask()`。最小验证：

```csharp
using var client = new HttpClient();
var response = await client.GetAsync("http://127.0.0.1:5000/health");
response.EnsureSuccessStatusCode();
string body = await response.Content.ReadAsStringAsync();
Debug.Assert(body.Contains("ok"));
```

**实现要点/坑：**WES 和 RCS 分开进程；绑定本机回环地址；任务提交接口返回“已接收”而非“已完成”；以 TaskId 去重；网络线程只投递命令，不直接修改仿真状态。

**验收演示：**启动 RCS→启动 WES→提交任务→RCS 日志显示接收→机器人执行→WES 查询任务最终状态。

**工时/难度：**18–28h；难度 4/5；主要风险是服务宿主、请求校验和异步任务状态。

## 课题 12：TCP 与 UDP 任务发送

**原文：**`12、 任务发送加入UDP和TCP通信方式 知识点：UDP和TCP`

**目标与验收：**在 HTTP 方式保留的基础上增加 TCP、UDP 任务发送；三种协议最终调用同一个任务处理服务；WES 可选择协议提交同一类任务。

**依赖：**课题 11 的稳定任务契约和业务入口。

**知识点：**TCP 是可靠、有序字节流，需自定义消息边界；UDP 是无连接数据报，不保证送达/顺序/不重复。方法：`TcpTaskServer.HandleClientAsync()`、`UdpTaskServer.ReceiveLoopAsync()`。最小验证：

```csharp
byte[] payload = Encoding.UTF8.GetBytes("{\"type\":\"PING\"}\n");
using var client = new TcpClient();
await client.ConnectAsync("127.0.0.1", 5100);
using NetworkStream stream = client.GetStream();
await stream.WriteAsync(payload, 0, payload.Length);
```

**实现要点/坑：**TCP 一次 Receive 不等于一条完整消息，第一版可用 UTF-8 单行 JSON + 换行分帧；UDP 需 MessageId、ACK、超时重试、TaskId 去重和报文大小限制；ACK 表示已接收，不代表任务完成；不得自动跨协议重试同一任务而造成重复。

**验收演示：**分别选择 HTTP/TCP/UDP 提交任务；检查三者任务状态与执行结果一致；断开 TCP、模拟 UDP 丢包/重复报文，验证重连、重试和去重。

**工时/难度：**18–28h；难度 4/5；主要风险是 TCP 分帧和 UDP 的可靠性补偿。

## 课题 13：gRPC 获取机器人状态

**原文：**`13、 WES通过gRPC获取机器人状态列表 知识点：gRPC`

**目标与验收：**WES 通过 gRPC 单次请求获取机器人状态列表；展示 RobotId、位置、朝向、状态、当前任务和更新时间。

**依赖：**稳定的 `RobotSnapshot` 与 RCS 服务宿主；建议 M7 后开始。

**知识点：**gRPC 使用 Protocol Buffers 定义服务和消息；第一版用 Unary RPC。方法：`RobotStatusService.GetRobotStates()`、WES `GrpcChannel` 客户端调用。最小验证：

```proto
syntax = "proto3";
service RobotStatus {
  rpc GetRobotStates (Empty) returns (RobotStates);
}
message Empty {}
message RobotStates { repeated RobotState items = 1; }
message RobotState { string robot_id = 1; string state = 2; }
```

**实现要点/坑：**proto 字段编号发布后不能随意复用；gRPC 查询只读快照，不阻塞仿真线程；超时、服务不可用要有错误提示；不要为本课题提前做双向流。

**验收演示：**RCS 启动并运行多台机器人→WES 调用 gRPC→得到与 RCS 状态列表一致的数据；停止 RCS→WES 显示可理解的连接错误。

**工时/难度：**10–16h；难度 3/5；主要风险是 .NET 目标框架和 gRPC 包/宿主兼容。

---

# 3. 整体架构与线程模型

## 3.1 逻辑分层

采用四个逻辑区域，不等于第一天就创建四个工程：

1. **表现层（Presentation）**：WinForms 控件、绘图、鼠标/键盘事件。
2. **仿真核心（Simulation Core）**：地图、机器人状态、运动、路径规划、交通控制、分拣任务。
3. **应用服务（Application Services）**：任务提交、任务查询、机器人状态快照、命令编排。
4. **通信适配（Communication）**：HTTP、TCP、UDP、gRPC 的协议解析和应答。

依赖方向：表现层/通信层调用应用服务；应用服务操作仿真核心；仿真核心不依赖 WinForms 和网络协议。

```mermaid
flowchart TB
    UI[WinForms 表现层\n绘制 / 键盘 / 鼠标 / 管理列表]
    WES[WES 客户端\n任务创建 / 协议选择 / 状态查询]
    HTTP[HTTP 入口]
    TCP[TCP 入口]
    UDP[UDP 入口]
    GRPC[gRPC 状态查询]
    APP[应用服务\n任务提交 / 查询 / 状态快照]
    CORE[仿真核心\n地图 / 机器人 / 运动 / 寻路 / 调度 / 分拣]
    UI --> CORE
    WES --> HTTP
    WES --> TCP
    WES --> UDP
    WES --> GRPC
    HTTP --> APP
    TCP --> APP
    UDP --> APP
    GRPC --> APP
    APP --> CORE
```

## 3.2 建议解决方案项目划分

| 项目 | 创建时机 | 职责 | 不负责 |
|---|---|---|---|
| `RobotSim.Core` | M0 创建 | 地图、机器人、运动、算法、交通、分拣；不依赖 UI/网络 | 控件、Socket、HTTP |
| `RobotSim.WinForms` | M0 创建 | RCS 仿真可视化界面、输入、管理列表；持有仿真引擎实例 | 算法细节、协议解析 |
| `RobotSim.Contracts` | M7 创建 | WES/RCS 跨进程请求/响应 DTO、协议版本和 proto 文件 | 任务执行业务逻辑 |
| `RobotSim.Wes` | M7 创建 | 独立 WES 客户端，创建/发送任务；M9 调用 gRPC 查状态 | 直接修改 RCS 内存对象 |

为控制复杂度，第一阶段只建 `Core` 与 `WinForms`。M7 出现真实进程边界后再建 `Contracts` 和 `Wes`。RCS 服务端先作为 WinForms 仿真进程中的宿主能力运行，方便观察执行；如导师要求无 UI 服务，再把服务宿主抽为独立进程，但继续复用 Core，不重写仿真。

**宿主技术的选择门槛：**如果确认采用现代 .NET，可评估在 WinForms 进程中启动 ASP.NET Core/Kestrel，集中承载 HTTP 与 gRPC；TCP/UDP 使用独立 Socket 循环。窗体关闭时统一停止 Web Host、Socket 服务和仿真循环。如果公司环境是旧版 .NET Framework，不能直接照搬现代 .NET 的 Kestrel/gRPC 示例；应先做兼容性验证，再决定 HTTP 使用何种宿主、gRPC 是否单独使用受支持的服务进程。无论宿主怎么调整，协议入口都只调用同一任务应用服务。

## 3.3 UI 与仿真关系

- UI 输入：键盘、鼠标、按钮、WES 请求均转换为命令。
- 仿真线程：唯一拥有并修改可变机器人/地图运行状态的线程。
- UI 显示：仿真线程发布只读快照；UI 定时读取快照并绘制。
- 网络处理：只做协议解析、校验和命令投递；不直接改 Robot 对象。

## 3.4 线程模型

建议两个主要执行循环：仿真固定步长循环 + UI 渲染循环；网络服务使用异步 I/O，不自行操作仿真状态。

```mermaid
flowchart LR
    KEY[键盘 / 鼠标 / 按钮] --> Q[线程安全命令队列]
    HTTP[HTTP/TCP/UDP 请求] --> Q
    Q --> SIM[仿真工作线程\n固定步长 50ms]
    SIM --> STATE[只读状态快照]
    STATE --> TIMER[UI Timer\n约 30FPS]
    TIMER --> PAINT[OnPaint / Skia 绘制]
```

**建议参数：**仿真步长 `dt = 0.05s`（20Hz），UI 刷新约 30FPS（33ms）。二者独立：仿真步长服务运动/碰撞/调度一致性；渲染频率服务视觉流畅度。参数需配置化，最终以导师要求和压测结果为准。

**时间差处理：**记录每次循环实际经过时间；使用固定步长累加器推进若干个仿真 tick；单次循环最多补算有限 tick（例如 5 次），超过上限则记录过载并丢弃过量积压，避免 UI/系统卡顿后无限追赶。该上限是保护策略，不代表模拟真实时间完全不丢失。

**跨线程规则：**

- `ConcurrentQueue<SimulationCommand>` 用于 UI/网络线程到仿真线程的命令传递。
- 快照采用复制后的只读数据对象；不要把可变 `Robot` 列表直接交给 UI。
- UI 线程读取快照后再更新控件；不得跨线程调用控件属性。
- 仿真循环由 `CancellationToken` 或明确停止信号结束；窗体关闭时停止服务、停止仿真，再释放资源。

**定时器选择：**仿真循环推荐 `Stopwatch + Task/线程循环 + 延迟等待`，避免将 UI Timer 当作精确定时器；UI 刷新用 WinForms Timer，因为它在 UI 消息循环中触发，适合刷新显示。目标框架未定时，避免依赖仅新版本 .NET 才有的 API。

## 3.5 绘图、坐标变换与 DPI

坐标关系：

- 网格坐标 `(row, col)`。
- 世界坐标 `(xMeters, yMeters)`，单位 m。
- 屏幕坐标 `(screenX, screenY)`，单位 DIP/像素（具体与控件 DPI 模式相关）。

缩放和平移集中在 `ViewTransform`：

`screenX = offsetX + xMeters × pixelsPerMeter × zoom`  
`screenY = offsetY + yMeters × pixelsPerMeter × zoom`

缩放围绕鼠标锚点：先求锚点对应世界坐标，再变更 zoom，最后调整 offset，使锚点在屏幕上的位置不变。高 DPI 下线宽、字体和控件尺寸按 DPI 策略处理；不能把 0.55m 直接当 0.55px。

**渲染替换策略：**课题 1 先直接使用 GDI+；课题 4 出现第二套实现时再定义 `IMapRenderer`，例如 `DrawMap()`、`DrawRobots()`。视口变换和场景数据不放在渲染器内，避免替换后重写缩放/命中测试。

---

# 4. 数据模型与关键约定

## 4.1 坐标与单位

地图左上角为世界坐标原点；每格 `cellSizeMeters = 0.55`。

- 网格中心世界坐标：`x = (col + 0.5) × cellSizeMeters`，`y = (row + 0.5) × cellSizeMeters`。
- 世界坐标转列：`col = floor(x / cellSizeMeters)`。
- 世界坐标转行：`row = floor(y / cellSizeMeters)`。
- 屏幕坐标先经 ViewTransform 逆变换到世界坐标，再转换为 row/col。
- 地图有效范围：`0 ≤ row < rows` 且 `0 ≤ col < columns`。

越界坐标返回失败，不自动 Clamp 到边缘，避免鼠标点出地图后误选边缘格。

## 4.2 参数配置

| 参数 | 建议初始值 | 说明 |
|---|---:|---|
| Rows / Columns | 30 / 30 | 原题明确；未来可扩展 |
| CellSizeMeters | 0.55 | 原题明确 |
| DefaultMaxSpeedMps | 1.5 | 原题默认速度；需明确是目标速度还是上限 |
| DefaultAccelerationMps2 | 待导师确认 | 可配置，不擅自设值 |
| SimulationStepSeconds | 0.05 | 教学仿真初始步长 |
| RenderIntervalMs | 33 | 约 30FPS |
| TurnAngleDegrees | 90 | 暂定 |
| NeighborMode | FourWay | 暂定 |
| MaxReturnAttempts | 2 | 教学回流上限候选值，需确认 |
| TcpPort/UdpPort/HttpPort/GrpcPort | 配置文件 | 不写死在代码中 |

## 4.3 核心数据对象

```csharp
public sealed class GridMap
{
    public int Rows { get; init; }
    public int Columns { get; init; }
    public double CellSizeMeters { get; init; }
    public bool[,] Blocked { get; init; }
    public bool IsWalkable(int row, int col) { /* bounds + obstacle check */ }
}

public sealed class Robot
{
    public string RobotId { get; init; }
    public GridPosition GridPosition { get; set; }
    public WorldPosition WorldPosition { get; set; }
    public Heading Heading { get; set; }
    public double SpeedMps { get; set; }
    public double AccelerationMps2 { get; set; }
    public RobotState State { get; set; }
    public string? CurrentTaskId { get; set; }
    public IReadOnlyList<GridPosition> Path { get; set; }
}
```

以上为结构示意。`GridPosition`、`WorldPosition` 建议用不可变值对象；机器人运行状态由仿真线程独占修改。对外只发布 `RobotSnapshot`，避免外部拿到可变实体。

**机器人状态：**

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Moving: 收到有效路径/前进命令
    Moving --> Waiting: 下一格被占用/预约失败
    Waiting --> Moving: 冲突解除
    Moving --> Idle: 到达目标
    Moving --> Paused: 单机暂停
    Waiting --> Paused: 单机暂停
    Paused --> Moving: 恢复且仍有路径
    Paused --> Idle: 取消任务
    Idle --> Faulted: 发现不可恢复错误
    Moving --> Faulted: 运动状态非法
    Waiting --> Faulted: 超过恢复策略上限
    Faulted --> Idle: 人工复位
```

状态边界：`Paused` 是机器人级暂停；全局仿真暂停是引擎时钟停止，不应逐一篡改所有机器人的状态。全局 Stop 是取消当前仿真会话/清空或保留状态的操作，需要在 UI 上区分“停止运动”和“重置仿真”。

## 4.4 地图文件结构

### JSON Schema 草案

```json
{
  "$schema": "https://json-schema.org/draft/2020-12/schema",
  "title": "RobotSimMap",
  "type": "object",
  "required": ["schemaVersion", "mapId", "rows", "columns", "cellSizeMeters", "blockedCells"],
  "properties": {
    "schemaVersion": { "type": "integer", "minimum": 1 },
    "mapId": { "type": "string", "minLength": 1 },
    "rows": { "type": "integer", "minimum": 1, "maximum": 500 },
    "columns": { "type": "integer", "minimum": 1, "maximum": 500 },
    "cellSizeMeters": { "type": "number", "exclusiveMinimum": 0 },
    "blockedCells": { "type": "array", "items": { "$ref": "#/$defs/cell" } },
    "stations": { "type": "array", "items": { "$ref": "#/$defs/station" } },
    "initialRobots": { "type": "array", "items": { "$ref": "#/$defs/robot" } }
  },
  "$defs": {
    "cell": { "type": "object", "required": ["row", "col"], "properties": { "row": { "type": "integer", "minimum": 0 }, "col": { "type": "integer", "minimum": 0 } } },
    "station": { "type": "object", "required": ["stationId", "row", "col", "category"], "properties": { "stationId": { "type": "string" }, "row": { "type": "integer", "minimum": 0 }, "col": { "type": "integer", "minimum": 0 }, "category": { "type": "string" } } },
    "robot": { "type": "object", "required": ["robotId", "row", "col", "heading"], "properties": { "robotId": { "type": "string" }, "row": { "type": "integer", "minimum": 0 }, "col": { "type": "integer", "minimum": 0 }, "heading": { "enum": ["North", "East", "South", "West"] } } }
  }
}
```

### 示例地图

```json
{
  "schemaVersion": 1,
  "mapId": "training-map-001",
  "rows": 30,
  "columns": 30,
  "cellSizeMeters": 0.55,
  "blockedCells": [
    { "row": 5, "col": 8 },
    { "row": 5, "col": 9 },
    { "row": 6, "col": 9 }
  ],
  "stations": [
    { "stationId": "SORT-A", "row": 2, "col": 25, "category": "A" },
    { "stationId": "RETURN-1", "row": 27, "col": 25, "category": "RETURN" }
  ],
  "initialRobots": [
    { "robotId": "R001", "row": 1, "col": 1, "heading": "East" }
  ]
}
```

加载校验：尺寸合法；障碍/站点/机器人坐标在边界内；站点与障碍不重叠；机器人初始位置可通行且互不重叠；ID 不重复；未知 `schemaVersion` 明确拒绝或走迁移逻辑。加载失败时保留当前有效地图，不执行半加载。

## 4.5 核心方法签名（候选）

```csharp
public interface IPathfinder
{
    PathResult FindPath(GridMap map, GridPosition start, GridPosition goal);
}

public sealed class SimulationEngine
{
    public void Enqueue(SimulationCommand command);
    public SimulationSnapshot GetLatestSnapshot();
    public Task RunAsync(CancellationToken cancellationToken);
}

public sealed class TaskApplicationService
{
    public SubmitTaskResult SubmitTask(CreateTaskRequest request);
    public TaskStatusResult GetTaskStatus(string taskId);
}

public sealed class RobotStatusQueryService
{
    public IReadOnlyList<RobotSnapshot> GetRobotSnapshots();
}
```

只保留真正需要跨模块调用的方法。若工程使用较旧 C# 版本，不支持 `init`、nullable reference 等语法，应按目标框架调整，不为使用新语法而升级公司环境。

---

# 5. 路径规划与交通调度

## 5.1 网格寻路规则

第一版采用四邻接：上、下、左、右；每一步代价为 1。禁止对角移动，避免机器人“切角”穿过障碍物。

| 维度 | Dijkstra | A* |
|---|---|---|
| 排序代价 | `g(n)` | `f(n)=g(n)+h(n)` |
| 启发函数 | 无 | 四方向用曼哈顿距离 |
| 最短性 | 非负边权时保证 | 启发函数可采纳且一致时保证 |
| 搜索范围 | 通常向各方向扩散 | 目标方向性更强，常减少扩展节点 |
| 本项目用途 | 基准算法、验证最短代价 | 重点算法、机器人目的地规划 |

**验证实验：**准备三张固定地图：空旷地图、中央墙体带缺口地图、狭窄通道地图。对相同起终点运行两算法，记录 `expandedNodes`、`pathCost`、`elapsedMs`。两算法应返回相同最短路径代价；A* 的扩展节点通常更少，但不承诺每张地图都更少。若地图中存在多条等长路径，具体路径形状可不同。

**关键细节：**

- Open 集按优先级弹出；Close 集避免重复展开。
- 维护 `cameFrom`，终点回溯到起点。
- Dijkstra 使用 `g`；A* 使用 `g+h`；不能通过同一方法只换名字冒充两种实现。
- 对重复入队采用“弹出时检查是否过期”或 decrease-key 策略。
- 起点=终点时返回包含一个节点的路径；不可达返回明确失败码；起终点在障碍上直接拒绝。

## 5.2 路径跟随与运动

路径是格子中心序列：`P0 → P1 → ... → Pn`。运动器只跟踪当前目标节点 `Pi+1`；每个仿真 tick 根据 `dt`、当前速度、加速度算本次可移动距离，使用 `min(可移动距离, 到目标距离)` 截断，避免越过节点。到达节点后切换下一个节点；所有节点完成后置为 Completed/Idle。

简化运动公式：

- `vNext = min(vCurrent + acceleration × dt, maxSpeed)`。
- `distance = vCurrent × dt + 0.5 × acceleration × dt²`（需按是否加速/减速完善）。
- 方向向量为 `(target - current) / distanceToTarget`。
- 若剩余距离小于本步移动距离，直接吸附到节点中心并推进节点索引。

若后续要求减速停车，可增加目标点减速曲线；首版不模拟轮式底盘转弯半径。

## 5.3 多机器人交通控制

### 第一版策略

使用**确定性优先级 + 下一格预约 + 等待 + 超时重规划**。目的不是最优吞吐，而是先实现安全、可复现、可演示的冲突处理。

每个仿真 tick 分四步：

1. 收集所有 Moving 机器人的下一格移动意图，不立即更新位置。
2. 按优先级排序：等待时间越长优先级越高；相同等待时间按 RobotId 固定排序。
3. 依次检查目标格占用、同一目标格预约、对向边交换；通过者获得本 tick 移动许可。
4. 统一提交移动结果；未通过者进入 Waiting，累计等待时间；超过阈值后重规划或选择安全等待点。

### 冲突规则

| 冲突 | 判定 | 第一版处理 |
|---|---|---|
| 同格冲突 | 两台机器人目标格相同 | 优先级高者预约，其他等待 |
| 对向交换 | A: X→Y，同时 B: Y→X | 两者均禁止本 tick 交换；按优先级安排一方先行或双方等待 |
| 前方占用 | 目标格被静止机器人占据 | 等待，不得穿越 |
| 连续等待 | 超过配置阈值 | 重新规划；保留等待时间优先级 |
| 死锁 | 等待关系构成环，或系统长时间无移动但仍有任务 | 触发死锁检测；选择低优先级机器人退让/重新规划 |
| 目标不可达 | A*/Dijkstra 返回失败 | 任务标记 Blocked/Failed，不无限重试 |

### 死锁第一版定义

建立 Wait-For Graph：若机器人 A 的下一格被机器人 B 占据，记 A→B。检测有向环；发现环后选取优先级最低/等待时间较短的机器人作为让行者，撤销其当前路径并规划至最近安全等待格，再重试目标路径。若地图不存在安全等待格，则进入人工处理状态并记录原因。

**注意：**如果第一版只做“所有当前占用格均不可进入”的保守规则，吞吐会下降但逻辑简单、安全性容易证明；后续再考虑允许机器人同 tick 连锁离开和进入。不要在第一个版本同时实现复杂的时间扩展预约算法。

## 5.4 随机任务与可复现性

- 使用可配置随机种子；同种子、同地图、同参数应产生相同任务序列。
- 随机目标必须满足可通行、非当前格、与机器人/站点规则兼容。
- 随机目的地不可达时计数并重抽有限次数，超出次数标记无任务，不死循环。
- 记录每台机器人完成数、等待 tick、重规划次数和冲突拦截次数。

## 5.5 分拣与回流流程

教学模型将分拣流程抽象成任务状态，而不是模拟真实输送线 PLC：

```mermaid
flowchart TD
    A[创建分拣任务] --> B[分配机器人]
    B --> C[前往取货点]
    C --> D[前往目标分拣站]
    D --> E{类别匹配/站点接收?}
    E -->|是| F[Completed / 产能+1]
    E -->|否| G[Returning]
    G --> H[前往回流缓冲点]
    H --> I{回流次数达到上限?}
    I -->|否| B
    I -->|是| J[Failed / 人工处理]
```

任务状态：`Created → Assigned → Executing → Completed`；拒收时 `Executing → Returning → Assigned`；超过重试上限 `Returning → Failed`。任务必须有唯一 TaskId、回流次数、当前机器人、源点、目标站点、创建时间和完成时间。

产能口径建议：`完成任务数 / 仿真运行分钟数`，同时显示累计完成数。只有首次进入 Completed 时计数，回流重试不能重复计产能。

---

# 6. WES/RCS 通信设计

## 6.1 角色与数据流

- **WES（Warehouse Execution System，仓库执行系统仿真端）**：生成分拣任务、选择协议、提交任务、查询任务状态和机器人状态。
- **RCS（Robot Control System，机器人控制系统仿真端）**：接收任务、校验任务、调用任务服务、分配机器人并推进仿真。
- **Simulation Core**：唯一执行机器人移动、路径规划和调度的核心，不关心请求来自 HTTP/TCP/UDP。

```mermaid
sequenceDiagram
    participant WES
    participant Adapter as 协议入口 HTTP/TCP/UDP
    participant App as TaskApplicationService
    participant Core as Simulation Core
    WES->>Adapter: 提交 CreateTask
    Adapter->>Adapter: 解析、校验、去重
    Adapter->>App: SubmitTask(request)
    App->>Core: 投递 CreateTask 命令
    Core-->>App: 任务已接收/排队
    App-->>Adapter: taskId + Accepted
    Adapter-->>WES: ACK / HTTP Response
    Core->>Core: 分配机器人、规划、执行
    WES->>Adapter: 查询任务状态（HTTP）
    Adapter->>App: GetTaskStatus(taskId)
    App-->>WES: 当前任务状态
```

**关键原则：协议入口只负责适配，业务逻辑只有一份。**HTTP、TCP、UDP 调用同一个 `TaskApplicationService.SubmitTask()`；gRPC 读取状态快照，不直接控制机器人。

## 6.2 统一任务契约

```json
{
  "messageId": "MSG-20261118-0001",
  "protocolVersion": "1.0",
  "taskId": "TASK-000001",
  "messageType": "CreateSortingTask",
  "timestampUtc": "2026-11-18T08:00:00Z",
  "payload": {
    "source": { "row": 2, "col": 2 },
    "targetStationId": "SORT-A",
    "category": "A",
    "priority": 5
  }
}
```

契约规则：`taskId` 是业务去重主键；`messageId` 是单次传输消息标识；`protocolVersion` 用于兼容演进；时间统一 UTC；坐标单位是网格 row/col；服务端校验必填字段和地图可达性。不要把 socket 连接 ID 当 TaskId。

## 6.3 HTTP

建议端点：

| 方法 | 路径 | 用途 | 成功响应 |
|---|---|---|---|
| GET | `/health` | 服务健康检查 | `200 {"status":"ok"}` |
| POST | `/api/v1/tasks` | 提交分拣任务 | `202 Accepted` + taskId/state |
| GET | `/api/v1/tasks/{taskId}` | 查询任务状态 | `200` + 当前状态 |

建议 HTTP 状态码：`400` 参数错误；`404` taskId 不存在；`409` taskId 已存在但请求内容冲突；`202` 已受理（并非已完成）；`503` 服务正在停止或仿真不可接收。

重复提交：相同 TaskId、相同 payload 返回已有任务状态；相同 TaskId、不同 payload 返回 409。不要依赖客户端“只发送一次”。

## 6.4 TCP

TCP 是字节流，不保留应用层消息边界。第一版使用**UTF-8 单行 JSON + `\n` 作为分帧符**：每条请求序列化为一行 JSON，末尾换行；服务端按换行读取，允许一次 Receive 只收到半条消息，也允许一次读取到多条消息。限制单条消息最大长度，例如 64KB，超限断开并记录。

请求和响应示意：

```json
{"messageId":"M-1","taskId":"T-1","messageType":"CreateSortingTask","payload":{"targetStationId":"SORT-A"}}
{"messageId":"M-1","status":"Accepted","taskId":"T-1"}
```

TCP 连接断开不代表任务失败；客户端重连后使用原 TaskId 查询任务状态，不能无脑创建新 TaskId 重发。

## 6.5 UDP

UDP 是数据报协议，不提供送达、顺序和去重保证。教学实现增加应用层确认：

1. WES 发送包含 `messageId/taskId` 的数据报。
2. RCS 校验并去重后返回 ACK，ACK 表示“请求已接收/已识别”，不代表任务已执行完成。
3. WES 在超时后按有限次数重试同一 messageId/taskId。
4. RCS 对相同 TaskId 幂等处理，避免重复创建任务。
5. 设定最大报文长度，第一版控制在约 1200 字节内，避免 IP 分片风险；大任务数据不通过 UDP 传输。

UDP 适合演示轻量报文和丢包补偿，不应描述成比 TCP 更可靠或默认更适合任务下发。

## 6.6 gRPC

课题 13 采用 Unary RPC（单次请求/响应），状态列表直接由最新只读快照构建：

```proto
syntax = "proto3";
option csharp_namespace = "RobotSim.Contracts";

service RobotStatusService {
  rpc GetRobotStates (GetRobotStatesRequest) returns (GetRobotStatesResponse);
}
message GetRobotStatesRequest {
  string requested_by = 1;
}
message GetRobotStatesResponse {
  repeated RobotState robots = 1;
  string snapshot_time_utc = 2;
}
message RobotState {
  string robot_id = 1;
  int32 row = 2;
  int32 col = 3;
  double x_meters = 4;
  double y_meters = 5;
  string heading = 6;
  string state = 7;
  string current_task_id = 8;
  double speed_mps = 9;
}
```

字段编号一旦发布不可随意复用；废弃字段保留编号并标记 reserved；状态接口只读，不允许 gRPC 查询操作直接改变仿真状态。第一版不做双向流和推送订阅。

## 6.7 协议共存、端口与安全边界

| 协议 | 方向 | 端口示例 | 用途 | 交付阶段 |
|---|---|---:|---|---|
| HTTP | WES → RCS | 5000 | 任务提交/查询 | M7 |
| TCP | WES → RCS | 5100 | 任务提交 | M8 |
| UDP | WES → RCS | 5200/UDP | 任务提交 + ACK | M8 |
| gRPC | WES → RCS | 5300 | 机器人状态列表查询 | M9 |

端口仅为本地演示候选值，统一放配置。默认绑定 `127.0.0.1`；若要跨机器联调，由导师确认网络、安全和防火墙要求。项目不是生产服务，不得宣称具备生产级鉴权、TLS、HA 或审计能力。

## 6.8 联调顺序与故障排查

| 顺序 | 联调内容 | 通过标准 | 常见故障排查 |
|---|---|---|---|
| 1 | RCS 本地健康检查 | `/health` 返回 200 | 端口占用、服务未启动、绑定地址错误 |
| 2 | HTTP 提交固定任务 | 返回 202 和 TaskId | JSON 字段、Content-Type、模型校验 |
| 3 | 任务执行与查询 | 状态从 Accepted/Queued 进入 Executing/Completed | 命令队列、无机器人、无可达路径 |
| 4 | TCP 提交 | 半包/粘包情况下仍能正确解析 | 分帧、编码、连接生命周期 |
| 5 | UDP 提交 | ACK、重试、重复去重可验证 | 防火墙、报文长度、超时、重复 TaskId |
| 6 | gRPC 状态查询 | 返回的机器人状态与 RCS 快照一致 | proto 版本、端口、服务注册、超时 |

所有通信错误记录：时间、协议、MessageId、TaskId、错误类别、远端地址（本地演示可记录）、异常摘要。日志不得记录不必要的敏感数据。

---

# 7. C# 学习路径与 MVP-0 操作清单

## 7.1 最小学习路线

| 顺序 | 知识 | 对应课题 | 学到什么程度就够用 |
|---:|---|---|---|
| 1 | C# 语法、类、属性、方法、枚举 | 全部 | 能定义 Robot/Map 类，读懂构造函数、属性和方法 |
| 2 | 集合、泛型、数组、Dictionary、List | 1、5、7、8 | 能保存网格、机器人集合、路径和 ID 索引 |
| 3 | WinForms 窗体、控件、事件 | 1、3、8 | 能响应 Paint、Mouse、KeyDown、Button 点击 |
| 4 | GDI+ Graphics、Pen、Brush | 1 | 能绘制网格和简单图形，理解坐标系统与资源释放 |
| 5 | 委托、事件、线程安全队列 | 2、3、8 | 理解事件回调、命令投递和线程边界 |
| 6 | Task、CancellationToken、Stopwatch、async/await | 2、11～13 | 能启动/停止循环，正确等待异步网络操作 |
| 7 | 数学向量、距离、速度/加速度 | 2、6 | 能按 dt 更新位置、判断是否到达节点 |
| 8 | 图、栅格、优先队列、哈希集合 | 5～7 | 能独立实现 Dijkstra/A*，记录扩展节点 |
| 9 | SkiaSharp 基本绘制 | 4 | 能创建画布、绘制线/圆/矩形并释放资源 |
| 10 | JSON 序列化、文件读写、异常处理 | 9 | 能保存/加载配置并校验字段 |
| 11 | HTTP Client/Server、状态码、JSON API | 11 | 能提交请求、处理响应、查询任务 |
| 12 | TCP/UDP Socket、分帧、ACK、超时 | 12 | 能做最小客户端/服务端通信和异常处理 |
| 13 | Protocol Buffers、gRPC Unary | 13 | 能定义 proto、生成客户端/服务端代码、查询状态 |

不需要先学 ASP.NET 全家桶、复杂 DI、数据库 ORM、分布式系统、Unity 或工业机器人控制算法。

## 7.2 MVP-0 可打勾步骤

- [ ] 确认 Windows、Visual Studio、C# 语言版本、.NET 目标框架。
- [ ] 创建 WinForms 项目并运行空窗体。
- [ ] 理解 `Form`、控件、`OnPaint` 和 `PaintEventArgs`。
- [ ] 使用 `Graphics.DrawLine()` 绘制横纵网格线。
- [ ] 将网格数量固定为 30×30，常量集中管理。
- [ ] 用 `ViewTransform` 保存缩放比例和偏移量。
- [ ] 实现屏幕坐标 ↔ 世界坐标 ↔ 网格坐标转换。
- [ ] 实现滚轮缩放，缩放锚点保持在鼠标位置。
- [ ] 实现鼠标拖动平移。
- [ ] 实现 `OnPaint` 全量重绘，验证遮挡/恢复无残影。
- [ ] 增加鼠标命中测试，状态栏显示 row/col。
- [ ] 对边界、最小缩放、最大缩放做测试。
- [ ] 保存 M0 版本并记录已知问题。

---

# 8. 排期、验收与风险

## 8.1 首月交付与完整 v1.0

在没有明确每周工时和导师验收口径前，不把 13 项全部承诺为首月完成。按首次接触 C#/WinForms、每周 40 小时投入估算，首月建议目标：

- **必须完成：**M0、M1，确保 GDI+ 地图、单机器人运动、键盘控制可运行。
- **争取完成：**M2、M3 的核心功能，即 SkiaSharp 替换、Dijkstra/A*、单机器人设目的地。
- **条件允许再推进：**M4 的基础多机器人冲突验证。
- **后续完整 v1.0：**M4～M9 全部验收，包含地图文件、分拣、HTTP、TCP/UDP、gRPC。

如果导师明确要求首月覆盖全部 13 项，应先请导师确认每项的深度是“最小可演示”还是“完整健壮实现”，否则工期风险很高。

## 8.2 工时换算

以总投入 200–300 小时（含基础学习、开发、测试缓冲）估算：

| 每周投入 | 完整 v1.0 周期估算 | 适用情况 |
|---:|---:|---|
| 10 小时 | 20–30 周 | 兼职/业余学习 |
| 20 小时 | 10–15 周 | 实习期间需兼顾其他工作 |
| 40 小时 | 5–8 周 | 全职集中投入，仍需导师及时答疑 |

工期不是承诺值。若环境未知、导师要求变化、协议需要接公司内部规范，需重新估算。

## 8.3 各里程碑演示脚本

| 里程碑 | 演示脚本 | 核心验收依据 |
|---|---|---|
| M0 | 打开程序→缩放→平移→窗口遮挡恢复→点选网格 | 30×30、物理格尺寸配置正确、无残影、命中坐标正确 |
| M1 | 启动机器人→调速/加速度→键盘前进/左右转→暂停恢复 | 位置按 dt 更新；速度参数有效；UI 无跨线程异常 |
| M2 | 切换/启动 SkiaSharp 版本→重复 M0/M1 操作 | 所有原有功能保留，视图行为一致 |
| M3 | 放置障碍→选择起终点→运行两算法→机器人移动 | 路径合法；两算法代价相同；不可达处理正确 |
| M4 | 添加多台→随机目的地→制造瓶颈→查看状态和产能 | 无同格/对向交换；等待/重规划有记录；启停/增删正确 |
| M5 | 编辑地图→保存→重启→加载→加载非法文件 | 合法数据还原；非法数据拒绝且不破坏当前地图 |
| M6 | 创建分类任务→分配→到站→模拟拒收→回流 | 任务状态流转正确；产能不重复计数 |
| M7 | 启动 RCS→WES HTTP 提交→机器人执行→查任务状态 | HTTP 契约有效；提交与执行状态区分；TaskId 去重 |
| M8 | HTTP/TCP/UDP 分别提交；模拟断线/丢包/重复 | 三种入口调用同一业务逻辑；重复任务不重复创建 |
| M9 | RCS 运行机器人→WES gRPC 获取状态→关闭 RCS | 状态字段一致；服务不可用有明确错误 |

## 8.4 项目终验指标

| 指标 | 采集方法 | 建议验收方式 |
|---|---|---|
| 地图坐标正确性 | 随机采样网格中心，往返转换 | 网格→世界→网格结果一致 |
| 路径正确性 | 固定地图集跑两算法 | 路径相邻、无障碍、代价一致 |
| 搜索效率 | 记录 expandedNodes 与耗时 | 同图同端点可复现；比较趋势，不强制 A* 每次更快 |
| 碰撞次数 | 运行期断言占格唯一、边交换禁止 | 固定随机种子跑指定 tick，非法冲突为 0 |
| 任务完成率 | 完成数 / 已受理可执行任务数 | 明确排除不可达任务，并报告失败原因 |
| 回流成功率 | 回流后完成数 / 进入回流任务数 | 记录回流次数和最终状态 |
| 通信成功率 | 成功 ACK/响应数 / 测试请求数 | HTTP/TCP 正常请求成功；UDP 按重试策略统计 |
| 状态查询耗时 | WES 记录请求发出至响应时间 | 先测量形成基线，再与导师协商阈值 |
| 稳定性 | 固定场景运行 30–60 分钟 | 无未处理异常、线程泄漏、资源持续增长 |

阈值原则：没有导师给定的目标时，先采集基线，再提出建议值；不可把自拟阈值写成公司正式要求。

## 8.5 风险 Top 5

| 风险 | 原因与影响 | 预防 | 应急方案 |
|---|---|---|---|
| 环境与包版本不兼容 | .NET/WinForms/SkiaSharp/gRPC 版本不匹配 | M0 前确认目标框架并锁定包版本 | 暂停升级，按公司环境选择兼容包/替代宿主 |
| 坐标模型不统一 | 屏幕/世界/网格坐标混用，导致点击、移动、碰撞错误 | 统一 `ViewTransform` 和坐标转换单元测试 | 暂停后续功能，先修正坐标基准并回归 |
| 多机器人死锁/碰撞 | 同时规划和更新顺序错误 | 先收集意图再统一裁决；固定种子；不变量断言 | 降级为保守占格等待策略，保存现场日志 |
| 线程与 UI 交叉访问 | 网络/仿真线程直接修改控件或共享实体 | 仿真线程独占状态、命令队列、只读快照 | 禁用跨线程写入路径，回退到单线程最小运行版本定位 |
| 通信语义不清 | ACK 被当作完成、重试重复创建任务、TCP 分帧错误 | TaskId 幂等、messageId、协议契约、故障注入测试 | 暂停多协议，先恢复 HTTP 单协议闭环，再逐个恢复 |

---

# 附录 A：待导师确认事项

| 优先级 | 问题 | 需要确认的内容 | 未确认时的处理 |
|---|---|---|---|
| P0 | 开发环境 | Windows 版本、Visual Studio、.NET Framework/.NET、C# 版本、CPU 架构 | 不锁 NuGet 版本，不写依赖新 API 的代码 |
| P0 | Graphic 含义 | 是否指 `System.Drawing.Graphics` | 本方案按 GDI+ Graphics 实现 |
| P0 | 机器人模型 | 尺寸、格子占用、朝向角度、移动控制粒度 | 教学模型按单格占用、90°转向 |
| P0 | 加速度 | 默认值、最大速度是否为 1.5m/s | 仅配置参数，不虚构默认值 |
| P1 | 地图规则 | 四/八方向、不可通行区、是否存在特殊通道 | 四方向、障碍格 |
| P1 | 多机器人调度 | 是否要求特定交通控制算法/性能指标 | 优先级预约避让 |
| P1 | 产能定义 | 按机器人、分拣任务还是单位时间统计 | 完成任务数/仿真分钟 |
| P1 | 分拣模型 | 站点、回流点、任务类型和判定条件 | 可配置虚拟站点 |
| P1 | WES/RCS 关系 | WES/RCS 是否需独立进程、端口规范、任务字段 | 本机两个进程、通用 JSON 契约 |
| P1 | 通信要求 | TCP/UDP 是任务下发还是状态上报；是否有指定消息格式 | 按任务提交实现并标记待确认 |
| P2 | gRPC 查询 | 是否只需 Unary 列表，是否有指定 proto 字段 | Unary 状态列表 |
| P2 | 验收标准 | 首月必须完成哪些课题、演示环境、量化指标 | 首月优先 M0～M3，完整 v1.0 延后 |

# 附录 B：项目目录建议

初期（课题 1～10）：

```text
RobotSim.sln
├─ RobotSim.Core/
│  ├─ Map/                 # GridMap、GridPosition、WorldPosition
│  ├─ Robots/              # Robot、RobotState、RobotMotion
│  ├─ Simulation/          # SimulationEngine、SimulationCommand、Snapshot
│  ├─ Pathfinding/         # Dijkstra、AStar、PathResult
│  ├─ Traffic/             # TrafficCoordinator、ReservationTable
│  └─ Sorting/             # SortingTask、SortingTaskService
└─ RobotSim.WinForms/
   ├─ Forms/               # MainForm
   ├─ Rendering/           # GDI+；课题 4 后增加 SkiaSharp
   ├─ Input/               # 鼠标、键盘命令转换
   └─ Controls/             # 状态表格、参数面板
```

通信阶段（课题 11～13）再增加：

```text
RobotSim.sln
├─ RobotSim.Core/
├─ RobotSim.WinForms/       # RCS 仿真端与服务宿主
├─ RobotSim.Contracts/     # WES/RCS 契约、proto
└─ RobotSim.Wes/            # WES 独立客户端
   ├─ Http/
   ├─ Tcp/
   ├─ Udp/
   └─ Grpc/
```

目录只是定位建议，不代表每个文件夹必须立即创建。先按实际代码量组织；类少时不为目录完整而空建文件。

---

## 方案使用说明

1. 先把第 0 章和附录 A 给导师确认，特别是环境、机器人模型、首月范围和通信语义。
2. 确认后按 M0→M9 一次推进一个里程碑，不同时让 AI 生成多个阶段的大量代码。
3. 每轮开发只要求：本阶段设计确认、最小可运行实现、运行步骤、验收结果、回归清单、变更文件列表。
4. 若实现受目标框架限制，先适配环境，再考虑升级；不得为了某个 API 擅自改变公司技术栈。

**最终目标：交付一个从地图仿真、机器人运动、路径规划、多机器人调度、分拣任务，到 WES/RCS 多协议交互的完整教学工程；所有功能共享同一份仿真核心与任务执行逻辑。**
