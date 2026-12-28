# TradingStudio MarketData 专项整改任务书与执行计划 V1.1

| 项目 | 内容 |
|---|---|
| 项目名称 | TradingStudio |
| 任务名称 | MarketData 专项整改（任务书 + 执行计划） |
| 文档版本 | V1.1（合并原《任务书 V1.0》与《执行计划 V1.0》） |
| 编制日期 | 2026-12-28 |
| 技术基线 | .NET 11 / C# 15 |
| 执行工具 | Claude Code for VS Code |
| 整改范围 | MarketData 模块（按仓库实际 11 个生产项目） |
| 任务性质 | 行情基础设施可靠性、数据一致性及可运维性整改 |
| 执行方式 | 分阶段审计、设计、实施、测试和验收 |
| 配套设计基线 | `docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` 附录 I（MarketData 数据生命周期与 Phase 1 可靠性设计 V1.0 定稿） |
| 当前状态 | Phase 0 已完成（审计报告见 `docs/reviews/MarketData_Phase0_*.md`）；Phase 1 设计已定稿（附录 I），待 G1 实施批准后按 Stage 1→Stage 5 执行 |

> **合并说明（V1.1）**：本文件合并原《MarketData 专项整改任务书 V1.0》与《MarketData 专项整改执行计划 V1.0》，并经核对与 V1.0 设计基线附录 I 对齐。正文第一部分为整改任务书（原则、范围、MD-01～MD-08 任务定义、权限与验收准则），第二部分为执行计划（追踪矩阵、量化阈值、Stage 0–8、发布约束），第三部分为下一步明确计划。与设计文档冲突时，以 `TradingStudio_Quant_Execution_Engine_V1.0_Design.md` 正文及附录 I 为准；两者冲突时以原任务书的权限边界、停止条件和审计原则为最高约束。

---

# 1. 项目背景

TradingStudio 是面向个人量化交易研究和交易执行的一体化平台。

MarketData 是整个系统的基础设施模块，负责行情接入、标准化、事件分发、原始数据存储、K 线聚合、历史查询、数据归档和行情恢复。

MarketData 的可靠性直接影响：

- 实时行情展示。
- 策略计算和信号生成。
- 历史行情查询。
- 回测结果准确性。
- 交易决策和风险判断。
- AI 行情分析及研究数据质量。

因此，MarketData 不仅是一个行情接入模块，更是 TradingStudio 的基础数据生产系统。

本次整改以现有代码为基础，重点解决行情链路的数据可靠性、并发安全、数据一致性、恢复能力和运维可观测性问题。

**本次任务不是重新开发 MarketData，也不是进行大规模架构重写，而是在充分理解现有实现的前提下进行有证据、有测试、有回滚能力的渐进式整改。**

# 2. 总体目标

建立一套可靠、可恢复、可验证、可监控的行情基础设施。

具体目标如下：

## 2.1 行情接入可靠性

1. CTP 行情接收过程可追踪。
2. 行情事件具有明确的序列和来源标识。
3. 队列容量、背压和溢出行为明确。
4. 行情丢失、重复、乱序能够识别。
5. CTP 断线重连后能够恢复订阅并识别行情缺口。
6. 行情接收线程不能因数据库操作或耗时处理而长时间阻塞。

## 2.2 数据持久化可靠性

1. 区分行情接收、标准化、队列接受和数据库提交。
2. Raw 行情持久化具有明确的成功确认语义。
3. 数据库异常和进程异常退出后能够恢复。
4. 已确认持久化的数据不会因普通服务重启而丢失。
5. Checkpoint 不能超过实际成功提交的数据范围。

## 2.3 数据归档可靠性

1. Parquet 归档具备明确的事务状态。
2. 文件和 Catalog 一致性可验证。
3. 归档中断后可以恢复。
4. 归档操作具备幂等性。
5. 文件具有可校验的 Hash 和 Schema 版本信息。

## 2.4 K 线数据可靠性

1. K 线可以从 Raw 数据重新生成。
2. 聚合规则明确且具有版本。
3. 支持重复行情和乱序行情处理。
4. 迟到行情能够触发必要的 K 线修订。
5. 交易日、夜盘和交易时段处理准确。

## 2.5 运维能力

1. 能够实时了解行情链路运行状态。
2. 能够识别数据积压和处理延迟。
3. 能够定位行情缺失发生在哪个阶段。
4. 能够追踪数据从接收至归档的完整生命周期。
5. 能够进行故障诊断、恢复和事后分析。

# 3. 整改范围

## 3.1 本次整改范围

重点涉及以下项目：

- TradingStudio.MarketData.Abstractions
- TradingStudio.MarketData.Core
- TradingStudio.MarketData.Aggregation
- TradingStudio.MarketData.Consumer
- TradingStudio.MarketData.Storage
- TradingStudio.MarketData.Persistence.DuckDB
- TradingStudio.MarketData.Archive.Parquet
- TradingStudio.MarketData.Observability
- TradingStudio.MarketData.Adapters.Ctp
- TradingStudio.MarketData.Api
- TradingStudio.MarketData.Worker
- MarketData 相关测试项目（Ctp.Tests、Api.Tests、Persistence.DuckDB.Tests、Archive.Parquet.Tests、Architecture.Tests）
- MarketData 基准项目（`src/Benchmarks/MarketData`）
- MarketData 相关配置、运维和部署脚本（`src/Ops/MarketData/**`）

实际项目名称、目录结构和依赖关系，以仓库当前代码为准（共 11 个生产项目、5 个测试项目、1 个基准项目）。

## 3.2 暂不纳入整改范围

未经单独批准，不得修改：

- Risk 模块。
- Strategy 模块。
- Trading 模块。
- Backtest 模块。
- Research 模块。
- Web 和 WPF 客户端。
- CTP 原生库和第三方依赖的内部实现。

如果发现其他模块存在与 MarketData 直接相关的接口问题，可以提出建议，但不得擅自扩大修改范围。

# 4. 执行原则

## 4.1 保护现有投资

现有代码、数据结构、历史数据和已实现功能均视为需要保护的资产。

任何修改必须说明：

- 为什么需要修改。
- 现有实现存在什么问题。
- 如何证明问题真实存在。
- 修改会影响哪些模块。
- 是否涉及数据兼容性。
- 如何回滚。

不得为了追求代码整洁而进行无实际价值的重构。

## 4.2 先验证，后修改

所有整改必须遵循：

审计 → 复现 → 设计 → 实施 → 测试 → 验收。

不能仅凭代码阅读就认定某个问题一定存在。

对于无法通过静态代码分析确定的问题，应设计专项测试验证。

## 4.3 最小必要修改

优先使用：

- 局部代码修复。
- 接口兼容性增强。
- 新增必要的状态和指标。
- 增加自动化测试。
- 优化资源管理和并发控制。

避免不必要的接口重设计和大规模项目迁移。

## 4.4 分阶段提交

每个 Phase 独立完成。

每个重要整改项尽可能独立提交 Git Commit。

不得将多个尚未验证的重大改动混合提交。

---

# 5. Phase 0：现状复核与基线建立（已完成，2026-12-28）

**优先级：最高**

**执行要求：只审计，不修改业务代码。**

> 状态：已完成。审计报告见 `docs/reviews/MarketData_Phase0_{项目结构,行情链路,并发与持久化,数据模型,测试与性能基线,审计汇总}.md`；结论与风险追踪见第二部分 E.3。

## 5.1 任务目标

建立当前 MarketData 的真实技术基线。

前期审计已经发现一些潜在问题，但需要结合当前仓库最新代码重新确认。

重点区分：

- 已经存在的问题。
- 已经修复的问题。
- 仍然存在的问题。
- 尚未验证的问题。
- 需要进一步设计的问题。

不得将历史审计发现直接当作当前缺陷。

## 5.2 具体任务

### T0-01：项目结构审计

检查：

1. MarketData 所有项目和目录。
2. 项目之间的依赖关系。
3. 核心接口和实现。
4. Worker 生命周期。
5. CTP 会话生命周期。
6. DuckDB 连接和事务管理。
7. Parquet 文件管理。
8. 后台任务和定时任务。
9. 配置项和默认值。
10. 测试项目覆盖范围。

输出：

`docs/reviews/MarketData_Phase0_项目结构审计.md`

### T0-02：行情链路审计

从 CTP 回调开始，完整追踪：

```text
CTP Callback
    ↓
CTP Session
    ↓
Channel
    ↓
Event Normalization
    ↓
Worker Event Router
    ↓
Raw Writer
    ↓
DuckDB
    ↓
Market Event Hub
    ↓
Minute Bar Aggregator
    ↓
Minute Bar Writer
    ↓
DuckDB
    ↓
Parquet Archive
```

必须根据真实代码修正上述流程。

检查每个阶段：

- 输入和输出。
- 线程和任务模型。
- 队列容量。
- 背压行为。
- 异常处理。
- 数据丢弃行为。
- 数据确认语义。
- 资源释放。
- 重启恢复。

输出：

`docs/reviews/MarketData_Phase0_行情链路审计.md`

### T0-03：并发和持久化审计

重点检查：

- SemaphoreSlim。
- Lock。
- Channel。
- Task。
- CancellationToken。
- DuckDB Connection。
- DuckDB Transaction。
- Async 枚举生命周期。
- 数据库读写竞争。
- Checkpoint 更新时机。
- Writer 批量提交行为。

