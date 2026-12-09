# MarketData Worker Windows Deployment

The Worker hosts the market-data API in the same process. It exposes HTTP and
SignalR/WebSocket endpoints on `127.0.0.1:5080` by default, using the `Kestrel`
section of `appsettings.json`. The API shares the Worker's DuckDB connection and
live event hub, so `/api/bars` and `/hub/marketdata` work while the collector is
running. SSE and gRPC market-data endpoints are no longer part of the runtime.

Do not start the standalone `TradingStudio.MarketData.Api` against the same live DuckDB file.
DuckDB allows only one read-write process per database; the standalone API is
intended for offline databases or archive-only queries.

The published Worker targets .NET 11 and requires the .NET 11 Runtime and
ASP.NET Core 11 Runtime.

## 日志与监控

Worker 使用 MEL + Serilog + OpenTelemetry。默认将中文运行日志写入程序目录下的
`logs\`，按模块和级别分流，按天滚动，保留 14 个文件。日志通过 Serilog
Async sink 写入，不阻塞 CTP 回调线程。

```json
"Serilog": {
  "Path": "logs",
  "RetentionDays": 14,
  "FileSizeLimitBytes": 104857600,
  "MinimumLevel": {
    "Default": "Information",
    "Override": {
      "Microsoft": "Warning",
      "System": "Warning",
      "Microsoft.Hosting.Lifetime": "Warning"
    }
  },
  "Properties": {
    "Application": "TradingStudio.MarketData.Worker",
    "Environment": "Production"
  }
},
"Observability": {
  "Enabled": true,
  "Environment": "Production",
  "OtlpEndpoint": ""
}
```

- `Serilog:Path` 为相对路径时按程序目录解析；服务账户需要对该目录有写权限。
- 日志文件：
  - `logs\marketdata\marketdata-yyyyMMdd.log`：行情运行日志（Information+）
  - `logs\ctp\ctp-yyyyMMdd.log`：CTP 模块（当前预留）
  - `logs\system\system-yyyyMMdd.log`：Warning+
  - `logs\system\system-error-yyyyMMdd.log`：Error+
- 日志级别显示为 `[信息]`、`[警告]`、`[错误]`、`[严重]`。
- 日志头带 `[Application/Module]`；关键事件带 `event=3201` 等 EventId；有活动 Span 时带 `trace=... span=...`，可直接关联 OTel 链路。
- 启动参数、CTP 前置（脱敏）、TD 合约发现、订阅计划、连接/重连、拒绝快照、
  队列丢弃、归档、停机排空统计都会记录。
- 每 5 分钟输出一次运行状态：队列深度、写入/丢弃计数、checkpoint、最后
  tick、最后 K 线；交易时段内 60 秒无行情会额外告警。
- Worker 内置的 API 与 Worker 共用同一套日志和 OTel 管道；独立运行
  `TradingStudio.MarketData.Api.exe` 时使用自己的管道。

监控端点：

- `GET http://127.0.0.1:5080/health`：Worker 健康时返回 200，异常时返回 503。
- `GET http://127.0.0.1:5080/metrics`：Prometheus 指标，包含
  `marketdata_ticks_received_total`、`marketdata_ticks_rejected_total`、
  `marketdata_reconnects_total`、`marketdata_raw_written_total`、
  `marketdata_raw_dropped_total`、`marketdata_bars_written_total`、
  `marketdata_bars_dropped_total`、`marketdata_archive_duration`、
  `marketdata_raw_queue_depth`、`marketdata_bars_queue_depth`、
  `marketdata_raw_queue_capacity`、`marketdata_bars_queue_capacity`、
  `marketdata_last_tick_age`、`marketdata_worker_healthy`、`marketdata_in_session`、
  `marketdata_shards_expected`、`marketdata_shards_connected`、
  `marketdata_checkpoint`、`marketdata_push_connections`、
  `marketdata_push_batches_total`、`marketdata_push_ticks_total`、
  `marketdata_push_dropped_total`，以及 ASP.NET Core / HttpClient / .NET Runtime 指标。
- 配置 `Observability:OtlpEndpoint` 后，指标和链路通过 gRPC OTLP 导出到
  OpenTelemetry Collector；为空时只使用 Prometheus。

