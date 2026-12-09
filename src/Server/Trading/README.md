# Trading（交易模块）

负责订单、成交、持仓和 CTP 交易执行。

计划项目：

- `TradingStudio.Trading.Abstractions`：订单、成交、持仓、执行器契约。
- `TradingStudio.Trading.Core`：订单状态机、持仓核算、目标仓位到订单的转换。
- `TradingStudio.Trading.Adapters.Ctp`：CTP TraderApi 适配器。
- `TradingStudio.Trading.Host`：交易运行时。

依赖规则：

- 只依赖 `Shared.Contracts`/`Shared.Domain`，不引用 MarketData、Strategy、Risk 的实现。
- CTP 类型只允许出现在 `Adapters.Ctp`。
- 交易指令不依赖实时推送的可靠性；关键状态以交易回报和查询为准。
