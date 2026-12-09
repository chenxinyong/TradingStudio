# 本地 NuGet 包

`FtdcNet.CTP 1.5.0` 是 CTP 6.7.13 的 .NET 封装，许可证为 MIT，项目主页：
<https://github.com/shawn666liu/FtdcNet.CTP>。该版本尚未发布到 nuget.org，
因此仓库内置 nupkg，确保本地和 CI 构建可复现。

根目录 `NuGet.config` 通过相对路径 `src/Packages` 引用本目录。升级版本时：

1. 将新版本 nupkg 放入本目录；
2. 更新以下文件中的版本字符串：
   - `src/Server/MarketData/TradingStudio.MarketData.Adapters.Ctp/TradingStudio.MarketData.Adapters.Ctp.csproj`
   - `src/Server/MarketData/TradingStudio.MarketData.Worker/MarketDataWorker.cs`
   - `src/Server/Tooling/MarketData/SimNowSmoke/Program.cs`
3. 重新构建并跑全量测试。