特别检查 ReplayAsync 是否长期持有数据库访问锁，以及归档任务是否影响实时写入。

不能直接假定某种锁机制一定存在问题，必须结合实际调用关系和并发测试验证。

输出：

`docs/reviews/MarketData_Phase0_并发与持久化审计.md`

### T0-04：数据模型审计

检查：

- MarketDataEnvelope。
- Raw Tick。
- MarketEventSequence。
- MinuteBar。
- DerivedBar。
- TradingDay。
- Exchange。
- Symbol。
- Product。
- SourceTimestamp。
- ReceiveTimestamp。

确认：

1. 事件唯一性。
2. 时间语义。
3. 序列生成规则。
4. 成交量增量计算规则。
5. 交易日归属规则。
6. 夜盘处理规则。
7. 重复事件识别。
8. 乱序事件处理。
9. 数据版本管理。

输出：

`docs/reviews/MarketData_Phase0_数据模型审计.md`

### T0-05：测试和性能基线

执行当前已有测试。

至少统计：

- 测试总数。
- 通过数量。
- 失败数量。
- 跳过数量。
- 测试覆盖的核心功能。
- 未覆盖的核心场景。

建立性能基线：

| 指标 | 记录要求 |
|---|---|
| Tick 接收吞吐 | events/sec |
| Raw 写入吞吐 | events/sec |
| Raw 写入延迟 | P50/P95/P99 |
| Channel 积压 | 当前值及峰值 |
| DuckDB 批量提交 | 次数、耗时 |
| K 线聚合延迟 | P50/P95/P99 |
| 归档耗时 | 按交易日、合约统计 |
| 归档内存 | 峰值工作集 |
| 重启恢复时间 | 实际测量 |

测试环境、硬件和数据规模必须记录。

不能用虚构数字填充性能基线。

输出：

`docs/reviews/MarketData_Phase0_测试与性能基线.md`

## 5.3 Phase 0 验收

必须完成：

- [ ] 项目结构梳理。
- [ ] 完整行情链路追踪。
- [ ] 并发与持久化审计。
- [ ] 数据模型审计。
- [ ] 现有测试执行。
- [ ] 性能基线建立。
- [ ] 历史问题状态复核。
- [ ] 风险分级。
- [ ] 整改优先级确认。

Phase 0 完成后，先提交审计报告，等待人工确认，再进入 Phase 1。

---

# 6. Phase 1：数据链路可靠性整改

> **设计与执行约束（V1.1 对齐）**：MD-01/MD-02/MD-03 的详细实现方案、默认参数与测试矩阵已定稿于 V1.0 设计基线**附录 I**（`docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md`）：
> - MD-01 对应 **I.5**：分页短锁读取、健康主循环去阻塞、归档独立后台任务、宇宙刷新后台化、`LiveDerivedRebuild=false`、旧 `/api/bars` 保护、DuckDB.NET 1.3.0 语义验证清单；
> - MD-02 对应 **I.4**：`EventIndex/EventCount`、快照组原子入队、有界重排窗口 + 缺口超时、连续 checkpoint（事件/缺口/checkpoint 同事务）、`market_data_gaps`、SchemaVersion 2（兼容旧记录）；
> - MD-03 对应 **I.6**：CTP `_ticks` 非阻塞丢弃计数/健康/缺口、Raw 快照组异步背压（默认）、Bar 受控丢弃不触发重连、Hub/Push 慢订阅者隔离、Router 错误隔离；
> - 配套补齐项 A-01～A-08、量化验收阈值、Stage 0–8 与发布约束见第二部分；编码前必须按任务书 §14 完成 G1 实施批准（MD-01 数据库访问架构、MD-02 新增表/持久化语义、D-01 Raw 主键另批）。

## MD-01：DuckDB 读写隔离与并发治理

**优先级：P0**

### 问题背景

重点调查 ReplayAsync、实时 Raw 写入和归档读取之间的竞争关系。

如果历史查询或归档任务长期占用共享访问锁，可能导致：

- 实时 Raw 写入等待。
- Channel 积压。
- 行情处理延迟上升。
- 队列溢出。
- 数据延迟或丢失。

### 具体任务

1. 梳理所有 DuckDB 读写入口。
2. 梳理数据库连接的创建、共享和释放方式。
3. 检查锁的获取与释放范围。
4. 测量 ReplayAsync 对实时写入的影响。
5. 测量归档任务对实时写入的影响。
6. 评估独立读取连接、独立写入连接或快照读取。
7. 评估批量查询、分页读取和流式处理。
8. 建立并发压力测试。

### 实施要求

优先考虑：

- 实时写入路径与长时间读取任务隔离。
- 缩短临界区。
- 避免持有锁进行不必要的异步枚举。
- 归档采用分批读取。
- 控制并发归档数量。
- 为数据库访问设置明确的超时和取消机制。

不得未经测试直接引入新的读写锁。

必须核实当前 DuckDB.NET 版本及其连接、事务、并发访问语义。

### 验收

- [ ] 实时写入不再受到不可接受的长时间读取阻塞。
- [ ] 并发压力测试通过。
- [ ] 没有数据库连接泄漏。
- [ ] 没有事务状态异常。
- [ ] 写入数据完整性通过验证。
- [ ] 性能变化有量化报告。

## MD-02：行情数据状态和持久化确认

**优先级：P0**

### 任务目标

建立清晰的数据生命周期。

建议统一定义：

```text
Received
    ↓
Normalized
    ↓
Accepted
    ↓
Persisted
    ↓
Archived
    ↓
Verified
```

状态定义：

| 状态 | 含义 |
|---|---|
| Received | 接收到原始行情回调 |
| Normalized | 已完成标准化 |
| Accepted | 已被内部处理队列接受 |
| Persisted | 数据库事务成功提交 |
| Archived | 已完成归档文件提交及 Catalog 登记 |
| Verified | 已通过归档完整性校验 |

### 具体任务

1. 检查现有状态和序列设计。
2. 明确每个状态的产生条件。
3. 明确状态转换是否允许重复。
4. 定义持久化确认机制。
5. 明确批量事务成功和失败后的处理规则。
6. 定义 Checkpoint 更新条件。
7. 定义重启后的恢复方式。

### Checkpoint 规则

Checkpoint 必须代表实际成功持久化的数据范围。

对于连续序列：

只有当某个序列之前的所有必要事件均已成功提交，才能将其更新为最大连续持久化序列。

不能简单使用最新收到的事件序列作为持久化 Checkpoint。

### 验收

- [ ] 能区分 Accepted 和 Persisted。
- [ ] 数据库提交失败不会推进 Checkpoint。
- [ ] 进程异常退出后能够识别未完成数据。
- [ ] 批量写入失败有明确处理策略。
- [ ] 状态能够通过日志或指标查询。

## MD-03：CTP 队列溢出和背压治理

**优先级：P0**

### 具体任务

检查：

- CTP 原生回调线程。
- Tick Channel。
- Worker Channel。
- Raw Writer Channel。
- MinuteBar Writer Channel。
- 所有异步消费任务。

对每个 Channel 建立清单：

| 项目 | 记录内容 |
|---|---|
| 容量 | 实际配置 |
| FullMode | 实际配置 |
| TryWrite | 失败处理 |
| WriteAsync | 是否可能阻塞 |
| 消费者 | 消费速度 |
| 退出行为 | 取消和清理方式 |
| 监控 | 积压、丢弃、异常 |

### 实施要求

1. CTP 回调必须保持轻量。
2. 不能在回调中执行数据库写入。
3. 必须明确队列满时的行为。
4. 丢弃事件必须计数。
5. 队列溢出必须进入健康状态。
6. 需要标记相关合约或订阅分片的数据完整性。
7. 必要时触发告警和恢复流程。

不能仅仅记录一条 Warning 日志就认为问题已经解决。

### 验收

- [ ] 所有关键 Channel 已登记。
- [ ] 溢出行为有测试。
- [ ] 丢弃计数可以监控。
- [ ] 数据不完整状态可以识别。
- [ ] 回调线程不会被数据库操作阻塞。
- [ ] 高负载下行为符合设计。

---

# 7. Phase 2：归档与恢复

## MD-04：Parquet 归档一致性

**优先级：P0**

### 问题背景

Parquet 文件提交和 Catalog 更新并非天然处于同一个数据库事务中。

必须解决文件和 Catalog 之间可能出现的不一致。

### 建议归档状态机

```text
Pending
    ↓
Writing
    ↓
FileCommitted
    ↓
CatalogCommitted
    ↓
Verified
    ↓
Completed
```

### 具体任务

1. 检查现有临时文件机制。
2. 检查 File.Move 的使用。
3. 检查 Catalog 更新机制。
4. 检查 Hash 计算方式。
5. 检查 SchemaVersion。
6. 检查进程异常退出后的残留文件。
7. 检查文件存在但 Catalog 缺失的情况。
8. 检查 Catalog 存在但文件缺失的情况。
9. 检查重复归档和重复执行。
10. 建立启动恢复和一致性扫描机制。

### 实施要求

