# SimNow 验证报告

- 时间：2026-12-05 18:51:16 +08:00
- 合约：rb2701
- BrokerId：9999
- 行情前置：tcp://182.254.243.31:40011
- 交易前置：tcp://182.254.243.31:40001
- Worker 退出：运行中被脚本停止
- 最后 Tick 年龄（秒）：无
- 拒绝快照：55756
- 结果：**NO_TICKS**
- 说明：NO_TICKS 表示登录/健康正常，但非交易时段可能没有 Tick；
  FAIL（检测到队列丢弃）表示收到行情但存在数据缺失。若 Ticks=0 且
  Rejected>0，说明快照被交易时段/合约映射校验拒绝，查看日志 event=3301。

## 采样

| 时间 | 健康 | Ticks | LastTickAge(s) | InSession | ShardsConnected | Rejected | RawDropped | BarsDropped |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 18:48:16 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:18 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:20 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:22 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:24 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:26 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:28 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:30 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:32 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:34 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:36 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:38 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:40 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:42 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:45 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:47 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:49 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:51 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:53 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:55 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:57 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:48:59 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:01 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:03 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:05 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:07 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:09 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:11 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:13 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:15 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:17 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:19 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:21 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:23 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:25 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 18:49:27 | 异常(503) | 0 | -1 | 0 | 0 | 773 | 0 | 0 |
| 18:49:29 | 异常(503) | 0 | -1 | 0 | 2 | 1300 | 0 | 0 |
| 18:49:31 | 异常(503) | 0 | -1 | 0 | 2 | 3069 | 0 | 0 |
| 18:49:33 | 健康 | 0 | -1 | 0 | 4 | 4308 | 0 | 0 |
| 18:49:35 | 健康 | 0 | -1 | 0 | 4 | 5264 | 0 | 0 |
| 18:49:37 | 健康 | 0 | -1 | 0 | 4 | 6236 | 0 | 0 |
| 18:49:39 | 健康 | 0 | -1 | 0 | 4 | 7280 | 0 | 0 |
| 18:49:41 | 健康 | 0 | -1 | 0 | 4 | 8639 | 0 | 0 |
| 18:49:43 | 健康 | 0 | -1 | 0 | 4 | 9530 | 0 | 0 |
| 18:49:45 | 健康 | 0 | -1 | 0 | 4 | 10305 | 0 | 0 |
| 18:49:47 | 健康 | 0 | -1 | 0 | 4 | 11555 | 0 | 0 |
| 18:49:49 | 健康 | 0 | -1 | 0 | 4 | 12740 | 0 | 0 |
| 18:49:51 | 健康 | 0 | -1 | 0 | 4 | 13955 | 0 | 0 |
| 18:49:53 | 健康 | 0 | -1 | 0 | 4 | 14674 | 0 | 0 |
| 18:49:55 | 健康 | 0 | -1 | 0 | 4 | 15922 | 0 | 0 |
| 18:49:57 | 健康 | 0 | -1 | 0 | 4 | 16897 | 0 | 0 |
| 18:49:59 | 健康 | 0 | -1 | 0 | 4 | 17997 | 0 | 0 |
| 18:50:01 | 健康 | 0 | -1 | 0 | 4 | 19097 | 0 | 0 |
| 18:50:03 | 健康 | 0 | -1 | 0 | 4 | 20475 | 0 | 0 |
| 18:50:05 | 健康 | 0 | -1 | 0 | 4 | 21880 | 0 | 0 |
| 18:50:07 | 健康 | 0 | -1 | 0 | 4 | 22837 | 0 | 0 |
| 18:50:09 | 健康 | 0 | -1 | 0 | 4 | 24235 | 0 | 0 |
| 18:50:11 | 健康 | 0 | -1 | 0 | 4 | 25346 | 0 | 0 |
| 18:50:13 | 健康 | 0 | -1 | 0 | 4 | 26474 | 0 | 0 |
| 18:50:15 | 健康 | 0 | -1 | 0 | 4 | 27430 | 0 | 0 |
| 18:50:17 | 健康 | 0 | -1 | 0 | 4 | 28497 | 0 | 0 |
| 18:50:19 | 健康 | 0 | -1 | 0 | 4 | 29291 | 0 | 0 |
| 18:50:22 | 健康 | 0 | -1 | 0 | 4 | 30139 | 0 | 0 |
| 18:50:24 | 健康 | 0 | -1 | 0 | 4 | 31475 | 0 | 0 |
| 18:50:26 | 健康 | 0 | -1 | 0 | 4 | 32400 | 0 | 0 |
| 18:50:28 | 健康 | 0 | -1 | 0 | 4 | 33463 | 0 | 0 |
| 18:50:30 | 健康 | 0 | -1 | 0 | 4 | 34485 | 0 | 0 |
| 18:50:32 | 健康 | 0 | -1 | 0 | 4 | 35135 | 0 | 0 |
| 18:50:34 | 健康 | 0 | -1 | 0 | 4 | 36229 | 0 | 0 |
| 18:50:36 | 健康 | 0 | -1 | 0 | 4 | 36992 | 0 | 0 |
| 18:50:38 | 健康 | 0 | -1 | 0 | 4 | 37743 | 0 | 0 |
| 18:50:40 | 健康 | 0 | -1 | 0 | 4 | 39234 | 0 | 0 |
| 18:50:42 | 健康 | 0 | -1 | 0 | 4 | 40240 | 0 | 0 |
| 18:50:44 | 健康 | 0 | -1 | 0 | 4 | 41262 | 0 | 0 |
| 18:50:46 | 健康 | 0 | -1 | 0 | 4 | 42064 | 0 | 0 |
| 18:50:48 | 健康 | 0 | -1 | 0 | 4 | 42981 | 0 | 0 |
| 18:50:50 | 健康 | 0 | -1 | 0 | 4 | 44095 | 0 | 0 |
| 18:50:52 | 健康 | 0 | -1 | 0 | 4 | 44919 | 0 | 0 |
| 18:50:54 | 健康 | 0 | -1 | 0 | 4 | 46005 | 0 | 0 |
| 18:50:56 | 健康 | 0 | -1 | 0 | 4 | 46877 | 0 | 0 |
| 18:50:58 | 健康 | 0 | -1 | 0 | 4 | 47800 | 0 | 0 |
| 18:51:00 | 健康 | 0 | -1 | 0 | 4 | 48537 | 0 | 0 |
| 18:51:02 | 健康 | 0 | -1 | 0 | 4 | 49765 | 0 | 0 |
| 18:51:04 | 健康 | 0 | -1 | 0 | 4 | 51020 | 0 | 0 |
| 18:51:06 | 健康 | 0 | -1 | 0 | 4 | 52038 | 0 | 0 |
| 18:51:08 | 健康 | 0 | -1 | 0 | 4 | 52906 | 0 | 0 |
| 18:51:10 | 健康 | 0 | -1 | 0 | 4 | 53719 | 0 | 0 |
| 18:51:12 | 健康 | 0 | -1 | 0 | 4 | 54902 | 0 | 0 |
| 18:51:14 | 健康 | 0 | -1 | 0 | 4 | 55756 | 0 | 0 |

