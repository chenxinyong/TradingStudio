# 测试规范

> 适用范围：`src/Tests/` 下全部测试项目。框架版本以
> [Directory.Packages.props](../Directory.Packages.props) 为准。

## 测试框架

全仓统一使用 **NUnit 4**（`NUnit 4.4.0` + `NUnit3TestAdapter 5.2.0`）。

- 现有测试项目保持 NUnit，不迁移到 xUnit。
- 新增测试项目沿用 NUnit，不在同一仓库混用两套测试框架。
- 断言统一使用 NUnit 4 的约束模型 `Assert.That(actual, Is.EqualTo(expected))`；
  不要混用 NUnit 3 风格的经典断言（`ClassicAssert` / `Assert.AreEqual`）。
- 特性使用以 NUnit 4 为准：`[Test]`、`[TestCase]`、`[TestCaseSource]`、
  `[SetUp]`/`[TearDown]`、`[OneTimeSetUp]`/`[OneTimeTearDown]`、`[Category]`。

选型说明：NUnit 与 xUnit 能力足够接近，迁移没有功能收益；NUnit 在参数化和数据驱动
测试（行情边界、质量标记组合）上表达力更强，且仓库已有测试全部基于 NUnit。

## 编写约定

- **用例隔离**：每个测试自行准备数据（临时 DuckDB 目录、独立配置文件、独立服务名），
  结束后清理；不共享可变静态状态。NUnit 中同一 fixture 共用一个测试类实例，
  特别注意不要把可变状态放进实例字段、`[OneTimeSetUp]` 或静态成员。
- **断言可观察行为与不变量**：断言输出值、状态变化、错误码、守恒/单调等不变量；
  不断言私有实现细节，避免重构时无谓失败。
- **外部依赖可注入**：时间（时钟）、随机数、文件与网络 I/O 通过接口注入；
  测试不依赖真实 CTP、真实行情网络或外部服务。
- **确定性**：固定时间、固定随机种子、固定测试数据；测试结果不受执行顺序和并行度影响。
- **并行策略**：默认不并行；确认用例完全隔离后，再按 fixture 级开启
  `[assembly: Parallelizable(ParallelScope.Fixtures)]` 以压缩 CI 时间。
- **黄金样本**：涉及行情聚合、归档解析等核心逻辑保留人工核实过的黄金样本；
  修改样本必须在提交说明中说明原因。
- **缺陷回归**：修复缺陷必须先补能复现问题的失败测试，再修复实现。

## 验证命令

```powershell
dotnet restore TradingStudio.sln
dotnet build TradingStudio.sln --configuration Release --no-restore
dotnet test TradingStudio.sln --configuration Release --no-build --no-restore
```

测试也必须使用 Release 配置与 `--no-build --no-restore`，与 CI 和发布产物保持一致。
