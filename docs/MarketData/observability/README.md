# MarketData 可观测性部署资料

| 文件 | 用途 |
| --- | --- |
| `../../../src/Ops/observability/prometheus.yml` | Prometheus 抓取 Worker `/metrics` |
| `../../../src/Ops/observability/alerts.yml` | 健康、无行情、丢包、重连、队列、归档告警 |
| `../../../src/Ops/observability/grafana-dashboard.json` | MarketData Worker 看板 |
| `../../../src/Ops/observability/otel-collector.yml` | OTLP Collector 示例（Prometheus/Tempo/Loki） |
| `runbook.md` | 告警处置与 SimNow 模拟验证步骤 |
| `benchmarks.md` | Tick 管道、分钟聚合、日志关闭路径性能门禁 |
| `universe.md` | 全市场自动订阅、接收监控、每日质量报告 |
| [validation/](validation/README.md) | SimNow 和全市场验证记录索引 |
| `../../../src/Ops/MarketData/validate/simnow-validate.ps1` | SimNow Worker 端到端自动验证脚本 |
| `../../../src/Ops/MarketData/validate/start-local-collection.ps1` | 启动本地 Worker，支持 `-FullMarket`、`worker.pid` 和停止标记 |
| `../../../src/Ops/MarketData/validate/run-marketdata-session.ps1` | 计划任务编排：启动、监控、盘中摘要、停止、质量报告 |
| `../../../src/Ops/MarketData/validate/collect-marketdata-evidence.ps1` | 对运行中的 Worker 采集 `/health`、`/metrics` 证据，识别进程重启 |
| `../../../src/Ops/MarketData/validate/write-marketdata-summary.ps1` | 从证据目录生成盘中/收盘汇总 |
| `../../../src/Ops/MarketData/validate/check-marketdata.py` | 离线检查 DuckDB Raw/分钟线质量 |
| `../../../src/Ops/MarketData/validate/finalize-marketdata-day.ps1` | 收盘停止 Worker、重建日线、生成最终报告 |

> `validation/` 下为历史验证报告，接口、配置和路径以当时版本为准。

## 快速开始

> 以下命令默认在仓库根目录执行。

1. 启动 Worker（默认 `127.0.0.1:5080`）。
2. 修改 `src/Ops/observability/prometheus.yml` 的 targets，启动 Prometheus：

```bash
prometheus --config.file=src/Ops/observability/prometheus.yml
```

3. 导入 `src/Ops/observability/grafana-dashboard.json`，选择 Prometheus 数据源。
4. 如需 OTLP，配置 Worker：

```json
"Observability": {
  "Enabled": true,
  "Environment": "Production",
  "OtlpEndpoint": "http://127.0.0.1:4317"
}
```

并启动 Collector：

```bash
otelcol-contrib --config=src/Ops/observability/otel-collector.yml
```

Collector 的 `otlp/tempo` 和 `otlphttp/loki` 端点是示例，请替换为实际地址。

## SimNow 环境

- 盘中：第一套仿真 `30001`（交易）/ `30011`（行情）。
- 非盘中：7×24 开发环境 `40001`（交易）/ `40011`（行情），服务窗口为
  交易日 16:00-次日 09:00、非交易日 16:00-次日 12:00。
- `30001/30011` 在非交易时段会返回 4097 或握手超时，不是客户端故障。

详细步骤和 2026-12-05 实测记录见 `runbook.md`。

## 指标命名

OTel instrument 名不带 `_total`；Prometheus exporter 会给 Counter 追加
`_total`。看板和告警使用 Prometheus 名称，例如
`marketdata_ticks_received_total`、`marketdata_raw_dropped_total`。
推送侧使用 `marketdata_push_connections`、`marketdata_push_batches_total`、
`marketdata_push_ticks_total`、`marketdata_push_dropped_total`。
