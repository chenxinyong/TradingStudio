namespace TradingStudio.MarketData.Adapters.Ctp;

/// <summary>
/// 识别常见 SimNow 前置地址所属环境，便于启动日志直接提示服务时段。
/// 只做提示，不改变连接行为。
/// </summary>
public static class CtpFrontEnvironment
{
    public static string Describe(string address)
    {
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) ||
            string.IsNullOrWhiteSpace(uri.Host))
        {
            return "CTP 前置";
        }

        var host = uri.Host;
        if (!IsSimNowHost(host))
        {
            return "CTP 前置";
        }

        return uri.Port switch
        {
            40001 or 40011 =>
                "SimNow 7×24 开发环境（交易日 16:00-次日 09:00，非交易日 16:00-次日 12:00）",
            30001 or 30011 or 30002 or 30012 or 30003 or 30013 =>
                "SimNow 第一套仿真环境（仅交易时段开放）",
            10130 or 10131 or
            10100 or 10101 or 10102 or
            10110 or 10111 or 10112 =>
                "SimNow 旧版前置（已停用，请核对官网）",
            _ => "SimNow 前置"
        };
    }

    public static bool IsSimNow(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out var uri) &&
        IsSimNowHost(uri.Host);

    private static bool IsSimNowHost(string host) =>
        host.Equals("182.254.243.31", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("180.168.146.187", StringComparison.OrdinalIgnoreCase) ||
        host.Equals("218.202.237.33", StringComparison.OrdinalIgnoreCase);
}
