# Desktop 客户端

计划使用 .NET 11 + WPF，项目目录建议为 `TradingStudio.Client.Wpf/`。

- MVVM 结构，界面线程不阻塞行情接收。
- 只引用 `TradingStudio.Shared.Contracts` 和 API/SignalR 客户端。
- 不直接引用 `TradingStudio.MarketData.*`、DuckDB 或 CTP 适配器。
- 目标框架使用 `net11.0-windows`，加入解决方案的 `src/Clients` 文件夹。
