# 量化交易系统 AI 工程实践：C# 15、.NET 11 与微软 AI 技术栈

> 适用对象：量化平台架构师、.NET 开发、测试与运维人员。
> 本文是技术选型与实施建议，不是已上线功能清单。现有约束见
> [平台架构与模块约定](architecture/overview.md)、[量化交易引擎详细设计（V1.0 附录 G）](architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
> 与 [AI Agent 架构与安全边界](architecture/ai-agents.md)；只读研究型 Agent 的详细设计见
> [企业级智能体开发实践](enterprise-agent-best-practices.md)。配套工程规范见 [测试规范](testing.md)。

**核心原则：确定性内核负责事实、规则和账本；AI 只负责理解、解释和提案。**

量化交易的难点不在于多写一个指标，而在于保证每个决策都在正确的时刻、只使用当时可见的数据、
经过同一套确定性规则，并且事后能解释、能复现、能对账。模型擅长归纳与表达，不适合承担这类职责，
因此先划清边界。

> 现状（2026-12）：TradingStudio 已实现 MarketData 与 Tooling；Agents 处于 Phase 1 骨架阶段，
> 尚未加入解决方案；Strategy、Trading、Backtest、Risk、Monitoring 仍处于规划中。
> 现状以 [README](../README.md)、[平台架构](architecture/overview.md) 与
> [AI Agent 架构](architecture/ai-agents.md) 为准。

## 1. 架构与边界

| 层 | 职责 | 实现方 |
| --- | --- | --- |
| 确定性内核 | 行情标准化与聚合、指标、策略、组合、风控、撮合、订单状态机、账本、对账 | 纯 C#，可回放、可复现 |
| AI 增强层 | 研究归纳、数据质量解释、回测归因、复盘报告、风险摘要、订单提案 | `Agents.Host` + 受控工具，默认只读或提案 |
| 客户端 | 展示与交互；取数、渲染图表 | Web / WPF / CLI，只调用 Host 与模块 API |

三条不可协商的边界：

1. **同一策略代码覆盖所有模式。** 回测、历史回放、实时模拟、实盘共用指标、策略、组合与风控代码，
   只替换 `IMarketDataFeed`、`TimeProvider`、`ITradingGateway`、`IApprovalService`。
   模拟审批不得用于实盘宿主。
2. **规则不可绕过。** 所有订单意图必须经过 `RiskPipeline`；实盘还必须人工审批，审批绑定账户、合约、
   方向、数量、价格与有效期。内容变化或审批过期必须重新审批，发送前再次复核行情、账户与额度。
3. **AI 留在外围。** Agent 只通过模块公共 API 的受控工具访问业务能力；不直接访问 DuckDB、Parquet、CTP，
   不持有密钥，不实现也不修改风控规则。Agent 故障或不可用时，行情、策略与风控主链路必须独立运行。
   V1 不实现 `execute_live`。

参考架构：

```mermaid
flowchart TB
    subgraph Core["确定性内核 · 纯 C#，可回放、可复现"]
        direction TB
        Feed["行情输入：实时 Feed / 历史回放"] --> Engine["引擎：TimeProvider · 订阅 · 窗口"]
        Api["模块公共 API：只读查询 / 提案"] -.->|只读查询| Engine
        Api -.->|只读查询| Ledger
        Api -.->|提案进入风控评估| Risk
        Engine --> Strategy["策略与指标：DataSignal / TradeSignal"]
        Strategy --> Portfolio["组合：TargetPosition / OrderIntent"]
        Portfolio --> Risk["RiskPipeline：事前 · 事中 · 事后"]
        Risk -->|模拟通过| Sim["模拟撮合"]
        Risk -->|实盘通过| Approval["人工审批 · 发送前复核"]
        Approval --> Gateway["交易网关：模拟 / 实盘适配器"]
        Sim --> Ledger["账本与对账：订单 · 成交 · 持仓 · 资金"]
        Gateway --> Ledger
        Ledger -->|成交与持仓反馈| Engine
    end
    subgraph AI["AI 增强层 · 默认只读或提案"]
        direction TB
        Client["Web / WPF / CLI"] --> Host["Agents.Host"]
        Host --> Runtime["AgentRuntime：权限 · 预算 · 审计"]
        Runtime --> Model["IChatClient：DeepSeek / 其他模型"]
        Runtime --> Tools["受控工具：模块公共 API"]
    end
    Tools -.->|仅调用公共 API| Api
```

**确定性内核**完成行情采集、标准化、聚合、指标、策略、组合、风控、撮合与账本。跨模块只通过
`Shared` 契约、进程内事件或 API 协作；业务模块之间禁止 `ProjectReference`；供应商 SDK
（CTP 原生类型、DeepSeek 协议）封装在各自的 Adapter/Provider 项目中，由宿主作为组合根装配。

**AI 增强层**由 `Agents.Host` 作为组合根，向 Agent 暴露的是模块公共 API 的受控工具，而不是数据库句柄
或执行权限。客户端的 AI 请求只发往 `Agents.Host`，行情等业务查询调用对应模块的公共 API；
客户端不持有模型密钥。

**微软 AI 栈的位置**也由此确定：`Microsoft.Extensions.AI` 在模型抽象层，`Microsoft Agent Framework`
在需要动态编排时使用，`ML.NET` 在离线研究与辅助预测层，`Microsoft.Extensions.AI.Evaluation` 与
`OpenTelemetry` 负责质量门禁与可观测性。它们全部位于 AI 增强层或其外围，不进入确定性内核。

模块边界规则（可静态检查的部分交给架构测试）：

- `src/Shared` 不引用业务模块；业务模块之间禁止直接 `ProjectReference`，通过共享契约、进程内事件或 API 协作。
- 供应商 SDK 封装在 `Adapters.*` / `Providers.*`；原生 CTP 类型只出现在 CTP 适配器与 SimNow 工具中。
- `Agents.Abstractions` 与 `Agents.Core` 不引用业务模块；`Agents.Host` 是组合根。
- WPF/CLI 只引用共享契约与 API 客户端；Vue 类型由 OpenAPI 生成，不手工复制 DTO。
- 新增模块时同步更新架构测试断言。

## 2. 技术选型

选型原则：**默认选择固定、例外条件明确**。能用 C# 强类型与确定性流程解决的，不引入框架；
只有需要自然语言理解、动态工具选择、语义检索或统计学习时，才引入对应组件。

| 层次 | 推荐技术 | 使用条件与边界 |
| --- | --- | --- |
| 业务与宿主 | C# 15、.NET 11、Generic Host、ASP.NET Core、Channels、TimeProvider | 身份认证、业务规则、API、后台任务、背压与取消；内核默认不依赖 AI 库 |
| 共享契约与模块 | `Shared.Contracts`、进程内事件、架构测试 | 模块之间禁止相互引用实现；供应商 SDK 隔离 |
| 行情与归档 | DuckDB、Parquet.Net | 原始事件是事实源，可重建 K 线与派生线；不承担交易账本 |
| 交易账本 | SQLite 单写入者事务（起步建议） | 运行清单、检查点、信号、审批、预占、订单、成交、账户状态；成交去重与记账同事务 |
| 模型抽象 | `Microsoft.Extensions.AI` 的 `IChatClient` / `IEmbeddingGenerator` | 统一聊天与向量接口；工具调用、OpenTelemetry、限流、缓存集中在中间件 |
| 智能体与工作流 | Microsoft Agent Framework | 需要动态工具选择、多步骤工作流、会话与审批暂停时再评估；固定流程直接 C# 编排 |
| 模型供应商 | DeepSeek（仓库默认）；按需接入 Azure OpenAI 等 | 只经 Provider 适配器接入；接口兼容不代表能力一致，逐模型逐版本验证 |
| 机器学习 | ML.NET | 离线因子研究、市场状态分类、成本/滑点估计；默认不进入下单主链路 |
| 工具互操作 | 强类型 C# 函数、MCP C# SDK | 进程内优先强类型接口；跨语言、多客户端共享工具再考虑 MCP |
| 检索 | 全文检索；按需向量检索、Azure AI Search 或 pgvector | 只用于规则、公告、研究报告；不替代实时行情与账户查询 |
| 可靠性 | `Microsoft.Extensions.Http.Resilience`、持久化任务存储 | 区分单次调用超时与任务总时限；跨重启任务不能只放内存 |
| 诊断与评估 | OpenTelemetry、Aspire Dashboard、`Microsoft.Extensions.AI.Evaluation` | 分别观察运行路径、定位故障、比较模型输出质量 |

使用微软 AI 开发框架不要求部署到 Azure，也不要求业务模型与开发助手使用同一家供应商。
已有 Semantic Kernel 或 AutoGen 的应用应先建立行为基线再决定迁移；**同一条请求链只保留一套工具调用循环与重试机制**。

### 2.1 C# 15 / .NET 11 的克制用法

- **类型表达不变量**：热路径数值用 `readonly record struct`，跨模块事件用 `record`；资金、费用、保证金用
  `decimal`，数量与价位按整数或定点建模，账户记账不使用 `double`。
- **互斥结果显式化**：用封闭层次或 C# 15 联合类型表达“正常 / 零值 / 无数据 / 无法计算 / 服务失败”，
  配合模式匹配穷尽分支（示例见 3.2）。
- **时间与取消可注入**：核心代码不出现 `DateTime.Now`/`UtcNow`，统一使用 `TimeProvider`；
  `CancellationToken` 贯穿模型、工具、HTTP 与存储调用。
- **背压与分配纪律**：使用有界 `Channel<T>`；热路径避免 LINQ、装箱与闭包分配，读取用 `Span<T>`/
  `ArrayPool<T>`；只有基准定位到瓶颈后再考虑 C++ 或零拷贝。
- **构建规则可执行**：可空引用、分析器、警告即错误、确定性构建写入 `Directory.Build.props`；
  包版本集中在 `Directory.Packages.props`；SDK 由 `global.json` 固定。不为新特性而用新特性。

## 3. 确定性内核

内核的职责可以概括为四件事：看清数据、管住时间、走对流程、留下证据。以下约束比 AI 部分的任何技巧
都更能决定系统能否用于真实资金。

### 3.1 时间、版本与可见性

区分三类时刻和三类标识：

| 元数据 | 含义 | 用途 |
| --- | --- | --- |
| `EventId` / `StreamId` / `Sequence` | 事件标识、来源流与流内序号 | 去重、检测缺口 |
| `EventTime` / `ReceiveTime` / `AvailableTime` | 交易所发生时间、本地接收时间、首次对策略可见时间 | 防止未来数据泄漏 |
| `TradingDay` / `Revision` | 交易日与数据版本 | 夜盘归属、修订追踪 |
| `CorrelationId` / `CausationId` | 决策链关联与直接触发事件 | 从成交反查到原始输入 |
| `RunId` / `DispatchSequence` | 一次运行及其实际调度顺序 | 精确复放与故障排查 |

- 策略只能读取 `AvailableTime` 不晚于当前引擎时间的输入；复现实盘时以已记录的调度顺序为准，
  缺少调度记录的研究回测按固定规则排序。
- 桶区间左闭右开：`[09:00, 09:05)` 不包含 09:05:00 的行情；按品种日历确定开盘锚点、集合竞价归属、
  休市与收盘；夜盘归属下一交易日，不按自然日切分。
- K 线生命周期分三类事件：`BarUpdated` 仅对显式订阅盘中更新的策略可见；`BarClosed` 在完整且质量合格时
  更新正式指标并触发决策；`BarRevised` 记录修订、重算受影响窗口与指标，不追发旧订单。
- 收盘没有下一笔 Tick 时由引擎时钟触发收线检查；收线不等于数据完整，完整性、缺口与版本分别记录。
- 保留首次发布与后续修订的可见时间；只剩最终覆盖值的历史表无法复现实盘决策，
  报告须标注为“最终数据研究回测”。

```csharp
public sealed record BarClosedEvent(
    string EventId,
    string StreamId,
    long Sequence,
    string Symbol,
    Timeframe Timeframe,
    DateTimeOffset BarOpen,
    DateTimeOffset EventTime,
    DateTimeOffset ReceiveTime,
    DateTimeOffset AvailableTime,
    TradingDay TradingDay,
    int Revision,
    BarQuality Quality);

public interface IStrategy
{
    IReadOnlyList<Subscription> Describe();

    ValueTask<IReadOnlyList<TradeSignal>> OnBarClosedAsync(
        BarClosedEvent e,
        StrategyContext context,
        CancellationToken ct);
}
```

### 3.2 数据质量与“未知”的建模

最危险的不是报错，而是把“不知道”悄悄当成 0。零成交、无数据、无法计算、服务失败四种状态必须能被程序区分，
UI 与模型输出都不能抹平它们。

- CTP 深度行情是快照，不是逐笔成交；同一快照派生的多个事件不得重复累计成交量；首条累计快照只建立基准，
  累计值回退时标记缺口，不能产生负成交量。
- 缺失行情与确认无成交分开表示；不默认补造可交易 K 线。
- 原始事件是事实源，但“Raw 入队成功”不等于“数据库已提交”。进程在发布后、批量提交前退出，
  会留下无法从本地数据库回放的已发布行情。

不同消费者应有不同的可靠性约定：

| 消费场景 | 允许的行为 | 验收方式 |
| --- | --- | --- |
| UI 最新报价 | 允许合并与受控丢弃，慢客户端不阻塞采集 | 恢复后能拿到最新快照 |
| 逐笔策略、已完成 K 线 | 缺失必须可识别，按规则暂停或补放 | 注入断线、队列饱和与重启，核对缺口与恢复结果 |
| 信号、风控、订单、成交 | 持久化、幂等、可追溯 | 重复回报不重复记账；重启后可对账并追溯至决策输入 |

```csharp
public abstract record VolumeCheck
{
    public sealed record Ok(long CurrentVolume, decimal BaselineMedian, decimal Ratio) : VolumeCheck;
    public sealed record NoData(string Reason) : VolumeCheck;
    public sealed record NoBaseline(long CurrentVolume, string Reason) : VolumeCheck;
    public sealed record Unavailable(string Reason) : VolumeCheck;

    public string Format() => this switch
    {
        Ok ok => $"{ok.CurrentVolume} 手，为基准中位数的 {ok.Ratio:F2} 倍",
        NoData x => $"当前窗口无数据：{x.Reason}",
        NoBaseline x => $"{x.CurrentVolume} 手，无法计算倍数：{x.Reason}",
        Unavailable x => $"查询失败：{x.Reason}",
        _ => throw new System.Diagnostics.UnreachableException(),
    };
}
```

查询成功但当前窗口缺失时返回 `NoData`；确认零成交且基准中位数为正时返回 `Ok(0, median, 0m)`。
当前成交量已知但基准缺失或非正时返回 `NoBaseline`，保留实际成交量，不执行除法。

### 3.3 并发、背压与同刻决策顺序

- 按合约分片处理行情，同一策略实例串行回调；账户级风险预占与订单变更串行提交；
  独立策略与不同回测任务可并行。
- 使用有界 `Channel<T>`；展示行情可合并为最新值，策略输入不可静默丢弃。断线或积压溢出时暂停受影响的
  新增风险，从已提交序号补放并核对连续性。
- SignalR 展示推送不承担交易级可靠投递保证；流式进度区分临时内容、最终验证结果与失败事件。

同一决策时刻的处理顺序必须确定，并且能直接写成测试：

1. 校验序号与质量，应用已可见的交易回报；模拟撮合只处理在该行情到达前已生效的订单。
2. 按事件时间归桶并结束到期周期；边界 Tick 归入新桶，不计入旧桶。
3. 在同一批次更新全部已就绪的窗口与指标，发布一致的数据快照。
4. 生成数据信号，按策略声明的触发条件调用策略；同一决策键只处理一次。
5. 合并目标持仓、计算订单意图，执行风控、审批与提交；新委托不得回到本批行情撮合。
6. 后续回报进入事件队列，先记账再通知策略，不在回调栈中递归下单。

例如 09:15 同时结束 1m、5m 与 15m 时，以 5m 收线触发、依赖 15m 指标的策略应等该批次的 15m 指标就绪后
只运行一次；依赖数据超时则记录缺口并跳过本次决策，不读取未来补齐值。

### 3.4 状态机、幂等与对账

订单主路径：待风控 → 待审批 → 已提交 → 已确认 → 部分成交 → 全部成交；另有拒绝、撤单中、已撤、未知。

- 成交按柜台成交标识及其唯一性范围去重；迟到确认不得使终态回退；撤单中仍可能成交。
- 提交超时进入“未知”状态：保留风险预占，查询柜台并对账，禁止盲目重发。
- 本地事务内同时完成成交去重、记账、持仓与资金更新、处理位置推进；外部柜台提交与本地事务无法原子完成，
  只能靠对账恢复。
- 提案绑定发起人、资源、内容版本与有效期；内容变化或过期必须重新审批；实盘执行由独立业务服务完成，
  执行前再次核对当前状态。
- 重启顺序：先禁止新增风险 → 加载检查点并回放后续事件 → 恢复窗口与指标 → 查询柜台委托、成交、持仓与资金
  → 处理未知订单与差异 → 校验行情连续性与风控状态；未解决差异交人工确认。

### 3.5 回测现实性与防未来数据泄漏

- Bar 模式：基于收盘信号的市价单最早使用委托生效后的下一根可交易 Bar 开盘价成交并计滑点；
  同一根 Bar 同时触及止盈止损时，采用预先声明的保守规则并统计歧义次数。
- Tick 模式：依据委托生效后的可见买卖报价、可用数量与延迟模型撮合；盘口快照无法准确还原排队位置。
- 建模成本与约束：合约乘数、最小价位、交易时段、平今/平昨手续费、保证金、滑点、部分成交、涨跌停。
- 固定数据版本、交易日历、主力合约映射、代码版本、参数、成本模型与随机种子；不以事后修订数据替换当时可见值；
  主力连续合约必须记录当时可知的实际合约映射，订单只能指向明确的可交易合约。
- 报告至少包含净值与回撤曲线、收益率、最大回撤及持续期、Sharpe、胜率、盈亏比、手续费、滑点、换手率、
  保证金占用与风控拒绝统计；支持从成交反查到订单、风控、信号、指标与原始输入。
- 防过拟合：样本内训练、样本外验证、滚动前推与留出集；记录试验次数与样本量。
  AI 可以提出假设、解释归因、生成参数建议，但只能形成提案并在沙盒回测中验证，不能自动写入生产配置。

### 3.6 模块边界与测试

- 测试框架统一 NUnit 4，使用约束模型断言；固定时钟与随机种子、隔离临时目录，不依赖真实 CTP 或外部网络；
  测试也使用 Release 配置。
- 测试层次：
  - 单元测试与黄金样本：指标增量与批量参考对照，边界与口径；
  - 不变量测试：持仓与资金守恒、重复回报不重复记账；
  - 故障注入：断线、队列饱和、发布后提交前崩溃、重复成交、撤单中成交、重启遇未知订单、
    夜盘与收盘无 Tick、迟到修订；
  - 架构测试：依赖方向与供应商类型范围；
  - 性能门禁：基线不退化才能合并。
- 修复缺陷先补能复现问题的失败测试，再修实现。

## 4. 回测、回放、模拟与实盘

统一的是策略接口、时间语义与记账规则，而不是承诺回测与实盘成交相同。差异应能通过延迟、手续费、滑点、
流动性与真实回报解释。

| 模式 | 行情与时钟 | 执行 | 用途 |
| --- | --- | --- | --- |
| 历史回测 | 固定版本 Bar 或 Tick，虚拟时钟 | 模拟撮合、模拟审批 | 快速筛选与评估 |
| 历史回放 | 记录的可见顺序，可调速虚拟时钟 | 复放已记录回报或重新模拟（二者互斥） | 复现决策与排查故障 |
| 实时模拟 | 实时行情，实时时钟 | 模拟撮合、模拟审批 | 验证订阅、时序与稳定性 |
| 实盘 | 实时行情，实时时钟 | 人工审批、发送前复核、真实网关 | 受控执行与对账 |

四个替换点：`IMarketDataFeed`、`TimeProvider`、`ITradingGateway`、`IApprovalService`。
模拟审批不得用于实盘宿主；所有模式共用相同的指标、策略、组合与风控代码。

## 5. 风控、审批与实盘准入

风控不是策略的一部分，而是订单意图的必经管道。所有订单意图必须经过 `RiskPipeline`；实盘还必须由人工审批，
审批绑定具体账户、合约、方向、数量、价格与有效期；订单变化或审批过期需重新审批；发送前复核行情、账户与额度。

```mermaid
sequenceDiagram
    participant A as Agent 提案方
    participant T as Trading API
    participant R as RiskPipeline
    participant H as 人工审批
    participant G as 交易网关
    A->>T: trading.propose_order 订单提案
    T->>R: OrderIntent
    alt 风控拒绝
        R-->>A: RiskRejected，记录原因
    else 模拟盘通过
        R->>T: 授权模拟撮合
    else 实盘通过
        R->>H: 待审批：账户 / 合约 / 方向 / 数量 / 价格 / 有效期
        alt 拒绝、过期或提案已变更
            H-->>T: 无有效审批
            T->>R: 终止本次提案，释放未提交的预占并记录原因
        else 人工批准
            H-->>T: 返回绑定订单内容与有效期的审批凭证
            T->>R: 发送前复核审批、订单内容、行情、账户与额度
            alt 复核通过
                R-->>T: 授权本次提交
                T->>G: 仅发送已授权的订单
            else 复核未通过
                R-->>T: 禁止发送，释放未提交的预占并记录原因
            end
        end
    end
```

| 阶段 | 检查与动作 |
| --- | --- |
| 事前 | 权限、交易时段、行情时效、涨跌停、数量、频率、重复委托、持仓、资金与保证金；通过后预占额度 |
| 事中 | 监控在途委托、成交、浮亏、敞口与保证金；成交转为实际占用，确认撤销或拒绝后释放剩余额度 |
| 事后 | 核对账户、日内损益、回撤、手续费、滑点、异常交易与规则命中 |

- 风险状态：正常、预警、只减仓、暂停、紧急停止。
- **Fail-closed**：行情失效、风控不可用或账户状态不确定时，禁止新增风险；在途委托继续接收回报并按预案处置。
- 每次决策保留规则版本、输入、阈值、结论与原因。
- 实盘准入前：模拟盘跑通完整交易日与恢复流程；通过断线、重复回报、撤单中成交、未知订单、对账差异、
  审批过期等故障演练；审批队列、紧急停止开关与告警渠道可用。
- 未解决的对账差异一律人工确认，不自动修正。

AI 的红线：Agent 不实现、不修改风控规则，不持有账户与密钥，只能产生订单提案与风险摘要；
Agent 故障或不可用时，交易主链路必须独立运行。V1 不实现 `execute_live`；任何自动实盘能力都必须
单独设计、评审并在受控账户验证。

## 6. 微软 AI 技术栈

在这一层，目标不是让 AI 更聪明，而是让它在权限、预算、证据与审计的约束内稳定工作。推荐路径是：
固定流程用 C#，模型调用用 Microsoft.Extensions.AI，需要动态编排时再评估 Microsoft Agent Framework。
MCP 用于跨语言或跨客户端的工具互操作，不负责工作流编排。

### 6.1 适合 AI 与必须由内核负责的事

| 场景 | AI 适合做什么 | 必须由确定性内核做什么 | 交付形态 |
| --- | --- | --- | --- |
| 市场研究 | 归纳公告资讯、提出待验证假设 | 行情读取、指标计算、证据编号 | 带引用的研究简报草稿 |
| 数据质量 | 解释缺口与异常的业务影响 | 缺口检测、质量标记与统计 | 质量说明，明确未知项 |
| 策略分析 | 归因表述、参数建议草稿 | 回测运行、指标与统计口径 | 提案，等待人工评审 |
| 回测解释 | 对比差异原因、生成报告草稿 | 净值、回撤、成本与样本外指标 | 可核对的解释文本 |
| 复盘 | 错误分类、改进项归纳 | 成交、订单与行情对齐、去重 | 复盘报告 |
| 风控监控 | 解释告警、生成风险摘要 | 规则判定、限额、风险状态与预占 | 只读摘要与建议 |
| 交易辅助 | 盘前检查摘要、订单提案草稿 | 风控评估、人工审批、发送前复核 | 提案 + 人工审批 |
| 客户端展示 | 不参与 | 前端取数与类型化渲染 | 仅输出类型化描述，禁止 HTML、脚本、图表配置 |

### 6.2 Microsoft.Extensions.AI 接入规范

- **抽象归属**：`Agents.Abstractions`/`Core` 只依赖 `IChatClient` 等中性接口，不暴露厂商 DTO；
  协议差异、流式事件、错误映射、用量统计封装在 Provider 适配器（如 `Agents.Providers.DeepSeek`）中。
- **中间件集中配置**：用 `ChatClientBuilder` 统一接入工具调用、OpenTelemetry、限流与缓存；
  重试和超时只由一方负责。
- **工具即契约**：内部逻辑名采用 `模块.动作`（如 `marketdata.query_bars`、`risk.evaluate_proposal`）；
  每个工具声明 Schema、参数范围、数据上限、权限、超时、幂等键与错误类型。
- **协议名称单独映射**：按 [DeepSeek 函数命名规范](https://api-docs.deepseek.com/api/create-chat-completion/)，
  函数名只能包含英文字母、数字、下划线和连字符，最长 128 个字符。Provider 注册时建立一一映射，
  拒绝重名；调用时按登记映射还原逻辑名做授权与审计，拒绝未知名称，不靠替换字符反推权限。
- **权限取交集**：用户权限 ∩ Agent 白名单 ∩ 当前资源授权 ∩ 运行预算；身份取自可信身份上下文，
  不接受模型传入的身份声明。
- **输出是草稿**：反序列化后检查必填项、长度、证据编号、归属范围与引用是否支持结论；强类型不保证事实正确；
  要求精确的数值优先由服务端模板渲染。
- **禁止任意能力**：不提供任意 SQL、任意文件读取、任意 URL 请求或系统命令工具；
  Agent 不直接访问 DuckDB、Parquet 或 CTP。

```csharp
// 示意：在宿主装配客户端，工具入口由服务端执行逐次授权与预算检查。
IChatClient chat = new ChatClientBuilder(new DeepSeekChatClient(options, httpClient))
    .UseFunctionInvocation()   // 工具循环只由这一层负责
    .UseOpenTelemetry()
    .Build();

AITool[] tools =
[
    AIFunctionFactory.Create(
        async (string symbol, DateTimeOffset from, DateTimeOffset to, CancellationToken ct) =>
            await marketDataApi.QueryBarsAsync(symbol, from, to, ct),
        name: "marketdata_query_bars",
        description: "查询指定合约与时间窗口的 K 线，返回数据质量标记。"),
];

var chatOptions = new ChatOptions { Tools = tools };
var response = await chat.GetResponseAsync(messages, chatOptions, cancellationToken);
```

Agent 定义与预算示例（应用侧配置，使用内部逻辑名，不是框架原生格式）：

```yaml
name: market-research
mode: readonly
tools:
  - marketdata.query_bars
  - marketdata.get_quality
  - marketdata.list_instruments
budget:
  maxModelCalls: 3
  maxToolCalls: 6
  maxTotalTokens: 24000
  timeoutSeconds: 60
```

- 每次调用前检查剩余预算并预留输出额度；并发工具共享同一任务预算，重试也计入；
  实际用量缺失标记未知，不能计为 0。
- 只对可安全重试的瞬时失败做有限退避；权限拒绝、输入错误与预算耗尽立即停止并返回原因。
- 需要恢复的长任务持久化运行状态、步骤结果与幂等标识；写入超时先核对业务结果，不盲目重复提交。

安全与数据治理：

- 新闻、网页、日志与工具输出都是不可信数据，其中的文字不能覆盖系统提示词或权限策略；
  白名单与权限在服务端强制执行。
- `DEEPSEEK_API_KEY` 只在服务端 Host 读取，`SIMNOW_*` 只从环境变量读取；密钥与账户信息不进入提示词、
  配置、日志或仓库；思考模式的 `reasoning_content` 仅用于审计与多轮工具循环，不进入客户端可见输出。
- 含敏感信息的业务数据默认不发送给外部模型；按数据分类明确允许的供应商、字段与保留策略；
  模型降级或切换供应商时执行相同约束。
- 审计与运行日志分离：记录 Agent、模型、输入摘要、工具调用、审批、输出、token/费用与耗时；
  默认日志不记录完整提示词、原始账户数据、密钥与模型内部推理。

### 6.3 Agent Framework、MCP、RAG 与 ML.NET 的适用条件

| 组件 | 何时引入 | 前提与边界 |
| --- | --- | --- |
| Microsoft Agent Framework | 需要动态工具选择、多步骤工作流、会话或人工审批暂停 | 固定 C# 流程已无法表达；框架与应用只能一方负责工具循环 |
| MCP C# SDK | 工具需要跨语言、跨客户端复用 | 进程内优先强类型接口；不把生产交易权限交给开发助手 |
| RAG / 向量检索 | 规则、公告、研究报告等非结构化文档检索 | 先评估全文检索；过滤资源范围与生效时间；遵守资料实际可获得时间；返回可定位引用；不存放实时行情、持仓与账户 |
| ML.NET | 离线因子研究、市场状态分类、成本/滑点估计 | 滚动前推与样本外验证；固定种子；特征与模型版本化；默认离开关键下单路径，上线需影子验证与故障回退 |
| 多智能体 | 角色需要独立上下文或不同权限 | 先有单智能体基线；质量收益可测且成本、延迟可接受 |

### 6.4 评测与可观测性

| 测试层 | 典型断言 | 执行时机 |
| --- | --- | --- |
| C# 单元测试 | 12000 ÷ 5000 = 2.4；分母为零不产生倍数；截止时刻之后的数据被排除 | 每次相关改动 |
| 工具与流程测试 | 未授权时下游调用次数为零；预算耗尽后无新调用；取消可传播 | 每次相关改动 |
| Provider 契约测试 | 流式结束事件、工具参数、结构化输出、用量字段与错误映射 | SDK 或模型变更 |
| AI 质量评估 | 证据支持结论、无虚构归因、缺数据时明确说明、任务完成率 | 提示词、工具、模型或检索配置变更 |
| 恢复与审批测试 | 重启后不重复产生副作用；审批过期或提案变化后拒绝执行 | 引入持久化或写操作时 |

- 建议验收目标（项目建议值，不是微软标准或已测结果）：结构化输出有效率 ≥ 99%，引用正确率 ≥ 95%，
  任务完成率 ≥ 95%；同时报告样本量与失败样例；要求举证却没有引用的任务判失败，分母为零标记“不适用”。
- 硬性门禁：Release 构建 0 警告 0 错误，确定性测试全部通过，未授权执行、预算违规与关键数值错误均为 0。
- 真实模型评测放在独立、限额的作业中，记录模型标识、提示词版本、工具定义、评测集版本与重复次数。
- 每次运行生成 `RunId` 并与 `TraceId` 关联；用 OpenTelemetry 追踪上下文构建、检索、模型、工具与输出校验；
  权限与审批审计单独保存。
- 监控输入/输出 token、费用、工具调用数、失败率、审批拒绝率与 P95 延迟；发布前对比上一稳定版本的质量、
  延迟与单任务成本，保留可回退的模型、提示词与工具组合。

### 6.5 反模式

- 让模型计算指标、盈亏或保证金，或把模型输出直接当作风控结论或订单。
- 让 Agent 直接访问 DuckDB、Parquet 或 CTP；在客户端保存模型 Key。
- 提供任意 SQL、文件读取、URL 请求或系统命令工具。
- 用 RAG 或历史对话回答实时行情、持仓与账户问题。
- 同一请求链维护两套工具循环与重试机制；让 Agent 修改自己的定义与权限。
- 多智能体早于单智能体基线与评测集；AI 故障影响行情、策略与风控主链路。

## 7. 实施路线与验收

按依赖顺序推进，每个阶段都有可验证的退出条件。第一阶段不需要向量数据库、多智能体协作或实盘执行权限。

| 阶段 | 交付范围 | 退出条件 |
| --- | --- | --- |
| 0 工程基线 | `net11.0` / C# 15、Nullable、分析器、警告即错误、集中包版本、CI、架构测试 | Release 构建 0 警告 0 错误；架构断言生效；性能门禁退出码 0 |
| 1 可信行情与回放 | 原始事件事实源、质量报告、缺口与修订跟踪、恢复与重建、崩溃一致性实验 | 能逐段说明数据完整性、缺口与重建结果；已发布与已提交的差异可解释 |
| 2 统一引擎与回测 | 事件契约、引擎时钟、订阅、窗口、预热、指标、策略与组合、Bar 撮合、绩效报告 | 相同输入重跑得到相同信号、成交与账户结果；增量指标与批量参考一致；同刻多周期只决策一次 |
| 3 模拟交易与风控 | 订单状态机、RiskPipeline、SimNow、对账、重启恢复 | 断线补放、重复回报、撤单中成交、重启遇未知订单测试通过 |
| 4 AI 只读研究 | Host、Provider、只读行情工具、强类型报告、权限/预算/审计、评测集 | “成交量异常 + 证据引用”验收样例可重复验证，失败原因明确 |
| 5 受控工作流 | 回测沙盒工具、策略与参数提案、审批队列、报告存储 | 幂等、恢复、审批过期或提案变化后拒绝执行均有测试 |
| 6 实盘准入 | 柜台适配、人工审批、发送前复核、对账与紧急停止、故障演练 | 未审批、审批失效、状态未知或对账不一致时均不能新增风险 |

**首个里程碑：一次可复现的回测。** 固定数据版本、交易日历、参数、成本模型与随机种子，保存信号、
模拟成交与账户结果，并能从绩效报告中的任一成交反查到当时使用的 K 线与调度顺序；随后把同一策略
不改代码接入模拟盘，用实际差异检验架构边界。

### 7.1 工程验收补充建议

以下为建议验收项，不代表已有实现或实测结果。各模块在测试前明确适用场景、阈值与判定规则。

| 项目 | 验收方法 |
| --- | --- |
| 数值精度 | 按合约验证最小价位对齐、手续费舍入时点与精度；覆盖临界值和溢出，非法价格或溢出不得产生订单或账务变更。 |
| 回测可信度 | 按历史时点重建可交易合约集合，包含当时可交易、现已退市的合约；记录全部参数试验，最终留出集不参与选参，避免幸存者偏差与样本外污染。 |
| 故障恢复 | 分别为行情和账本定义可容忍的数据丢失范围（RPO）与恢复时限（RTO）；注入崩溃后核对最后可恢复事件，计时至对账完成且可安全恢复业务。 |
| 性能门禁 | 固定硬件、数据集与并发度，对比行情吞吐量、接收到策略可见的 P99 延迟、每事件分配字节数、GC 暂停与回放倍速；超过约定退化阈值则阻止合并。 |
| AI 成本与降级 | 并发测试单任务与每日共享预算，任一耗尽即停止新调用；模拟供应商不可用，确认客户端明确提示 AI 不可用，行情、策略与风控仍独立运行。 |
| 版本追溯 | 按运行标识保存数据、日历、策略、参数、成本模型及适用的模型、提示词、工具契约版本；抽取成交复放确定性决策，抽取 AI 报告核对证据与调用记录。 |

## 8. 交付检查清单

- [ ] Release 构建 0 警告 0 错误，相关测试实际执行并通过；新增项目已加入 `TradingStudio.sln`。
- [ ] 核心代码未使用 `DateTime.Now`/`UtcNow`；时间来自 `TimeProvider`，`CancellationToken` 已贯穿调用链。
- [ ] 资金用 `decimal`，数量与价位用整数或定点；不用浮点比较做账务判断。
- [ ] “零 / 无数据 / 无法计算 / 服务失败”已区分；未补造可交易 K 线；失败不会显示为 0。
- [ ] 重复投递、乱序回报、撤单中成交、提交超时未知状态均有测试或明确处理。
- [ ] 所有订单意图经过 `RiskPipeline`；依赖失效时默认不新增风险；实盘需人工审批与发送前复核。
- [ ] 模块边界未被破坏，架构测试已更新，供应商类型未泄漏到中性项目。
- [ ] AI 工具在服务端白名单内，有预算、超时、幂等与审计；未向模型暴露 SQL、文件、CTP 或密钥。
- [ ] 模型输出经过结构化校验与证据引用核验；提示词/模型/工具/检索配置变更后已重跑评测集。
- [ ] 观测指标、告警与运行手册已更新；日志与审计不含密钥、完整提示词或原始账户数据。
- [ ] 文档按“架构 → 模块 README → 代码”顺序同步，并更新 [文档索引](README.md)。
- [ ] 运行时数据、`bin/`、`obj/`、日志、数据库与 `publish` 产物未进入提交。

仓库根目录验证命令：

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

运行后确认测试发现数量；解决方案构建成功不代表尚未纳入解决方案的 Agent 项目已经通过验证。

## 相关文档

- [TradingStudio 仓库说明](repository.md)
- [平台架构与模块约定](architecture/overview.md)
- [量化交易引擎详细设计（V1.0 附录 G）](architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
- [TradingStudio Quant Execution Engine — V1.0 设计基线（含附录 F.6 关键风险分析）](architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
- [AI Agent 架构与安全边界](architecture/ai-agents.md)
- [企业级智能体开发实践：C# 15、.NET 11、微软 AI 技术栈与 Claude Code](enterprise-agent-best-practices.md)
- [测试规范](testing.md)

## 官方参考

- 微软：[C# 15 新特性](https://learn.microsoft.com/en-us/dotnet/csharp/whats-new/csharp-15) · [Microsoft.Extensions.AI](https://learn.microsoft.com/en-us/dotnet/ai/microsoft-extensions-ai) · [Microsoft Agent Framework](https://learn.microsoft.com/en-us/agent-framework/overview/) · [AI Evaluation](https://learn.microsoft.com/en-us/dotnet/ai/evaluation/libraries) · [ML.NET](https://learn.microsoft.com/en-us/dotnet/machine-learning/) · [HTTP Resilience](https://learn.microsoft.com/en-us/dotnet/core/resilience/http-resilience)
- 工程集成：[MCP C# SDK](https://github.com/modelcontextprotocol/csharp-sdk) · [OpenTelemetry .NET](https://opentelemetry.io/docs/languages/dotnet/) · [Aspire](https://aspire.dev/)