## 日志尾部

~~~text
2026-12-05 18:51:00.583 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 48700 条）：行情时间 20261203 18:58:31 不在合约 p2701 的配置交易时段内。
2026-12-05 18:51:00.931 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 48800 条）：行情时间 20261203 18:58:29 不在合约 ag2708 的配置交易时段内。
2026-12-05 18:51:01.003 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 48900 条）：行情时间 20261203 18:58:30 不在合约 rb2704 的配置交易时段内。
2026-12-05 18:51:01.004 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 49000 条）：行情时间 20261203 18:58:31 不在合约 zn2708 的配置交易时段内。
2026-12-05 18:51:01.049 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 49100 条）：行情时间 20261203 18:58:31 不在合约 lu2708 的配置交易时段内。
2026-12-05 18:51:01.202 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 49200 条）：行情时间 20261203 18:58:05 不在合约 ru2709 的配置交易时段内。
2026-12-05 18:51:01.282 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 49300 条）：行情时间 20261203 18:58:31 不在合约 si2703 的配置交易时段内。
2026-12-05 18:51:01.596 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 49400 条）：行情时间 20261203 18:58:31 不在合约 nr2705 的配置交易时段内。
2026-12-05 18:51:01.717 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 49500 条）：行情时间 20261203 18:58:32 不在合约 pb2701 的配置交易时段内。
2026-12-05 18:51:01.911 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 49600 条）：行情时间 20261203 18:58:32 不在合约 IH2706 的配置交易时段内。
2026-12-05 18:51:02.348 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 49700 条）：行情时间 20261203 18:58:31 不在合约 eb2701 的配置交易时段内。
2026-12-05 18:51:02.605 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 49800 条）：行情时间 20261203 18:58:32 不在合约 sc2703 的配置交易时段内。
2026-12-05 18:51:02.787 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 49900 条）：行情时间 20261203 18:58:33 不在合约 nr2707 的配置交易时段内。
2026-12-05 18:51:02.884 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 50000 条）：行情时间 20261203 18:58:32 不在合约 hc2703 的配置交易时段内。
2026-12-05 18:51:03.334 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 50100 条）：行情时间 20261203 18:58:06 不在合约 sn2701 的配置交易时段内。
2026-12-05 18:51:03.376 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 50200 条）：行情时间 20261203 18:58:33 不在合约 IC2703 的配置交易时段内。
2026-12-05 18:51:03.567 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 50300 条）：行情时间 20261203 18:58:32 不在合约 CF705 的配置交易时段内。
2026-12-05 18:51:03.792 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 50400 条）：行情时间 20261203 18:58:34 不在合约 au2701 的配置交易时段内。
2026-12-05 18:51:04.078 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 50500 条）：行情时间 20261203 18:58:33 不在合约 IC2612 的配置交易时段内。
2026-12-05 18:51:04.080 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 50600 条）：行情时间 20261203 18:58:33 不在合约 eg2704 的配置交易时段内。
2026-12-05 18:51:04.171 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 50700 条）：行情时间 20261203 18:58:34 不在合约 fu2707 的配置交易时段内。
2026-12-05 18:51:04.294 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 50800 条）：行情时间 20261203 18:58:33 不在合约 v2705 的配置交易时段内。
2026-12-05 18:51:04.346 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 50900 条）：行情时间 20261203 18:58:06 不在合约 p2704 的配置交易时段内。
2026-12-05 18:51:04.451 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 51000 条）：行情时间 20261203 18:58:34 不在合约 pb2705 的配置交易时段内。
2026-12-05 18:51:04.870 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 51100 条）：行情时间 20261203 18:58:34 不在合约 ec2704 的配置交易时段内。
2026-12-05 18:51:05.269 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 51200 条）：行情时间 20261203 18:58:34 不在合约 zn2708 的配置交易时段内。
2026-12-05 18:51:05.452 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 51300 条）：行情时间 20261203 18:58:34 不在合约 al2706 的配置交易时段内。
2026-12-05 18:51:05.594 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 51400 条）：行情时间 20261203 18:58:35 不在合约 ad2704 的配置交易时段内。
2026-12-05 18:51:05.808 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 51500 条）：行情时间 20261203 18:58:35 不在合约 sc2702 的配置交易时段内。
2026-12-05 18:51:05.877 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 51600 条）：行情时间 20261203 18:58:36 不在合约 ni2707 的配置交易时段内。
2026-12-05 18:51:06.056 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 51700 条）：行情时间 20261203 18:58:36 不在合约 CY703 的配置交易时段内。
2026-12-05 18:51:06.251 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 51800 条）：行情时间 20261203 18:58:07 不在合约 op2703 的配置交易时段内。
2026-12-05 18:51:06.346 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 51900 条）：行情时间 20261203 18:58:36 不在合约 TA704 的配置交易时段内。
2026-12-05 18:51:06.376 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 52000 条）：行情时间 20261203 18:58:36 不在合约 eb2709 的配置交易时段内。
2026-12-05 18:51:06.888 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 52100 条）：行情时间 20261203 18:58:36 不在合约 br2708 的配置交易时段内。
2026-12-05 18:51:07.122 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 52200 条）：行情时间 20261203 18:58:37 不在合约 l2701 的配置交易时段内。
2026-12-05 18:51:07.741 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 52300 条）：行情时间 20261203 18:58:34 不在合约 MA707 的配置交易时段内。
2026-12-05 18:51:08.000 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 52400 条）：行情时间 20261203 18:58:38 不在合约 jd2701 的配置交易时段内。
2026-12-05 18:51:08.110 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 52500 条）：行情时间 20261203 18:58:38 不在合约 p2702 的配置交易时段内。
2026-12-05 18:51:08.113 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 52600 条）：行情时间 20261203 18:58:08 不在合约 hc2709 的配置交易时段内。
2026-12-05 18:51:08.235 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 52700 条）：行情时间 20261203 18:58:38 不在合约 wr2707 的配置交易时段内。
2026-12-05 18:51:08.386 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 52800 条）：行情时间 20261203 18:58:35 不在合约 lh2701 的配置交易时段内。
2026-12-05 18:51:08.406 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 52900 条）：行情时间 20261203 18:58:38 不在合约 IM2701 的配置交易时段内。
2026-12-05 18:51:08.522 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 53000 条）：行情时间 20261203 18:58:39 不在合约 CJ701 的配置交易时段内。
2026-12-05 18:51:08.736 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 53100 条）：行情时间 20261203 18:58:39 不在合约 rb2710 的配置交易时段内。
2026-12-05 18:51:08.915 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 53200 条）：行情时间 20261203 18:58:36 不在合约 rb2705 的配置交易时段内。
2026-12-05 18:51:09.237 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 53300 条）：行情时间 20261203 18:58:39 不在合约 j2707 的配置交易时段内。
2026-12-05 18:51:09.524 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 53400 条）：行情时间 20261203 18:58:36 不在合约 hc2702 的配置交易时段内。
2026-12-05 18:51:09.737 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 53500 条）：行情时间 20261203 18:58:37 不在合约 IH2706 的配置交易时段内。
2026-12-05 18:51:09.988 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 53600 条）：行情时间 20261203 18:58:09 不在合约 ss2704 的配置交易时段内。
2026-12-05 18:51:10.058 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 53700 条）：行情时间 20261203 18:58:38 不在合约 fu2702 的配置交易时段内。
2026-12-05 18:51:10.542 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 53800 条）：行情时间 20261203 18:58:40 不在合约 l2706 的配置交易时段内。
2026-12-05 18:51:10.642 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 53900 条）：行情时间 20261203 18:58:40 不在合约 rb2708 的配置交易时段内。
2026-12-05 18:51:10.700 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 54000 条）：行情时间 20261203 18:58:38 不在合约 pg2706 的配置交易时段内。
2026-12-05 18:51:10.868 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 54100 条）：行情时间 20261203 18:58:39 不在合约 cu2701 的配置交易时段内。
2026-12-05 18:51:10.990 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 54200 条）：行情时间 20261203 18:58:41 不在合约 pg2703 的配置交易时段内。
2026-12-05 18:51:11.549 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 54300 条）：行情时间 20261203 18:58:09 不在合约 sn2705 的配置交易时段内。
2026-12-05 18:51:11.633 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 54400 条）：行情时间 20261203 18:58:40 不在合约 l2707 的配置交易时段内。
2026-12-05 18:51:11.758 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 54500 条）：行情时间 20261203 18:58:41 不在合约 rb2708 的配置交易时段内。
2026-12-05 18:51:12.376 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 54600 条）：行情时间 20261203 18:58:41 不在合约 v2701 的配置交易时段内。
2026-12-05 18:51:12.378 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 54700 条）：行情时间 20261203 18:58:41 不在合约 cs2703 的配置交易时段内。
2026-12-05 18:51:12.444 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 54800 条）：行情时间 20261203 18:58:40 不在合约 au2712 的配置交易时段内。
2026-12-05 18:51:12.499 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 54900 条）：行情时间 20261203 18:58:42 不在合约 bz2704 的配置交易时段内。
2026-12-05 18:51:13.127 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 55000 条）：行情时间 20261203 18:58:42 不在合约 SF705 的配置交易时段内。
2026-12-05 18:51:13.129 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 55100 条）：行情时间 20261203 18:58:43 不在合约 RM705 的配置交易时段内。
2026-12-05 18:51:13.387 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 55200 条）：行情时间 20261203 18:58:42 不在合约 si2701 的配置交易时段内。
2026-12-05 18:51:13.592 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 55300 条）：行情时间 20261203 18:58:43 不在合约 jm2703 的配置交易时段内。
2026-12-05 18:51:14.030 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 55400 条）：行情时间 20261203 18:58:43 不在合约 PL701 的配置交易时段内。
2026-12-05 18:51:14.181 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 55500 条）：行情时间 20261203 18:58:41 不在合约 lh2703 的配置交易时段内。
2026-12-05 18:51:14.356 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 55600 条）：行情时间 20261203 18:58:44 不在合约 IF2612 的配置交易时段内。
2026-12-05 18:51:14.534 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 55700 条）：行情时间 20261203 18:58:44 不在合约 bc2701 的配置交易时段内。
2026-12-05 18:51:14.620 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 55800 条）：行情时间 20261203 18:58:44 不在合约 pb2703 的配置交易时段内。
2026-12-05 18:51:15.002 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 55900 条）：行情时间 20261203 18:58:44 不在合约 hc2707 的配置交易时段内。
2026-12-05 18:51:15.277 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 56000 条）：行情时间 20261203 18:58:45 不在合约 bz2612 的配置交易时段内。
2026-12-05 18:51:15.333 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 56100 条）：行情时间 20261203 18:58:45 不在合约 IF2612 的配置交易时段内。
2026-12-05 18:51:15.744 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 56200 条）：行情时间 20261203 18:58:10 不在合约 hc2705 的配置交易时段内。
2026-12-05 18:51:15.745 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=9b47376a8faf97e4 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 56300 条）：行情时间 20261203 18:58:10 不在合约 ag2711 的配置交易时段内。
2026-12-05 18:51:15.827 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=5ba3dc63f67982c5 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 3 拒绝行情快照（累计 56400 条）：行情时间 20261203 18:58:42 不在合约 pb2701 的配置交易时段内。
2026-12-05 18:51:15.972 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=4e736bd2933ec10c TradingStudio.MarketData.Worker.MarketDataWorker: 分片 2 拒绝行情快照（累计 56500 条）：行情时间 20261203 18:58:46 不在合约 sc2702 的配置交易时段内。
2026-12-05 18:51:16.333 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=4bd1623f763737aa79c66bac4239c2fe span=3a8660c12d660460 TradingStudio.MarketData.Worker.MarketDataWorker: 分片 1 拒绝行情快照（累计 56600 条）：行情时间 20261203 18:58:46 不在合约 fu2706 的配置交易时段内。
~~~

## 健康文件

~~~json
{"state":"Connected","healthy":true,"checkpoint":0,"written":0,"dropped":0,"activeInstruments":852,"desiredSubscriptions":852,"activeSubscriptions":852,"receivingInstruments":0,"staleInstruments":0,"missingInstruments":0,"rawQueueDepth":0,"barQueueDepth":0,"reconnects":0,"rejectedSnapshots":29989,"connectionReason":null,"lastTickAt":null,"lastBarAt":null,"lastArchivedDay":null,"failure":null,"updatedAt":"2026-12-05T10:50:21.7550195+00:00"}
~~~