- 归档操作必须具备幂等性。
- 临时文件不能被误认为完整归档。
- Catalog 不能在文件尚未成功提交时标记完成。
- 文件提交后 Catalog 更新失败，必须能够恢复。
- 文件校验失败必须进入异常状态。
- 不得静默覆盖已有有效归档文件。

### 验收

- [ ] 归档状态明确。
- [ ] 文件和 Catalog 一致。
- [ ] Hash 校验通过。
- [ ] 进程异常退出后能够恢复。
- [ ] 重复归档不会产生不可控的数据重复。
- [ ] 故障注入测试通过。

## MD-05：CTP 重连和行情缺口识别

**优先级：P1**

### 任务目标

确保连接恢复不等于错误地认定行情数据连续。

### 具体任务

1. 审计 CTP 断线检测。
2. 审计重连退避策略。
3. 审计登录超时。
4. 审计订阅恢复。
5. 审计合约分片订阅。
6. 审计重连前后的事件序列。
7. 检查重连期间数据缺口识别。
8. 检查重复 Tick 和乱序 Tick。
9. 建立行情完整性状态。

### 建议状态

```text
Connected
    ↓
Disconnected
    ↓
Reconnecting
    ↓
Authenticated
    ↓
Resubscribing
    ↓
Connected
    ↓
CompletenessCheck
```

### 验收

- [ ] 重连状态可观测。
- [ ] 订阅恢复结果可追踪。
- [ ] 重连期间数据完整性能够判断。
- [ ] 无法补齐的数据缺口有记录。
- [ ] 不会把重新连接成功误判为数据完整。

## MD-06：K 线聚合和重建

**优先级：P1**

### 任务目标

确保 K 线具有可重建性和一致性。

### 具体任务

1. 审计 DerivedBarAggregator。
2. 审计分钟边界。
3. 审计交易日和夜盘规则。
4. 审计累计成交量转换。
5. 审计重复事件。
6. 审计迟到行情。
7. 审计乱序行情。
8. 审计不完整交易时段。
9. 建立 Raw 重建 K 线流程。
10. 建立实时聚合和离线重建结果对比测试。

### 关键要求

必须明确：

- K 线时间戳代表开始时间还是结束时间。
- 使用交易所时间还是本地接收时间。
- 成交量采用累计值还是增量值。
- 跨交易日如何处理。
- 夜盘属于哪个交易日。
- 迟到行情如何触发修订。
- 聚合算法如何版本化。

### 验收

- [ ] 相同 Raw 输入可以得到一致的 K 线。
- [ ] 重复事件不会造成错误累计。
- [ ] 迟到行情处理符合规则。
- [ ] 夜盘交易日归属正确。
- [ ] 实时聚合与离线重建对比通过。
- [ ] 聚合算法版本可追踪。

---

# 8. Phase 3：监控、诊断和验收

## MD-07：行情质量和可观测性

**优先级：P1**

### 任务目标

让行情链路具备完整的诊断能力。

不能仅依赖文本日志判断系统健康。

### 需要建立的指标

#### 接入指标

- CTP 连接状态。
- 登录状态。
- 订阅数量。
- 订阅失败数量。
- Tick 接收数量。
- 接收速率。
- 回调异常数量。

#### 队列指标

- Channel 当前积压。
- Channel 容量。
- Channel 峰值积压。
- 队列写入失败。
- 数据丢弃数量。
- 消费速度。

#### 持久化指标

- Raw 写入数量。
- Raw 提交成功数量。
- Raw 提交失败数量。
- 批次大小。
- 批次提交耗时。
- 最后成功 Checkpoint。
- 最后提交时间。

#### 聚合指标

- Bar 生成数量。
- 聚合延迟。
- 聚合异常数量。
- K 线修订数量。
- Raw 重建数量。

#### 归档指标

- 归档文件数量。
- 归档文件大小。
- 归档耗时。
- Hash 校验结果。
- 未完成归档任务。
- 归档恢复次数。

### 日志要求

建议统一包含：

- Timestamp。
- Level。
- Service。
- Component。
- EventName。
- CorrelationId。
- SessionId。
- Exchange。
- Symbol。
- Sequence。
- ErrorCode。
- Duration。

日志中不得记录不必要的敏感账户信息、认证信息或密钥。

### 健康状态

建议提供：

```text
MarketDataHealth
    ├── ConnectionHealth
    ├── SubscriptionHealth
    ├── IngestionHealth
    ├── QueueHealth
    ├── PersistenceHealth
    ├── AggregationHealth
    └── ArchiveHealth
```

健康状态至少应支持：

- Healthy。
- Degraded。
- Unhealthy。
- Unknown。

### 验收

- [ ] 关键指标可以查询。
- [ ] 关键故障有结构化日志。
- [ ] 数据积压能够发现。
- [ ] 数据持久化异常能够发现。
- [ ] 行情缺口能够定位。
- [ ] 健康状态能够反映实际运行情况。

## MD-08：故障注入和压力测试

**优先级：P0**

### 必须覆盖的故障场景

| 场景 | 验证目标 |
|---|---|
| CTP 断线 | 重连和订阅恢复 |
| CTP 登录失败 | 超时和重试 |
| Channel 满 | 背压和丢弃治理 |
| DuckDB 写入失败 | Checkpoint 不错误推进 |
| DuckDB 读取阻塞 | 实时写入影响可控 |
| 进程异常退出 | 数据恢复 |
| 归档文件写入失败 | 不产生错误完成状态 |
| Catalog 更新失败 | 归档可恢复 |
| Hash 校验失败 | 数据完整性异常 |
| 重复 Tick | 不重复累计 |
| 乱序 Tick | 聚合结果正确 |
| 迟到 Tick | K 线修订正确 |
| 大规模历史归档 | 内存使用可控 |

### 压力测试要求

根据 Phase 0 基线制定目标。

至少测试：

- 正常负载。
- 高峰负载。
- 短时间突发负载。
- 持续高负载。
- 同时归档和实时接收。
- 数据库异常期间的行情接收。

测试结果必须记录：

- 输入规模。
- 并发度。
- 测试时长。
- CPU。
- 内存。
- 吞吐量。
- P50/P95/P99 延迟。
- 丢弃数量。
- 数据完整性检查结果。

### 验收

- [ ] 核心故障场景有自动化测试。
- [ ] 压力测试结果可重复。
- [ ] 数据一致性检查通过。
- [ ] 故障恢复流程经过验证。
- [ ] 测试报告完整。

---

# 9. 统一技术要求

## 9.1 技术栈

优先沿用现有技术：

- C#。
- .NET 11。
- Microsoft.Extensions.Hosting。
- Microsoft.Extensions.DependencyInjection。
- System.Threading.Channels。
- DuckDB。
- Parquet。
- Serilog / Microsoft.Extensions.Logging。
- OpenTelemetry（如现有架构已经引入或经评估需要）。

不得为了引入新技术而引入不必要的依赖。

## 9.2 性能要求

重点关注：

- 避免不必要的内存分配。
- 避免大对象堆压力。
- 合理使用 ArrayPool。
- 合理使用 Span 和 Memory。
- 避免无界队列。
- 避免长时间持锁。
- 避免无界并发任务。
- 避免一次性加载大量历史行情。
- 批量处理和流式处理结合。

性能优化必须建立在正确性基础之上。

不能为了提高吞吐量而牺牲数据完整性。

## 9.3 数据兼容性

任何数据模型和文件格式修改都必须说明：

1. 是否兼容现有数据。
2. 是否需要 Schema 版本升级。
3. 是否需要迁移历史数据。
4. 是否影响旧版本读取。
5. 是否影响 Raw 重建。
6. 是否影响回测结果。

未经批准，不得执行破坏性数据迁移。

---

# 10. Claude Code 执行规范

本任务由 Claude Code 协助实施，但所有涉及数据一致性、并发模型和架构变化的决策必须有明确依据。

## 10.1 权限边界

允许：

- 读取仓库代码。
- 分析项目结构。
- 执行非破坏性构建。
- 执行测试。
- 编写审计报告。
- 提出设计方案。
- 在获批阶段修改代码。
- 创建测试和文档。

未经确认禁止：

- 删除历史数据。
- 清空数据库。
- 修改生产环境配置。
- 执行生产数据库迁移。
- 删除已有归档文件。
- 修改其他核心模块。
- 引入无法验证的第三方依赖。
- 大规模重构。
- 执行不可逆操作。

## 10.2 执行流程

每个整改项严格按照以下步骤执行：

```text
1. 阅读现有实现
       ↓
2. 分析调用关系
       ↓
3. 识别问题和证据
       ↓
4. 编写整改设计
       ↓
5. 等待人工确认（涉及架构或数据风险时）
       ↓
6. 实施最小必要修改
       ↓
7. 编写或补充测试
       ↓
8. 执行测试和构建
       ↓
9. 检查兼容性
       ↓
10. 输出整改报告
       ↓
11. Git Commit
```

## 10.3 每阶段交付报告

每个 Phase 必须输出：

```text
Phase:
完成时间:
代码基线:
修改文件:
新增文件:
删除文件:
主要问题:
实施方案:
测试结果:
构建结果:
性能对比:
兼容性分析:
剩余风险:
回滚方式:
是否建议进入下一阶段:
```

没有完成测试的任务不得标记为完成。

没有证据的问题不得标记为已修复。

---

# 11. Git 管理和版本控制

## 11.1 分支管理

