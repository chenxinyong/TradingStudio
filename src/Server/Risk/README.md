# Risk（风控模块）

负责硬性风控、可配置风控规则和交易前检查。

计划项目：

- `TradingStudio.Risk.Abstractions`：`IRiskRule`、风险决策、组合快照。
- `TradingStudio.Risk.Core`：硬性检查、规则管道、拒绝原因。
- `TradingStudio.Risk.Host`（可选）：独立风控服务。

依赖规则：

- 只依赖 `Shared.Contracts`/`Shared.Domain`。
- 不引用 Trading 执行器或 MarketData 实现；输入通过共享组合/订单契约传递。
- 硬性风控不可绕过；软性规则可配置，但必须留下审计记录。
