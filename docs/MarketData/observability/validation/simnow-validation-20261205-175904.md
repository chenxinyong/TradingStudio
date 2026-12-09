# SimNow 验证报告

- 时间：2026-12-05 17:59:04 +08:00
- 合约：rb2612
- BrokerId：9999
- 行情前置：tcp://182.254.243.31:40011
- 交易前置：tcp://182.254.243.31:40001
- Worker 退出：运行中被脚本停止
- 最后 Tick 年龄（秒）：无
- 拒绝快照：4
- 结果：**NO_TICKS**
- 说明：NO_TICKS 表示登录/健康正常，但非交易时段可能没有 Tick；
  FAIL（检测到队列丢弃）表示收到行情但存在数据缺失。若 Ticks=0 且
  Rejected>0，说明快照被交易时段/合约映射校验拒绝，查看日志 event=3301。

## 结论

- 7×24 环境登录/订阅/健康链路通过：TD 登录成功、结算确认成功、
  `rb2612` 订阅确认，`marketdata_shards_connected=1`，`/health` 返回健康。
- 7×24 环境返回的是测试快照，时间为 `20261203 18:0x`，不在 RB 交易时段；
  归一化按设计拒绝 4 条，因此 `Ticks=0`、结果为 `NO_TICKS`。
- 这不是连接或订阅失败，也不能据此判断真实行情链路；真实 Tick 归一化需在
  21:00 夜盘或下一交易时段使用第一套环境 `30011/30001` 验证。

## 采样

| 时间 | 健康 | Ticks | LastTickAge(s) | InSession | ShardsConnected | Rejected | RawDropped | BarsDropped |
| --- | --- | --- | --- | --- | --- | --- | --- | --- |
| 17:58:03 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:05 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:07 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:09 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:11 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:13 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:15 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:17 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:19 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:21 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:23 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:25 | 异常(503) | 0 | -1 | 0 | 0 | 0 | 0 | 0 |
| 17:58:28 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:30 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:32 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:34 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:36 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:38 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:40 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:42 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:44 | 健康 | 0 | -1 | 0 | 1 | 1 | 0 | 0 |
| 17:58:46 | 健康 | 0 | -1 | 0 | 1 | 2 | 0 | 0 |
| 17:58:48 | 健康 | 0 | -1 | 0 | 1 | 2 | 0 | 0 |
| 17:58:50 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |
| 17:58:52 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |
| 17:58:54 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |
| 17:58:56 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |
| 17:58:58 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |
| 17:59:00 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |
| 17:59:02 | 健康 | 0 | -1 | 0 | 1 | 4 | 0 | 0 |

## 日志尾部

