using TradingStudio.MarketData.Worker;
using NUnit.Framework;

namespace TradingStudio.MarketData.Ctp.Tests;

public sealed class WorkerOptionsTests
{
    [Test]
    public void LoadsExplicitCtpConfigurationWithoutEchoingSecrets()
    {
        var password = "not-logged-secret";
        var settings = WorkerOptionsLoader.CreateCtpSettings(new WorkerOptions
        {
            DatabasePath = "market.duckdb",
            HealthPath = "health.json",
            BrokerId = "9999",
            UserId = "user",
            Password = password,
            MdFront = "tcp://md.example:18000",
            TdFront = "tcp://td.example:19000",
            AppId = "app",
            AuthCode = "auth"
        });

        Assert.Multiple(() =>
        {
            Assert.That(settings.Password, Is.EqualTo(password));
            Assert.That(settings.ToString(), Does.Not.Contain(password));
            Assert.That(settings.MarketDataFrontAddress, Is.EqualTo("tcp://md.example:18000"));
        });
    }

    [Test]
    public void ResolvesDeduplicatedMdFrontPool()
    {
        var options = new WorkerOptions
        {
            DatabasePath = "market.duckdb",
            HealthPath = "health.json",
            BrokerId = "9999",
            UserId = "user",
            Password = "secret",
            MdFronts =
            [
                " tcp://md-a.example:18000 ",
                "tcp://md-b.example:18000",
                "TCP://MD-A.EXAMPLE:18000"
            ],
            TdFront = "tcp://td.example:19000"
        };

        var fronts = WorkerOptionsLoader.ResolveMdFronts(
            options,
            loadLocalConfiguration: false);
        var settings = WorkerOptionsLoader.CreateCtpSettings(
            options,
            loadLocalConfiguration: false);

        Assert.Multiple(() =>
        {
            Assert.That(
                fronts,
                Is.EqualTo(new[]
                {
                    "tcp://md-a.example:18000",
                    "tcp://md-b.example:18000"
                }));
            Assert.That(
                settings.MarketDataFrontAddress,
                Is.EqualTo("tcp://md-a.example:18000"));
        });
    }

    [Test]
    public void NormalizesConfiguredInstruments()
    {
        var instruments = WorkerOptionsLoader.NormalizeInstruments(new WorkerOptions
        {
            DatabasePath = "market.duckdb",
            HealthPath = "health.json",
            Instruments = [" rb2612 ", "RB2612", "au2702"]
        });

        Assert.That(instruments, Is.EquivalentTo(["rb2612", "au2702"]));
    }

    [Test]
    public void InstrumentQueryCandidatesPreserveCaseVariants()
    {
        var lower = WorkerOptionsLoader.GetInstrumentQueryCandidates("rb2701");
        var upper = WorkerOptionsLoader.GetInstrumentQueryCandidates("RB2701");

        Assert.Multiple(() =>
        {
            Assert.That(lower, Does.Contain("rb2701"));
            Assert.That(lower, Does.Contain("RB2701"));
            Assert.That(lower, Does.Contain("rb701"));
            Assert.That(lower, Does.Contain("RB701"));
            Assert.That(upper, Does.Contain("rb2701"));
            Assert.That(upper, Does.Contain("RB2701"));
        });
    }

    [Test]
    public void MissingRequiredCtpValueFailsWithoutIncludingValue()
    {
        var exception = Assert.Throws<InvalidOperationException>(() =>
            WorkerOptionsLoader.CreateCtpSettings(
                new WorkerOptions
                {
                    DatabasePath = "market.duckdb",
                    HealthPath = "health.json"
                },
                loadLocalConfiguration: false));

        Assert.That(exception!.Message, Does.Match("缺少必需的 CTP 配置"));
    }

    [Test]
    public void LoadsValidatedContractCacheFallback()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(
                path,
                """
                {
                  "contracts": [
                    {
                      "InstrumentID": "SA705",
                      "ExchangeID": "CZCE",
                      "IsTrading": 1,
                      "ExpireDate": "20270515"
                    }
                  ]
                }
                """);

            var contracts = WorkerOptionsLoader.LoadCachedContracts(path);

            Assert.That(contracts, Has.Count.EqualTo(1));
            Assert.That(contracts[0].InstrumentId, Is.EqualTo("SA705"));
            Assert.That(
                contracts[0].Expiry,
                Is.EqualTo(new DateOnly(2027, 5, 15)));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Test]
    public void ResolvesServicePathsAgainstContentRoot()
    {
        var contentRoot = Path.Combine(
            Path.GetTempPath(),
            "market-data-service");
        var resolved = WorkerOptionsLoader.ResolvePath(
            contentRoot,
            Path.Combine("data", "market.duckdb"));

        Assert.That(
            resolved,
            Is.EqualTo(Path.GetFullPath(
                Path.Combine(contentRoot, "data", "market.duckdb"))));
    }
}