建议使用独立整改分支：

```text
feature/marketdata-reliability-v1
```

具体分支名称以当前仓库分支策略为准。

不得直接修改受保护的 master/main 分支。

## 11.2 提交要求

建议按照以下方式提交：

```text
docs(marketdata): add phase 0 audit report

fix(marketdata): improve persistence checkpoint semantics

fix(marketdata): improve channel overflow handling

fix(marketdata): improve archive recovery

test(marketdata): add failure injection tests

docs(marketdata): add final acceptance report
```

每个提交必须能够说明其目的和影响。

## 11.3 回滚要求

每个 Phase 必须具备独立回滚能力。

涉及数据格式变化时，必须额外提供数据兼容性和回滚方案。

---

# 12. 文档交付清单

整改完成后，至少形成以下文档：

```text
docs/
├── reviews/
│   ├── MarketData_Phase0_项目结构审计.md          # 已完成
│   ├── MarketData_Phase0_行情链路审计.md          # 已完成
│   ├── MarketData_Phase0_并发与持久化审计.md      # 已完成
│   ├── MarketData_Phase0_数据模型审计.md          # 已完成
│   ├── MarketData_Phase0_测试与性能基线.md        # 已完成
│   ├── MarketData_Phase0_审计汇总.md              # 已完成
│   └── MarketData_最终整改验收报告.md              # Phase 3 完成后
│
├── tasks/
│   └── MarketData_专项整改任务书与执行计划_V1.1.md  # 本文件（已合并原任务书与执行计划）
│
├── architecture/
│   ├── TradingStudio_Quant_Execution_Engine_V1.0_Design.md  # 附录 I：数据生命周期与 Phase 1 设计（原独立设计文件已合并）
│   ├── MarketData_归档恢复设计.md              # Phase 2 设计前创建
│   └── MarketData_数据质量与监控设计.md        # Phase 3 设计前创建
│
└── operations/
    └── MarketData_运维与故障恢复手册.md            # Phase 3 创建
```

如果现有文档已经覆盖相应内容，应优先更新现有文档，避免重复建设。

---

# 13. 最终验收标准

最终验收必须从以下几个方面进行。

## 13.1 正确性

- [ ] Raw 数据生命周期定义清楚。
- [ ] 持久化 Checkpoint 正确。
- [ ] 重复事件处理正确。
- [ ] 乱序事件处理明确。
- [ ] K 线重建结果一致。
- [ ] 交易日和夜盘处理正确。

## 13.2 可靠性

- [ ] CTP 重连经过验证。
- [ ] 队列溢出经过验证。
- [ ] DuckDB 异常经过验证。
- [ ] 归档异常经过验证。
- [ ] 进程崩溃恢复经过验证。
- [ ] 数据完整性可以检查。

## 13.3 性能

- [ ] 实时写入延迟有基线。
- [ ] 高负载下队列行为明确。
- [ ] 归档不会造成不可接受的实时阻塞。
- [ ] 内存占用有测量结果。
- [ ] 关键路径不存在明显资源泄漏。

## 13.4 可运维性

- [ ] CTP 状态可监控。
- [ ] 队列积压可监控。
- [ ] 数据库状态可监控。
- [ ] 归档状态可监控。
- [ ] 行情缺口可追踪。
- [ ] 故障恢复有操作手册。

## 13.5 工程质量

- [ ] 完整构建通过。
- [ ] 核心测试通过。
- [ ] 集成测试通过。
- [ ] 故障注入测试通过。
- [ ] 没有未经批准的模块修改。
- [ ] 没有未说明的数据兼容性变化。
- [ ] 所有修改均有对应提交记录。

---

# 14. 风险管理和停止条件

出现以下情况，Claude Code 必须停止当前整改项，并输出分析报告：

1. 需要改变核心数据模型。
2. 需要改变 Raw 数据存储格式。
3. 需要迁移历史数据。
4. 需要修改 CTP 原生接口。
5. 需要改变数据库访问架构。
6. 需要引入新的持久化机制。
7. 发现现有设计与任务书存在重大冲突。
8. 测试发现数据完整性问题。
9. 修改可能影响其他核心模块。
10. 需要执行不可逆操作。

停止不代表任务失败，而是为了避免未经验证的架构决策造成更大损失。

---

# 15. 当前执行指令（V1.1 更新）

> 历史记录：Phase 0 已于 2026-12-28 完成，审计报告见 `docs/reviews/MarketData_Phase0_*.md`，Phase 1 设计已定稿为 V1.0 设计基线附录 I。原始 Phase 0 启动指令中“只执行 Phase 0，不得进入 Phase 1”的约束已随 Phase 0 完成并人工确认优先级而结束；后续按下述指令执行。

你现在负责 TradingStudio 项目的 MarketData 专项整改（Phase 1 及后续）：

1. 完整阅读 `docs/architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md` 附录 I、`docs/reviews/MarketData_Phase0_*.md` 与本文件的第二部分执行计划。
2. 当前最高优先级：**保证 MarketData 采集稳定性与数据质量**；Strategy、Trading、Backtest、云端、Web/WPF、AI 等后续阶段暂缓。
3. 严格按设计文档附录 I 的方案实施：
   - MD-01 = 附录 I §I.5；MD-02 = §I.4；MD-03 = §I.6；D-01 仅先做防护检查，不修改 Raw 主键/事件键；
   - 先完成 Stage 1（最小埋点与失败复现）→ Stage 2（MD-01）→ Stage 3（MD-02）→ Stage 4（MD-03）→ Stage 5 收口；每项独立提交、独立测试、独立回滚。
4. 编码前完成 G1 实施批准（见第二部分 E.10 与附录 I §I.10）；涉及核心数据模型、Raw 存储格式、数据库访问架构等触发本文件 §14 停止条件的变更必须先停止并输出设计/分析报告，不得自行继续。
5. 不删除历史数据、不清空数据库、不修改生产配置、不执行破坏性迁移、不直接推送 `main`；不在采集会话中重启 Worker；发布遵循第二部分 E.7。
6. 每项完成后按 §10.3 输出整改报告，并等待人工确认后再进入下一阶段。

---

# 16. 项目最终原则

MarketData 的整改必须坚持以下原则：

**第一，行情接收不等于数据持久化。**

**第二，数据进入队列不等于数据已经保存。**

**第三，连接恢复不等于行情连续。**

**第四，文件写入成功不等于归档完整。**

**第五，K 线生成成功不等于聚合结果正确。**

**第六，日志没有报错不等于系统健康。**

**第七，所有重要数据都必须具备可追踪、可验证、可恢复的能力。**

本次整改的最终目标不是让代码看起来更先进，而是让 TradingStudio 的行情数据真正可信。

**数据可靠性优先于性能，正确性优先于重构，渐进演进优先于推倒重来。**

---

# 第二部分：执行计划与补齐要求

> 本部分为原《MarketData 专项整改执行计划 V1.0》的核对合并版本（章节编号加 E. 前缀，避免与第一部分章节号冲突），已对齐 V1.0 设计基线附录 I。执行计划中的 E.x 引用均指本部分。

### E.1 目标与成功标准

#### E.1.1 现阶段目标

在不破坏现有历史数据、采集链路和归档资产的前提下，优先建立并验证 MarketData 采集链路的：

1. **数据完整性**：能够证明哪些数据已接收、已入队、已持久化、已归档；丢失、重复、乱序和缺口可识别、可追踪。
2. **稳定性**：高负载、重连、归档、数据库竞争和异常恢复时，采集不中断、不静默丢数据、队列行为有界且可观测。
3. **数据质量**：质量门禁能够正确区分数据丢失与健康降级；会话报告、质量报告和基线指标可信。
4. **可运维性**：关键队列、持久化、归档和恢复指标可查询；故障有明确降级和恢复路径；所有变更可回滚。

#### E.1.2 退出标准（阶段验收总则）

- `dotnet restore`、Release 构建 0 警告 0 错误、全量测试通过；
- Phase 1 各项任务和新增故障注入/并发测试通过；
- 至少 1–2 个完整交易日（日盘+夜盘）的验证会话满足质量门禁和性能阈值；
- 所有验收结论有代码、测试、日志或真实会话证据，不采用估算数字；
- 相关架构/设计文档、运维手册、任务书 §10.3 格式整改报告已更新；
- 未经批准不修改历史数据、生产数据库、Raw 存储格式和 `main` 分支。

---

### E.2 范围与基线

#### E.2.1 范围项目（以仓库实际代码为准）

任务书 3.1 已按仓库实际补充为 11 个生产项目、5 个测试项目、1 个基准项目，全部纳入整改范围：

- 生产：`Abstractions`、`Core`、`Aggregation`、`Consumer`、`Storage`、`Persistence.DuckDB`、`Archive.Parquet`、`Observability`、`Adapters.Ctp`、`Api`、`Worker`
- 测试：`Ctp.Tests`、`Api.Tests`、`Persistence.DuckDB.Tests`、`Archive.Parquet.Tests`、`Architecture.Tests`
- 基准：`src/Benchmarks/MarketData`
- 运维脚本：`src/Ops/MarketData/{schedule,validate}` 中与采集、证据、质量门禁、归档和会话报告相关的脚本

