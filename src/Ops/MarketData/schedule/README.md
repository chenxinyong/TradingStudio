# MarketData 每日定时采集

本目录保存按交易日历自动执行夜盘/日盘采集的计划任务脚本，替代手工运行
`run-marketdata-session.ps1`。

## 文件

| 文件 | 作用 |
| --- | --- |
| `register-scheduled-tasks.ps1` | 注册 `MarketData-Daily-Day`（每天 08:40）与 `MarketData-Daily-Night`（每天 20:40）两个计划任务 |
| `run-scheduled-session.ps1` | 计划任务入口：读取交易日历判断是否开市，计算时间窗口并调用 `..\validate\run-marketdata-session.ps1` |

## 注册

```powershell
# 先确认输出参数
.\src\Ops\MarketData\schedule\register-scheduled-tasks.ps1 -DryRun

# 注册或覆盖同名任务
.\src\Ops\MarketData\schedule\register-scheduled-tasks.ps1
```

默认路径：

- 仓库：`C:\Works\TradingStudio`
- Worker：`C:\Works\TradingStudio\publish\worker`
- Lake CLI：`C:\Works\TradingStudio\src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\bin\Release\net11.0\win-x64\TradingStudio.MarketData.Lake.Cli.dll`
- 数据湖：`C:\MarketData\lake`
- 会话输出：`C:\MarketData\validation\<yyyyMMdd>-day|night`
- 调度日志：`C:\MarketData\scheduler\logs\scheduler-yyyyMMdd.log`

计划任务以当前用户交互式运行（`LogonType=Interactive`、`RunLevel=Limited`），
需要保持 Windows 登录且不休眠；`StartWhenAvailable` 开启，休眠唤醒后会补跑，
已错过停止时间的窗口会自动记录 skip 并退出。

## 会话规则

| 模式 | 触发 | StartAt | StopAt | 交易日 | 输出目录 |
| --- | --- | --- | --- | --- | --- |
| Day | 每天 08:40 | 当天 08:45 | 当天 15:16 | 当天（必须是交易日） | `<RootBase>\yyyyMMdd-day` |
| Night | 每天 20:40 | 当天 20:45 | 次日 02:35 | 当晚之后的下一个交易日 | `<RootBase>\yyyyMMdd-night` |

- Day：非交易日跳过（exit 0）；日期超出已加载日历覆盖范围时报错退出（exit 1），
  不再静默跳过；`QualityStart/End = 08:40/15:20`，`CollectMinutes = 391`。
- Night：当晚必须是交易日且不在日历 `nightSessionClosed` 列表中；凌晨 00:00–11:59
  补跑时归属前一晚；日期超出日历覆盖范围或找不到下一交易日（日历未续期）时
  报错退出（exit 1）。`QualityStart/End = 20:45/次日 02:40`，`CollectMinutes = 350`。
- 每次会话由 `run-marketdata-session.ps1` 完成 Worker 启动、质量检查、`archive-live`
  归档与报告；调度脚本读取 `session-report.md` 的 `- Result:`：
  `PASS` 返回 0，`PASS_WITH_WARNINGS` 返回 2（计划任务结果为 2，提示健康率/重连/
  登录超时/BarsGap 等异常，需要人工关注），其余失败结果返回 1。
- 日历读取 `src\Data\Reference\calendars\*.json` 全部文件；2026、2027 年日历已录入，
  后续年份需在前一年 12 月底前补充。

## 更新 Lake CLI

计划任务默认使用仓库 Release 构建输出；修改 Lake CLI 或 `Archive.Parquet` 后重新构建：

```powershell
dotnet build src\Server\Tooling\MarketData\TradingStudio.MarketData.Lake.Cli\TradingStudio.MarketData.Lake.Cli.csproj `
  --configuration Release
```

如改用独立发布目录，可通过 `-LakeCliPath` 重新执行 `register-scheduled-tasks.ps1`。

## 手动验证

```powershell
# 不实际运行，仅输出参数；-AsOf 可模拟任意时间
.\src\Ops\MarketData\schedule\run-scheduled-session.ps1 -Mode Day -DryRun -AsOf 2026-12-21T08:40:00+08:00
.\src\Ops\MarketData\schedule\run-scheduled-session.ps1 -Mode Night -DryRun -AsOf 2026-12-21T20:40:00+08:00
.\src\Ops\MarketData\schedule\run-scheduled-session.ps1 -Mode Night -DryRun -AsOf 2026-02-13T20:40:00+08:00
```

## 运维注意

- CTP 凭据继续只从 `%LOCALAPPDATA%\FtdcNet.CTP\collector.json` 或 `SIMNOW_*`
  环境变量读取，计划任务脚本不保存任何凭据。
- `archive-live` 使用仓库 Release 构建的 Lake CLI（含 `coverage.json` 跨进程锁）。
  导入进程若仍加载旧版 CLI，需重启后才会同样遵循锁文件
  `catalog\coverage.json.lock`（60 秒超时）。
- 2026-12-08/09 创建的旧一次性任务（`MarketData-Night-20261208`、
  `MarketData-Day-20261209`、`MarketData-Night-20261209`）指向旧仓库路径
  `C:\Works\Github\Lean\...`，与本目录新任务无关，确认后可手工清理。
- 若系统时间跨日或手动测试任务：可使用
  `Start-ScheduledTask -TaskName MarketData-Daily-Night`，结果查看任务
  `LastTaskResult` 与调度日志。
