using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using TradingStudio.Client.ApiClient;
using TradingStudio.Shared.Contracts.MarketData;

namespace TradingStudio.Client.Cli;

public sealed class CliApplication
{
    private const string Version = "0.1.0";
    private const string DefaultUrl = "http://127.0.0.1:5080";
    private const int ExitOk = 0;
    private const int ExitError = 1;
    private const int ExitUsage = 2;
    private const int ExitAuth = 3;
    private const int ExitNoData = 4;
    private const int ExitServer = 5;

    private static readonly string[] GlobalOptions =
    [
        "help",
        "version",
        "url",
        "api-key",
        "output",
        "file",
        "timeout",
        "verbose",
        "no-color",
        "json",
        "allow-empty"
    ];

    private static readonly Dictionary<string, string[]> CommandOptions =
        new(StringComparer.Ordinal)
        {
            ["doctor"] = [],
            ["capabilities"] = [],
            ["calendar"] = ["from", "to"],
            ["latest"] = ["instrument-ids", "depth"],
            ["instruments"] = ["date", "source", "exchange", "product", "symbol"],
            ["coverage"] = ["from", "to", "source", "instrument-id", "exchange", "symbol"],
            ["ticks"] =
            [
                "date", "from", "to", "source", "exchange", "symbol", "instrument-id",
                "depth", "limit", "cursor", "order", "all", "max-rows", "columns",
                "exclude-flags"
            ],
            ["bars"] =
            [
                "date", "from", "to", "source", "exchange", "symbol", "instrument-id",
                "resolution", "limit", "exclude-flags"
            ],
            ["smoke"] = ["date", "source"],
            ["api"] = ["query"]
        };

    private static readonly string[] TickDefaultTableColumns =
    [
        "exchangeTime", "sequence", "lastPrice", "volume", "turnover",
        "openInterest", "bid1Price", "bid1Size", "ask1Price", "ask1Size",
        "qualityFlags"
    ];

    private static readonly string[] TickDefaultCsvColumns =
    [
        "instrumentId", "exchange", "product", "symbol", "tradingDay", "businessDate",
        "exchangeTime", "receiveTime", "sequence", "source", "lastPrice", "volume",
        "turnover", "openInterest", "open", "high", "low", "prevClose", "prevSettlement",
        "settlement", "upperLimit", "lowerLimit", "averagePrice", "bid1Price", "bid1Size",
        "bid2Price", "bid2Size", "bid3Price", "bid3Size", "bid4Price", "bid4Size",
        "bid5Price", "bid5Size", "ask1Price", "ask1Size", "ask2Price", "ask2Size",
        "ask3Price", "ask3Size", "ask4Price", "ask4Size", "ask5Price", "ask5Size",
        "qualityFlags", "schemaVersion"
    ];

    private readonly TextWriter _stdout;
    private readonly TextWriter _stderr;
    private readonly HttpMessageHandler? _handler;
    private readonly Func<string, string?> _getEnvironmentVariable;
    private readonly CancellationToken _cancellationToken;

    public CliApplication(
        TextWriter stdout,
        TextWriter stderr,
        HttpMessageHandler? handler = null,
        Func<string, string?>? getEnvironmentVariable = null,
        CancellationToken cancellationToken = default)
    {
        _stdout = stdout ?? throw new ArgumentNullException(nameof(stdout));
        _stderr = stderr ?? throw new ArgumentNullException(nameof(stderr));
        _handler = handler;
        _getEnvironmentVariable = getEnvironmentVariable ??
            Environment.GetEnvironmentVariable;
        _cancellationToken = cancellationToken;
    }

    public async Task<int> RunAsync(string[] args)
    {
        try
        {
            var parsed = CliParser.Parse(args);
            if (parsed.HasFlag("version"))
            {
                await _stdout.WriteLineAsync($"tscli {Version}");
                return ExitOk;
            }

            if (string.IsNullOrWhiteSpace(parsed.Command))
            {
                await _stdout.WriteLineAsync(GetMainHelp());
                return ExitOk;
            }

            if (parsed.Command.Equals("help", StringComparison.OrdinalIgnoreCase))
            {
                var helpCommand = parsed.Positionals.Count > 0
                    ? parsed.Positionals[0]
                    : null;
                await _stdout.WriteLineAsync(GetHelp(helpCommand));
                return ExitOk;
            }

            var command = parsed.Command.ToLowerInvariant();
            if (!CommandOptions.ContainsKey(command))
            {
                throw new CliUsageException($"未知命令: {parsed.Command}");
            }

            if (parsed.HasFlag("help"))
            {
                await _stdout.WriteLineAsync(GetHelp(command));
                return ExitOk;
            }

            ValidateCommand(command, parsed);
            var settings = ResolveSettings(parsed);
            using var client = new MarketDataApiClient(
                new ApiClientOptions
                {
                    BaseUrl = settings.BaseUrl,
                    ApiKey = settings.ApiKey,
                    TimeoutSeconds = settings.TimeoutSeconds
                },
                _handler);
            return command switch
            {
                "doctor" => await RunDoctorAsync(client, settings),
                "capabilities" => await RunCapabilitiesAsync(client, settings),
                "calendar" => await RunCalendarAsync(client, parsed, settings),
                "latest" => await RunLatestTicksAsync(client, parsed, settings),
                "instruments" => await RunInstrumentsAsync(client, parsed, settings),
                "coverage" => await RunCoverageAsync(client, parsed, settings),
                "ticks" => await RunTicksAsync(client, parsed, settings),
                "bars" => await RunBarsAsync(client, parsed, settings),
                "smoke" => await RunSmokeAsync(client, parsed, settings),
                "api" => await RunApiAsync(client, parsed, settings),
                _ => throw new CliUsageException($"未知命令: {command}")
            };
        }
        catch (CliUsageException exception)
        {
            await _stderr.WriteLineAsync($"错误: {exception.Message}");
            await _stderr.WriteLineAsync("运行 tscli --help 查看用法。");
            return ExitUsage;
        }
        catch (ApiException exception)
        {
            await WriteApiErrorAsync(exception);
            return MapApiExitCode(exception);
        }
        catch (HttpRequestException exception)
        {
            await _stderr.WriteLineAsync($"错误 [network_error]: {exception.Message}");
            return ExitServer;
        }
        catch (OperationCanceledException)
        {
            await _stderr.WriteLineAsync("错误 [timeout]: 请求超时或被取消。");
            return ExitServer;
        }
        catch (Exception exception)
        {
            await _stderr.WriteLineAsync($"错误 [unexpected]: {exception.Message}");
            return ExitError;
        }
    }

    private void ValidateCommand(string command, ParsedCli parsed)
    {
        var allowed = new HashSet<string>(GlobalOptions, StringComparer.Ordinal);
        foreach (var option in CommandOptions[command])
        {
            allowed.Add(option);
        }

        foreach (var option in parsed.UsedCanonicalOptions)
        {
            if (!allowed.Contains(option))
            {
                throw new CliUsageException(
                    $"选项 --{option} 不适用于命令 {command}。");
            }
        }

        var count = parsed.Positionals.Count;
        if (command is "ticks" or "bars")
        {
            if (count > 1)
            {
                throw new CliUsageException(
                    $"命令 {command} 最多接受一个合约参数，例如 SHFE:AG2607。");
            }
        }
        else if (command == "api")
        {
            if (count < 1)
            {
                throw new CliUsageException("用法: tscli api get <path> 或 tscli api endpoints");
            }
        }
        else if (count > 0)
        {
            throw new CliUsageException($"命令 {command} 不接受位置参数。");
        }
    }

