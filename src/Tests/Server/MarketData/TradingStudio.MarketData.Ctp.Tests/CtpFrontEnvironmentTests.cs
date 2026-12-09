using TradingStudio.MarketData.Adapters.Ctp;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class CtpFrontEnvironmentTests
{
    [TestCase("tcp://182.254.243.31:30011", "第一套仿真环境")]
    [TestCase("tcp://182.254.243.31:30001", "第一套仿真环境")]
    [TestCase("tcp://182.254.243.31:40011", "7×24 开发环境")]
    [TestCase("tcp://182.254.243.31:40001", "7×24 开发环境")]
    [TestCase("tcp://180.168.146.187:10131", "旧版前置")]
    public void DescribesKnownSimNowFronts(string address, string expected)
    {
        Assert.That(
            CtpFrontEnvironment.Describe(address),
            Does.Contain(expected));
    }

    [Test]
    public void SettingsLogIncludesEnvironmentButNotSecrets()
    {
        var settings = new CtpSettings
        {
            BrokerId = "9999",
            UserId = "123456",
            Password = "secret-password",
            MarketDataFrontAddress = "tcp://182.254.243.31:30011",
            TradingFrontAddress = "tcp://182.254.243.31:30001",
            AppId = "simnow_client_test",
            AuthCode = "0000000000000000"
        };

        var text = settings.ToString();

        Assert.Multiple(() =>
        {
            Assert.That(text, Does.Contain("第一套仿真环境"));
            Assert.That(text, Does.Not.Contain("secret-password"));
            Assert.That(text, Does.Not.Contain("0000000000000000"));
            Assert.That(text, Does.Contain("12****"));
        });
    }

    [Test]
    public void LeavesNonSimNowFrontsUnclassified()
    {
        Assert.Multiple(() =>
        {
            Assert.That(
                CtpFrontEnvironment.Describe("tcp://127.0.0.1:18000"),
                Is.EqualTo("CTP 前置"));
            Assert.That(
                CtpFrontEnvironment.Describe("not-a-front"),
                Is.EqualTo("CTP 前置"));
            Assert.That(
                CtpFrontEnvironment.IsSimNow("tcp://127.0.0.1:18000"),
                Is.False);
            Assert.That(
                CtpFrontEnvironment.IsSimNow("tcp://182.254.243.31:40011"),
                Is.True);
        });
    }
}