~~~text
2026-12-05 17:58:03.486 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace= span= TradingStudio.MarketData.Worker.MarketDataWorker: 行情采集服务启动：数据库=%TEMP%\marketdata-simnow-<run>\market.duckdb，健康文件=%TEMP%\marketdata-simnow-<run>\health.json，归档目录=%TEMP%\marketdata-simnow-<run>\archive，合约=[rb2612, rb2612]，分片=1，Raw 队列=100000，分钟线队列=10000，批量=2000，健康间隔=2 秒，归档时间=23:59。
2026-12-05 17:58:03.535 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace= span= TradingStudio.MarketData.Worker.MarketDataWorker: 行情数据库已打开：%TEMP%\marketdata-simnow-<run>\market.duckdb。
2026-12-05 17:58:03.536 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace= span= TradingStudio.MarketData.Worker.MarketDataWorker: 持久化 checkpoint=0，事件序列从 1 开始。
2026-12-05 17:58:03.544 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace= span= TradingStudio.MarketData.Worker.MarketDataWorker: CTP 配置：CTP 配置 { 经纪商 = 9999, 用户 = <已脱敏用户>, 密码 = [已隐藏], 行情前置 = tcp://182.254.243.31:40011（SimNow 7×24 开发环境（交易日 16:00-次日 09:00，非交易日 16:00-次日 12:00））, 交易前置 = tcp://182.254.243.31:40001（SimNow 7×24 开发环境（交易日 16:00-次日 09:00，非交易日 16:00-次日 12:00））, AppId = si****************, AuthCode = [已隐藏] }
2026-12-05 17:58:03.553 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=6dee8ee9a7cf0092 TradingStudio.MarketData.Worker.MarketDataWorker: 正在登录 TD 前置并发现合约……
2026-12-05 17:58:11.424 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=6dee8ee9a7cf0092 TradingStudio.MarketData.Worker.MarketDataWorker: TD 登录成功，开始按配置查询合约。
2026-12-05 17:58:11.427 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=6dee8ee9a7cf0092 TradingStudio.MarketData.Worker.MarketDataWorker: 查询合约 rb2612，候选=[RB2612, RB612]。
2026-12-05 17:58:25.294 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=6dee8ee9a7cf0092 TradingStudio.MarketData.Worker.MarketDataWorker: TD 未返回合约 rb2612，改用本地合约缓存 rb2612（到期 20261215）。
2026-12-05 17:58:25.304 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=6dee8ee9a7cf0092 TradingStudio.MarketData.Worker.MarketDataWorker: TD 合约发现完成：共 1 个合约，1 个分片。
2026-12-05 17:58:25.304 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=6dee8ee9a7cf0092 TradingStudio.MarketData.Worker.MarketDataWorker: 订阅计划：合约=RB2612，CTP=rb2612，到期=20261215，分片=0。
2026-12-05 17:58:25.304 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 开始启动恢复：范围 2026-12-03 17:58:25 ~ 2026-12-05 17:58:25。
2026-12-05 17:58:25.313 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 启动恢复完成：重建 0 根分钟 K 线。
2026-12-05 17:58:25.316 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 写入器已启动：Raw 队列容量=100000，分钟线队列容量=10000。
2026-12-05 17:58:25.322 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 活跃分钟恢复完成，开始连接行情前置。
2026-12-05 17:58:25.323 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 归档游标：无（从上一个交易日开始）；每日归档时间=23:59。
2026-12-05 17:58:25.324 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 启动行情分片 0：订阅 1 个合约 [rb2612]。
2026-12-05 17:58:25.331 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event=3205 trace=d46731e920ce255319eb12abda8599cd span=2dce9694392759ba TradingStudio.MarketData.Worker.MarketDataWorker: 行情分片 0 状态：连接中（第 1 次连接）。
2026-12-05 17:58:25.365 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event= trace=d46731e920ce255319eb12abda8599cd span=539ae380caed0f77 TradingStudio.MarketData.Worker.MarketDataWorker: 运行状态：合约=1，Raw 队列=0/100000，分钟线队列=0/10000，已写入=0，丢弃=0，checkpoint=0，最后 tick=无，最后 K 线=无。
2026-12-05 17:58:26.985 +08:00 [信息] [TradingStudio.MarketData.Worker/MarketData] event=3201 trace=d46731e920ce255319eb12abda8599cd span=2dce9694392759ba TradingStudio.MarketData.Worker.MarketDataWorker: 行情分片 0 已连接（第 1 次连接）。
2026-12-05 17:58:26.991 +08:00 [警告] [TradingStudio.MarketData.Worker/MarketData] event=3301 trace=d46731e920ce255319eb12abda8599cd span=2dce9694392759ba TradingStudio.MarketData.Worker.MarketDataWorker: 分片 0 拒绝行情快照（累计 1 条）：行情时间 20261203 18:05:54 不在合约 rb2612 的配置交易时段内。
~~~

## 健康文件

~~~json
{"state":"Connected","healthy":true,"checkpoint":0,"written":0,"dropped":0,"activeInstruments":1,"rawQueueDepth":0,"barQueueDepth":0,"reconnects":0,"rejectedSnapshots":4,"connectionReason":null,"lastTickAt":null,"lastBarAt":null,"lastArchivedDay":null,"failure":null,"updatedAt":"2026-12-05T09:59:03.5371119+00:00"}
~~~