    private CliSettings ResolveSettings(ParsedCli parsed)
    {
        var url = parsed.GetOption("url")
            ?? _getEnvironmentVariable("MARKETDATA_API_URL")
            ?? _getEnvironmentVariable("MARKETDATA_API_BASE_URL")
            ?? DefaultUrl;
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp &&
             uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new CliUsageException($"无效的 API 地址: {url}");
        }

        var apiKey = parsed.GetOption("api-key")
            ?? _getEnvironmentVariable("MARKETDATA_API_KEY");
        var timeout = 30;
        var timeoutText = parsed.GetOption("timeout");
        if (!string.IsNullOrWhiteSpace(timeoutText))
        {
            if (!int.TryParse(
                timeoutText,
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out timeout) ||
                timeout <= 0 ||
                timeout > 3600)
            {
                throw new CliUsageException("--timeout 必须是 1–3600 之间的整数秒。");
            }
        }

        var filePath = parsed.GetOption("file");
        var output = parsed.GetOption("output")?.Trim().ToLowerInvariant();
        if (parsed.HasFlag("json"))
        {
            if (!string.IsNullOrWhiteSpace(output) && output != "json")
            {
                throw new CliUsageException("--json 不能与不同的 --output 同时使用。");
            }

            output = "json";
        }

        if (string.IsNullOrWhiteSpace(output))
        {
            output = InferOutputFormat(filePath);
        }

        if (output is not ("table" or "json" or "jsonl" or "csv"))
        {
            throw new CliUsageException(
                $"--output 仅支持 table、json、jsonl、csv，当前为“{output}”。");
        }

