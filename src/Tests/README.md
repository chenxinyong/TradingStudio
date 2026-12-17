# 测试

当前测试位于：

- `src/Tests/Server/Architecture/`：平台级模块边界和依赖规则测试。
- `src/Tests/Server/MarketData/`：行情模块的单元、宿主和架构测试。

后续预留：

| 目录 | 用途 |
| --- | --- |
| `src/Tests/Server/Agents/` | Agent 运行时、工具权限和回归评测 |
| `src/Tests/Server/Shared/` | 共享契约与基础设施测试 |
| `src/Tests/Server/Integration/` | 跨模块集成测试（行情 → 策略 → 风控 → 交易） |
| `src/Tests/Clients/` | WPF/CLI 客户端测试；Vue 使用独立的 web 测试 |

约定：

- 测试项目命名统一为 `TradingStudio.<Module>.Tests` 或 `TradingStudio.<Area>.Tests`。
- 平台级依赖规则优先放在 `src/Tests/Server/Architecture`，模块内部规则可保留在模块测试目录。
- 测试不依赖开发机绝对路径，统一使用 `AppContext.BaseDirectory` 或临时目录。
- 测试框架与编写约定见 [docs/testing.md](../../docs/testing.md)。