**暂不修改**：Risk/Strategy/Trading/Backtest/Research/Web/WPF、CTP 原生库和第三方依赖内部实现（任务书 3.2）。

#### E.2.2 已确认基线

| 项 | 当前值 |
| --- | --- |
| 构建 | `dotnet build TradingStudio.sln -c Release`：0 警告 0 错误 |
| 测试 | 252/252 通过（MarketData 206：Ctp 151、Api 23、DuckDB 16、Parquet 11、Architecture 5） |
| 性能基准（200k 操作） | 快照入队 2.08M/s（P99 2.5us）；分钟聚合 975k/s（P99 2.1us）；Raw Writer 合成 39k events/s（批量提交 P50 21.5ms / P99 110.2ms）；Raw Replay 108k/s |
| 真实会话（2026-12-28 日盘） | 7,248,018 Tick；21,744,054 Raw 事件；163,639 分钟线；Raw 队列峰值 1,527/100,000；Bar 队列峰值 65/10,000；丢包 0；健康率 98%；重连 26 次；live 归档 10,645,413 行耗时约 27m47s |
| 已知未测项 | 真实批次提交延迟、聚合端到端延迟、归档内存峰值、按合约归档耗时、有数据全市场重启恢复时间 — Phase 1 先补最小埋点，不得估算填充 |

#### E.2.3 文档基线

- 任务书与执行计划：`docs/tasks/MarketData_专项整改任务书与执行计划_V1.1.md`（本文件）
- Phase 0 报告：`docs/reviews/MarketData_Phase0_{项目结构,行情链路,并发与持久化,数据模型,测试与性能基线,审计汇总}.md`
- 架构基线：V1.0 设计基线的附录 F.1/F.4/F.5/F.6、附录 G、附录 H；`docs/architecture/overview.md`
- 当前工作区另有 Phase 0 前遗留、待单独提交的 `src/Ops/MarketData/validate/run-marketdata-session.ps1` 日志编码修复。

---

### E.3 任务追踪矩阵（任务书 + Phase 0 补齐项）

#### E.3.1 Phase 0 风险 → 整改任务

| 风险 ID | 严重度 | 问题摘要 | 任务书对应 | 执行计划归属 | 验收证据 |
| --- | --- | --- | --- | --- | --- |
| R-01 | P0 | Replay/Read 长期持有 DuckDB `_gate` 阻塞实时写入；归档在健康主循环内联执行 | MD-01 | Phase 1：MD-01 | 并发压测报告；队列峰值/写入延迟对比；无丢包 |
| R-02 | P0 | Checkpoint 取批内最大 sequence，非连续持久化 | MD-02 | Phase 1：MD-02 | 失败/崩溃注入测试；checkpoint 与已提交快照一致性校验 |
| R-03 | P0 | CTP `_ticks` 静默丢弃；Raw/Bar 队列满后丢事件并触发重连/退出 | MD-03 | Phase 1：MD-03 | 队列满故障注入测试；丢弃计数进入健康/指标/日志；无静默丢失 |
| R-04 | P0（潜在） | 同快照多个 Depth 事件共享 `(Sequence, Kind)`，与 Raw 主键和重建去重冲突 | 未单列 | Phase 1 增补项 **A-07 / D-01**（设计审批后实施；当前 SimNow Depth=0） | 临时库集成测试：多档 Depth 可唯一写入/重建/归档；兼容性说明 |
| R-05 | P0 | 归档文件覆盖 Move 与 Catalog 更新非原子，无启动恢复扫描 | MD-04 | Phase 2：MD-04 | 故障注入：Move 后/ Catalog 前崩溃可恢复；verify 通过；禁止静默覆盖有效文件 |
| R-06 | P0 | 归档阻塞健康循环、停机和新鲜度检查；非周末无数据仍推进游标 | MD-01/MD-04/MD-07 | Phase 1 移出健康循环（MD-01）；游标策略在 MD-04 处理 | 归档期间 health 更新间隔、stop 响应、游标行为测试 |
| R-07 | P1（待业务确认） | 实时链路拒绝迟到/乱序行情，迟到修订不可达；迟到修订 volume=0 | MD-05/MD-06 | Phase 2 设计确认后实施 | 迟到/乱序测试与规则文档；重连缺口报告 |
| R-08 | P1 | `DataGap` 未使用；`DataQuality` 与 `HasGap` 语义重叠 | MD-02/MD-05 | Phase 1 数据生命周期设计定义，Phase 2 持久化/查询 | `DataGap` 读写测试；API/报告可查询缺口 |
| R-09 | P1 | 缺 `EventId/CorrelationId`；事件唯一性依赖复合键；重连可能产生 Raw 重复 | MD-02/MD-05 | Phase 1 兼容 Schema 设计（与 V1.0 F.5 对齐） | Schema 兼容测试；事件关联/去重测试 |
| R-10 | P1 | `LiveDerivedRebuild=true` 默认值在全市场运行时风险高 | MD-01/MD-06 | Phase 1：MD-01 默认关闭/移出实时路径（A-04） | 配置默认值/启动日志/测试；全市场配置评审 |
| R-11 | P1 | 可观测性缺口（批次延迟/失败、CTP 丢弃、Hub 丢弃、聚合/归档/恢复指标、日志字段、组件健康） | MD-07 | Phase 1 先补最小埋点（A-01）；完整项 Phase 3 MD-07 | 指标清单与实测证据；零值/缺失区分；告警/日志验证 |
| R-12 | P1 | 健康循环 `GetCheckpointAsync` 等待 `_gate`；旧 `/api/bars` 直读 Worker DuckDB 竞争 `_gate`；API 与采集无资源隔离 | MD-01 | Phase 1：MD-01（A-06） | 混合负载压测；API 超时/并发限制验证；health 延迟验证 |
| R-13 | P1 | 内部 `ParquetArchive` 与数据湖 `HistoricalTickParquetStore` 双归档语义不一致 | 待决策 | Phase 1 确认主路径；Phase 2 MD-04 统一状态/校验 | 设计决策 ADR/文档；归档一致性测试 |
| R-14 | P1 | 生产配置依赖外部本地配置；启动日志未打印生效开关 | MD-07 | Phase 1 最小配置摘要与启动日志（A-04/A-01） | 启动日志字段检查；无凭据泄露 |
| R-15 | P2（待业务确认） | 交易时段外/集合竞价快照被静默跳过；跨日夜盘首分钟累计量可能标缺口 | MD-05/MD-06 | Phase 2 业务确认后处理 | 业务规则确认记录；对应测试 |
| R-16 | P2 | `TradeEvent.Quantity=0`、`Direction=Unknown`、`QuoteVolume` 语义；`CtpEventPipeline` 未用于生产 | 清理/文档 | 延后，不阻塞 Phase 1 | 文档记录/后续 ADR |
| R-17 | P1（未验证） | 启动恢复仅 2 天、整段读入内存；全市场有数据重启耗时/内存未测 | MD-02/MD-08 | Phase 1 补测量方案；Phase 3 MD-08 压测 | 临时库/副本恢复基准报告 |
| R-18 | P1 | 归档内存峰值未测；整分区读入合并；10.6M 行 27m47s | MD-04/MD-08 | Phase 2 MD-04/Phase 3 MD-08 | 归档内存/分阶段耗时报告 |
| R-19 | P2 | 会话报告中文日志漏计（工作区已修复待提交）；指标空值/零值不可区分 | 运维脚本修复 | Phase 1 质量运营小项（A-05） | 真实日志单测；证据报告零值/缺失区分；门禁判定用例 |

#### E.3.2 执行计划新增补齐项（A 类）

| 编号 | 补齐项 | 归属阶段 | 说明 |
| --- | --- | --- | --- |
| A-01 | 最小可观测性埋点与零值/缺失区分 | Phase 1 前置 | CTP `_ticks` dropped/queue depth、Raw/Bar 队列峰值、批次提交耗时/失败、Hub dropped、归档分阶段耗时/内存、恢复耗时；先加指标/日志不改变存储格式 |
| A-02 | 会话质量门禁分级修复 | Phase 1 质量运营 | 数据丢失类（Rejected/RawDropped/BarsDropped/PushDropped/破坏性校验失败）判 `FAIL` 或专用 `FAIL_DATA_LOSS`；健康率/重连类允许 `PASS_WITH_WARNINGS`；阈值配置化并写入报告；MD 登录超时准确计数 |
| A-03 | 归档移出健康主循环 | Phase 1：MD-01 | 归档作为独立任务/进程或可取消后台运行；健康循环不被归档阻塞；归档异常不直接终止采集（按策略降级并告警） |
| A-04 | `LiveDerivedRebuild` 全市场默认关闭/启动日志摘要 | Phase 1：MD-01 | 默认改为 `false` 或仅收盘/按需重建；启动日志打印实际生效的开关键（不打印任何凭据） |
| A-05 | 旧 `/api/bars` 与 `GetBarsAsync` 读路径保护 | Phase 1：MD-01 | 为读取 Worker DuckDB 的旧查询增加超时/并发限制，或改读独立数据湖快照；纳入混合负载压测 |
| A-06 | 配置生效摘要与阈值版本 | Phase 1：质量/运维 | 会话报告记录门禁阈值版本与关键采集开关；`worker.json`/启动日志可核对 |
| A-07 / D-01 | 多档 Depth 唯一键与兼容 Schema | Phase 1 仅防护检查；Raw 主键/事件键变更另行审批 | 先落多档 Depth 检测/防护检查与临时库测试；事件级唯一键方案（含 Side/Level 或 EventId）及 Raw PK/迁移兼容另行提交设计并审批（任务书 §14 停止条件 1/2） |
| A-08 | 数据生命周期与 `DataGap` 模型 | Phase 1 设计（MD-02） | 定义 Received/Normalized/Accepted/Persisted/Archived/Verified，给出持久化、恢复与缺口查询契约 |

