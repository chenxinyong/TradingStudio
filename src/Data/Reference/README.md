# TradingStudio 静态参考数据

`src/Data/Reference/` 存放跨模块共享的静态参考数据；当前包括 `symbols.json` 和
`calendars/`。行情、策略、回测、交易和监控模块通过共享契约或配置引用这些数据，
不在各自模块内复制。

## symbols.json

`symbols.json` 是国内期货品种的**静态元数据参考**，不是交易日历，也不是唯一的交易规则来源。

用途：

- 合约乘数、最小变动价位、报价单位、交割方式、月份、保证金率参考。
- 品种日盘/夜盘的文本描述，用于人工核对和生成测试数据。
- 不直接决定 Worker 的交易时段；Worker 使用 `ChinaFuturesSessions` 和后续的
  `ExchangeTradingCalendar`。

权威来源优先级：

1. 交易所合约细则、交易时间公告、节假日公告。
2. CTP 返回的 `TradingDay` 和实际行情。
3. 期货公司整理的交易时间表（交叉验证）。
4. 本文件。

## 更新规则

`symbols.json` 需要维护，不是一次性文件：

- **事件驱动**：交易所新增品种、调整夜盘、调整交易时间、发布节假日安排时立即更新。
- **定期复核**：至少每季度一次；每年 12 月核对下一年度节假日和夜盘安排。
- **重点时点**：春节、国庆等长假前，必须核对节前夜盘是否关闭、节后交易日归属。
- **自动校验**：`src/Tests/Server/MarketData/TradingStudio.MarketData.Ctp.Tests/SymbolsCatalogTests.cs` 会校验唯一性、交易所、
  交易时间格式和已知品种边界；CI 失败时必须人工确认。
- **运行时校验**：Worker 用 CTP `TradingDay` 与本地日历对账；不一致产生告警，
  不能静默接受或静默拒绝整段行情。

## 2026-12-05 修正

- SHFE `SS`、`AO` 夜盘结束改为 `01:00`。
- INE `EC` 移除夜盘（仅日盘）。
- DCE `C`、`CS` 增加夜盘 `21:00-23:00`。
- CZCE `PK`、`UR`、`SF`、`SM` 移除夜盘。
- 移除错误的 `CZCE PS`；多晶硅 `PS` 属于 GFEX。

## 交易日历

交易日历独立放在 `src/Data/Reference/calendars/`，规则见
[calendars/README.md](calendars/README.md)。目前已录入 2026 年交易日和
夜盘关闭日；2027 年日历需要在 2026-12-31 前补充。

## 尚未覆盖

- `symbols.json` 还没有成为 Worker 的运行时品种目录，代码仍有硬编码品种表。
- 品种交易时间的生效日期和历史版本：当前文件只代表 `reviewedAt` 时点。
- 交易所临时公告、特殊交易日：需要人工更新并记录来源。
- 2027 年度交易日历。
