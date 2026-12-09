namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed record CtpSettings
{
    public required string BrokerId { get; init; }

    public required string UserId { get; init; }

    public required string Password { get; init; }

    public required string MarketDataFrontAddress { get; init; }

    public required string TradingFrontAddress { get; init; }

    public string? AppId { get; init; }

    public string? AuthCode { get; init; }

    public override string ToString() =>
        $"CTP 配置 {{ 经纪商 = {BrokerId}, " +
        $"用户 = {Mask(UserId)}, 密码 = [已隐藏], " +
        $"行情前置 = {MarketDataFrontAddress}（{CtpFrontEnvironment.Describe(MarketDataFrontAddress)}）, " +
        $"交易前置 = {TradingFrontAddress}（{CtpFrontEnvironment.Describe(TradingFrontAddress)}）, " +
        $"AppId = {Mask(AppId)}, AuthCode = [已隐藏] }}";

    public void Validate()
    {
        Require(BrokerId, "BrokerId");
        Require(UserId, "UserId");
        Require(Password, "Password");
        Require(MarketDataFrontAddress, "MdFront");
        Require(TradingFrontAddress, "TdFront");

        if (!string.IsNullOrWhiteSpace(AppId) != !string.IsNullOrWhiteSpace(AuthCode))
        {
            throw new InvalidOperationException(
                "AppId 与 AuthCode 必须同时提供或同时省略。");
        }
    }

    private static void Require(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new InvalidOperationException(
                $"缺少必需的 CTP 配置：{name}。");
        }
    }

    private static string Mask(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return "<未配置>";
        }

        var visible = Math.Min(2, value.Length);
        return value[..visible] + new string('*', Math.Max(2, value.Length - visible));
    }
}
