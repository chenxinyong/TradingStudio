# TradingStudio

个人量化交易平台：行情采集、策略、交易执行、回测、风控、监控和工具的单仓。
当前已实现 MarketData 与 Tooling，Agents 处于 Phase 1 骨架阶段；其余模块状态见 README。

## 技术栈与构建

- .NET 11 / C# 15；Windows 项目使用 `net11.0-windows`。
- `global.json` 固定 SDK 11.0.100；NuGet 版本集中在 `Directory.Packages.props`。
- `Directory.Build.props` 开启 Nullable、分析器、警告即错误、确定性构建。
- 构建与测试（仓库根目录）：

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

- 提交前必须 0 警告 0 错误，相关测试通过。

## 模块边界（必须遵守）

- 服务端模块 `src/Server/<Module>`；客户端 `src/Clients/<Client>`；共享契约 `src/Shared`。
- `src/Shared` 不引用业务模块；业务模块可以引用 Shared。
- 业务模块之间不直接引用实现，通过共享契约、进程内事件或 API。
- `Agents.Core`/`Agents.Abstractions` 不引用业务模块；`Agents.Host` 是组合根。
- WPF/CLI 只引用共享契约和 API 客户端，不引用模块内部项目。
- Vue 使用 OpenAPI 生成类型，不手工复制 DTO。
- 运维脚本放 `src/Ops/`；性能门禁放 `src/Benchmarks/`；示例放 `src/Examples/`；测试放 `src/Tests/`；运行时数据不提交。

## 安全

- CTP 凭据只从 `SIMNOW_*` 环境变量读取；DeepSeek 密钥只从服务端 `DEEPSEEK_API_KEY` 读取。
- 密钥、`.env`、本地配置永不写入仓库或文档。
- Agent 不直接访问 DuckDB/Parquet/CTP，默认只读或提案；实盘下单必须经 `RiskPipeline` 和人工审批。
- 不直接执行删除、`git push`、发布或改动生产配置，先征求确认。

## 工作约定

- 改代码前先读模块 README 和 `docs/architecture/overview.md`；文档索引见 `docs/README.md`。
- 设计变更先更新架构文档，再改模块 README 与代码。
- 文档、注释和提交说明使用中文；保持现有命名与目录风格。
- 不要提交 `bin/`、`obj/`、`publish` 产物、数据库、日志、归档和质量报告。
- 不确定时先读代码或提问，不要猜测；改完自行运行构建和相关测试并汇报结果。
