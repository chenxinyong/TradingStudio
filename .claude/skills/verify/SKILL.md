---
name: verify
description: 构建并测试 TradingStudio；提交前或改动后使用。依次执行 restore、Release 构建、全量测试并汇总失败项。
---

在仓库根目录依次执行：

1. `dotnet restore TradingStudio.sln`
2. `dotnet build TradingStudio.sln --configuration Release --no-restore`
3. `dotnet test TradingStudio.sln --configuration Release --no-build --no-restore`

规则：

- 任一步骤失败就停止，不要把后续步骤当作通过。
- 最终汇报每一步的结果：通过 / 失败，以及失败时的关键错误输出和涉及文件。
- 有失败时不要继续改代码，先向我说明原因和修复建议。
