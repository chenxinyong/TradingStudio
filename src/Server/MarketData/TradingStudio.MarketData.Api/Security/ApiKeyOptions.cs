namespace TradingStudio.MarketData.Api.Security;

public sealed class ApiKeyOptions
{
    public const string SectionName = "ApiKey";

    public bool Enabled { get; set; }

    public string HeaderName { get; set; } = "X-API-Key";

    public ApiKeyEntry[] Keys { get; set; } = [];
}

public sealed class ApiKeyEntry
{
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// SHA-256 十六进制值，可带 "sha256:" 前缀。禁止保存明文 API Key。
    /// </summary>
    public string Hash { get; set; } = string.Empty;

    public string[] Scopes { get; set; } = [];
}

public static class ApiKeyAuthenticationDefaults
{
    public const string Scheme = "ApiKey";
}

public static class ApiKeyPolicies
{
    public const string Read = "MarketDataRead";
    public const string Stream = "MarketDataStream";

    public const string ReadScope = "marketdata.read";
    public const string StreamScope = "marketdata.stream";

    public static readonly string[] AllScopes =
        [ReadScope, StreamScope];
}
