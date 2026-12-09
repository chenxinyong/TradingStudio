using CTP;

namespace TradingStudio.MarketData.Adapters.Ctp;

internal static class FtdcCallbackExtensions
{
    public static bool IsSuccess(this ThostFtdcRspInfoField? response) =>
        response is null || response.ErrorID == 0;

    public static string GetMessage(this ThostFtdcRspInfoField? response) =>
        response is null
            ? "Unknown CTP response"
            : $"{response.ErrorID}: {response.ErrorMsg}";
}