---

### E.4 量化验收阈值（建议值，评审时确认）

> 以下阈值中带“基线”的引用 Phase 0 实测值；带“建议”的需人工确认后固化为门禁参数，不能未确认就当作通过标准。

#### E.4.1 功能与数据完整性

| 项 | 验收标准 |
| --- | --- |
| 构建/测试 | Release 构建 0 警告 0 错误；解决方案全量测试通过；新增/修改测试覆盖失败、边界和兼容性 |
| 正常采集 | RawDropped = 0、BarsDropped = 0、Rejected = 0、PushDropped = 0 才能判 PASS |
| 数据丢失类异常 | 出现任何 Raw/Bar 丢弃、拒绝快照、归档校验失败或关键持久化失败，会话结果为 FAIL（或明确的 FAIL_DATA_LOSS），不得降级为 PASS_WITH_WARNINGS |
| 队列满行为 | 故障注入下必须：有计数、有健康降级、有完整性标记/日志；不得静默丢弃；不得因单条事件抛异常导致整分片重连而不记录原因 |
| Checkpoint | 仅在“该 checkpoint 之前的所有必要事件已成功提交”后推进；批次失败不推进；崩溃恢复后 checkpoint ≤ 连续已持久化范围；同快照多事件/多分片交错/拆分批次场景测试通过 |
| 多档 Depth 唯一性 | 8 个非零档位（Bid/Ask × 2–5）在 Raw SQL、重建去重、Parquet 归档中全部保留且唯一可追溯；现有 Depth=0 数据兼容 |
| 归档一致性 | 归档操作幂等；文件写入失败/Catalog 更新失败/Hash 失败/进程中断后可通过一致性扫描识别并恢复；`VerifyEntryAsync` 通过；不得静默覆盖已有有效归档文件（需设计确认） |
| 质量门禁 | 真实日志中 MD 登录超时计数与报告一致；证据指标“缺失”与“0”可区分；`BarsGap` 比例阈值（现有默认 5%）与配置版本记录在报告中 |

#### E.4.2 性能与并发（建议阈值）

| 项 | 建议验收标准（需确认） |
| --- | --- |
| 并发读写隔离 | 并发执行 Replay/归档与实时 Raw 写入（使用临时 DuckDB + 真实规模样本）时，Raw 写入不被单个读任务无限阻塞；Raw 队列峰值 ≤ 容量 50%（50,000），且 dropped = 0 |
| 批次提交延迟 | 真实/准真实负载下 Raw 批次提交耗时 P99 不超过 Phase 0 合成基线（110 ms）的 2 倍且无持续增长；新增 Histogram 指标可查询 |
| 健康循环响应 | 归档/派生重建期间 `health/worker.json` 更新间隔不超过 2 × `HealthIntervalSeconds`（默认 5s，即 ≤10s）；停止标记在合理时间内响应（建议 ≤ 10s） |
| 聚合端到端延迟 | 建立 K 线从 Tick 到 DuckDB 可见的延迟基线（P50/P95/P99）；验收不超过确认后的阈值（Phase 0 未测，Phase 1 先埋点测量后再定阈值） |
| 归档 | 记录按交易所/分阶段耗时与进程工作集峰值；不出现内存失控或 OOM；阈值由 Phase 2 基线确认 |
| 重启恢复 | 在临时副本上测量全市场恢复时间/内存并报告；验收阈值由 Phase 1/2 基线确认，不得用空库数据代替 |

#### E.4.3 线上验证窗口

- Phase 1 代码变更完成并通过临时环境验证后，至少 1–2 个完整交易日（日盘+夜盘）采集满足：
  - 无数据丢失类事件；
  - 健康率 ≥ 98%（若低于则分析原因并记录，不得静默通过）；
  - 重连次数与 MD 登录超时次数有准确计数且未超过确认阈值（现有 20 次重连门禁沿用为警告阈值，是否收紧另行确认）；
  - 归档校验通过，session-report/quality-report 与原始日志一致。
- 观察期间若出现异常，回滚至上一版并输出分析报告，不进入下一阶段。

---

### E.5 分阶段执行计划

#### E.5 Stage 0：文档固化与评审（当前）

| 项 | 内容 |
| --- | --- |
| 目标 | 固化 Phase 0 与执行计划，获得 Phase 1 设计/实施批准 |
| 工作 | 提交任务书、Phase 0 报告、执行计划、文档对齐修改（分支 `feature/marketdata-reliability-v1`，不推送 main）；脚本修复单独提交；确认 E.6 决策项 |
| 交付 | 文档提交记录；Phase 1 设计任务清单；确认记录 |
| 门槛 G0 | 人工确认执行计划与 E.6 决策；未确认前不改业务代码 |

#### E.5 Stage 1：Phase 1 前置 — 最小埋点与失败复现（建议 2–4 天，按实际评审调整）

| 项 | 内容 |
| --- | --- |
| 目标 | 让现有问题“可见、可测、可验收”，不改变业务语义/存储格式 |
| 工作 | A-01 最小指标/日志；A-02 质量门禁分级与登录超时验证；补失败复现测试：Replay 阻塞写入、队列满/丢弃、checkpoint 拆分批次、Depth 多档 PK 冲突（临时库）、归档 Move 后中断；记录真实基线；将未测指标补测 |
| 交付 | 埋点指标清单与测试；复现测试报告（预期先失败或标记为待修复）；基线补充记录 |
| 验收 | 所有新增指标在临时/真实数据上可见且零值/缺失可区分；复现用例可稳定重现当前缺陷（不修业务逻辑） |

#### E.5 Stage 2：MD-01 DuckDB 读写隔离与并发治理（P0，设计→审批→实施）

| 项 | 内容 |
| --- | --- |
| 目标 | 实时写入不再被长读/归档不可接受地阻塞；健康循环不被归档阻塞；API 读与采集隔离有边界 |
| 设计先行 | 按 V1.0 设计基线**附录 I §I.5**（V1.0 定稿）实施：分页短锁读取（Replay/ReadMinuteBars/ReadDerivedBars 页间释放 `_gate`，`ReadPageSize=2000`）、健康主循环只读内存缓存 checkpoint、归档独立后台任务（状态机/失败不杀采集/游标仅成功推进）、合约宇宙刷新后台化、`LiveDerivedRebuild` 默认关闭（A-04）、旧 `/api/bars` 并发/超时保护（A-05）、DuckDB.NET 1.3.0 语义验证清单；**先审批，因涉及数据库访问架构（任务书 §14 第 5 条）** |
| 实施范围 | 最小必要修改：缩短临界区、禁止跨 `yield` 长时间持锁、归档任务解耦、健康循环不阻塞、必要配置/日志；不改 Raw 表结构 |
| 测试 | 并发压力测试（真实规模/临时库样本）；回放/归档与实时写入并行；健康/停止响应；状态兼容性回归 |
| 验收 | 满足 E.4.2 并发/延迟/健康响应阈值；0 丢包；完整回归测试通过；输出整改报告 |
| 回滚 | 保留旧发布目录/配置；功能开关可回退归档/派生重建行为；不触碰历史数据 |

#### E.5 Stage 3：MD-02 数据生命周期与持久化确认（P0，设计→审批→实施）

| 项 | 内容 |
| --- | --- |
| 目标 | 明确 Accepted 与 Persisted；checkpoint 代表连续已持久化范围；失败/崩溃可识别未完成数据 |
| 设计先行 | 按 V1.0 设计基线**附录 I §I.4**（V1.0 定稿）实施：`EventIndex/EventCount` 向后兼容字段、`NormalizedSnapshot` 快照组原子入队、RawWriter 有界重排窗口 + 缺口超时（`SnapshotGapTimeoutMilliseconds=5000`、`MaxReorderSnapshots=20000`）、连续 checkpoint 不变量（事件+缺口+checkpoint 同事务）、`market_data_gaps` 表（新增，编码前 G1 实施批准）、重启/遗留兼容、DataGap；涉及核心数据模型/存储语义的先审批 |
| 实施范围 | 最小修改 checkpoint 推进逻辑、批量事务失败语义、恢复识别；不迁移/不删除历史数据；Schema 变化必须版本化且向后兼容 |
| 测试 | 故障注入：批次中部分事件/同快照拆分、DuckDB 提交失败、进程强杀重启、多分片交错；验证 checkpoint 不超前、无静默丢失、缺口可查询 |
| 验收 | 任务书 MD-02 验收项全部通过；现有历史/实时数据兼容性验证；输出报告 |

#### E.5 Stage 4：MD-03 队列溢出与背压治理（P0，设计→审批→实施）

