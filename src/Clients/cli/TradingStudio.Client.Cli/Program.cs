using System.Text;
using TradingStudio.Client.Cli;

try
{
    Console.OutputEncoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);
}
catch (Exception exception) when (
    exception is IOException or PlatformNotSupportedException)
{
    // 重定向或受限终端下忽略编码设置失败。
}

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, eventArgs) =>
{
    eventArgs.Cancel = true;
    cancellation.Cancel();
};
var application = new CliApplication(
    Console.Out,
    Console.Error,
    cancellationToken: cancellation.Token);
return await application.RunAsync(args);
