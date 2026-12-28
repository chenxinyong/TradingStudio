# TradingStudio 文档

这里保存平台设计、模块说明、运维手册和历史验证记录。代码、测试、数据、基准和脚本
分别位于 `src/` 下；文档中的路径均以仓库根目录为基准，历史文档会注明其时效性。

## 概览

- [TradingStudio 仓库说明](repository.md)
- [测试规范](testing.md)
- [C++ 编码规范](cpp-coding-standard.md)
- [C++ 学习路线](cpp-learning-path.md)

## 量化研究

- [国内商品期货量化策略研究：从市场假设到模拟验证](futures-strategy-research.md)

## 架构

- [平台架构与模块约定](architecture/overview.md)
- [TradingStudio 交互设计提案：AI Coding 时代的量化工作台](architecture/ai-native-interaction.md)
- [量化交易系统 AI 工程实践：C# 15、.NET 11 与微软 AI 技术栈](quant-ai-engineering-best-practices.md)
- [TradingStudio Quant Execution Engine 设计基线 V1.0](architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
- [AI Agent 架构与安全边界](architecture/ai-agents.md)

## Agents

- [使用 Claude Code 开发 C# 15 / .NET 11 企业级 AI 应用：工程实践指南](claude-code-engineering.md)
- [企业级智能体开发实践：C# 15、.NET 11、微软 AI 技术栈与 Claude Code](enterprise-agent-best-practices.md)
- [Claude Code 项目约定](../CLAUDE.md)
- [Claude Code 学习手册](claude-code-handbook.md)
- [Claude Code 工作原理深度解析](claude-code-internals.md)
- [Agents 模块说明](../src/Server/Agents/README.md)
- [Agent 定义与提示词](../src/Server/Agents/Definitions/README.md)
- [AI Agent 架构与安全边界](architecture/ai-agents.md)

## MarketData

- [模块说明](MarketData/README.md)
- [品种静态元数据](MarketData/symbols.md)
- [SignalR 认证](MarketData/api/signalr-authentication.md)
- [统一行情 API 与 Web/WPF/CLI 接入](MarketData/api/unified-market-data-api.md)
- [历史 Tick 数据质量检查报告生成说明](MarketData/historical-quality-report.md)
- [金数源历史 Tick 导入方案](MarketData/plans/JINSHUYUAN_TICK_IMPORT_PLAN.md)
- [统一 Tick 数据契约](MarketData/tick-contract.md)
- [Tick 数据湖统一与 2020–2026 回补：验证报告与改进计划](MarketData/plans/TICK_LAKE_UNIFICATION_PLAN.md)
- [实时推送 V1.1 简化方案](MarketData/TradingStudio.MarketData.Push.V1.1.SimplifiedPlan.md)
- [可观测性部署与运维](MarketData/observability/README.md)
- [运维手册](MarketData/observability/runbook.md)
- [全市场自动订阅](MarketData/observability/universe.md)
- [性能门禁](MarketData/observability/benchmarks.md)

## 整改任务与审计

- [设计基线附录 J：MarketData 专项整改任务书与执行计划 V1.1](architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
- [设计基线附录 I：MarketData 数据生命周期与 Phase 1 可靠性设计 V1.0](architecture/TradingStudio_Quant_Execution_Engine_V1.0_Design.md)
- [MarketData Phase 0 审计汇总与整改优先级](reviews/MarketData_Phase0_审计汇总.md)
- [T0-01 项目结构审计](reviews/MarketData_Phase0_项目结构审计.md)
- [T0-02 行情链路审计](reviews/MarketData_Phase0_行情链路审计.md)
- [T0-03 并发与持久化审计](reviews/MarketData_Phase0_并发与持久化审计.md)
- [T0-04 数据模型审计](reviews/MarketData_Phase0_数据模型审计.md)
- [T0-05 测试与性能基线](reviews/MarketData_Phase0_测试与性能基线.md)
- [MarketData Phase 1 Stage 1 最小埋点与失败复现报告](reviews/MarketData_Stage1_最小埋点与失败复现报告.md)
- [MarketData Phase 1 Stage 2 MD-01 读写隔离与健康循环解耦报告](reviews/MarketData_Stage2_MD-01_读写隔离与健康循环解耦报告.md)
- [MarketData Phase 1 Stage 3 MD-02 快照完整性与连续 Checkpoint 报告](reviews/MarketData_Stage3_MD-02_快照完整性与连续Checkpoint报告.md)
- [MarketData Phase 1 Stage 4 MD-03 队列溢出与错误隔离报告](reviews/MarketData_Stage4_MD-03_队列溢出与错误隔离报告.md)
- [MarketData Phase 1 收口与 Stage 5 报告](reviews/MarketData_Phase1_收口与Stage5报告.md)

## 客户端

- [tscli 使用说明](cli/README.md)

## 历史记录

以下文档记录当时的方案、审核或验证结果，路径和接口可能已变化；当前实现以
[模块说明](MarketData/README.md) 和 [平台架构](architecture/overview.md) 为准。

- [推送 V1.0 设计](MarketData/TradingStudio.MarketData.Push.V1.0.Design.md)
- [.NET 10 日志与可观测性架构规范](MarketData/DotNet10_Logging_Observability_Architecture_V1.0.md)
- [可观测性方案 V1.0](MarketData/plans/OBSERVABILITY_PLAN.md)
- [可观测性执行计划](MarketData/plans/OBSERVABILITY_EXECUTION_PLAN.md)
- [代码审核报告（2026-12-05）](MarketData/reviews/CODE_REVIEW_2026-12-05.md)
- [SimNow 与全市场验证记录](MarketData/observability/validation/README.md)

## 维护约定

- 当前目录、模块状态和构建命令以根目录 [README](../README.md) 与本索引为准。
- 移动代码目录时同步更新 Markdown 相对链接、CI 路径和 `TradingStudio.sln`。
- 历史文档保留原始结论；仓库路径和链接可同步到现行布局，行为与接口以现行文档为准。
- 设计变更先更新架构文档，再更新模块 README 和运维手册。
