# Agents（AI 智能体模块）

AI 是平台的一等能力。Agents 模块负责市场研究、策略分析、交易/回测辅助、风控监控和复盘分析，
但不直接拥有账户、数据库或 CTP 执行权限。

当前状态（2026-12-09）：Phase 1 骨架目录已建立，尚未加入 `TradingStudio.sln`，
不参与构建；DeepSeek Provider、Host API 和 MarketResearchAgent 仍待完成。

## Agent 角色

| Agent | 职责 | 主要输入 | 输出 | 默认权限 |
| --- | --- | --- | --- | --- |
| MarketResearchAgent | 市场研究、品种跟踪、异动归因 | 行情、合约、日历、外部资讯 | 研究简报、观察列表、假设 | 只读 |
| StrategyAnalysisAgent | 策略表现分析、参数与假设建议 | 策略配置、信号、回测结果 | 分析报告、策略提案 | 只读/提案 |
| BacktestAgent | 回测执行、对比、过拟合检查 | 历史行情、策略、参数 | 回测报告、对比结果 | 沙盒执行 |
| TradingAssistantAgent | 盘面问答、交易前检查、订单建议 | 持仓、订单、风险、行情 | 订单建议/审批请求 | 只读/提案 |
| RiskMonitoringAgent | 风险与平台健康监控、异常解释 | 风险规则、持仓、指标、告警 | 风险摘要、告警说明 | 只读 |
| PostTradeReviewAgent | 成交复盘、归因、错误分类 | 成交、订单、行情、回测对比 | 复盘报告、改进项 | 只读 |

## 项目结构

```text
src/Server/Agents/
├─ TradingStudio.Agents.Abstractions         # Agent、模型、工具、权限、审计契约
├─ TradingStudio.Agents.Core                 # 运行时、工具注册、上下文、审批、记忆
├─ TradingStudio.Agents.Providers.DeepSeek   # DeepSeek Chat Completions 适配
├─ TradingStudio.Agents.Host                 # API/后台任务/工具组合根
└─ Definitions/                              # 版本化 Agent 配置、提示词、工具白名单
```

Agent 角色可以先作为 `Core` 中的定义和提示词实现；当单一角色需要独立部署或独立依赖时再拆项目。

## 边界

- `Agents.Abstractions`/`Core` 不引用任何业务模块；通过工具接口和 `Shared.Contracts` 协作。
- `Agents.Host` 是组合根，可以引用业务模块的公共 API/契约并注册工具。
- Agent 不直接访问 DuckDB、Parquet 或 CTP；所有数据访问通过模块 API/工具。
- 默认只读或提案；实盘下单必须经过独立 RiskPipeline 和人工审批。
- Agent 不接收账户密钥、CTP 密码或 API Key 原文。

## 模型接入

- 默认提供商：DeepSeek；默认模型 `deepseek-v4-pro`，高频 Agent 可使用 `deepseek-flash`。
- API：`https://api.deepseek.com` 的 OpenAI 兼容 Chat Completions；流式 SSE、
  Function Calling，并保留思考模式的 `reasoning_content`。
- 认证：服务端环境变量 `DEEPSEEK_API_KEY`，以 Bearer Token 发送；客户端、仓库和日志中不出现密钥。
- 模型、工具白名单、预算和审批策略按 Agent 定义配置；不在代码中散落提示词。
- 旧模型别名 `deepseek-chat`、`deepseek-reasoner` 不作为新项目默认值。

## 相关文档

- [AI Agent 架构与安全边界](../../../docs/architecture/ai-agents.md)
