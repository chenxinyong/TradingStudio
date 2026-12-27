namespace TradingStudio.MarketData.Api;

/// <summary>
/// 带稳定错误码的行情 API 异常，由统一异常处理中间件转换为 RFC 7807 ProblemDetails。
/// </summary>
public sealed class MarketDataApiException : Exception
{
    public MarketDataApiException(
        int statusCode,
        string code,
        string detail,
        string? title = null)
        : base(detail)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(code);
        ArgumentException.ThrowIfNullOrWhiteSpace(detail);
        StatusCode = statusCode;
        Code = code;
        Title = title ?? DefaultTitle(statusCode);
    }

    public int StatusCode { get; }

    public string Code { get; }

    public string Title { get; }

    private static string DefaultTitle(int statusCode) => statusCode switch
    {
        StatusCodes.Status400BadRequest => "无效的行情查询",
        StatusCodes.Status404NotFound => "未找到行情资源",
        StatusCodes.Status409Conflict => "数据尚未就绪",
        StatusCodes.Status413PayloadTooLarge => "分页或范围超出限制",
        StatusCodes.Status503ServiceUnavailable => "行情数据源不可用",
        _ => "行情查询失败"
    };
}