| 项 | 内容 |
| --- | --- |
| 目标 | 所有关键 Channel 有清单与明确满队列行为；不静默丢弃；溢出可观测、可降级、可标记完整性 |
| 设计先行 | 按 V1.0 设计基线**附录 I §I.6**（V1.0 定稿）实施：Channel 清单与满队列策略；CTP `_ticks` 配置容量/丢弃计数/健康降级/DataGap（不阻塞回调）；Raw 队列快照组异步背压（已确定默认；受控丢弃仅作故障降级配置）；Bar 队列受控丢弃/可从 Raw 重建、不触发重连；Hub/Push 慢订阅者隔离与指标；Router 错误隔离（单合约异常不触发分片重连）；健康/指标/日志字段 |
| 实施范围 | `FtdcMdSession._ticks` 丢弃接入健康/指标；Raw/Bar Writer 满队列行为与 Router 错误隔离；Hub dropped 暴露；最小必要修改 |
| 测试 | 故障注入：CTP 队列满、Raw/Bar 队列满、Hub 满、慢消费者；验证计数、健康降级、不静默丢失、恢复行为 |
| 验收 | 任务书 MD-03 验收项全部通过；输出报告 |

#### E.5 Stage 5：D-01、质量运营与 Phase 1 收口

| 项 | 内容 |
| --- | --- |
| D-01（Phase 1 仅防护） | 先增加多档 Depth 检测/防护检查并用临时 DuckDB 验证（不修改 Raw 主键/事件键）；Raw 主键/EventId 方案单独提交设计，经 G1 另行审批后方可实施（任务书 §14 停止条件 1/2） |
| A-02/A-06 质量运营 | 门禁判定单测/真实日志验证；阈值版本配置；真实会话报告修复验证 |
| 观察窗口 | 按 E.4.3 完成 1–2 个交易日验证；收集 session-report、quality-report、worker.json、日志证据 |
| 收口交付 | Phase 1 整改报告（任务书 §10.3 模板）、阶段验收记录、遗留风险清单；**等待人工确认后再进入 Phase 2** |

#### E.5 Stage 6–8：Phase 2 / Phase 3（在 Phase 1 验收后启动）

- **Phase 2（MD-04/05/06）**：归档状态机与恢复扫描（含 R-18 归档内存/耗时分阶段测量）；重连/缺口状态与 `DataGap`；K 线重建一致性与迟到修订规则；先补 `MarketData_归档恢复设计.md`。
- **Phase 3（MD-07/MD-08）**：完整指标体系、日志规范、组件级健康；故障注入与压力测试矩阵；`MarketData_数据质量与监控设计.md`、`MarketData_运维与故障恢复手册.md`、最终整改验收报告。
- 各阶段均按任务书 §10.2/§10.3 执行：设计→审批→实施→测试→兼容性→报告→独立提交。

---

### E.6 设计决策与实施批准事项

> **设计状态（2026-12-28）**：Phase 1 设计已按《MarketData 数据生命周期与 Phase 1 可靠性设计》V1.0 定稿（已合并为 V1.0 设计基线**附录 I**），第 2、4、6、7、8 项的设计与默认值已确定。编码前仍需按任务书 §14 完成 G1 实施批准（特别是 MD-01 数据库访问架构、MD-02 新增表/SchemaVersion 2、D-01 Raw 主键另批）；第 1、3、5 项属执行边界/参数，待人工确认。

1. **归档主路径（待确认）**：建议以数据湖 `source=live`（`LiveTickArchiver`/`HistoricalTickParquetStore`）为统一研究归档主路径；Worker 内部 `ParquetArchive`（raw/bars）在 Phase 2 前保留为二级恢复/备份，待 MD-04 明确去留。请确认。
2. **`LiveDerivedRebuild` 默认值（已确定）**：全市场默认关闭实时派生重建（`false`），改为收盘/按需重建；纳入 G1 实施批准。
3. **集合竞价/盘前与迟到行情（待确认）**：Phase 1 先不扩展采集时段，先保证现有 `[09:00,15:15)` / `[21:00,夜盘结束)` 时段稳定与准确性；迟到/乱序修订规则在 Phase 2 MD-05/MD-06 另行确认。请确认。
4. **D-01 实施时机（已确定）**：Phase 1 仅落多档 Depth 检测/防护检查并加临时库测试；Raw 主键/写入版本变更不在本设计授权范围，需单独审批（任务书 §14 停止条件 1/2）。
5. **验收阈值（待确认）**：E.4 中带“建议”的数值（队列峰值上限、延迟倍数、健康更新间隔、观察窗口）是否按建议固化，或由人工调整后写入配置/文档。请确认。
6. **MD-01 设计（已确定）**：采用 V1.0 设计基线**附录 I §I.5**的方案 1（分页短锁读取 + 健康主循环去阻塞 + 归档独立后台任务 + 缓存 checkpoint），Phase 1 不启用独立只读连接/进程；默认参数 `ReadPageSize=2000`、`LegacyMaxConcurrentReads=2`、`LegacyQueryTimeoutSeconds=10`、`LiveDerivedRebuild=false`；G1 实施批准后编码。
7. **MD-02 设计（已确定）**：采用 V1.0 设计基线**附录 I §I.4.3** 的“快照组原子入队 + `EventIndex/EventCount` + 有界重排窗口 + 缺口超时 + 连续 checkpoint（同事务）”方案；新增 `market_data_gaps` 表（只新增）、现有 Raw 主键/列不变、`SchemaVersion` 新记录标记 2 并兼容旧记录；默认 `SnapshotGapTimeoutMilliseconds=5000`、`MaxReorderSnapshots=20000`；G1 实施批准后编码。
8. **MD-03 设计（已确定）**：Raw 队列默认采用“快照组异步背压”，受控丢弃仅作为故障降级/回退配置；CTP `_ticks` 非阻塞 + 丢弃计数/健康/缺口，Bar 队列受控丢弃不触发重连，Hub/Push 慢订阅者隔离与指标，Router 异常隔离；默认 `CtpMdQueueCapacity=100000`、`RawBackpressureWaitWarnMilliseconds=1000`；G1 实施批准后编码。

---

### E.7 线上采集变更与发布约束

1. **先测试后部署**：所有修改先在临时 DuckDB/隔离副本和测试环境验证；不得在正在采集的会话中重启 Worker 或改动数据目录。
2. **变更窗口**：发布安排在收盘后/非交易时段；避开 `08:40` 日盘和 `20:40` 夜盘启动窗口前的最小缓冲期（建议与上一场结束/下一场启动至少间隔 30 分钟；具体由运维确认）。
3. **备份与回滚**：发布前备份 `publish/worker` 与无凭据配置副本（备份路径不进仓库、不打印凭据）；保留上一版本二进制与配置，定义回滚步骤和触发条件。
4. **配置开关**：涉及行为的改动优先使用配置开关/默认安全值；启动日志记录关键生效配置摘要（`LiveDerivedRebuild`、队列容量、门禁阈值版本等，不记录密码/密钥）。
5. **验证**：变更后首个交易日按 E.4.3 采集证据并核对 `session-report.md`、`quality-report.md`、`worker.json`、日志与归档校验；异常时回滚并停止后续整改项。
6. **权限与安全**：凭据只从 `SIMNOW_*`/服务端环境变量/本地配置读取，文档与提交不得包含密钥、`.env`、数据库、日志、归档、`bin/obj/publish`；未经确认不删除历史数据、不清空数据库、不执行破坏性迁移、不直接推送 `main`。

---

### E.8 测试、故障注入与证据要求

- **单元测试**：每个缺陷先有失败复现测试再修复；覆盖不变量和边界。
- **并发/压力**：使用临时 DuckDB 与真实规模样本复现 Replay/归档与实时写入并行；不得在生产数据库上做压测。
- **故障注入矩阵（分期实现）**：CTP 断线/登录失败、CTP `_ticks` 满、Raw/Bar 队列满、Hub 慢消费者、DuckDB 写失败/提交失败/读阻塞、进程强杀重启、归档写失败/Catalog 失败/Hash 失败/中断恢复、重复/乱序/迟到 Tick、多档 Depth 写入。
- **真实数据验证**：只读使用 `C:\MarketData\lake` 与验证会话副本；真实会话证据只追加读取，不改写。
- **证据要求**：每项验收保存命令、环境、输入规模、指标、日志/报告路径；所有未测项明确标注，不估算填充。

---

### E.9 文档交付与提交规范

| 阶段 | 文档（沿用任务书 §12，已存在的不重复创建） |
| --- | --- |
| Phase 1 设计前 | V1.0 设计基线**附录 I**（MD-01/MD-02/MD-03 设计）；本执行计划更新 |
| Phase 2 设计前 | `docs/architecture/MarketData_归档恢复设计.md` |
| Phase 3 | `docs/architecture/MarketData_数据质量与监控设计.md`、`docs/operations/MarketData_运维与故障恢复手册.md`、`docs/reviews/MarketData_最终整改验收报告.md` |
| 每项完成 | 任务书 §10.3 格式整改报告（追加到对应阶段报告或 `docs/reviews/`） |

提交规范：
- 在 `feature/marketdata-reliability-v1` 分支按整改项独立提交；建议提交类型：`docs(marketdata): ...`、`fix(marketdata): ...`、`test(marketdata): ...`；提交前执行 `verify` 并说明影响/回滚；
- 不提交 `bin/obj`、`publish`、数据库、日志、归档、质量报告、临时实验目录；
- 文档变更同步更新 `docs/README.md` 索引；设计变更先更新架构文档再改代码（遵循 CLAUDE.md）。