排查时优先搜索 `[严重]`、`[错误]`、`"已断开"`、`"正在重连"`、
`"拒绝行情快照"`、`"交易时段内已"`、`"归档"`，并同时查看 `/health` 和
`marketdata_last_tick_age`。

## Publish

```powershell
powershell -ExecutionPolicy Bypass -File src\Ops\MarketData\deploy\publish-worker.ps1
```

The command publishes `publish\worker`, including the service scripts.

## Configure

Edit `publish\worker\appsettings.json` for non-secret settings such as:

- DuckDB, Parquet archive, and health paths.
- MD shard count.
- instrument list.
- queue, batch, archive, and retry settings.

Set CTP secrets as machine-level environment variables (or for the dedicated
service account). The default `sc.exe` installation runs as `LocalSystem`, which
reads machine-level variables, not the variables of the administrator who
installed the service:

```text
SIMNOW_BROKER_ID
SIMNOW_USER_ID
SIMNOW_PASSWORD
SIMNOW_MD_FRONT
SIMNOW_TD_FRONT
SIMNOW_APP_ID
SIMNOW_AUTH_CODE
```

Do not put CTP credentials in `appsettings.json` or this repository.

## API Key 认证

`ApiKey:Enabled` 默认是 `false`，只适合本机开发。生产环境对外提供 API 或
SignalR 时必须启用：

1. 在发布目录运行密钥生成脚本：

   ```powershell
   .\tools\security\new-apikey.ps1 -Name "quant-reader" -Scope read
   ```

   明文 Key 只显示一次，保存到密码管理器；脚本输出的 `Hash` 写入
   `appsettings.json`。

2. 配置 `publish\worker\appsettings.json`：

   ```json
   "ApiKey": {
     "Enabled": true,
     "HeaderName": "X-API-Key",
     "Keys": [
       {
         "Name": "quant-reader",
         "Hash": "sha256:...",
         "Scopes": [ "marketdata.read" ]
       },
       {
         "Name": "live-trader",
         "Hash": "sha256:...",
         "Scopes": [ "marketdata.read", "marketdata.stream" ]
       }
     ]
   }
   ```

3. 重启 `MarketDataWorker` 生效。

`marketdata.read` 允许 `/api/schema`、`/api/instruments`、`/api/bars`、
`/api/archive/bars`；
`marketdata.stream` 允许 `/hub/marketdata` 的 SignalR 批量流。配置多个 Key
可以滚动轮换；删除条目后重启即吊销。

浏览器 SignalR WebSocket 会把 Key 放在 `access_token` 查询字符串，生产环境
必须启用 HTTPS，并避免反向代理记录完整查询字符串。`/live`、`/health`、
`/metrics` 保持匿名且默认只监听 `127.0.0.1`，对外暴露时应在代理层限制来源。

完整配置、客户端示例和安全说明见
[docs/MarketData/api/signalr-authentication.md](../../../../docs/MarketData/api/signalr-authentication.md)。

## Install

Run PowerShell as Administrator from the published directory:

```powershell
.\install-service.ps1
Start-Service MarketDataWorker
Get-Content .\health\worker.json
```

## 服务化与自恢复

`install-service.ps1` 现在会：

- 设置 `start= auto`，系统重启后自动启动；
- 依赖 `Tcpip/Dnscache`，避免网络栈未就绪时启动；
- 设置 SCM 恢复策略：崩溃后 5 秒、10 秒、30 秒重试，24 小时重置计数；
- 服务本身在致命失败时返回退出码 `1`，由 SCM 触发恢复。

健康端点分两类：

- `GET /live`：进程存活探针，只要 HTTP 进程能响应就返回 200；用于看门狗。
- `GET /health`：业务就绪探针，CTP 连接、分片、订阅、队列和写入正常才返回
  200；用于监控和告警，不用于判断进程是否死亡。

### 外部看门狗

`/live` 失败或进程挂起时，SCM 不会自动重启（因为进程还在）。安装一次性
计划任务，每分钟检查一次：

```powershell
.\install-watchdog.ps1
```

看门狗连续 3 次 `/live` 失败后重启服务；维护窗口可创建
`C:\ProgramData\MarketDataWorker\maintenance.flag` 暂停看门狗。卸载：

