# Backtest（回测模块）

负责历史回放、模拟撮合和绩效统计。

计划项目：

- `TradingStudio.Backtest.Abstractions`：回放时钟、撮合、绩效接口。
- `TradingStudio.Backtest.Core`：事件回放、模拟撮合、费用与滑点。
- `TradingStudio.Backtest.Host`：回测编排入口。

依赖规则：

- 作为编排型 Host，可以引用 Strategy/Risk/Trading 的公共接口和 Shared.Contracts。
- 历史行情通过 MarketData API 或中性 Bar/Tick 契约获取，不直接读取 DuckDB。
- 回测与实盘共用策略、风控和订单转换逻辑，差异只在执行适配器。
