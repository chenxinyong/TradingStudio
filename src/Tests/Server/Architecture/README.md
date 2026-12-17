# 平台架构测试

`TradingStudio.Architecture.Tests` 扫描 `src/` 下全部 `.csproj` 与源码，约束平台级模块边界和依赖方向：

- 业务模块之间不得直接 `ProjectReference`（`src/Server/<Module>`，`Tooling` 除外）；
  `*.Host` 编排项目可以跨模块引用。
- `src/Shared` 项目不得引用业务模块，只能引用 `src/Shared` 内部项目。
- `src/Clients` 项目只能引用 `TradingStudio.Shared.Contracts` 或 `src/Clients` 下项目。
- `Agents.Abstractions`/`Agents.Core` 不得引用其他业务模块；`Agents.*` 项目不得引用
  DuckDB/Parquet/CTP 供应商实现或包。
- CTP、DuckDB、Parquet 的 `PackageReference` 与 `using` 只能出现在对应
  `*.Adapters.Ctp`、`*.Persistence.DuckDB`、`*.Archive.Parquet` 项目。

规则说明见 [docs/architecture/overview.md](../../../../docs/architecture/overview.md)
的“平台模块规则”。新增模块时同步更新 `PlatformArchitectureRules` 与
`PlatformArchitectureTests`；每条规则都有基于合成项目图的用例，确保规则本身有效。

运行：

```powershell
dotnet test src/Tests/Server/Architecture/TradingStudio.Architecture.Tests/TradingStudio.Architecture.Tests.csproj --configuration Release
```

MarketData 内部的分层约束仍由
[src/Tests/Server/MarketData/TradingStudio.MarketData.Architecture.Tests](../MarketData/TradingStudio.MarketData.Architecture.Tests)
覆盖。