```powershell
Unregister-ScheduledTask -TaskName MarketDataWorkerWatchdog -Confirm:$false
```

## 单机服务验证

以管理员身份运行：

```powershell
.\verify-single-node.ps1 `
  -AppDirectory C:\MarketData\verify-app `
  -ServiceName MarketDataWorkerVerify
```

脚本会使用独立服务名和测试配置：

1. 安装服务并检查自动启动类型；
2. 启动服务并等待 `/live` 返回 200；
3. 强制杀掉服务进程，等待 SCM 恢复并检查新 PID；
4. 停止服务，调用看门狗，确认看门狗能重新启动服务；
5. 默认卸载测试服务并清理。

脚本不会重启整机。`sc qc` 显示 `AUTO_START` 只能证明启动类型；真正的重启验证需要维护窗口执行：

```powershell
Restart-Computer
```

重启后检查 `Get-Service MarketDataWorker`、`/live`、`/health`。

## 生产目录与服务账户

不要把数据、归档和日志放在发布目录下，否则升级会覆盖或删除：

```text
C:\MarketData\app          # publish 输出
C:\MarketData\data         # DuckDB
C:\MarketData\archive      # Parquet
C:\MarketData\logs         # Serilog
C:\MarketData\quality      # 每日质量报告
C:\MarketData\calendars    # 交易日历
```

`appsettings.json` 使用绝对路径。服务账户需要对这些目录有读写权限；默认
`sc.exe` 以 `LocalSystem` 运行，读取机器级环境变量。生产环境建议使用
专用服务账户或 gMSA，并只授予上述目录和“作为服务登录”的权限。

CTP 凭据只放机器级环境变量或密钥管理，不能写入 appsettings、服务
`binPath` 参数或脚本。

## 高可用拓扑

当前 Worker 是**单写实例**：

- DuckDB 同一时间只允许一个读写进程；
- CTP TD 账号通常只允许一个交易会话；
- Worker 内置 API 与采集进程共享 DuckDB 和事件 Hub。

因此不能简单启动两个 Active Worker 写同一个库。推荐：

### 方案 A：单机服务 + 自恢复（最低成本）

- Windows Service 自动启动 + SCM 恢复 + 外部看门狗 + Prometheus 告警；
- UPS、RAID、磁盘空间告警；
- DuckDB/Parquet 定期备份；
- RTO 约 1-3 分钟，RPO 为最后一次批写/队列；
- 不解决整机、磁盘、机房故障。

### 方案 B：Active-Passive（推荐生产）

- 两台服务器，只有 Active 节点运行 Worker；
- 使用 Windows Failover Cluster + 共享块存储，或 VM 复制/云盘复制；
- 故障时先 fencing 旧节点，再移动数据盘/VIP，最后启动 Worker；
- Standby 节点不登录 CTP TD/MD，避免账号会话冲突；
- RTO 约 5-15 分钟，RPO 取决于磁盘复制；
- 需要健康检查、仲裁/防脑裂、切换演练。

### 方案 C：云上托管

- 单实例托管组 + 持久盘 + 自动修复；
- 跨可用区需要磁盘复制/快照恢复；
- 密钥放 Key Vault/托管身份；
- 读取 API 可独立扩容，但写实例仍保持单例。

### 不建议：Active-Active 采集

两个 Worker 同时写同一 DuckDB 会冲突；两个 TD 会话可能互踢；即使使用
不同账号，也需要事件去重、分片归属和合并存储，复杂度高。当前阶段应保持
**单写、多读**，而不是双写。

## 升级与回滚

1. 停止服务，等待队列排空；
2. 发布新版本到版本目录；
3. 切换 `C:\MarketData\app` 链接/路径；
4. 启动服务，检查 `/live`、`/health`、日志和 `/metrics`；
5. 失败则切回旧版本目录。

升级前备份 DuckDB 和 `archive-state.txt`；Parquet 分区不可变，可直接保留。

## Stop and uninstall

```powershell
Stop-Service MarketDataWorker
.\uninstall-service.ps1
```

The Worker drains Raw and minute-bar queues before closing DuckDB.
