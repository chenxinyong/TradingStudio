using System.Net;
using System.Text;
using System.Text.Json;
using NUnit.Framework;
using TradingStudio.Client.Cli;
using TradingStudio.Shared.Contracts.MarketData;

namespace TradingStudio.Client.Cli.Tests;

public sealed class CliApplicationTests
{
    private StubHttpMessageHandler _handler = null!;
    private Dictionary<string, string?> _environment = null!;

    [SetUp]
    public void SetUp()
    {
        _handler = new StubHttpMessageHandler();
        _environment = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["MARKETDATA_API_URL"] = "http://127.0.0.1:5080",
            ["MARKETDATA_API_KEY"] = "test-key"
        };
    }

    [Test]
    public async Task HelpAndVersionReturnZero()
    {
        var (versionCode, versionOut, _) = await RunAsync(["--version"]);
        Assert.That(versionCode, Is.EqualTo(0));
        Assert.That(versionOut, Does.StartWith("tscli "));

        var (helpCode, helpOut, _) = await RunAsync(["--help"]);
        Assert.That(helpCode, Is.EqualTo(0));
        Assert.That(helpOut, Does.Contain("用法:"));
        Assert.That(helpOut, Does.Contain("ticks"));

        var (ticksHelpCode, ticksHelpOut, _) = await RunAsync(["ticks", "--help"]);
        Assert.That(ticksHelpCode, Is.EqualTo(0));
        Assert.That(ticksHelpOut, Does.Contain("用法: tscli ticks"));
    }

    [Test]
    public async Task InvalidOptionsReturnUsageError()
    {
        var (unknownCode, _, unknownErr) = await RunAsync(
            ["ticks", "SHFE:AG2607", "--bogus", "x"]);
        Assert.That(unknownCode, Is.EqualTo(2));
        Assert.That(unknownErr, Does.Contain("未知选项"));

        var (missingCode, _, missingErr) = await RunAsync(["ticks", "--date", "2026-06-30"]);
        Assert.That(missingCode, Is.EqualTo(2));
        Assert.That(missingErr, Does.Contain("请提供合约"));
    }

    [Test]
    public async Task CapabilitiesUsesEnvironmentAndWritesJson()
    {
        _environment["MARKETDATA_API_URL"] = "http://api.example.test:5099";
        _handler.Responder = request => JsonResponse(CreateCapabilities());
        var (code, stdout, stderr) = await RunAsync(["capabilities", "-o", "json"]);

        Assert.That(code, Is.EqualTo(0));
        Assert.That(stderr, Is.Empty);
        Assert.That(stdout, Does.Contain("\"sources\""));
        Assert.That(_handler.Requests, Has.Count.EqualTo(1));
        Assert.That(_handler.Requests[0].Host, Is.EqualTo("api.example.test"));
        Assert.That(_handler.AuthHeaders[0], Is.EqualTo("test-key"));
    }

    [Test]
    public async Task CalendarOutputsTradingDaysAndNightClosures()
    {
        _handler.Responder = _ => JsonResponse(
            new MarketTradingCalendar(
                1,
                "Asia/Shanghai",
                "2026-12-01",
                "2027-01-31",
                "2026-01-01",
                "2027-12-31",
                ["2026-12-31", "2027-01-04"],
                ["2026-12-31"],
                ["https://example.test/calendar"],
                "2026-12-27"));
        var (code, stdout, stderr) = await RunAsync(
            ["calendar", "--from", "2026-12-01", "--to", "2027-01-31"]);

        Assert.That(code, Is.EqualTo(0), stderr);
        Assert.That(stdout, Does.Contain("2026-12-31"));
        Assert.That(stdout, Does.Contain("2027-01-04"));
        Assert.That(stdout, Does.Contain("true"));
        Assert.That(
            _handler.Requests[0].AbsolutePath,
            Is.EqualTo("/api/v1/calendar"));
        Assert.That(
            _handler.Requests[0].Query,
            Does.Contain("from=2026-12-01"));

        var (jsonCode, jsonOut, _) = await RunAsync(["calendar", "-o", "json"]);
        Assert.That(jsonCode, Is.EqualTo(0));
        Assert.That(jsonOut, Does.Contain("\"tradingDays\""));
        Assert.That(jsonOut, Does.Contain("\"nightSessionClosed\""));
    }

    [Test]
    public async Task LatestTicksRequiresInstrumentIdsAndRendersTable()
    {
        _handler.Responder = _ => JsonResponse(
            new MarketLatestTicks(
                new DateTimeOffset(2026, 6, 30, 14, 30, 0, TimeSpan.FromHours(8)),
                "2026-06-30",
                CreateTickPage(1, hasMore: false).Ticks));
        var (code, stdout, stderr) = await RunAsync(
            ["latest", "--instrument-ids", "1783237472", "--depth", "5"]);

        Assert.That(code, Is.EqualTo(0), stderr);
        Assert.That(stdout, Does.Contain("1783237472"));
        Assert.That(stdout, Does.Contain("AG2607"));
        Assert.That(stdout, Does.Contain("14110"));
        Assert.That(
            _handler.Requests[0].AbsolutePath,
            Is.EqualTo("/api/v1/ticks/latest"));
        Assert.That(ParseQuery(_handler.Requests[0])["depth"], Is.EqualTo("5"));
        Assert.That(
            ParseQuery(_handler.Requests[0])["instrumentIds"],
            Is.EqualTo("1783237472"));

        var (missingCode, _, missingErr) = await RunAsync(["latest"]);
        Assert.That(missingCode, Is.EqualTo(2));
        Assert.That(missingErr, Does.Contain("--instrument-ids"));

        var (badDepthCode, _, badDepthErr) = await RunAsync(
            ["latest", "--instrument-ids", "1783237472", "--depth", "3"]);
        Assert.That(badDepthCode, Is.EqualTo(2));
        Assert.That(badDepthErr, Does.Contain("--depth"));
    }

    [Test]
    public async Task InstrumentsJsonReturnsArray()
    {
        _handler.Responder = _ => JsonResponse(new[] { CreateInstrument() });
        var (code, stdout, stderr) = await RunAsync(
            ["instruments", "--date", "2026-06-30", "--exchange", "SHFE", "-o", "json"]);

        Assert.That(code, Is.EqualTo(0), stderr);
        Assert.That(stdout.TrimStart(), Does.StartWith("["));
        Assert.That(stdout, Does.Contain("\"symbol\": \"AG2607\""));
    }

    [Test]
    public async Task TicksAcceptsPositionalContractAndColumns()
    {
        _handler.Responder = request => JsonResponse(CreateTickPage(2, hasMore: false));
        var (code, stdout, stderr) = await RunAsync(
        [
            "ticks", "SHFE:AG2607", "--date", "2026-06-30", "--depth", "5",
            "--limit", "2", "--columns", "exchangeTime,lastPrice,bid1Price", "-o", "csv"
        ]);

        Assert.That(code, Is.EqualTo(0), stderr);
        var lines = stdout.Trim().Split('\n');
        Assert.That(lines, Has.Length.EqualTo(3));
        Assert.That(lines[0].Trim(), Is.EqualTo("exchangeTime,lastPrice,bid1Price"));
        Assert.That(lines[1], Does.Contain("14110"));
        var query = ParseQuery(_handler.Requests[0]);
        Assert.That(query["exchange"], Is.EqualTo("SHFE"));
        Assert.That(query["symbol"], Is.EqualTo("AG2607"));
        Assert.That(query["tradingDay"], Is.EqualTo("2026-06-30"));
        Assert.That(query["depth"], Is.EqualTo("5"));
        Assert.That(query["limit"], Is.EqualTo("2"));
    }

    [Test]
    public async Task TicksExcludeFlagsAreSentAndValidated()
    {
        _handler.Responder = _ => JsonResponse(CreateTickPage(1, hasMore: false));
        var (code, _, stderr) = await RunAsync(
            ["ticks", "SHFE:AG2607", "--date", "2026-06-30", "--exclude-flags", "8", "-o", "csv"]);

        Assert.That(code, Is.EqualTo(0), stderr);
        Assert.That(
            ParseQuery(_handler.Requests[0])["excludeQualityFlags"],
            Is.EqualTo("8"));

        var (badCode, _, badErr) = await RunAsync(
            ["ticks", "SHFE:AG2607", "--date", "2026-06-30", "--exclude-flags", "-1"]);
        Assert.That(badCode, Is.EqualTo(2));
        Assert.That(badErr, Does.Contain("--exclude-flags"));

        var (tooLargeCode, _, tooLargeErr) = await RunAsync(
            ["bars", "SHFE:AG2607", "--date", "2026-06-30", "--exclude-flags", "524288"]);
        Assert.That(tooLargeCode, Is.EqualTo(2));
        Assert.That(tooLargeErr, Does.Contain("--exclude-flags"));
    }

    [Test]
    public async Task TicksAllFollowsCursorAndWritesCsvFile()
    {
        _handler.Responder = request =>
        {
            var query = ParseQuery(request.RequestUri!);
            return query.ContainsKey("cursor")
                ? JsonResponse(CreateTickPage(1, hasMore: false, startSequence: 3))
                : JsonResponse(CreateTickPage(2, hasMore: true, nextCursor: "cursor-1"));
        };
        var file = Path.Combine(
            Path.GetTempPath(),
            "TradingStudio.Cli.Tests",
            Guid.NewGuid().ToString("N") + ".csv");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        try
        {
            var (code, stdout, stderr) = await RunAsync(
            [
                "ticks", "SHFE:AG2607", "--date", "2026-06-30", "--depth", "5",
                "--limit", "2", "--all", "-f", file
            ]);

            Assert.That(code, Is.EqualTo(0), stderr);
            Assert.That(stdout, Is.Empty);
            Assert.That(stderr, Does.Contain("第 1 页"));
            Assert.That(stderr, Does.Contain("已写入"));
            Assert.That(_handler.Requests, Has.Count.EqualTo(2));
            Assert.That(ParseQuery(_handler.Requests[1])["cursor"], Is.EqualTo("cursor-1"));
            var lines = File.ReadAllLines(file);
            Assert.That(lines, Has.Length.EqualTo(4));
            Assert.That(lines[0], Does.Contain("instrumentId"));
            Assert.That(lines[3], Does.Contain("14130"));
        }
        finally
        {
            if (File.Exists(file))
            {
                File.Delete(file);
            }
        }
    }

    [Test]
    public async Task EmptyResultReturnsNoDataUnlessAllowed()
    {
        _handler.Responder = request => JsonResponse(CreateTickPage(0, hasMore: false));
        var (code, _, stderr) = await RunAsync(
            ["ticks", "SHFE:AG2607", "--date", "2026-06-30"]);
        Assert.That(code, Is.EqualTo(4));
        Assert.That(stderr, Does.Contain("未找到数据"));

        var (allowedCode, _, _) = await RunAsync(
            ["ticks", "SHFE:AG2607", "--date", "2026-06-30", "--allow-empty"]);
        Assert.That(allowedCode, Is.EqualTo(0));
    }

    [TestCase(400, "invalid_query", 2)]
    [TestCase(401, "unauthorized", 3)]
    [TestCase(403, "forbidden", 3)]
    [TestCase(404, "instrument_not_found", 4)]
    [TestCase(413, "page_size_exceeded", 2)]
    [TestCase(500, "source_unavailable", 5)]
    public async Task ApiProblemStatusCodesMapToExitCodes(
        int status,
        string code,
        int expectedExit)
    {
        _handler.Responder = _ => ProblemResponse(status, code, "test error");
        var (exitCode, _, stderr) = await RunAsync(["api", "get", "/api/v1/ticks"]);
        Assert.That(exitCode, Is.EqualTo(expectedExit));
        Assert.That(stderr, Does.Contain($"[{code}]"));
        Assert.That(stderr, Does.Contain($"HTTP {status}"));
    }

    [Test]
    public async Task DoctorAndSmokeWorkWithStubApi()
    {
        _handler.Responder = SmokeResponder;
        var (doctorCode, doctorOut, doctorErr) = await RunAsync(["doctor", "-o", "json"]);
        Assert.That(doctorCode, Is.EqualTo(0), doctorErr);
        Assert.That(doctorOut, Does.Contain("\"healthy\": true"));
        Assert.That(doctorOut, Does.Contain("\"sources\""));

        _handler.Requests.Clear();
        var (smokeCode, smokeOut, smokeErr) = await RunAsync(["smoke", "-o", "json"]);
        Assert.That(smokeCode, Is.EqualTo(0), smokeOut + smokeErr);
        var report = JsonSerializer.Deserialize(
            smokeOut,
            CliJsonContext.Default.SmokeReport);
        Assert.That(report, Is.Not.Null);
        Assert.That(report!.Passed, Is.True);
        Assert.That(report.FailedCount, Is.EqualTo(0));
        Assert.That(report.Checks.Any(check => check.Name == "bars" && check.Passed), Is.True);
        Assert.That(report.Checks.Any(check => check.Name == "ticks-cursor" && check.Passed), Is.True);
        Assert.That(report.Checks.Count(check => check.Name.StartsWith("error-")), Is.EqualTo(3));
    }

    [Test]
    public async Task ApiEndpointsAndGetUseRawResponse()
    {
        _handler.Responder = request =>
        {
            if (request.RequestUri!.AbsolutePath == "/openapi/v1.json")
            {
                return RawJsonResponse(
                    """{"paths":{"/api/v1/ticks":{},"/api/v1/coverage":{},"/health":{}}}""");
            }

            return RawJsonResponse("""{"ok":true}""");
        };
        var (endpointsCode, endpointsOut, _) = await RunAsync(["api", "endpoints", "-o", "json"]);
        Assert.That(endpointsCode, Is.EqualTo(0));
        Assert.That(endpointsOut, Does.Contain("/api/v1/ticks"));
        Assert.That(endpointsOut, Does.Contain("/health"));

        var (getCode, getOut, _) = await RunAsync(
            ["api", "get", "/api/v1/ticks", "--query", "instrumentId=1", "--query", "limit=2"]);
        Assert.That(getCode, Is.EqualTo(0));
        Assert.That(getOut.Trim(), Is.EqualTo("{\"ok\":true}"));
        Assert.That(
            _handler.Requests[^1].Query,
            Does.Contain("instrumentId=1").And.Contain("limit=2"));
    }

    private async Task<(int ExitCode, string Stdout, string Stderr)> RunAsync(string[] args)
    {
        using var stdout = new StringWriter();
        using var stderr = new StringWriter();
        var application = new CliApplication(
            stdout,
            stderr,
            _handler,
            name => _environment.TryGetValue(name, out var value) ? value : null);
        var exitCode = await application.RunAsync(args);
        return (exitCode, stdout.ToString(), stderr.ToString());
    }

    private HttpResponseMessage SmokeResponder(HttpRequestMessage request)
    {
        var path = request.RequestUri!.AbsolutePath;
        var query = ParseQuery(request.RequestUri);
        return path switch
        {
            "/health" => RawJsonResponse("""{"status":"健康"}"""),
            "/openapi/v1.json" => RawJsonResponse(
                """{"paths":{"/api/v1/ticks":{},"/api/v1/bars":{},"/api/v1/coverage":{},"/api/v1/instruments":{},"/api/v1/capabilities":{},"/health":{}}}"""),
            "/api/v1/capabilities" => JsonResponse(CreateCapabilities()),
            "/api/v1/coverage" => JsonResponse(CreateCoverage()),
            "/api/v1/instruments" => JsonResponse(new[] { CreateInstrument() }),
            "/api/v1/bars" => JsonResponse(CreateBarList()),
            "/api/v1/ticks" => TickResponder(query),
            _ => ProblemResponse(404, "not_found", "unknown path")
        };
    }

    private HttpResponseMessage TickResponder(Dictionary<string, string> query)
    {
        if (query.TryGetValue("depth", out var depth) && depth == "7")
        {
            return ProblemResponse(400, "invalid_query", "depth 仅支持 0、1、5。");
        }

        if (query.TryGetValue("limit", out var limit) && limit == "5001")
        {
            return ProblemResponse(413, "page_size_exceeded", "limit 不能超过 5000。");
        }

        if (query.TryGetValue("symbol", out var symbol) && symbol == "TSMOKE_NOT_EXISTS")
        {
            return ProblemResponse(404, "instrument_not_found", "未找到合约 SHFE/TSMOKE_NOT_EXISTS。");
        }

        return query.ContainsKey("cursor")
            ? JsonResponse(CreateTickPage(1, hasMore: false, startSequence: 3))
            : JsonResponse(CreateTickPage(2, hasMore: true, nextCursor: "cursor-1"));
    }

    private static MarketCapabilities CreateCapabilities() =>
        new(
            1,
            new DateTimeOffset(2026, 6, 30, 16, 0, 0, TimeSpan.FromHours(8)),
            "2026-06-30",
            [
                new MarketDataSource(
                    "jinshuyuan",
                    "history",
                    "2020-01-02",
                    "2026-06-30",
                    5,
                    7134,
                    13_595_661_021)
            ],
            ["Minute", "FiveMinutes"],
            new MarketCapabilitiesLimits(5000, 200, 200, 1));

    private static MarketCoverage CreateCoverage() =>
        new(
            1783237472,
            "auto",
            "jinshuyuan",
            "2026-06-30",
            "2026-06-30",
            [
                new MarketCoverageDay(
                    "2026-06-30",
                    "jinshuyuan",
                    ["SHFE"],
                    3,
                    null,
                    new DateTimeOffset(2026, 6, 29, 21, 0, 0, TimeSpan.FromHours(8)),
                    new DateTimeOffset(2026, 6, 30, 15, 0, 0, TimeSpan.FromHours(8)),
                    true,
                    0)
            ]);

    private static MarketInstrument CreateInstrument() =>
        new(
            1783237472,
            "CN",
            "SHFE",
            "AG",
            "AG2607",
            "ag2607",
            "Future",
            "CNY",
            "2026-06-30",
            "jinshuyuan");

    private static MarketBarList CreateBarList() =>
        new(
            1783237472,
            "auto",
            "jinshuyuan",
            "Minute",
            "2026-06-30",
            new DateTimeOffset(2026, 6, 29, 21, 0, 0, TimeSpan.FromHours(8)),
            new DateTimeOffset(2026, 6, 29, 21, 1, 0, TimeSpan.FromHours(8)),
            [
                new MarketBar(
                    1783237472,
                    "Minute",
                    "2026-06-30",
                    null,
                    new DateTimeOffset(2026, 6, 29, 21, 0, 0, TimeSpan.FromHours(8)),
                    new DateTimeOffset(2026, 6, 29, 21, 1, 0, TimeSpan.FromHours(8)),
                    14100m,
                    14110m,
                    14100m,
                    14110m,
                    2m,
                    0m,
                    2,
                    100m,
                    0m,
                    true,
                    true,
                    false,
                    0,
                    "Complete",
                    1)
            ]);

    private static MarketTickPage CreateTickPage(
        int count,
        bool hasMore,
        int startSequence = 1,
        string? nextCursor = null)
    {
        var ticks = new List<MarketTickSnapshot>();
        for (var index = 0; index < count; index++)
        {
            var sequence = startSequence + index;
            ticks.Add(new MarketTickSnapshot(
                1783237472,
                "SHFE",
                "AG",
                "AG2607",
                "2026-06-30",
                "2026-06-29",
                new DateTimeOffset(2026, 6, 29, 21, 0, 0, TimeSpan.FromHours(8))
                    .AddSeconds(sequence * 30),
                new DateTimeOffset(2026, 6, 29, 21, 0, 0, TimeSpan.FromHours(8))
                    .AddSeconds(sequence * 30),
                sequence,
                "jinshuyuan",
                14100m + sequence * 10m,
                10L + sequence,
                1000m + sequence,
                100m,
                14100m,
                14110m,
                14090m,
                14080m,
                14070m,
                0m,
                15000m,
                13000m,
                14100m,
                [
                    new MarketDepthLevel(14095m, 7),
                    new MarketDepthLevel(0m, 0),
                    new MarketDepthLevel(0m, 0),
                    new MarketDepthLevel(0m, 0),
                    new MarketDepthLevel(0m, 0)
                ],
                [
                    new MarketDepthLevel(14101m, 3),
                    new MarketDepthLevel(0m, 0),
                    new MarketDepthLevel(0m, 0),
                    new MarketDepthLevel(0m, 0),
                    new MarketDepthLevel(0m, 0)
                ],
                0,
                1));
        }

        return new MarketTickPage(
            1,
            1783237472,
            "2026-06-30",
            "auto",
            "jinshuyuan",
            hasMore ? nextCursor ?? "cursor-1" : null,
            hasMore,
            ticks);
    }

    private static HttpResponseMessage JsonResponse(object value) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(
                    value,
                    value.GetType(),
                    MarketDataJsonContext.Default),
                Encoding.UTF8,
                "application/json")
        };

    private static HttpResponseMessage RawJsonResponse(string json) =>
        new(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };

    private static HttpResponseMessage ProblemResponse(
        int status,
        string code,
        string detail)
    {
        var problem = new ApiProblem(
            "https://httpstatuses.com/" + status,
            "测试错误",
            status,
            detail,
            "/test",
            code,
            "trace-test");
        return new HttpResponseMessage((HttpStatusCode)status)
        {
            Content = new StringContent(
                JsonSerializer.Serialize(problem, MarketDataJsonContext.Default.ApiProblem),
                Encoding.UTF8,
                "application/problem+json")
        };
    }

    private static Dictionary<string, string> ParseQuery(Uri uri)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var query = uri.Query;
        if (query.StartsWith('?'))
        {
            query = query[1..];
        }

        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var separator = pair.IndexOf('=', StringComparison.Ordinal);
            if (separator < 0)
            {
                result[Uri.UnescapeDataString(pair)] = string.Empty;
            }
            else
            {
                result[Uri.UnescapeDataString(pair[..separator])] =
                    Uri.UnescapeDataString(pair[(separator + 1)..]);
            }
        }

        return result;
    }

    private sealed class StubHttpMessageHandler : HttpMessageHandler
    {
        public List<Uri> Requests { get; } = [];

        public List<string?> AuthHeaders { get; } = [];

        public Func<HttpRequestMessage, HttpResponseMessage> Responder { get; set; } =
            _ => new HttpResponseMessage(HttpStatusCode.NotFound);

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Requests.Add(request.RequestUri!);
            AuthHeaders.Add(
                request.Headers.TryGetValues("X-API-Key", out var values)
                    ? values.FirstOrDefault()
                    : null);
            return Task.FromResult(Responder(request));
        }
    }
}