        return new CliSettings(
            url.TrimEnd('/'),
            apiKey,
            timeout,
            output,
            filePath,
            parsed.HasFlag("verbose"),
            parsed.HasFlag("allow-empty"));
    }

    private static string InferOutputFormat(string? filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath))
        {
            return "table";
        }

        return Path.GetExtension(filePath).ToLowerInvariant() switch
        {
            ".csv" => "csv",
            ".jsonl" or ".ndjson" => "jsonl",
            ".json" => "json",
            _ => "table"
        };
    }

    private async Task<int> RunDoctorAsync(
        MarketDataApiClient client,
        CliSettings settings)
    {
        EnsureOutputFormat(settings, "table", "json");
        var output = CreateOutput(settings);
        var healthy = false;
        var error = new List<string>();
        var healthStatus = "unknown";
        try
        {
            await client.GetRawAsync("/health", _cancellationToken);
            healthStatus = "HTTP 200";
            healthy = true;
        }
        catch (ApiException exception)
        {
            healthStatus = $"HTTP {exception.StatusCode}";
            error.Add($"{exception.Code}: {exception.Message}");
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException)
        {
            healthStatus = "unreachable";
            error.Add(exception.Message);
        }

        var sources = new List<SourceSummary>();
        if (healthy)
        {
            try
            {
                var capabilities = await client.GetCapabilitiesAsync(_cancellationToken);
                sources.AddRange(capabilities.Sources.Select(source => new SourceSummary(
                    source.Name,
                    source.Kind,
                    source.From,
                    source.To,
                    source.Partitions,
                    source.Rows)));
                if (sources.Count == 0)
                {
                    error.Add("API 未返回任何可用数据源");
                }
            }
            catch (ApiException exception)
            {
                healthy = false;
                error.Add($"{exception.Code}: {exception.Message}");
            }
        }

        var report = new DoctorReport(
            settings.BaseUrl,
            healthStatus,
            healthy && sources.Count > 0,
            error.Count == 0 ? null : string.Join("; ", error),
            sources.Count,
            sources);
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(report, CliJsonContext.Default.DoctorReport);
        }
        else
        {
            var rows = new List<string[]>
            {
                new[] { "base-url", settings.BaseUrl },
                new[] { "health", healthStatus },
                new[] { "sources", sources.Count.ToString(CultureInfo.InvariantCulture) },
                new[] { "api-key", string.IsNullOrWhiteSpace(settings.ApiKey) ? "not-set" : "configured" }
            };
            if (report.Error is not null)
            {
                rows.Add(["error", report.Error]);
            }

            foreach (var source in sources)
            {
                rows.Add(
                [
                    $"source:{source.Name}",
                    $"{source.Kind} {source.From}..{source.To} partitions={source.Partitions} rows={source.Rows}"
                ]);
            }

            await output.WriteTableAsync(["检查项", "结果"], rows);
        }

        await NoteFileAsync(settings);
        return report.Healthy ? ExitOk : ExitServer;
    }

    private async Task<int> RunCapabilitiesAsync(
        MarketDataApiClient client,
        CliSettings settings)
    {
        EnsureOutputFormat(settings, "table", "json");
        var capabilities = await client.GetCapabilitiesAsync(_cancellationToken);
        var output = CreateOutput(settings);
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                capabilities,
                MarketDataJsonContext.Default.MarketCapabilities);
        }
        else
        {
            var rows = capabilities.Sources
                .Select(source => new[]
                {
                    source.Name,
                    source.Kind,
                    source.From,
                    source.To,
                    source.TickDepth.ToString(CultureInfo.InvariantCulture),
                    source.Partitions.ToString(CultureInfo.InvariantCulture),
                    source.Rows.ToString(CultureInfo.InvariantCulture)
                })
                .ToList();
            await output.WriteTableAsync(
                ["name", "kind", "from", "to", "depth", "partitions", "rows"],
                rows);
        }

        await NoteFileAsync(settings);
        return capabilities.Sources.Count > 0 || settings.AllowEmpty
            ? ExitOk
            : await EmptyResultAsync();
    }

    private async Task<int> RunCalendarAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureOutputFormat(settings, "table", "json");
        var from = ParseDateOption(parsed, "from");
        var to = ParseDateOption(parsed, "to");
        var calendar = await client.GetCalendarAsync(from, to, _cancellationToken);
        var output = CreateOutput(settings);
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                calendar,
                MarketDataJsonContext.Default.MarketTradingCalendar);
        }
        else
        {
            var nightClosed = new HashSet<string>(
                calendar.NightSessionClosed,
                StringComparer.Ordinal);
            var rows = calendar.TradingDays
                .Select(day => new[]
                {
                    day,
                    nightClosed.Contains(day) ? "true" : "false"
                })
                .ToList();
            foreach (var day in calendar.NightSessionClosed.Where(
                day => !calendar.TradingDays.Contains(day, StringComparer.Ordinal)))
            {
                rows.Add([day, "true"]);
            }

            rows.Sort((left, right) => string.CompareOrdinal(left[0], right[0]));
            await output.WriteTableAsync(["tradingDay", "nightSessionClosed"], rows);
        }

        await NoteFileAsync(settings);
        return ExitOk;
    }

    private async Task<int> RunLatestTicksAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureOutputFormat(settings, "table", "json");
        var instrumentIds = parsed.GetOption("instrument-ids");
        if (string.IsNullOrWhiteSpace(instrumentIds))
        {
            throw new CliUsageException("latest 需要 --instrument-ids，例如 42,43。");
        }

        var depth = ParseIntOption(parsed, "depth") ?? 1;
        if (depth is not (0 or 1 or 5))
        {
            throw new CliUsageException("--depth 仅支持 0、1、5。");
        }

        var latest = await client.GetLatestTicksAsync(
            instrumentIds,
            depth,
            _cancellationToken);
        var output = CreateOutput(settings);
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                latest,
                MarketDataJsonContext.Default.MarketLatestTicks);
        }
        else
        {
            var rows = latest.Ticks
                .Select(tick => new[]
                {
                    tick.InstrumentId.ToString(CultureInfo.InvariantCulture),
                    tick.Exchange,
                    tick.Product,
                    tick.Symbol,
                    tick.TradingDay,
                    tick.BusinessDate,
                    CliFormat.TimeIso(tick.ExchangeTime),
                    CliFormat.Decimal(tick.LastPrice),
                    CliFormat.Long(tick.Volume),
                    CliFormat.Decimal(tick.Bids.Count > 0 ? tick.Bids[0].Price : null),
                    CliFormat.Long(tick.Bids.Count > 0 ? tick.Bids[0].Size : null),
                    CliFormat.Decimal(tick.Asks.Count > 0 ? tick.Asks[0].Price : null),
                    CliFormat.Long(tick.Asks.Count > 0 ? tick.Asks[0].Size : null),
                    tick.QualityFlags.ToString(CultureInfo.InvariantCulture)
                })
                .ToList();
            await output.WriteTableAsync(
                [
                    "instrumentId", "exchange", "product", "symbol", "tradingDay",
                    "businessDate", "exchangeTime", "lastPrice", "volume",
                    "bid1Price", "bid1Size", "ask1Price", "ask1Size", "qualityFlags"
                ],
                rows);
        }

        await NoteFileAsync(settings);
        return latest.Ticks.Count > 0 || settings.AllowEmpty
            ? ExitOk
            : await EmptyResultAsync();
    }

    private async Task<int> RunInstrumentsAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureListOutputFormat(settings);
        var tradingDay = ParseDateOption(parsed, "date");
        var source = parsed.GetOption("source");
        var exchange = parsed.GetOption("exchange");
        var product = parsed.GetOption("product");
        var symbol = parsed.GetOption("symbol");
        var instruments = await client.GetInstrumentsAsync(
            tradingDay,
            source,
            exchange,
            product,
            symbol,
            _cancellationToken);
        var output = CreateOutput(settings);
        var headers = new[]
        {
            "instrumentId", "exchange", "product", "symbol", "sourceSymbol",
            "tradingDay", "source"
        };
        var rows = instruments
            .Select(item => new[]
            {
                item.InstrumentId.ToString(CultureInfo.InvariantCulture),
                item.Exchange,
                item.Product,
                item.Symbol,
                item.SourceSymbol,
                item.TradingDay,
                item.Source
            })
            .ToList();
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                instruments.ToArray(),
                MarketDataJsonContext.Default.MarketInstrumentArray);
        }
        else if (settings.Format == "jsonl")
        {
            await output.WriteJsonLinesAsync(
                instruments,
                MarketDataJsonContext.Default.MarketInstrument);
        }
        else if (settings.Format == "csv")
        {
            await output.WriteCsvAsync(headers, rows);
        }
        else
        {
            await output.WriteTableAsync(headers, rows);
        }

        await NoteFileAsync(settings);
        return instruments.Count > 0 || settings.AllowEmpty
            ? ExitOk
            : await EmptyResultAsync();
    }

    private async Task<int> RunCoverageAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureListOutputFormat(settings);
        var from = ParseDateOption(parsed, "from");
        var to = ParseDateOption(parsed, "to");
        var source = parsed.GetOption("source");
        var instrumentId = ParseLongOption(parsed, "instrument-id");
        var exchange = parsed.GetOption("exchange");
        var symbol = parsed.GetOption("symbol");
        var coverage = await client.GetCoverageAsync(
            from,
            to,
            source,
            instrumentId,
            exchange,
            symbol,
            _cancellationToken);
        var output = CreateOutput(settings);
        var headers = new[]
        {
            "tradingDay", "source", "exchanges", "tickCount", "byteCount",
            "complete", "qualityFlags", "firstExchangeTime", "lastExchangeTime"
        };
        var rows = coverage.Days
            .Select(day => new[]
            {
                day.TradingDay,
                day.Source,
                string.Join(',', day.Exchanges),
                day.TickCount.ToString(CultureInfo.InvariantCulture),
                CliFormat.Long(day.ByteCount),
                CliFormat.Bool(day.Complete),
                CliFormat.Int(day.QualityFlags),
                CliFormat.TimeIso(day.FirstExchangeTime),
                CliFormat.TimeIso(day.LastExchangeTime)
            })
            .ToList();
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                coverage,
                MarketDataJsonContext.Default.MarketCoverage);
        }
        else if (settings.Format == "jsonl")
        {
            await output.WriteJsonLinesAsync(
                coverage.Days,
                MarketDataJsonContext.Default.MarketCoverageDay);
        }
        else if (settings.Format == "csv")
        {
            await output.WriteCsvAsync(headers, rows);
        }
        else
        {
            await output.WriteTableAsync(headers, rows);
        }

        await NoteFileAsync(settings);
        return coverage.Days.Count > 0 || settings.AllowEmpty
            ? ExitOk
            : await EmptyResultAsync();
    }

    private async Task<int> RunTicksAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureListOutputFormat(settings);
        var target = ResolveInstrumentTarget(parsed);
        ValidateDayOrRange(parsed, out var tradingDay, out var from, out var to);
        var source = parsed.GetOption("source");
        var depth = ParseIntOption(parsed, "depth");
        if (depth is not null && depth is not (0 or 1 or 5))
        {
            throw new CliUsageException("--depth 仅支持 0、1、5。");
        }

        var limit = ParseIntOption(parsed, "limit");
        if (limit is <= 0)
        {
            throw new CliUsageException("--limit 必须为正数。");
        }

        var order = parsed.GetOption("order");
        if (order is not null && order is not ("asc" or "desc"))
        {
            throw new CliUsageException("--order 仅支持 asc 或 desc。");
        }

        var excludeFlags = ParseExcludeQualityFlags(parsed);
        var all = parsed.HasFlag("all");
        var maxRows = ParseIntOption(parsed, "max-rows") ?? 200_000;
        if (maxRows <= 0)
        {
            throw new CliUsageException("--max-rows 必须为正数。");
        }

        if (all && settings.Format == "table")
        {
            throw new CliUsageException(
                "--all 请配合 -o csv、-o jsonl、-o json 或 -f 导出文件使用。");
        }

        var columnNames = ParseTickColumns(parsed, settings.Format);
        var output = CreateOutput(settings);
        if (all)
        {
            return await RunTicksAllAsync(
                client,
                output,
                settings,
                target,
                tradingDay,
                from,
                to,
                source,
                depth,
                limit,
                order,
                parsed.GetOption("cursor"),
                maxRows,
                excludeFlags,
                columnNames);
        }

        var page = await client.GetTicksAsync(
            target.InstrumentId,
            target.Exchange,
            target.Symbol,
            tradingDay,
            from,
            to,
            source,
            depth,
            limit,
            parsed.GetOption("cursor"),
            order,
            excludeFlags,
            _cancellationToken);
        await WriteTicksPageAsync(output, settings, page, columnNames);
        await NoteFileAsync(settings);
        return page.Ticks.Count > 0 || settings.AllowEmpty
            ? ExitOk
            : await EmptyResultAsync();
    }

    private async Task<int> RunTicksAllAsync(
        MarketDataApiClient client,
        CliOutput output,
        CliSettings settings,
        InstrumentTarget target,
        DateOnly? tradingDay,
        DateTimeOffset? from,
        DateTimeOffset? to,
        string? source,
        int? depth,
        int? limit,
        string? order,
        string? cursor,
        int maxRows,
        int? excludeFlags,
        IReadOnlyList<TickColumn> columns)
    {
        await using var sink = await output.OpenStreamingAsync();
        var writer = sink.Writer;
        var headerWritten = false;
        var jsonArrayStarted = false;
        if (settings.Format == "json")
        {
            await writer.WriteAsync("[");
            jsonArrayStarted = true;
        }

        var total = 0;
        var pageNumber = 0;
        while (true)
        {
            pageNumber++;
            var page = await client.GetTicksAsync(
                target.InstrumentId,
                target.Exchange,
                target.Symbol,
                tradingDay,
                from,
                to,
                source,
                depth,
                limit,
                cursor,
                order,
                excludeFlags,
                _cancellationToken);
            if (pageNumber == 1 && settings.Format == "csv" && !headerWritten)
            {
                await CliOutput.WriteCsvLineAsync(
                    writer,
                    columns.Select(column => column.Name).ToArray());
                headerWritten = true;
            }

            foreach (var tick in page.Ticks)
            {
                if (total >= maxRows)
                {
                    throw new CliUsageException(
                        $"结果超过 --max-rows {maxRows} 上限，请提高 --max-rows 或缩小查询范围。");
                }

                if (settings.Format == "csv")
                {
                    await CliOutput.WriteCsvLineAsync(
                        writer,
                        columns.Select(column => column.Value(tick)).ToArray());
                }
                else if (settings.Format == "jsonl")
                {
                    await writer.WriteLineAsync(
                        CliOutput.SerializeCompact(
                            tick,
                            MarketDataJsonContext.Default.MarketTickSnapshot));
                }
                else
                {
                    if (total > 0)
                    {
                        await writer.WriteAsync(",");
                    }

                    await writer.WriteAsync(
                        CliOutput.SerializeCompact(
                            tick,
                            MarketDataJsonContext.Default.MarketTickSnapshot));
                }

                total++;
            }

            await _stderr.WriteLineAsync(
                $"第 {pageNumber} 页: {page.Ticks.Count} 条，累计 {total} 条");
            if (!page.HasMore || string.IsNullOrWhiteSpace(page.NextCursor))
            {
                break;
            }

            cursor = page.NextCursor;
        }

        if (jsonArrayStarted)
        {
            await writer.WriteAsync("]");
            await writer.WriteLineAsync();
        }

        if (total == 0 && !settings.AllowEmpty)
        {
            await _stderr.WriteLineAsync("未找到数据。");
            await NoteFileAsync(settings);
            return ExitNoData;
        }

        await NoteFileAsync(settings);
        return ExitOk;
    }

    private async Task<int> RunBarsAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureListOutputFormat(settings);
        var target = ResolveInstrumentTarget(parsed);
        ValidateDayOrRange(parsed, out var tradingDay, out var from, out var to);
        var resolution = CliFormat.ExpandResolution(
            parsed.GetOption("resolution") ?? "Minute");
        var limit = ParseIntOption(parsed, "limit");
        if (limit is <= 0)
        {
            throw new CliUsageException("--limit 必须为正数。");
        }

        var excludeFlags = ParseExcludeQualityFlags(parsed);
        var bars = await client.GetBarsAsync(
            target.InstrumentId,
            target.Exchange,
            target.Symbol,
            tradingDay,
            from,
            to,
            resolution,
            parsed.GetOption("source"),
            limit,
            excludeFlags,
            _cancellationToken);
        var output = CreateOutput(settings);
        var headers = new[]
        {
            "instrumentId", "resolution", "tradingDay", "start", "end", "open",
            "high", "low", "close", "volume", "quoteVolume", "tradeCount",
            "openInterest", "settlementPrice", "isComplete", "hasGap", "quality"
        };
        var rows = bars.Bars
            .Select(bar => new[]
            {
                bar.InstrumentId.ToString(CultureInfo.InvariantCulture),
                bar.Resolution,
                bar.TradingDay,
                CliFormat.TimeIso(bar.Start),
                CliFormat.TimeIso(bar.End),
                CliFormat.Decimal(bar.Open),
                CliFormat.Decimal(bar.High),
                CliFormat.Decimal(bar.Low),
                CliFormat.Decimal(bar.Close),
                CliFormat.Decimal(bar.Volume),
                CliFormat.Decimal(bar.QuoteVolume),
                bar.TradeCount.ToString(CultureInfo.InvariantCulture),
                CliFormat.Decimal(bar.OpenInterest),
                CliFormat.Decimal(bar.SettlementPrice),
                CliFormat.Bool(bar.IsComplete),
                CliFormat.Bool(bar.HasGap),
                bar.Quality
            })
            .ToList();
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                bars,
                MarketDataJsonContext.Default.MarketBarList);
        }
        else if (settings.Format == "jsonl")
        {
            await output.WriteJsonLinesAsync(
                bars.Bars,
                MarketDataJsonContext.Default.MarketBar);
        }
        else if (settings.Format == "csv")
        {
            await output.WriteCsvAsync(headers, rows);
        }
        else
        {
            var tableColumns = new[] { "tradingDay", "start", "open", "high", "low", "close", "volume", "tradeCount", "quality" };
            var tableIndexes = new[] { 2, 3, 5, 6, 7, 8, 9, 11, 16 };
            var tableRows = rows
                .Select(row => tableIndexes.Select(index => row[index]).ToArray())
                .ToList();
            await output.WriteTableAsync(tableColumns, tableRows);
        }

        await NoteFileAsync(settings);
        return bars.Bars.Count > 0 || settings.AllowEmpty
            ? ExitOk
            : await EmptyResultAsync();
    }

    private async Task<int> RunSmokeAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        EnsureOutputFormat(settings, "table", "json");
        var totalWatch = Stopwatch.StartNew();
        var checks = new List<SmokeCheckResult>();
        var requestedDate = ParseDateOption(parsed, "date");
        var requestedSource = parsed.GetOption("source") ?? "auto";
        if (requestedSource is not ("auto" or "history" or "live" or "jinshuyuan"))
        {
            throw new CliUsageException("--source 仅支持 auto、history、live、jinshuyuan。");
        }

        checks.Add(await RunSmokeCheckAsync(
            "health",
            async () =>
            {
                await client.GetRawAsync("/health", _cancellationToken);
                return "HTTP 200";
            }));

        checks.Add(await RunSmokeCheckAsync(
            "openapi",
            async () =>
            {
                var raw = await client.GetRawAsync("/openapi/v1.json", _cancellationToken);
                using var document = JsonDocument.Parse(raw);
                var paths = document.RootElement.GetProperty("paths");
                foreach (var expected in new[] { "/api/v1/ticks", "/api/v1/bars", "/api/v1/coverage" })
                {
                    if (!paths.TryGetProperty(expected, out _))
                    {
                        throw new InvalidOperationException($"OpenAPI 缺少路径 {expected}");
                    }
                }

                return $"paths={paths.EnumerateObject().Count()}";
            }));

        MarketCapabilities? capabilities = null;
        checks.Add(await RunSmokeCheckAsync(
            "capabilities",
            async () =>
            {
                capabilities = await client.GetCapabilitiesAsync(_cancellationToken);
                if (capabilities.Sources.Count == 0)
                {
                    throw new InvalidOperationException("没有可用数据源");
                }

                return $"sources={capabilities.Sources.Count}";
            }));

        if (capabilities is null || capabilities.Sources.Count == 0)
        {
            return await FinishSmokeAsync(settings, checks, totalWatch);
        }

        var tradingDay = requestedDate ?? ResolveSmokeTradingDay(capabilities, requestedSource);
        var dayText = tradingDay.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        checks.Add(await RunSmokeCheckAsync(
            "coverage",
            async () =>
            {
                var coverage = await client.GetCoverageAsync(
                    tradingDay,
                    tradingDay,
                    requestedSource,
                    cancellationToken: _cancellationToken);
                if (coverage.Days.Count == 0)
                {
                    throw new InvalidOperationException($"交易日 {dayText} 无覆盖数据");
                }

                return $"days={coverage.Days.Count} ticks={coverage.Days.Sum(day => day.TickCount)}";
            }));

        MarketInstrument? instrument = null;
        checks.Add(await RunSmokeCheckAsync(
            "instruments",
            async () =>
            {
                var instruments = await client.GetInstrumentsAsync(
                    tradingDay,
                    requestedSource,
                    cancellationToken: _cancellationToken);
                if (instruments.Count == 0)
                {
                    throw new InvalidOperationException($"交易日 {dayText} 无合约数据");
                }

                instrument = instruments[0];
                return $"instruments={instruments.Count} first={instrument.Exchange}:{instrument.Symbol}";
            }));

        if (instrument is null)
        {
            return await FinishSmokeAsync(settings, checks, totalWatch);
        }

        MarketTickPage? firstPage = null;
        checks.Add(await RunSmokeCheckAsync(
            "ticks",
            async () =>
            {
                firstPage = await client.GetTicksAsync(
                    instrumentId: instrument.InstrumentId,
                    tradingDay: tradingDay,
                    source: requestedSource,
                    depth: 5,
                    limit: 2,
                    cancellationToken: _cancellationToken);
                if (firstPage.Ticks.Count == 0)
                {
                    throw new InvalidOperationException("未返回 Tick");
                }

                return $"ticks={firstPage.Ticks.Count} hasMore={firstPage.HasMore}";
            }));

        if (firstPage is not null &&
            firstPage.HasMore &&
            !string.IsNullOrWhiteSpace(firstPage.NextCursor))
        {
            checks.Add(await RunSmokeCheckAsync(
                "ticks-cursor",
                async () =>
                {
                    var nextPage = await client.GetTicksAsync(
                        instrumentId: instrument.InstrumentId,
                        tradingDay: tradingDay,
                        source: requestedSource,
                        depth: 5,
                        limit: 2,
                        cursor: firstPage.NextCursor,
                        cancellationToken: _cancellationToken);
                    if (nextPage.Ticks.Count == 0)
                    {
                        throw new InvalidOperationException("游标下一页无数据");
                    }

                    return $"ticks={nextPage.Ticks.Count} firstSequence={nextPage.Ticks[0].Sequence}";
                }));
        }

        checks.Add(await RunSmokeCheckAsync(
            "bars",
            async () =>
            {
                var bars = await client.GetBarsAsync(
                    instrumentId: instrument.InstrumentId,
                    tradingDay: tradingDay,
                    resolution: "Minute",
                    source: requestedSource,
                    limit: 5,
                    cancellationToken: _cancellationToken);
                if (bars.Bars.Count == 0)
                {
                    throw new InvalidOperationException("未返回 K 线");
                }

                return $"bars={bars.Bars.Count} resolution={bars.Resolution}";
            }));

        checks.Add(await RunSmokeExpectedErrorAsync(
            "error-invalid-query",
            400,
            "invalid_query",
            () => client.GetTicksAsync(
                instrumentId: instrument.InstrumentId,
                tradingDay: tradingDay,
                depth: 7,
                cancellationToken: _cancellationToken)));
        checks.Add(await RunSmokeExpectedErrorAsync(
            "error-page-size-exceeded",
            413,
            "page_size_exceeded",
            () => client.GetTicksAsync(
                instrumentId: instrument.InstrumentId,
                tradingDay: tradingDay,
                limit: 5001,
                cancellationToken: _cancellationToken)));
        checks.Add(await RunSmokeExpectedErrorAsync(
            "error-instrument-not-found",
            404,
            "instrument_not_found",
            () => client.GetTicksAsync(
                exchange: "SHFE",
                symbol: "TSMOKE_NOT_EXISTS",
                tradingDay: tradingDay,
                source: requestedSource,
                cancellationToken: _cancellationToken)));

        return await FinishSmokeAsync(settings, checks, totalWatch);
    }

    private async Task<int> FinishSmokeAsync(
        CliSettings settings,
        List<SmokeCheckResult> checks,
        Stopwatch totalWatch)
    {
        totalWatch.Stop();
        var passedCount = checks.Count(check => check.Passed);
        var failedCount = checks.Count - passedCount;
        var report = new SmokeReport(
            settings.BaseUrl,
            failedCount == 0,
            passedCount,
            failedCount,
            Math.Round(totalWatch.Elapsed.TotalMilliseconds, 1),
            checks);
        var output = CreateOutput(settings);
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(report, CliJsonContext.Default.SmokeReport);
        }
        else
        {
            var rows = checks
                .Select(check => new[]
                {
                    check.Name,
                    check.Passed ? "PASS" : "FAIL",
                    check.Detail,
                    check.ElapsedMilliseconds.ToString("0.0", CultureInfo.InvariantCulture) + "ms"
                })
                .ToList();
            await output.WriteTableAsync(
                ["检查项", "结果", "详情", "耗时"],
                rows);
        }

        await NoteFileAsync(settings);
        return report.Passed ? ExitOk : ExitServer;
    }

    private async Task<SmokeCheckResult> RunSmokeCheckAsync(
        string name,
        Func<Task<string>> action)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            var detail = await action();
            watch.Stop();
            return new SmokeCheckResult(
                name,
                true,
                detail,
                Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
        catch (ApiException exception)
        {
            watch.Stop();
            return new SmokeCheckResult(
                name,
                false,
                $"HTTP {exception.StatusCode} [{exception.Code}]: {exception.Message}",
                Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException or InvalidOperationException or JsonException)
        {
            watch.Stop();
            return new SmokeCheckResult(
                name,
                false,
                exception.Message,
                Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
    }

    private async Task<SmokeCheckResult> RunSmokeExpectedErrorAsync(
        string name,
        int expectedStatus,
        string expectedCode,
        Func<Task> action)
    {
        var watch = Stopwatch.StartNew();
        try
        {
            await action();
            watch.Stop();
            return new SmokeCheckResult(
                name,
                false,
                "期望返回错误但请求成功",
                Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
        catch (ApiException exception)
        {
            watch.Stop();
            var passed = exception.StatusCode == expectedStatus &&
                string.Equals(exception.Code, expectedCode, StringComparison.Ordinal);
            return new SmokeCheckResult(
                name,
                passed,
                $"HTTP {exception.StatusCode} [{exception.Code}]",
                Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
        catch (Exception exception) when (
            exception is HttpRequestException or OperationCanceledException)
        {
            watch.Stop();
            return new SmokeCheckResult(
                name,
                false,
                exception.Message,
                Math.Round(watch.Elapsed.TotalMilliseconds, 1));
        }
    }

    private static DateOnly ResolveSmokeTradingDay(
        MarketCapabilities capabilities,
        string requestedSource)
    {
        MarketDataSource? source;
        if (requestedSource is "live" or "jinshuyuan")
        {
            source = capabilities.Sources.FirstOrDefault(item =>
                item.Name.Equals(requestedSource, StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            source = capabilities.Sources.FirstOrDefault(item =>
                    item.Kind.Equals("history", StringComparison.OrdinalIgnoreCase))
                ?? capabilities.Sources.FirstOrDefault();
        }

        if (source is null ||
            !DateOnly.TryParseExact(
                source.To,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var day))
        {
            throw new CliUsageException("无法从 capabilities 推断可用交易日，请传入 --date。");
        }

        return day;
    }

    private async Task<int> RunApiAsync(
        MarketDataApiClient client,
        ParsedCli parsed,
        CliSettings settings)
    {
        var subcommand = parsed.Positionals[0].ToLowerInvariant();
        var output = CreateOutput(settings);
        if (subcommand == "endpoints")
        {
            if (parsed.Positionals.Count != 1)
            {
                throw new CliUsageException("用法: tscli api endpoints");
            }

            EnsureOutputFormat(settings, "table", "json");
            var raw = await client.GetRawAsync("/openapi/v1.json", _cancellationToken);
            using var document = JsonDocument.Parse(raw);
            var paths = document.RootElement
                .GetProperty("paths")
                .EnumerateObject()
                .Select(property => property.Name)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToArray();
            if (settings.Format == "json")
            {
                var json = "[" + string.Join(
                    ",",
                    paths.Select(path =>
                        "\"" + JsonEncodedText.Encode(path).ToString() + "\"")) + "]";
                await output.WriteRawAsync(json);
            }
            else
            {
                await output.WriteTableAsync(
                    ["path"],
                    paths.Select(path => new[] { path }).ToList());
            }

            await NoteFileAsync(settings);
            return ExitOk;
        }

        if (subcommand != "get")
        {
            throw new CliUsageException("用法: tscli api get <path> 或 tscli api endpoints");
        }

        if (parsed.Positionals.Count != 2)
        {
            throw new CliUsageException("用法: tscli api get <path> [--query k=v ...]");
        }

        var path = parsed.Positionals[1];
        if (path.Contains("://", StringComparison.Ordinal))
        {
            throw new CliUsageException("api get 只接受服务端路径，不接受完整 URL。");
        }

        if (!path.StartsWith('/'))
        {
            path = "/" + path;
        }

        var queryParts = parsed.GetOptions("query")
            .Select(item => item.Contains('=', StringComparison.Ordinal)
                ? item
                : throw new CliUsageException($"--query 需要 key=value 格式: {item}"))
            .ToArray();
        if (queryParts.Length > 0)
        {
            path += (path.Contains('?', StringComparison.Ordinal) ? "&" : "?") +
                string.Join('&', queryParts);
        }

        var content = await client.GetRawAsync(path, _cancellationToken);
        await output.WriteRawAsync(content);
        await NoteFileAsync(settings);
        return ExitOk;
    }

    private static void EnsureOutputFormat(
        CliSettings settings,
        params string[] allowed)
    {
        if (!allowed.Contains(settings.Format, StringComparer.Ordinal))
        {
            throw new CliUsageException(
                $"该命令仅支持输出格式: {string.Join(", ", allowed)}，当前为 {settings.Format}。");
        }
    }

    private static void EnsureListOutputFormat(CliSettings settings) =>
        EnsureOutputFormat(settings, "table", "json", "jsonl", "csv");

    private CliOutput CreateOutput(CliSettings settings) =>
        new(
            _stdout,
            _stderr,
            settings.Format,
            settings.FilePath,
            settings.Verbose);

    private async Task NoteFileAsync(CliSettings settings)
    {
        if (!string.IsNullOrWhiteSpace(settings.FilePath))
        {
            await _stderr.WriteLineAsync($"已写入: {settings.FilePath}");
        }
    }

    private async Task<int> EmptyResultAsync()
    {
        await _stderr.WriteLineAsync("未找到数据。");
        return ExitNoData;
    }

    private async Task WriteTicksPageAsync(
        CliOutput output,
        CliSettings settings,
        MarketTickPage page,
        IReadOnlyList<TickColumn> columns)
    {
        if (settings.Format == "json")
        {
            await output.WriteJsonAsync(
                page,
                MarketDataJsonContext.Default.MarketTickPage);
        }
        else if (settings.Format == "jsonl")
        {
            await output.WriteJsonLinesAsync(
                page.Ticks,
                MarketDataJsonContext.Default.MarketTickSnapshot);
        }
        else if (settings.Format == "csv")
        {
            await output.WriteCsvAsync(
                columns.Select(column => column.Name).ToArray(),
                page.Ticks
                    .Select(tick => columns.Select(column => column.Value(tick)).ToArray())
                    .ToList());
        }
        else
        {
            await output.WriteTableAsync(
                columns.Select(column => column.Name).ToArray(),
                page.Ticks
                    .Select(tick => columns.Select(column => column.Value(tick)).ToArray())
                    .ToList());
        }
    }

    private static IReadOnlyList<TickColumn> ParseTickColumns(
        ParsedCli parsed,
        string format)
    {
        var allColumns = BuildTickColumns();
        var names = parsed.GetOption("columns");
        if (string.IsNullOrWhiteSpace(names))
        {
            var defaults = format == "csv"
                ? TickDefaultCsvColumns
                : TickDefaultTableColumns;
            return defaults.Select(name => allColumns[name]).ToArray();
        }

        var selected = new List<TickColumn>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rawName in names.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (!allColumns.TryGetValue(rawName, out var column))
            {
                throw new CliUsageException(
                    $"未知列: {rawName}。可用列: {string.Join(", ", allColumns.Keys)}");
            }

            if (seen.Add(column.Name))
            {
                selected.Add(column);
            }
        }

        if (selected.Count == 0)
        {
            throw new CliUsageException("--columns 至少需要指定一列。");
        }

        return selected;
    }

    private static Dictionary<string, TickColumn> BuildTickColumns()
    {
        var columns = new Dictionary<string, TickColumn>(StringComparer.OrdinalIgnoreCase);
        void Add(string name, Func<MarketTickSnapshot, string> value) =>
            columns[name] = new TickColumn(name, value);

        Add("instrumentId", tick => tick.InstrumentId.ToString(CultureInfo.InvariantCulture));
        Add("exchange", tick => tick.Exchange);
        Add("product", tick => tick.Product);
        Add("symbol", tick => tick.Symbol);
        Add("tradingDay", tick => tick.TradingDay);
        Add("businessDate", tick => tick.BusinessDate);
        Add("exchangeTime", tick => CliFormat.TimeIso(tick.ExchangeTime));
        Add("receiveTime", tick => CliFormat.TimeIso(tick.ReceiveTime));
        Add("sequence", tick => tick.Sequence.ToString(CultureInfo.InvariantCulture));
        Add("source", tick => tick.Source);
        Add("lastPrice", tick => CliFormat.Decimal(tick.LastPrice));
        Add("volume", tick => CliFormat.Long(tick.Volume));
        Add("turnover", tick => CliFormat.Decimal(tick.Turnover));
        Add("openInterest", tick => CliFormat.Decimal(tick.OpenInterest));
        Add("open", tick => CliFormat.Decimal(tick.Open));
        Add("high", tick => CliFormat.Decimal(tick.High));
        Add("low", tick => CliFormat.Decimal(tick.Low));
        Add("prevClose", tick => CliFormat.Decimal(tick.PrevClose));
        Add("prevSettlement", tick => CliFormat.Decimal(tick.PrevSettlement));
        Add("settlement", tick => CliFormat.Decimal(tick.Settlement));
        Add("upperLimit", tick => CliFormat.Decimal(tick.UpperLimit));
        Add("lowerLimit", tick => CliFormat.Decimal(tick.LowerLimit));
        Add("averagePrice", tick => CliFormat.Decimal(tick.AveragePrice));
        Add("qualityFlags", tick => tick.QualityFlags.ToString(CultureInfo.InvariantCulture));
        Add("schemaVersion", tick => tick.SchemaVersion.ToString(CultureInfo.InvariantCulture));
        for (var level = 1; level <= 5; level++)
        {
            var index = level - 1;
            Add($"bid{level}Price", tick => DepthValue(tick.Bids, index, isSize: false));
            Add($"bid{level}Size", tick => DepthValue(tick.Bids, index, isSize: true));
            Add($"ask{level}Price", tick => DepthValue(tick.Asks, index, isSize: false));
            Add($"ask{level}Size", tick => DepthValue(tick.Asks, index, isSize: true));
        }

        return columns;
    }

    private static string DepthValue(
        IReadOnlyList<MarketDepthLevel> levels,
        int index,
        bool isSize)
    {
        if (index >= levels.Count)
        {
            return string.Empty;
        }

        return isSize
            ? levels[index].Size.ToString(CultureInfo.InvariantCulture)
            : levels[index].Price.ToString(CultureInfo.InvariantCulture);
    }

    private static InstrumentTarget ResolveInstrumentTarget(ParsedCli parsed)
    {
        var instrumentId = ParseLongOption(parsed, "instrument-id");
        var exchange = parsed.GetOption("exchange");
        var symbol = parsed.GetOption("symbol");
        if (parsed.Positionals.Count == 1)
        {
            if (instrumentId.HasValue ||
                !string.IsNullOrWhiteSpace(exchange) ||
                !string.IsNullOrWhiteSpace(symbol))
            {
                throw new CliUsageException(
                    "合约位置参数不能与 --instrument-id、--exchange 或 --symbol 同时使用。");
            }

            var contract = parsed.Positionals[0];
            var separator = contract.IndexOf(':', StringComparison.Ordinal);
            if (separator <= 0 || separator == contract.Length - 1)
            {
                separator = contract.IndexOf('/', StringComparison.Ordinal);
            }

            if (separator <= 0 || separator == contract.Length - 1)
            {
                throw new CliUsageException(
                    $"合约格式应为 EXCHANGE:SYMBOL，例如 SHFE:AG2607；当前为“{contract}”。");
            }

            exchange = contract[..separator];
            symbol = contract[(separator + 1)..];
        }

        if (!instrumentId.HasValue &&
            (string.IsNullOrWhiteSpace(exchange) || string.IsNullOrWhiteSpace(symbol)))
        {
            throw new CliUsageException(
                "请提供合约（如 SHFE:AG2607）、--instrument-id，或同时提供 --exchange 和 --symbol。");
        }

        return new InstrumentTarget(instrumentId, exchange, symbol);
    }

    private static void ValidateDayOrRange(
        ParsedCli parsed,
        out DateOnly? tradingDay,
        out DateTimeOffset? from,
        out DateTimeOffset? to)
    {
        tradingDay = ParseDateOption(parsed, "date");
        from = ParseTimeOption(parsed, "from");
        to = ParseTimeOption(parsed, "to");
        if (tradingDay.HasValue && (from.HasValue || to.HasValue))
        {
            throw new CliUsageException("--date 与 --from/--to 不能同时使用。");
        }

        if (!tradingDay.HasValue && (!from.HasValue || !to.HasValue))
        {
            throw new CliUsageException("请提供 --date，或同时提供 --from 和 --to。");
        }
    }

    private static int? ParseExcludeQualityFlags(ParsedCli parsed)
    {
        var value = ParseIntOption(parsed, "exclude-flags");
        if (value is < 0 or > 0x7FFFF)
        {
            throw new CliUsageException(
                "--exclude-flags 必须是 0..524287 之间的整数位掩码。");
        }

        return value;
    }

    private static DateOnly? ParseDateOption(ParsedCli parsed, string name)
    {
        var value = parsed.GetOption(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!DateOnly.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date))
        {
            throw new CliUsageException($"--{name} 需要 yyyy-MM-dd 格式，当前为“{value}”。");
        }

        return date;
    }

    private static DateTimeOffset? ParseTimeOption(ParsedCli parsed, string name)
    {
        var value = parsed.GetOption(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var time))
        {
            throw new CliUsageException($"--{name} 需要 ISO 8601 时间，当前为“{value}”。");
        }

        return time;
    }

    private static long? ParseLongOption(ParsedCli parsed, string name)
    {
        var value = parsed.GetOption(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!long.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var result))
        {
            throw new CliUsageException($"--{name} 需要整数，当前为“{value}”。");
        }

        return result;
    }

    private static int? ParseIntOption(ParsedCli parsed, string name)
    {
        var value = parsed.GetOption(name);
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!int.TryParse(
            value,
            NumberStyles.Integer,
            CultureInfo.InvariantCulture,
            out var result))
        {
            throw new CliUsageException($"--{name} 需要整数，当前为“{value}”。");
        }

        return result;
    }

    private async Task WriteApiErrorAsync(ApiException exception)
    {
        var code = string.IsNullOrWhiteSpace(exception.Code)
            ? "http_error"
            : exception.Code;
        await _stderr.WriteLineAsync(
            $"错误 [{code}]: {exception.Message} (HTTP {exception.StatusCode})");
    }

    private static int MapApiExitCode(ApiException exception) =>
        exception.StatusCode switch
        {
            400 or 413 => ExitUsage,
            401 or 403 => ExitAuth,
            404 or 409 => ExitNoData,
            _ => ExitServer
        };

    private string GetMainHelp() =>
        $"""
        tscli {Version} - TradingStudio 行情 API 命令行客户端

        用法:
          tscli <command> [options]

        命令:
          doctor                      检查 API 连通性、数据和配置
          capabilities                查看数据源、覆盖范围和查询限制
          calendar                    查看交易日历与夜盘关闭日
          latest                      查看进程内最新实时快照
          instruments                 查看历史合约列表
          coverage                    查看目录级或单合约每日覆盖
          ticks                       查询历史 Tick（支持五档、游标分页、导出）
          bars                        查询从 Tick 聚合的分钟/日内 K 线
          smoke                       执行只读 API 冒烟测试
          api get <path>              调用任意 GET API 路径
          api endpoints               列出 OpenAPI 暴露的路径
          help [command]              查看帮助

        全局选项:
          --url <url>                 API 地址（默认 {DefaultUrl}）
          --api-key <key>             API Key（优先使用环境变量 MARKETDATA_API_KEY）
          -o, --output <format>       table | json | jsonl | csv（默认 table）
          -f, --file <path>           输出到文件（按扩展名推断格式）
          --timeout <seconds>         请求超时，默认 30
          --verbose                   stderr 输出详细请求信息
          --no-color                  禁用颜色
          --allow-empty               空结果返回退出码 0
          -h, --help                  显示帮助
          --version                   显示版本

        环境变量:
          MARKETDATA_API_URL          API 地址（默认 {DefaultUrl}）
          MARKETDATA_API_KEY          API Key

        示例:
          tscli doctor
          tscli capabilities -o json
          tscli calendar --from 2026-12-01 --to 2027-01-31
          tscli latest --instrument-ids 42,43 --depth 5
          tscli instruments --date 2026-06-30 --exchange SHFE --product AG
          tscli ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --limit 20
          tscli ticks SHFE:AG2607 --date 2026-06-30 --depth 5 --all -f ag2607.csv
          tscli bars SHFE:AG2607 --date 2026-06-30 -r 5m
          tscli coverage --from 2026-06-01 --to 2026-06-30 --exchange SHFE --symbol AG2607
          tscli smoke
          tscli api endpoints
        """;

    private static string GetHelp(string? command) =>
        command?.ToLowerInvariant() switch
        {
            "ticks" =>
                """
                用法: tscli ticks [SHFE:SYMBOL] [options]

                合约（三选一）:
                  SHFE:AG2607                         位置参数
                  --instrument-id <long>
                  --exchange <ex> --symbol <symbol>

                日期（二选一）:
                  --date <yyyy-MM-dd>                 也接受 --trading-day
                  --from <ISO8601> --to <ISO8601>     半开区间

                选项:
                  --source auto|history|live|jinshuyuan
                  --depth 0|1|5                       默认 1；5 档单次最多 1 个交易日
                  --limit <1..5000>                   单页大小
                  --cursor <token>                    手动游标翻页
                  --order asc|desc
                  --all                               自动翻页（配合 -o csv/jsonl/json 或 -f）
                  --max-rows <n>                      --all 总行数上限，默认 200000
                  --columns a,b,c                     选择输出列（如 exchangeTime,lastPrice,volume）
                  -o table|json|jsonl|csv
                  -f <file>
                  --allow-empty                       空结果不返回退出码 4
                """,
            "bars" =>
                """
                用法: tscli bars [SHFE:SYMBOL] [options]

                选项:
                  --date <yyyy-MM-dd> 或 --from/--to
                  -r, --resolution Minute|ThreeMinutes|FiveMinutes|FifteenMinutes|ThirtyMinutes|Hour
                                    也接受 1m/3m/5m/15m/30m/1h，默认 Minute
                  --source auto|history|live|jinshuyuan
                  --limit <n>                       最多返回 K 线数量
                  -o table|json|jsonl|csv
                  -f <file>
                  --allow-empty
                """,
            "coverage" =>
                """
                用法: tscli coverage [options]

                选项:
                  --from <yyyy-MM-dd> --to <yyyy-MM-dd>
                  --source auto|history|live|jinshuyuan
                  --instrument-id <long> 或 --exchange <ex> --symbol <symbol>
                  -o table|json|jsonl|csv
                  -f <file>
                  --allow-empty
                """,
            "latest" =>
                """
                用法: tscli latest --instrument-ids <id,id,...> [--depth 0|1|5] [-o table|json]

                读取运行中 Worker 进程内的最新实时快照；独立 API 无实时行情时返回 409 data_not_ready。
                """,
            "calendar" =>
                """
                用法: tscli calendar [--from yyyy-MM-dd --to yyyy-MM-dd] [-o table|json]

                返回交易日列表与夜盘关闭日；不传日期时返回已加载日历覆盖范围。
                """,
            "instruments" =>
                """
                用法: tscli instruments [options]

                选项:
                  --date <yyyy-MM-dd>                 也接受 --trading-day；默认最新交易日
                  --source auto|history|live|jinshuyuan
                  --exchange <ex> --product <product> --symbol <symbol>
                  -o table|json|jsonl|csv
                  -f <file>
                  --allow-empty
                """,
            "doctor" => "用法: tscli doctor [-o table|json] [--url <url>]",
            "capabilities" => "用法: tscli capabilities [-o table|json] [--url <url>]",
            "smoke" =>
                """
                用法: tscli smoke [options]

                自动选择最近可用的历史交易日和首个合约，验证:
                  health、openapi、capabilities、coverage、instruments、
                  ticks、ticks-cursor、bars 及三个错误码场景。

                选项:
                  --date <yyyy-MM-dd>                覆盖自动选择的交易日
                  --source auto|history|live|jinshuyuan
                  -o table|json
                  --json                             等价于 -o json
                """,
            "api" =>
                """
                用法:
                  tscli api endpoints [-o table|json]
                  tscli api get <path> [--query key=value ...] [-f <file>]
                """,
            _ => "运行 tscli --help 查看所有命令。"
        };

    private sealed record InstrumentTarget(
        long? InstrumentId,
        string? Exchange,
        string? Symbol);

    private sealed record TickColumn(
        string Name,
        Func<MarketTickSnapshot, string> Value);

    private sealed record CliSettings(
        string BaseUrl,
        string? ApiKey,
        int TimeoutSeconds,
        string Format,
        string? FilePath,
        bool Verbose,
        bool AllowEmpty);
}
