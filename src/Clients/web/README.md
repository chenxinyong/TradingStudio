# Web 客户端

计划使用 Vue 3 + Vite + TypeScript。

- 通过 HTTP 查询 schema、合约、历史 K 线和归档数据。
- 通过 SignalR WebSocket 订阅 `/hub/marketdata` 的批量行情。
- 从 `/openapi/v1.json` 生成 TypeScript DTO，不手工维护接口类型。
- 认证使用 API Key；浏览器环境通过 `access_token` 查询参数连接 SignalR。
