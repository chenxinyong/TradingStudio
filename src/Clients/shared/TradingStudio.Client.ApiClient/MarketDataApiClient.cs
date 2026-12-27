using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using TradingStudio.Shared.Contracts.MarketData;

namespace TradingStudio.Client.ApiClient;

/// <summary>
/// 统一历史查询 API (/api/v1/*) 的强类型 HTTP 客户端。
/// 仅依赖共享契约，不引用服务端实现。
/// </summary>
public sealed class MarketDataApiClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttpClient;

    public MarketDataApiClient(ApiClientOptions options, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentException.ThrowIfNullOrWhiteSpace(options.BaseUrl);
        if (options.TimeoutSeconds <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options),
                "TimeoutSeconds must be positive.");
        }

        var baseUri = new Uri(options.BaseUrl.TrimEnd('/') + "/", UriKind.Absolute);
        _http = handler is null
            ? new HttpClient()
            : new HttpClient(handler, disposeHandler: false);
        _ownsHttpClient = true;
        _http.BaseAddress = baseUri;
        _http.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("tscli/0.1.0");
        if (!string.IsNullOrWhiteSpace(options.ApiKey))
        {
            _http.DefaultRequestHeaders.TryAddWithoutValidation(
                "X-API-Key",
                options.ApiKey.Trim());
        }
    }

    public MarketDataApiClient(HttpClient httpClient)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        _http = httpClient;
        _ownsHttpClient = false;
    }

    public async Task<string> GetRawAsync(
        string pathAndQuery,
        CancellationToken cancellationToken = default)
    {
        using var response = await _http.GetAsync(
            pathAndQuery,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        return await response.Content.ReadAsStringAsync(cancellationToken);
    }

    public Task<MarketCapabilities> GetCapabilitiesAsync(
        CancellationToken cancellationToken = default) =>
        GetJsonAsync(
            "/api/v1/capabilities",
            MarketDataJsonContext.Default.MarketCapabilities,
            cancellationToken);

    public Task<MarketLatestTicks> GetLatestTicksAsync(
        string instrumentIds,
        int? depth = null,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryBuilder();
        query.Add("instrumentIds", instrumentIds);
        query.Add("depth", depth);
        return GetJsonAsync(
            "/api/v1/ticks/latest" + query.Build(),
            MarketDataJsonContext.Default.MarketLatestTicks,
            cancellationToken);
    }

    public Task<MarketTradingCalendar> GetCalendarAsync(
        DateOnly? from = null,
        DateOnly? to = null,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryBuilder();
        query.AddDate("from", from);
        query.AddDate("to", to);
        return GetJsonAsync(
            "/api/v1/calendar" + query.Build(),
            MarketDataJsonContext.Default.MarketTradingCalendar,
            cancellationToken);
    }

    public async Task<IReadOnlyList<MarketInstrument>> GetInstrumentsAsync(
        DateOnly? tradingDay = null,
        string? source = null,
        string? exchange = null,
        string? product = null,
        string? symbol = null,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryBuilder();
        query.AddDate("tradingDay", tradingDay);
        query.Add("source", source);
        query.Add("exchange", exchange);
        query.Add("product", product);
        query.Add("symbol", symbol);
        var result = await GetJsonAsync(
            "/api/v1/instruments" + query.Build(),
            MarketDataJsonContext.Default.MarketInstrumentArray,
            cancellationToken);
        return result;
    }

    public Task<MarketCoverage> GetCoverageAsync(
        DateOnly? from = null,
        DateOnly? to = null,
        string? source = null,
        long? instrumentId = null,
        string? exchange = null,
        string? symbol = null,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryBuilder();
        query.AddDate("from", from);
        query.AddDate("to", to);
        query.Add("source", source);
        query.Add("instrumentId", instrumentId);
        query.Add("exchange", exchange);
        query.Add("symbol", symbol);
        return GetJsonAsync(
            "/api/v1/coverage" + query.Build(),
            MarketDataJsonContext.Default.MarketCoverage,
            cancellationToken);
    }

    public Task<MarketTickPage> GetTicksAsync(
        long? instrumentId = null,
        string? exchange = null,
        string? symbol = null,
        DateOnly? tradingDay = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? source = null,
        int? depth = null,
        int? limit = null,
        string? cursor = null,
        string? order = null,
        int? excludeQualityFlags = null,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryBuilder();
        query.Add("instrumentId", instrumentId);
        query.Add("exchange", exchange);
        query.Add("symbol", symbol);
        query.AddDate("tradingDay", tradingDay);
        query.AddTime("from", from);
        query.AddTime("to", to);
        query.Add("source", source);
        query.Add("depth", depth);
        query.Add("limit", limit);
        query.Add("cursor", cursor);
        query.Add("order", order);
        query.Add("excludeQualityFlags", excludeQualityFlags);
        return GetJsonAsync(
            "/api/v1/ticks" + query.Build(),
            MarketDataJsonContext.Default.MarketTickPage,
            cancellationToken);
    }

    public Task<MarketBarList> GetBarsAsync(
        long? instrumentId = null,
        string? exchange = null,
        string? symbol = null,
        DateOnly? tradingDay = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? resolution = null,
        string? source = null,
        int? limit = null,
        int? excludeQualityFlags = null,
        CancellationToken cancellationToken = default)
    {
        var query = new QueryBuilder();
        query.Add("instrumentId", instrumentId);
        query.Add("exchange", exchange);
        query.Add("symbol", symbol);
        query.AddDate("tradingDay", tradingDay);
        query.AddTime("from", from);
        query.AddTime("to", to);
        query.Add("resolution", resolution);
        query.Add("source", source);
        query.Add("limit", limit);
        query.Add("excludeQualityFlags", excludeQualityFlags);
        return GetJsonAsync(
            "/api/v1/bars" + query.Build(),
            MarketDataJsonContext.Default.MarketBarList,
            cancellationToken);
    }

    public void Dispose()
    {
        if (_ownsHttpClient)
        {
            _http.Dispose();
        }
    }

    private async Task<T> GetJsonAsync<T>(
        string pathAndQuery,
        JsonTypeInfo<T> typeInfo,
        CancellationToken cancellationToken)
        where T : class
    {
        using var response = await _http.GetAsync(
            pathAndQuery,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        await EnsureSuccessAsync(response, cancellationToken);
        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        var value = await JsonSerializer.DeserializeAsync(stream, typeInfo, cancellationToken);
        return value ?? throw new ApiException(
            (int)response.StatusCode,
            "invalid_response",
            "API 返回了空响应。");
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode)
        {
            return;
        }

        var statusCode = (int)response.StatusCode;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        ApiProblem? problem = null;
        try
        {
            problem = JsonSerializer.Deserialize(
                body,
                MarketDataJsonContext.Default.ApiProblem);
        }
        catch (JsonException)
        {
            // 非 ProblemDetails 响应使用通用错误码。
        }

        var code = problem?.Code;
        if (string.IsNullOrWhiteSpace(code))
        {
            code = statusCode switch
            {
                401 => "unauthorized",
                403 => "forbidden",
                404 => "not_found",
                409 => "data_not_ready",
                413 => "page_size_exceeded",
                _ => "http_error"
            };
        }

        var detail = problem?.Detail;
        if (string.IsNullOrWhiteSpace(detail))
        {
            detail = string.IsNullOrWhiteSpace(body)
                ? $"HTTP {statusCode} {response.ReasonPhrase}"
                : body.Length > 500 ? body[..500] : body;
        }

        throw new ApiException(
            statusCode,
            code,
            detail,
            problem?.Title,
            problem?.TraceId);
    }

    private sealed class QueryBuilder
    {
        private readonly List<string> _parts = [];

        public void Add(string name, string? value)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                AddRaw(name, value.Trim());
            }
        }

        public void Add(string name, long? value)
        {
            if (value.HasValue)
            {
                AddRaw(
                    name,
                    value.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        public void Add(string name, int? value)
        {
            if (value.HasValue)
            {
                AddRaw(
                    name,
                    value.Value.ToString(CultureInfo.InvariantCulture));
            }
        }

        public void AddDate(string name, DateOnly? value)
        {
            if (value.HasValue)
            {
                AddRaw(
                    name,
                    value.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            }
        }

        public void AddTime(string name, DateTimeOffset? value)
        {
            if (value.HasValue)
            {
                AddRaw(name, value.Value.ToString("O", CultureInfo.InvariantCulture));
            }
        }

        public string Build() =>
            _parts.Count == 0 ? string.Empty : "?" + string.Join('&', _parts);

        private void AddRaw(string name, string value) =>
            _parts.Add(
                Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value));
    }
}
