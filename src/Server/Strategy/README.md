# Strategy（策略模块）

负责把行情转换为“看法”，不直接决定手数或下单。

计划项目：

- `TradingStudio.Strategy.Abstractions`：`IStrategy`、`Signal`、信号聚合契约。
- `TradingStudio.Strategy.Core`：指标、信号聚合、冲突处理。
- `TradingStudio.Strategy.Host`：策略运行时和生命周期管理。

依赖规则：

- 只依赖 `Shared.Contracts`/`Shared.Domain`，不引用 Trading、Risk、Backtest 的实现。
- 不直接访问 DuckDB、Parquet 或 CTP；历史数据通过 API/共享契约获取。
- 仓位计算和风控在 Risk/Trading 模块完成，Strategy 只输出方向、置信度和理由。
