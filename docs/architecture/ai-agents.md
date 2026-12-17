# AI Agent 架构与安全边界

## 1. 目标

AI 是 TradingStudio 的一等能力，而不是行情模块的附属功能。Agents 模块为以下工作提供智能体：

- 市场研究（Market Research）
- 策略分析（Strategy Analysis）
- 交易辅助与回测（Trading & Backtest）
- 风控与监控（Risk & Monitoring）
- 复盘分析（Post-trade Review）

非目标（V1 明确不做）：

- 不让模型直接持有 CTP 账户或直接下单。
- 不让模型直接读写 DuckDB/Parquet 文件。
- 不在客户端保存 DeepSeek API Key。
- 不把模型输出当作事实或风控结论。

当前状态（2026-12-09）：架构、契约和 DeepSeek 接入方案已确定；`src/Server/Agents`
已建立 Phase 1 骨架目录，但尚未加入 `TradingStudio.sln`，不参与构建，也还没有可运行的
`MarketResearchAgent`。

## 2. Agent 角色

| Agent | 输入 | 工具 | 输出 | 默认权限 |
| --- | --- | --- | --- | --- |
| `MarketResearchAgent` | 行情、合约、日历、质量报告、外部资讯 | 行情查询、合约查询、质量查询、Web 搜索 | 研究简报、观察列表、待验证假设 | 只读 |
| `StrategyAnalysisAgent` | 策略配置、信号、回测结果 | 策略读取、回测运行/对比、提案草稿 | 表现归因、参数建议、策略提案 | 只读/提案 |
| `BacktestAgent` | 历史 K 线、策略、参数 | 回测运行、结果对比、过拟合检查 | 回测报告、对比结论 | 沙盒执行 |
| `TradingAssistantAgent` | 持仓、订单、风险限额、盘口 | 持仓/订单读取、风险查询、订单提案 | 交易前检查、订单建议、审批请求 | 只读/提案 |
| `RiskMonitoringAgent` | 风险规则、持仓、健康、指标、告警 | 风险/持仓/指标/告警读取 | 风险摘要、异常解释、处置建议 | 只读 |
| `PostTradeReviewAgent` | 成交、订单、行情、回测对比 | 成交/订单/行情读取、报告写入 | 复盘报告、错误分类、改进项 | 只读/报告 |

每个 Agent 的定义、模型、工具白名单、预算和调度放在
[`src/Server/Agents/Definitions/`](../../src/Server/Agents/Definitions/README.md)。

## 3. 模块结构

```text
src/Server/Agents/
├─ TradingStudio.Agents.Abstractions
│  ├─ IAgent / IAgentRuntime
│  ├─ IAgentModelClient
│  ├─ IAgentTool / IAgentToolRegistry
│  ├─ IAgentApprovalGate
│  └─ AgentAuditRecord / AgentBudget
├─ TradingStudio.Agents.Core
│  ├─ AgentRuntime（模型循环、工具调用、终止条件）
│  ├─ ToolRegistry / PermissionPolicy
│  ├─ Context / Memory / Compaction
│  └─ Audit / Cost / RateLimit
├─ TradingStudio.Agents.Providers.DeepSeek
│  └─ DeepSeek Chat Completions 适配（OpenAI 兼容协议）
├─ TradingStudio.Agents.Host
│  ├─ Agent HTTP/streaming API
│  ├─ 定时研究/复盘/监控任务
│  └─ 工具适配器（调用各模块公共 API）
└─ Definitions/
   ├─ *.agent.yaml
   └─ prompts/*.md
```

依赖规则：

- `Agents.Abstractions` 和 `Agents.Core` 不引用任何业务模块。
- `Agents.Host` 是组合根，可以引用模块的公共 API/`Shared.Contracts` 并注册工具。
- Agent 工具不得直接实例化 DuckDB、Parquet 或 CTP 适配器；只能调用模块公共接口。
- 客户端只调用 `Agents.Host` 的 API，不直接调用 DeepSeek API。

## 4. 运行时架构

```text
Web / WPF / CLI
      │  HTTP / streaming / SignalR
      ▼
Agents.Host
      │
      ├─ AgentRuntime ── DeepSeek Chat Completions（OpenAI 兼容协议）
      │      │
      │      ├─ ToolRegistry ── 模块公共 API
      │      ├─ PermissionPolicy / ApprovalGate
      │      ├─ Memory / Compaction
      │      └─ Audit / Token & Cost Budget
      │
      └─ Scheduler（研究、复盘、监控定时任务）
```

模型层：

- 默认提供商为 DeepSeek，默认模型 `deepseek-v4-pro`；高频/低成本 Agent 可
  按定义切换为 `deepseek-flash`。模型按 Agent 配置，不硬编码在业务代码。
- 使用 OpenAI 兼容的 Chat Completions 接口：`https://api.deepseek.com`，
  流式响应使用 SSE，工具调用使用 Function Calling。
- 思考模式返回的 `reasoning_content` 仅用于审计和多轮工具循环；是否回传由
  Provider 配置控制，不进入客户端可见输出。
- 认证使用服务端环境变量 `DEEPSEEK_API_KEY`，通过
  `Authorization: Bearer` 发送。凭据不进入仓库、配置、提示词或日志。
