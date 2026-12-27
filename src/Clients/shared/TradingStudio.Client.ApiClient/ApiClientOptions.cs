namespace TradingStudio.Client.ApiClient;

public sealed record ApiClientOptions
{
    public string BaseUrl { get; init; } = "http://127.0.0.1:5080";

    public string? ApiKey { get; init; }

    public int TimeoutSeconds { get; init; } = 30;
}
