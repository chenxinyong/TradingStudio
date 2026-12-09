# 2026-12-08/09 全市场自动采集任务

## 目标

- 2026-12-08 夜盘：全市场订阅、盘中跟踪、收盘报告；
- 2026-12-09 日盘：全市场订阅、盘中跟踪、15:05 停止并输出报告。

## Windows 计划任务

| 任务 | 触发时间 | 实际开始 | 停止 | 输出目录 |
| --- | --- | --- | --- | --- |
| `MarketData-Night-20261208` | 21:09 | 21:10 | 次日 02:35 | `C:\MarketData\validation\20261208-night-fixed` |
| `MarketData-Day-20261209` | 08:45、09:10 备份 | 08:50 | 15:05 | `C:\MarketData\validation\20261209` |

> 2026-12-08 21:00 首次 rc.6 夜盘运行时，非夜盘合约的过期快照触发连续拒绝和重连；
> 已用 rc.7 修复并从 21:10 重新开始，旧数据保留在 `20261208-night`。
> rc.8 增加重连稳定期、60 秒最大退避和 200ms 订阅批间隔，用于降低前置抖动。

任务以当前用户交互式运行。采集期间保持 Windows 登录状态和电源开启；
任务设置为 `StartWhenAvailable`，休眠唤醒后会补跑。

## 编排脚本

`src\Ops\MarketData\validate\run-marketdata-session.ps1`

流程：

1. 启动 Web 监控 `http://127.0.0.1:8090/`；
2. 启动 rc.8 Worker，使用 `-FullMarket`；
3. 等待 `/health` 200；
4. 启动证据采集器；
5. 每 30 分钟生成盘中 summary；
6. 到停止时间创建 `worker.stop`，验证队列排空；
7. 运行 `check-marketdata.py`；
8. 生成 `session-report.md`。

## 全市场参数

由 `start-local-collection.ps1 -FullMarket` 自动设置：

```text
MdShards=8
SubscriptionBatchSize=50
SubscriptionTimeoutSeconds=60
SubscriptionBatchStaggerMilliseconds=2000
LiveDerivedRebuild=false
AutoDiscover=true
```

## 产物

- 盘中监控：`http://127.0.0.1:8090/`
- 盘中摘要：`summaries\summary-HHmmss.md`
- 采集证据：`evidence\summary.md`
- 质量报告：`quality-report.md`
- 会话报告：`session-report.md`
- 编排日志：`orchestration\session.log`
- Worker 日志：`logs\marketdata\`

## 注意

- `LiveDerivedRebuild=false` 时全市场只保证分钟线，派生线和日线需要后续 P2-2 重建；
- 夜盘并非所有品种交易，订阅数可能为全市场，但接收合约数会少于日盘；
- 若 SimNow 限制 8 个 MD 会话，回退 `-MdShards 6`。
