using Microsoft.AspNetCore.Diagnostics;

namespace TradingStudio.MarketData.Api.Middleware;

public sealed class ApiExceptionHandler(
    ILogger<ApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is MarketDataApiException apiException)
        {
            logger.LogWarning(exception, "拒绝无效的行情请求：{Code}", apiException.Code);
            httpContext.Response.StatusCode = apiException.StatusCode;
            httpContext.Response.ContentType = "application/problem+json";
            await Results.Problem(
                title: apiException.Title,
                detail: apiException.Message,
                statusCode: apiException.StatusCode,
                instance: httpContext.Request.Path,
                extensions: new Dictionary<string, object?>
                {
                    ["code"] = apiException.Code
                }).ExecuteAsync(httpContext);
            return true;
        }

        if (exception is not ArgumentException
            and not InvalidOperationException
            and not KeyNotFoundException)
        {
            return false;
        }

        logger.LogWarning(exception, "拒绝无效的行情请求。");
        var status = exception is KeyNotFoundException
            ? StatusCodes.Status404NotFound
            : StatusCodes.Status400BadRequest;
        httpContext.Response.StatusCode = status;
        httpContext.Response.ContentType = "application/problem+json";
        await Results.Problem(
            title: status == StatusCodes.Status404NotFound
                ? "未找到行情资源"
                : "无效的行情请求",
            detail: status == StatusCodes.Status404NotFound
                ? "请求的归档分区不存在。"
                : "提供的 instrumentId、resolution 或时间范围无效。",
            statusCode: status,
            instance: httpContext.Request.Path).ExecuteAsync(httpContext);
        return true;
    }
}
