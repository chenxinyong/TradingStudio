# MarketData 性能基准（2026-12-05）

命令：

```powershell
dotnet run --project src\Benchmarks\MarketData\TradingStudio.MarketData.Benchmarks `
  --configuration Release -- 200000
```

环境：Windows 11、.NET 10（历史基准；当前仓库已升级 .NET 11）、Release、本机单进程。使用仓库现有的自定义
`BenchmarkRunner`（非 BenchmarkDotNet），结果用于性能门禁对比。

| 基准 | 吞吐 | P50 (µs) | P95 (µs) | P99 (µs) | 分配/操作 |
| --- | --- | --- | --- | --- | --- |
| snapshot-enqueue-struct | 2,762,729/s | 0.2 | 0.7 | 2.3 | 0 B |
| snapshot-enqueue-class | 3,807,421/s | 0.1 | 0.8 | 1.9 | 0 B |
| snapshot-enqueue-ring | 11,350,029/s | 0.1 | 0.1 | 0.2 | 0 B |
| minute-aggregation | 662,982/s | 1.6 | 2.1 | 3.1 | 32.1 B |
| logging-disabled | 14,297,561/s | 0.0 | 0.1 | 0.1 | 0 B |
| raw-writer（批量 flush） | 38,141/s | 22,348.9 | 114,137.2 | 140,784.9 | 0 B |
| raw-replay | 75,364/s | 0.0 | 0.0 | 0.0 | 0 B |

## 门禁

`PerformanceGates` 全部通过：

- `snapshot-enqueue-struct` P99 <= 20 µs、吞吐 >= 200k/s、分配 <= 128 B/op；
- `minute-aggregation` P99 <= 1000 µs；
- `raw-writer` 批量 flush P99 <= 1000 ms；
- `logging-disabled` 分配 <= 1 B/op、吞吐 >= 1M/s。

## 说明

- `logging-disabled` 使用 `NullLogger` + Source Generated `[LoggerMessage]`，
  验证 Debug 日志在 `IsEnabled=false` 时不会格式化字符串或分配。
- Tick 热路径不写日志、不创建 Span；该基准是热路径日志门禁，不是鼓励在
  Tick 上记录日志。
- `raw-writer` 是批量写 DuckDB 的 flush 延迟，P99 与磁盘/批大小相关，
  门禁上限 1000 ms。
