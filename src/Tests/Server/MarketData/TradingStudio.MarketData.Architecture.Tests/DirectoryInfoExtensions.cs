namespace TradingStudio.MarketData.Architecture.Tests;

internal static class DirectoryInfoExtensions
{
    public static string GetDirectoryName(this string directory, string name) =>
        Path.Combine(directory, name);
}
