# tscli 使用说明

`tscli` 是 TradingStudio 的命令行客户端，用于验证和调用统一历史查询 API（`/api/v1/*`），支持人工查看、JSON/CSV 导出和只读冒烟测试。CLI 只通过 HTTP 访问后端，**不直接读取 DuckDB、Parquet、数据湖或 CTP**。

- 项目：`src/Clients/cli/TradingStudio.Client.Cli`
- 共享契约：`src/Shared/TradingStudio.Shared.Contracts`
- HTTP 客户端：`src/Clients/shared/TradingStudio.Client.ApiClient`
- 发布模式：**NativeAOT**（`PublishAot=true`），输出 `tscli.exe`

## 1. 构建与测试

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

## 2. NativeAOT 发布

```powershell
dotnet publish src\Clients\cli\TradingStudio.Client.Cli `
  --configuration Release -r win-x64 -o publish\tscli
```

产物为 `publish\tscli\tscli.exe`（NativeAOT 单文件可执行程序）。将 `publish\tscli` 加入 PATH 后可直接运行 `tscli`。

## 3. 配置

优先级：命令行选项 > 环境变量 > 默认值。

| 选项 | 环境变量 | 默认值 | 说明 |
|---|---|---|---|
| `--url <url>`（别名 `--base-url`） | `MARKETDATA_API_URL`（兼容 `MARKETDATA_API_BASE_URL`） | `http://127.0.0.1:5080` | API 根地址 |
| `--api-key <key>` | `MARKETDATA_API_KEY` | 空 | 请求头 `X-API-Key`，不会输出到日志 |
| `-o, --output <table\|json\|jsonl\|csv>` | — | `table` | 输出格式；`--json` 等价于 `-o json` |
| `-f, --file <path>` | — | stdout | 写入文件；未指定 `-o` 时按 `.csv/.jsonl/.json` 扩展名推断 |
| `--timeout <seconds>` | — | `30` | HTTP 超时（1–3600） |
| `--verbose` | — | 关闭 | 冗余信息输出到 stderr |
| `--no-color` | `NO_COLOR` | 自动 | 禁用颜色 |
| `--allow-empty` | — | 关闭 | API 返回空结果时仍返回退出码 0 |
| `-h, --help` / `--version` | — | — | 帮助/版本 |

一次性配置（PowerShell）：

```powershell
[Environment]::SetEnvironmentVariable("MARKETDATA_API_URL", "http://127.0.0.1:5080", "User")
[Environment]::SetEnvironmentVariable("MARKETDATA_API_KEY", "<key>", "User")
```

## 4. 命令

```text
tscli doctor
tscli capabilities
tscli calendar [options]
tscli latest --instrument-ids <id,id,...> [options]
tscli instruments [options]
tscli coverage [options]
tscli ticks [CONTRACT] [options]
tscli bars  [CONTRACT] [options]
tscli smoke [options]
tscli api get <path> [--query k=v ...]
tscli api endpoints
```

### 4.1 `doctor`

检查 API 连通性、`/health`、`/api/v1/capabilities` 和数据源范围。支持 `-o table|json`。

### 4.2 `capabilities`

查看数据源、日期范围、分区数、行数、分辨率和查询限制。支持 `-o table|json`。

### 4.3 `calendar`

```powershell
tscli calendar --from 2026-12-01 --to 2027-01-31
tscli calendar -o json
```

- 返回交易日列表、夜盘关闭日、已加载日历覆盖范围、来源与核对日期；
- 不传 `--from/--to` 时返回已加载日历的完整覆盖范围；只传一端时按该年 1 月 1 日或 12 月 31 日补齐；
- 请求范围超出已加载日历覆盖范围返回退出码 2（`invalid_query`）；支持 `-o table|json`。

### 4.4 `latest`

```powershell
tscli latest --instrument-ids 1783237472,1783237473 --depth 5
tscli latest --instrument-ids 1783237472 -o json
```

- 读取运行中 Worker 进程内的最新实时快照，不查 Parquet；
- `--instrument-ids` 必填，逗号分隔；`--depth` 支持 `0/1/5`（默认 1）；
- 仅在实时 Worker 中可用；独立 API 无实时行情时返回 `409 data_not_ready`（退出码 4）。

### 4.5 `instruments`

```powershell
tscli instruments --date 2026-06-30 --exchange SHFE --product AG --symbol AG2607
```

- `--date`（别名 `--trading-day`）：默认最新交易日；
- `--source`：`auto|history|live|jinshuyuan`；
- 支持 `-o table|json|jsonl|csv`。

### 4.6 `coverage`

