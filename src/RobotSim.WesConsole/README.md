# RobotSim.WesConsole

独立 WES 联调客户端。它只通过 HTTP/TCP/UDP 访问 RCS，不引用 `RobotSim.Core` 或 `RobotSim.WinForms`。

## 启动 RCS 接入服务

```powershell
dotnet run --project ..\RobotSim.WinForms\RobotSim.WinForms.csproj -- `
  --wes-loopback 5199 `
  --wes-tcp-events 5200 `
  --wes-udp-observations 5201
```

普通启动 RCS 不会自动开放 WES 端点。

## 启动控制台

```powershell
dotnet run --project RobotSim.WesConsole.csproj -- `
  --url http://127.0.0.1:5199/ `
  --tcp 5200 `
  --udp 5201
```

## 无窗口自检

```powershell
dotnet run --project RobotSim.WesConsole.csproj -- `
  --self-test wes-console-self-test.txt `
  --url http://127.0.0.1:5199/ `
  --tcp 5200 `
  --udp 5201
```

自检覆盖能力声明、创建、幂等重放、查询、机器人快照、21 指标、取消、TCP 可靠事件和 UDP `robotObservation`。当前只支持 `DevelopmentLoopback`，不代表共享网络、TLS/OIDC/mTLS、gRPC 或生产 WES 已接入。
