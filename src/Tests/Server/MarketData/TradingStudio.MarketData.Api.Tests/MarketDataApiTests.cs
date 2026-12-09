using System.Net;
using System.Net.Http.Json;
using NUnit.Framework;

namespace TradingStudio.MarketData.Api.Tests;

public sealed class MarketDataApiTests
{
    private MarketDataApiFactory _factory = null!;
    private HttpClient _client = null!;

    [SetUp]
    public void SetUp()
    {
        _factory = new MarketDataApiFactory();
        _client = _factory.CreateClient();
    }

    [TearDown]
    public void TearDown()
    {
        _client.Dispose();
        _factory.Dispose();
    }

    [Test]
    public async Task ExposesSchemaAndOpenApi()
    {
        var schema = await _client.GetFromJsonAsync<SchemaResponse>(
            "/api/schema");
        var openApi = await _client.GetStringAsync("/openapi/v1.json");

        Assert.That(schema!.CoreVersion, Is.EqualTo(1));
        Assert.That(openApi, Does.Contain("/api/instruments"));
        Assert.That(openApi, Does.Contain("/api/bars"));
        Assert.That(openApi, Does.Contain("/api/archive/bars"));
        Assert.That(openApi, Does.Not.Contain("/api/stream"));
    }

    [Test]
    public async Task ExposesInstrumentMapping()
    {
        var instruments =
            await _client.GetFromJsonAsync<MarketInstrumentResponse[]>(
                "/api/instruments?exchange=SHFE&product=RB");

        Assert.That(instruments, Has.Length.EqualTo(1));
        Assert.That(instruments![0].InstrumentId, Is.EqualTo(42));
        Assert.That(instruments[0].Exchange, Is.EqualTo("SHFE"));
        Assert.That(instruments[0].Product, Is.EqualTo("RB"));
        Assert.That(instruments[0].Symbol, Is.EqualTo("rb2701"));
        Assert.That(instruments[0].Expiry, Is.EqualTo(new DateOnly(2027, 1, 15)));
    }

    [Test]
    public async Task InvalidResolutionReturnsBadRequestProblem()
    {
        var response = await _client.GetAsync(
            "/api/bars?instrumentId=42&resolution=Invalid" +
            "&start=2026-12-03T00:00:00Z&end=2026-12-04T00:00:00Z");

        Assert.That(response.StatusCode, Is.EqualTo(HttpStatusCode.BadRequest));
        Assert.That(
            response.Content.Headers.ContentType!.MediaType,
            Is.EqualTo("application/problem+json"));
    }

    [Test]
    public async Task ReadsArchivedBarPartition()
    {
        var response = await _client.GetFromJsonAsync<MarketBarListResponse>(
            "/api/archive/bars?instrumentId=42" +
            "&tradingDay=2026-12-03&resolution=FiveMinutes");

        Assert.That(response!.InstrumentId, Is.EqualTo(42));
        Assert.That(response.Resolution, Is.EqualTo("FiveMinutes"));
    }
}