```powershell
tscli coverage --from 2026-06-01 --to 2026-06-30 --source auto
tscli coverage --exchange SHFE --symbol AG2607 --from 2026-06-01 --to 2026-06-30
```

不提供合约时为目录级每日覆盖；提供 `--instrument-id` 或 `--exchange/--symbol` 时为单合约每日 tick 数、时间范围和 QualityFlags。

### 4.7 `ticks`

合约三选一：位置参数 `SHFE:AG2607`、`--instrument-id`、`--exchange/--symbol`。  
日期二选一：`--date/--trading-day` 或 `--from/--to`（ISO 8601 半开区间）。

```powershell
# 单页 table
tscli ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --limit 20

# JSON 输出用于脚本
tscli ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --limit 2 -o json

# 手动游标翻页
tscli ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --limit 2 --cursor <nextCursor>

# 自动翻完并导出完整 CSV
tscli ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --limit 5000 --all -f ag2607.csv

# 只导出部分列
tscli ticks SHFE:AG2607 --date 2026-06-30 --columns exchangeTime,lastPrice,volume,bid1Price,ask1Price -o csv
```

选项：
- `--depth 0|1|5`，默认 1；`depth=5` 单次最多跨 1 个交易日；
- `--limit 1..5000`，单页大小；`--all` 自动翻页，进度写 stderr；`--max-rows` 默认 200000；
- `--order asc|desc`；
- `--exclude-flags <mask>`：排除带匹配 `TickQualityFlags` 位的 Tick（0..524287，如 `8` 排除 `CrossedBook`）；
- `--columns` 用于 table/csv 列选择；可用列包含 `exchangeTime`、`sequence`、`lastPrice`、`volume`、`turnover`、`openInterest`、`open/high/low/...`、`bid1Price..bid5Size`、`ask1Price..ask5Size`、`qualityFlags` 等；
- `--all` 支持 `-o csv`、`-o jsonl`、`-o json` 或 `-f` 导出文件，不支持直接打到 table 终端；
- 无数据默认退出码 4，`--allow-empty` 返回 0。

### 4.8 `bars`

```powershell
tscli bars SHFE:AG2607 --date 2026-06-30 -r 5m
tscli bars SHFE:AG2607 --date 2026-06-30 --resolution Minute -o json
```

支持 `Minute`、`ThreeMinutes`、`FiveMinutes`、`FifteenMinutes`、`ThirtyMinutes`、`Hour`，也接受 `1m/3m/5m/15m/30m/1h`，默认 `Minute`。K 线由后端从 Tick 按需聚合。

可用 `--exclude-flags <mask>` 在聚合前过滤带匹配质量位的 Tick（例如 `--exclude-flags 8` 排除 `CrossedBook`）。

### 4.9 `smoke`

```powershell
tscli smoke
tscli smoke --url http://127.0.0.1:5181 -o json
tscli smoke --date 2026-06-30 --source auto
```

自动选择最近可用历史交易日和首个合约，执行只读检查：`health`、`openapi`、`capabilities`、`coverage`、`instruments`、`ticks`、`ticks-cursor`、`bars`，以及 `invalid_query`、`page_size_exceeded`、`instrument_not_found` 三个错误码场景。全部通过返回 0，否则返回 5。

### 4.10 `api` 调试入口

```powershell
tscli api endpoints
tscli api get /api/v1/ticks --query instrumentId=1783237472 --query tradingDay=2026-06-30 --query depth=5 --query limit=2
```

`api get` 只接受服务端相对路径，不允许完整外部 URL；响应正文原样输出。

## 5. 输出与退出码

- **stdout**：只输出数据（table/json/jsonl/csv 或原始响应）；
- **stderr**：错误、分页进度、文件写入提示；
- 错误格式：`错误 [code]: detail (HTTP status)`。

| 退出码 | 含义 |
|---:|---|
| 0 | 成功（非空结果，或指定 `--allow-empty`） |
| 1 | 未分类错误 |
| 2 | CLI 参数错误、HTTP 400/413 |
| 3 | HTTP 401/403 认证失败 |
| 4 | HTTP 404、HTTP 409 或无数据（200 空结果） |
| 5 | HTTP 5xx、网络错误、超时、`smoke` 失败、`doctor` 检查失败 |

## 6. 证据和限制

- CLI 不访问数据湖；历史数据由服务端 `MarketDataApi:LakeRoot` 配置的 `/api/v1/*` 接口提供；
- `/api/v1/ticks/latest` 尚未实现，实时最新快照继续使用 SignalR；
- `source=live` 目前只读取已归档的 live Parquet 分区；
- `api get` 不做 JSON 格式化，按服务端原始响应输出。
