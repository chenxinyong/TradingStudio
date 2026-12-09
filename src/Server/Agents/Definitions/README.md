# Agent Definitions

版本化的 Agent 配置、提示词和工具白名单。代码负责运行时，定义文件负责“这个 Agent 能做什么”。

当前状态：仅目录和字段约定已建立，`*.agent.yaml` 与 `prompts/` 尚未落地。

计划文件：

```text
market-research.agent.yaml
strategy-analysis.agent.yaml
backtest.agent.yaml
trading-assistant.agent.yaml
risk-monitoring.agent.yaml
post-trade-review.agent.yaml
```

建议字段：

```yaml
name: market-research
model: deepseek-v4-pro
system_prompt: prompts/market-research.md
tools:
  - marketdata.query_bars
  - marketdata.list_instruments
  - marketdata.get_schema
  - marketdata.query_archive
permissions:
  - read
schedule: "0 8 * * 1-5"
temperature: 0.2
budget:
  max_steps: 8
  max_input_tokens: 200000
  max_output_tokens: 16000
  max_tool_calls: 40
  tool_timeout_seconds: 30
outputs:
  - research_note
```

约定：

- 定义文件不包含凭据；DeepSeek 密钥只从服务端 `DEEPSEEK_API_KEY` 读取。
- 默认模型为 `deepseek-v4-pro`；高频任务可在单个定义中改为 `deepseek-flash`。
- 提示词与工具白名单必须版本化并可审计。
- `permissions` 只能是 `read`、`propose`、`execute_sandboxed`；`execute_live` 默认禁止。
- 修改模型、工具或权限需要评审；Agent 不能自行修改自己的定义。
