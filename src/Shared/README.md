# Shared

跨模块共享层。`Shared` 不引用任何业务模块；业务模块可以引用 `Shared`。

计划中的项目：

| 项目 | 职责 |
| --- | --- |
| `TradingStudio.Shared.Contracts` | 跨模块 DTO、事件、接口和 API 契约 |
| `TradingStudio.Shared.Domain` | 通用值对象和领域原语（价格、数量、合约标识） |
| `TradingStudio.Shared.Infrastructure` | 时钟、ID、配置、序列化、进程内消息抽象 |
| `TradingStudio.Shared.Observability` | 日志、指标、链路追踪的统一接入 |
| `TradingStudio.Shared.Testing` | 测试假对象、数据构造器和集成测试基类 |

抽取原则：

1. 不为单一模块使用的类型提前建共享项目。
2. 当第二个模块需要同一类型时，再把它从模块内提取到 `Shared`。
3. `Shared` 项目不得引用 MarketData、Strategy、Trading 等业务模块。
4. 现有 `TradingStudio.MarketData.Observability` 暂时保留；第二个模块需要统一日志/指标时，
   再提取为 `TradingStudio.Shared.Observability`。
