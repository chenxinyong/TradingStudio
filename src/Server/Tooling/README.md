# Tooling（工具模块）

产品级工具，区别于 `src/Ops/` 下的部署/验证/安全脚本。

当前项目：

- `MarketData/TradingStudio.MarketData.Rebuild`：从 Raw 事件重建分钟线与派生线。
- `MarketData/TradingStudio.MarketData.Export.Parquet`：导出 DuckDB 数据到 Parquet 归档。
- `MarketData/SimNowSmoke`：SimNow MD/TD 登录、订阅与持久化 smoke 测试。

约定：

- 工具只通过模块公共接口访问数据，不复制模块内部类型。
- 诊断工具不写入生产数据库。
- 运维脚本放 `src/Ops/`，产品工具放 `src/Server/Tooling/`。
