# Risk（风控模块）

负责硬性风控、可配置风控规则和交易前检查。所有订单意图在进入交易执行前必须经过
`RiskPipeline`；实盘还需人工审批，审批绑定账户、合约、方向、开平、数量、价格与有效期。

## 项目

| 项目 | 说明 |
| --- | --- |
| `TradingStudio.Risk.Abstractions` | `RiskLimits`、`RiskEvaluationContext`、`RiskDecision`、`IRiskPipeline`、`IRiskRule`、`OrderApproval`、`IOrderApprovalValidator`、`IRiskReservationLedger` |
| `TradingStudio.Risk.Core` | `RiskPipeline`、13 条事前规则、`OrderApprovalValidator`、`InMemoryRiskReservationLedger` |

测试位于 `src/Tests/Server/Risk/TradingStudio.Risk.Tests/`。

## 当前已实现（v0.1 基础内核）

- 事前规则：交易权限、交易时段、风控状态（`ReduceOnly`/`Paused`/`EmergencyStop`）、
  委托数量、限价/市价参考价与涨跌停校验、行情时效（默认 5 秒）、合约乘数、
  单笔名义金额上限、一分钟委托频率、在途委托数、重复委托、单合约净持仓上限、
  可用资金与保证金占用率。
- 所有规则都会执行并在 `RiskDecision.Rules` 中保留规则版本、阈值与失败原因；
  任一事前规则失败即 `Rejected`。
- 实盘审批：`RequireManualApproval=true` 时，缺少审批返回 `RequiresApproval`
  （`approval_required`）；账户/合约/方向/开平/数量/限价变化返回 `approval_mismatch`，
  过期返回 `approval_expired`。
- `InMemoryRiskReservationLedger`：按 `reservationId` 预占/释放保证金与名义金额，
  可按账户汇总在途占用；用于调用方在审批通过后预占、成交或撤单确认后释放。

## 依赖规则

- 只依赖 `Shared.Contracts`（`TradingStudio.Shared.Contracts.Trading` 下的订单、行情、
  持仓、账户契约）。
- 不引用 Trading 执行器或 MarketData 实现。
- 硬性风控不可绕过；规则调整后需提升 `RiskLimits.RuleVersion` 以便审计追溯。

## 尚未实现

- 事中监控（在途委托、成交转占用、浮亏、敞口）、事后核对（对账、日内损益、回撤）。
- 持久化审计与审批存储、交易/回测/实时模拟宿主接入。
- 合约级别的保证金率、手续费与乘数主数据（当前由调用方在 `Context`/`OrderIntent` 中提供）。