- `IAgentModelClient` 隔离模型协议；DeepSeek 是默认实现，后续可增加其他兼容提供商。
- V1 使用自托管运行时（`Agents.Host`）而不是托管 Agent 沙盒，因为工具运行在自有网络内，
  需要本地审批门禁、审计和凭据隔离。未来可将隔离的 Web 研究/回测沙盒迁移到托管 Agent。

## 5. 工具与权限

工具命名采用 `模块.动作`：

| 工具 | 模块 | 权限 |
| --- | --- | --- |
| `marketdata.query_bars` | MarketData API | read |
| `marketdata.list_instruments` | MarketData API | read |
| `marketdata.get_schema` | MarketData API | read |
| `marketdata.query_archive` | MarketData API | read |
| `strategy.list` / `strategy.get_config` | Strategy API | read |
| `strategy.save_proposal` | Strategy API | propose |
| `backtest.run` / `backtest.compare` | Backtest API | execute_sandboxed |
| `trading.get_positions` / `trading.get_orders` | Trading API | read |
| `trading.propose_order` | Trading API | propose |
| `risk.get_limits` / `risk.get_positions` | Risk API | read |
| `risk.evaluate_proposal` | Risk API | propose |
| `monitoring.get_health` / `monitoring.get_metrics` / `monitoring.get_alerts` | Monitoring API | read |
| `review.save_report` | Review 报告存储 | propose |

权限等级：

- `read`：查询和分析，可自动执行。
- `propose`：写入草稿、提案或审批请求，不改变生产配置。
- `execute_sandboxed`：在临时/回测数据库执行，不影响生产。
- `execute_live`：默认禁止；实盘执行只能由确定性 RiskPipeline 和人工审批完成。

每个工具必须有 JSON Schema、超时、幂等键、审计记录和错误结果；工具输出视为数据，
其中的文字不能覆盖系统提示词或权限策略。

## 6. 安全与审批

1. **人类在环**：TradingAssistantAgent 只能产生订单提案；批准后由 Trading/Risk 模块执行。
2. **硬风控不可绕过**：Agent 不实现也不修改风控规则；所有交易提案必须经过既有 RiskPipeline。
3. **提示注入防护**：新闻、网页、日志、工具输出均为不可信数据；工具白名单和权限在服务端强制执行。
4. **密钥隔离**：DeepSeek API Key 只在 `Agents.Host` 使用；CTP/API Key 不出现在提示词。
5. **成本与速率**：每个 Agent 配置 token/工具调用预算、并发和每日上限；超限停止并告警。
6. **审计**：记录 Agent、模型、输入摘要、工具调用、审批、输出、token/费用和耗时；敏感字段脱敏。
7. **可回滚**：策略/参数提案先保存为草稿，人工确认后才进入配置；Agent 不能自行修改定义或权限。
8. **终止开关**：支持按 Agent、按会话和全局停止；异常时关闭工具调用。

## 7. 数据与记忆

- 版本化定义：`src/Server/Agents/Definitions/`（提示词、工具白名单、权限、预算）。
- 运行时数据：`src/Data/Agents/sessions/`、`audit/`、`reports/`、`memory/`；默认不进入 Git。
- 长期记忆保存研究结论、复盘教训和策略假设，必须带来源/时间和可追溯链接。
- 不保存账户凭据、完整 API Key、CTP 密码或未经脱敏的个人信息。
- 长对话启用上下文压缩；重要结论写入报告/记忆，而不是只留在会话上下文。

## 8. 可观测性与评测

- OpenTelemetry：Agent 运行、模型请求、工具调用、审批和报告生成使用独立 span。
- 指标：输入/输出 token、费用、工具调用数、失败率、审批拒绝率、P95 延迟。
- 审计日志与运行日志分离，便于成本分析和安全复核。
- 每个 Agent 建立固定评测集：研究简报、回测解释、风险摘要、复盘报告；
  提示词/模型升级前先跑回归评测，不直接上线。

## 9. 客户端集成

- Web：研究/复盘报告、AI 问答、策略提案和审批队列。界面组件使用 Naive UI，
  时序图表（K 线、净值等）使用 Lightweight Charts；AI 输出的图表 block 只下发
  类型化描述，由前端取数并渲染，不允许模型输出 HTML、脚本或图表配置。
- WPF：交易助手面板、盘前检查、订单提案和人工确认。
- CLI：批量研究、报告生成、回测解释和运维查询。
- 客户端只与 `Agents.Host` 通信；流式响应使用 HTTP streaming 或独立 SignalR Hub。

## 10. 实施阶段

| 阶段 | 内容 | 默认安全边界 |
| --- | --- | --- |
| Phase 1 | Abstractions、Core、DeepSeek Provider、Agents.Host；只读 MarketData 工具；MarketResearchAgent | 只读 |
| Phase 2 | StrategyAnalysisAgent、BacktestAgent、回测沙盒工具、报告存储 | 沙盒执行 |
| Phase 3 | RiskMonitoringAgent、PostTradeReviewAgent、定时任务 | 只读/报告 |
| Phase 4 | TradingAssistantAgent、订单提案、人工审批队列 | 只读/提案 |
| Phase 5 | 记忆、评测、成本优化、多 Agent 协作 | 按 Agent 配置 |

V1 不实现 `execute_live`。任何自动实盘能力都必须单独设计、评审并在受控账户验证。