---

### E.10 审批门与停止条件

| 审批门 | 需要人工确认的内容 |
| --- | --- |
| G0（现在） | Phase 0 报告、本执行计划、E.6 决策、文档提交 |
| G1（Phase 1 编码前） | MD-01 并发/数据库访问架构设计；MD-02 生命周期/checkpoint 设计；MD-03 队列背压设计；D-01 数据模型/Raw 主键方案（如实施） |
| G2（每项完成） | 验收测试/压测报告、兼容性分析、回滚方案、遗留风险 |
| G3（Phase 1 收口） | 1–2 个交易日观察结果与整改报告，批准后进入 Phase 2 |
| G4（Phase 2/3） | 各阶段设计及验收批准 |

遇到任务书 §14 任一停止条件（核心数据模型、Raw 存储格式、历史数据迁移、CTP 原生接口、数据库访问架构、新持久化机制、重大冲突、数据完整性问题、影响其他核心模块、不可逆操作）立即停止当前整改项并输出分析报告，不得自行继续。

---

### E.11 变更记录

| 版本 | 日期 | 内容 |
| --- | --- | --- |
| V1.0 | 2026-12-28 | 基于任务书 V1.0 与 Phase 0 审计编制执行计划；补充 A-01～A-08、量化验收阈值、分阶段门槛、线上采集变更约束与追踪矩阵 |
| V1.1 | 2026-12-28 | 对齐《MarketData 数据生命周期与 Phase 1 可靠性设计》V1.0 定稿（MD-01/MD-02/MD-03 细化方案与实施批准边界）；并入《MarketData 专项整改任务书与执行计划 V1.1》第二部分 |

---

# 第三部分：下一步明确计划（V1.1）

> 当前状态：Phase 0 已完成，Phase 1（MD-01/MD-02/MD-03）设计已定稿于 V1.0 设计基线附录 I；尚未进入编码。以下为按顺序执行的明确计划，所有步骤必须符合附录 I 的设计与默认参数。

## P0. 立即（Stage 0 收尾 / G0→G1）
1. 完成并确认执行计划 E.6 中仍待确认的执行边界：归档主路径（建议数据湖 `source=live` 为主、内部 ParquetArchive 暂作二级备份）、集合竞价/盘前与迟到行情处理规则、量化阈值（队列峰值上限、延迟倍数、健康更新间隔、观察窗口）。
2. 提交本次文档合并与设计定稿修改到分支 `feature/marketdata-reliability-v1`（`run-marketdata-session.ps1` 修复单独提交，不混入）；不推送 `main`。
3. 完成 G1 实施批准：MD-01 数据库访问架构（附录 I §I.5 方案 1）、MD-02 新增 `market_data_gaps` 表与 `EventIndex/EventCount`/SchemaVersion 2（§I.4）、MD-03 队列策略（§I.6）；D-01 Raw 主键变更不在本次批准范围，另行审批。
4. 批准前不修改业务代码；批准后进入 Stage 1。

## P1. Stage 1 — 最小埋点与失败复现（Phase 1 前置）
- 按附录 I §I.4.5/§I.6.7 增加最小指标/日志（CTP `_ticks` dropped/queue depth/peak、Raw/Bar 队列深度/峰值/丢弃、Raw 批次提交耗时/失败、Raw reorder depth、Hub dropped、聚合/Router 错误、checkpoint/提交时间、归档阶段耗时/内存、恢复耗时等）与证据零值/缺失区分（A-01）。
- 按执行计划 E.5 与 A-02 修复质量门禁：数据丢失类（Rejected/RawDropped/BarsDropped/PushDropped、关键持久化/归档校验失败）判 FAIL；健康率/重连类可 `PASS_WITH_WARNINGS`；阈值配置化并在 session-report 记录；MD 登录超时按修复后口径统计。
- 增加失败复现测试（先复现后修复）：Replay 阻塞写入、队列满/丢弃、checkpoint 拆分/乱序/缺口、多档 Depth 唯一键冲突（临时库）、归档 Move 后中断、健康循环被归档阻塞。
- 交付：最小指标清单与测试、复现测试报告、补充基线；确认后再进入 Stage 2。

## P2. Stage 2 — MD-01（附录 I §I.5）
- 实施分页短锁读取：`ReplayAsync`/`ReadMinuteBarsAsync`/`ReadDerivedBarsAsync` 页间释放 `_gate`（`ReadPageSize=2000`）；现有接口兼容包装，输出顺序/结果等价测试。
- 健康主循环去阻塞：checkpoint 读内存缓存（提交成功后更新），移除 `GetCheckpointAsync`/归档/质量报告/宇宙刷新长 await；`RefreshUniverseAsync` 后台单飞。
- 归档独立后台任务：状态机 Idle/Running/Succeeded/Failed/Cancelled、单飞、失败不杀采集、游标仅成功推进、空数据不静默推进；停止顺序符合附录 I §I.5.5。
- 配置默认：`LiveDerivedRebuild=false`（启动日志打印生效摘要，无凭据）；旧 `/api/bars` 增加 `LegacyMaxConcurrentReads=2`、`LegacyQueryTimeoutSeconds=10`。
- 测试：M1-T1～T9（分页等价、写不阻塞、健康循环、归档失败隔离、游标、派生配置、旧 API 保护、混合负载、兼容回归）；输出整改报告并提交。

## P3. Stage 3 — MD-02（附录 I §I.4）
- 实现 `EventIndex/EventCount`（`MarketEventHeader` init 属性）与归一化赋值；引入内部 `NormalizedSnapshot` 快照组原子入队；旧 `EventCount=0` 兼容。
- 实现 RawWriter 连续 checkpoint 算法：`nextSequence`、有界 `reorder`（`MaxReorderSnapshots=20000`）、`readySnapshots`、`pendingGaps`、缺口超时（`SnapshotGapTimeoutMilliseconds=5000`，仅在更高序号待处理时计时）；批次不拆快照。
- 事务：事件 + `market_data_gaps` 缺口 + `market_checkpoints` 同事务提交；仅 Commit 成功后更新 Persisted/内存 checkpoint；失败回滚不推进并按附录 I 策略进入健康故障。
- 新写入 Raw 记录 `SchemaVersion=2`，兼容读取旧记录/旧库；实现启动恢复/遗留检测/Recovery 缺口记录；不修改现有 Raw 主键/列；D-01 仅做防护性检查。
- 测试：M2-T1～T11（元数据、快照原子、乱序提交、缺口超时、入队失败、提交失败注入、强杀重启、重复过期、遗留兼容、重排上限、并发）；输出整改报告并提交。

## P4. Stage 4 — MD-03（附录 I §I.6）
- CTP `_ticks`：容量配置 `CtpMdQueueCapacity=100000`、保持非阻塞 TryWrite；`ctp.ticks.dropped`/queue depth/peak 指标、限频日志、健康 `ctpDropped`、DataGap（stage=Ingest）。
- Raw 队列：快照组异步背压（默认，`WriteSnapshotAsync`，`FullMode.Wait`）；`RawBackpressureWaitWarnMilliseconds=1000`；Writer 失败/取消显式错误与缺口；受控丢弃仅作故障降级配置。
- Bar 队列：受控丢弃、计数/健康/可重建标记，不抛 IOException、不触发分片重连；Hub/Push 慢订阅者隔离与 `hub.dropped` 指标；Router 单合约异常隔离，不冒泡到 ReconnectController。
- 配置、指标、健康、日志字段按附录 I §I.6.7；测试 M3-T1～T9（CTP 队列满、Raw 背压、Writer 失败、Bar 满、Hub 慢订阅、聚合异常隔离、停止排空、指标一致性、高负载）；输出整改报告并提交。

## P5. Stage 5 — 收口与观察窗口
1. D-01 防护检查 + 临时库多档 Depth 测试（不修改 Raw 主键）；如后续要实施主键/事件键变更，另行提交方案并审批。
2. 验证质量运营（A-02/A-06）：门禁判定单测、真实日志 MD 超时计数、阈值版本记录、证据零值/缺失区分。
3. 按执行计划 E.4.3 在真实交易日观察 1–2 个交易日（日盘+夜盘）：无数据丢失类事件、健康率 ≥98%（低于需分析）、重连/MD 超时准确计数、归档校验通过、session-report/quality-report 与日志一致；异常则回滚并分析。
4. 输出 Phase 1 整改报告（§10.3 模板）、阶段验收记录、遗留风险清单；提交 G3 审批，获批后方可进入 Phase 2（MD-04/MD-05/MD-06）与后续阶段。

## P6. 执行纪律（全程）
- 所有代码修改前先完成对应设计与 G1 批准（触发 §14 停止条件时先停下输出分析报告）；
- 每项独立提交并运行构建/测试（0 警告 0 错误、全量测试通过）；测试使用临时数据库/隔离副本，不触碰生产库和历史数据；
- 不在采集会话中重启 Worker；发布遵循执行计划 E.7；不直接推送 `main`；文档/提交不含密钥、数据库、日志、归档、`bin/obj/publish`；
- 未获批准不启动 Strategy/Trading/Backtest/云端/Web/AI 等后续模块。

---
