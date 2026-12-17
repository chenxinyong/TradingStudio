# Web 客户端

技术栈：Vue 3 + Vite + TypeScript + Naive UI + TradingView Lightweight Charts。

- 通过 HTTP 查询 schema、合约、历史 K 线和归档数据。
- 通过 SignalR WebSocket 订阅 `/hub/marketdata` 的批量行情。
- 从 `/openapi/v1.json` 生成 TypeScript DTO，不手工维护接口类型。
- 认证使用 API Key；浏览器环境通过 `access_token` 查询参数连接 SignalR。
- 后续 AI 流式输出与结构化界面结果基于 Naive UI 组件和结构化 block 渲染，
  不让模型直接输出 HTML 或脚本。

## UI 与图表选型

- **基础组件**：Naive UI，负责表格、表单、卡片、标签、弹窗、审批按钮等通用界面。
- **K 线与金融时序图**：TradingView Lightweight Charts v5（Apache-2.0）。
  覆盖 `Candlestick`、`Line`、`Area`、`Bar`、`Baseline`、`Histogram`，
  通过多 pane 支持成交量、MACD 等副图；回测净值/回撤等时序曲线也复用它。
- **非时序可视化**：优先用 Naive UI 表格、卡片和进度组件表达；只有出现
  Lightweight Charts 无法表达的需求时，再单独评估引入其他图表库，不预先引入。
- **署名要求**：Lightweight Charts 要求保留 `NOTICE` 中的声明和
  https://www.tradingview.com 链接；保持 `attributionLogo` 默认显示，或在页面中
  提供等效署名，不得直接移除后不补声明。

## Lightweight Charts 使用约定

- 固定 v5 版本，使用 `chart.addSeries(CandlestickSeries, options)` 等 v5 API；
  所有图表代码封装在 `KlineChart.vue` 等适配组件内，页面不直接依赖库 API。
- 历史数据用 `setData()` 一次性加载，实时推送用 `update()`：
  - 时间等于最后一根 Bar：原地更新；
  - 时间大于最后一根 Bar：追加；
  - 修正历史 Bar：使用 `historicalUpdate: true`（性能较慢）或重新拉取窗口后 `setData()`。
- SignalR 推送先经 Pinia store 按 `sequence` 去重、合并，再按帧（`requestAnimationFrame`）
  或 50–100ms 节流刷新图表，不逐条 Tick 重载。
- 断线重连后先用 REST 历史接口重新对齐快照，再恢复增量更新。
- 图表实例使用 `shallowRef` / `markRaw`，配合 `ResizeObserver` 或 `autoSize` 自适应容器，
  卸载时销毁实例和订阅。
- 时间戳统一使用带交易所时区含义的时间并转换为 UTC epoch 秒；夜盘归属交易日等规则
  与服务端聚合/查询契约保持一致。非交易时段不传数据，Lightweight Charts 按数据点绘制，
  不会留下空白时段；交易日分隔线、夜盘背景等需要自定义 primitive。
- Lightweight Charts 不内置技术指标和画线工具：
  - MA、EMA、BOLL、MACD、KDJ 等指标放在纯 TypeScript 模块中计算并编写单元测试，
    长历史数据只增量重算尾部 Bar；
  - 画线工具、图例、时间范围选择器、多图联动分别用自定义 primitive 或 Naive UI 组件实现，
    多图时间轴同步需自行订阅 `visibleLogicalRange` 并防止循环触发。
- AI 的 `chart` block 第一阶段只支持时序类型：`candlestick`、`line`、`area`、`histogram`；
  block 只携带图表类型、合约、周期、指标和范围等类型化参数，由前端复用同一组件取数渲染。
