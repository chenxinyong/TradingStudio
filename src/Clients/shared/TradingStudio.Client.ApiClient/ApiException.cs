namespace TradingStudio.Client.ApiClient;

/// <summary>
/// 后端返回非 2xx 时抛出的统一异常，携带 HTTP 状态码和 ProblemDetails code。
/// </summary>
public sealed class ApiException : Exception
{
    public ApiException(
        int statusCode,
        string? code,
        string detail,
        string? title = null,
        string? traceId = null)
        : base(detail)
    {
        StatusCode = statusCode;
        Code = code;
        Title = title;
        TraceId = traceId;
    }

    public int StatusCode { get; }

    public string? Code { get; }

    public string? Title { get; }

    public string? TraceId { get; }
}
