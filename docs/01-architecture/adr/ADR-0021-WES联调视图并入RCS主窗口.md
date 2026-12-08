# ADR-0021 · WES 联调视图并入 RCS 主窗口

| 项 | 内容 |
|---|---|
| 编号 | ADR-0021 |
| 状态 | **Accepted** |
| 决策日期 | 2026-12-08 |
| 影响模块 | VIEW、ADPT/WES、SIM、TASK |
| 相关需求 | REQ-035 ~ REQ-040 |
| 相关设计 | ARCH-01 §4.10、§5.8、§6.4；MOD-08；MOD-11 |
| 替代关系 | 替代 ADR-0014 |

## 1. 背景与问题

ADR-0014 将 WES 接入服务保留在 RCS，并将联调控制台拆为独立进程。该方案强化了真实进程边界，但也使日常开发必须启动两个程序、切换两个窗口。项目负责人认为当前仿真验证阶段的分开启动已没有必要，要求把 WES 与 RCS 合并到一个页面。

需要同时满足两个目标：

- 日常入口集中在 RCS 主窗口。
- 联调界面仍只通过 HTTP/TCP/UDP 访问 RCS，不直接持有 `SortingScenarioHost`、Fleet、任务或预约对象。

## 2. 决策驱动因素

- 降低日常联调启动和窗口切换成本。
- 保持 UI、仿真核心和 WES 应用适配的职责边界。
- 继续使用现有真实协议客户端，避免另造一套“进程内直连”测试入口。
- 保留无窗口自检和独立跨进程诊断能力。
- 不在当前阶段扩大 WES 生产网络或认证范围。

## 3. 候选方案

### A. 恢复进程内直连页

页面直接调用 `SortingScenarioHost` 或 WES 应用适配器。

- 优点：实现短，状态读取直接。
- 缺点：绕过 HTTP/TCP/UDP 协议，联调结果不再证明真实外部边界；UI 与仿真状态耦合。

### B. 主窗口嵌入协议客户端视图

把原 WES 控制台拆成可复用视图，嵌入 RCS 主窗口；RCS 同时保留 WES 接入服务。视图只调用协议客户端。

- 优点：入口集中，保留协议边界，复用既有能力检查和 9 项自检。
- 缺点：同一产品窗口同时展示服务宿主与模拟客户端，需要通过命名和说明明确角色。

### C. 维持两个独立进程

继续采用 ADR-0014。

- 优点：进程边界最直观。
- 缺点：日常启动成本较高；项目负责人已判断当前阶段收益不足。

## 4. 方案比较

| 维度 | A 进程内直连 | B 嵌入式协议视图 | C 独立进程 |
|---|---|---|---|
| 日常联调便利性 | 高 | 高 | 中 |
| 协议边界真实性 | 低 | 高 | 高 |
| 模块职责 | 混淆 | 清晰 | 清晰 |
| 联调工具生命周期 | 与 RCS 绑定 | 与 RCS 绑定 | 可独立启停 |
| 实现与维护成本 | 低 | 中 | 中 |

## 5. 决策

采用方案 B：

1. RCS 主窗口恢复 `WES` 导航页。
2. `RobotSim.WesConsole` 中的控制台布局拆为可复用 `WesConsoleView`，由 RCS 主窗口承载。
3. `WesConsoleView` 仍只使用 `WesConsoleClient` 的 HTTP/TCP/UDP 协议路径，不引用 `RobotSim.Core` 或 `RobotSim.WinForms`。
4. RCS 保留 `WesGatewayHost`、HTTP/TCP/UDP 接入服务和 `SortingScenarioWesApplication`。
5. RCS 默认以 `127.0.0.1` 的 `5199`、`5200`、`5201` 启动 DevelopmentLoopback；命令行端口参数仍可覆盖。
6. 独立 `RobotSim.WesConsole` 可执行入口继续保留，用于无窗口自检和真实跨进程诊断，但不再是日常联调必需步骤。
7. 界面文案明确“WES 页面通过本机协议联调”，不得表述为生产 WES 管理后台。

## 6. 选择理由

WES 的任务写入仍必须经过 RCS 接入服务和应用命令边界。嵌入式视图复用真实协议客户端，既减少两个窗口的操作成本，又不会因同一进程而获得仿真对象写权限。独立控制台继续存在，使跨进程协议链仍可单独验证。

## 7. 优势与代价

优势：

- 一个 RCS 窗口即可观察仿真并执行 WES 联调。
- 保留认证、版本、幂等、outbox、TCP/UDP 和场景代次等协议行为。
- 可通过删除导航入口或配置端口快速隔离联调功能。

代价：

- RCS 主窗口的视图代码增加一个对 WES 控制台程序集的引用。
- 默认启动会尝试占用三个本机回环端口；端口冲突必须显式显示为启动失败。
- 同进程联调不再单独证明“客户端进程退出不影响 RCS”；该判据仍需由独立控制台或专项测试覆盖。

## 8. 风险与限制

- 当前仅适用于 DevelopmentLoopback，不改变 ADR-0010 的 Proposed 状态。
- 页面复用不代表共享网络 TLS/OIDC/mTLS、gRPC 或生产持久介质已完成。
- WES 页面关闭或隐藏不得停止 RCS 接入服务；服务生命周期仍由主窗口管理。

## 9. 验证计划

- Debug/Release 全解决方案构建通过。
- 主窗口暴露监控、任务、统计、WES、设置五个页面。
- `tools/verify-navigation-rail.ps1` 验证 WES 导航页可达。
- `tools/verify-wes-embedded-ui.ps1` 验证连接、创建、查询、取消和 9 项自检。
- `tools/verify-wes-ui.ps1` 继续验证独立控制台进程路径。
- 旧版 WES 可靠性文件缺少事件窗口字段时可迁移加载，不静默删除既有幂等记录。

## 10. 重新评估条件

- 日常联调需要 WES 或 RCS 独立部署、独立权限或独立升级。
- RCS 需要无界面的生产宿主。
- 嵌入式视图导致 UI 生命周期、端口占用或故障隔离不可接受。
- 认证 profile 或部署介质要求真实的进程隔离。

## 11. 相关代码与文档

- `src/RobotSim.WinForms/Forms/MainForm.cs`
- `src/RobotSim.WinForms/Controls/NavigationRail.cs`
- `src/RobotSim.WinForms/Simulation/WesGatewayHost.cs`
- `src/RobotSim.WesConsole/WesConsoleView.cs`
- `src/RobotSim.WesConsole/WesConsoleWindow.cs`
- `tools/verify-wes-embedded-ui.ps1`
- `docs/02-modules/08-VIEW-UI展示与交互.md`
- `docs/02-modules/11-WES-外部系统协作.md`
