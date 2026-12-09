# 平台架构测试

用于约束跨模块依赖和分层边界，后续在此加入：

- 业务模块之间不得直接 `ProjectReference`。
- `src/Shared` 不得引用业务模块。
- `clients` 只能引用 `Shared.Contracts`/API 客户端。
- CTP、DuckDB、Parquet 等供应商类型只能出现在对应适配器项目。

当前 MarketData 内部边界仍由
[src/Tests/Server/MarketData/TradingStudio.MarketData.Architecture.Tests](../MarketData/TradingStudio.MarketData.Architecture.Tests)
覆盖；平台级规则在引入第二个业务模块时启用。
