using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using TradingStudio.MarketData.Archive.Parquet;

namespace TradingStudio.MarketData.Lake.Cli;

internal sealed class JinshuyuanImporter
{
    private static readonly Regex ArchivePattern = new(
        @"FutAC_Tick.*KZ_CTP_Daily_(\d{6})\.rar$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex CsvDayPattern = new(
        @"_(\d{8})\.csv$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private readonly string _sourceRoot;
    private readonly string _lakeRoot;
    private readonly string _password;
    private readonly string _sevenZip;
    private readonly string _tempRoot;
    private readonly HistoricalTickParquetStore _store;
    private readonly int _maxDays;

    public JinshuyuanImporter(
        string sourceRoot,
        string lakeRoot,
        string password,
        string sevenZip,
        string tempRoot,
        int maxDays = 0)
    {
        _sourceRoot = Path.GetFullPath(sourceRoot);
        _lakeRoot = Path.GetFullPath(lakeRoot);
        _password = password;
        _sevenZip = sevenZip;
        _tempRoot = Path.GetFullPath(tempRoot);
        _store = new HistoricalTickParquetStore(_lakeRoot);
        _maxDays = maxDays;
    }

    public async Task<int> RunAsync(
        string fromMonth,
        string toMonth,
        CancellationToken cancellationToken)
    {
        var from = ParseMonth(fromMonth);
        var to = ParseMonth(toMonth);
        if (from > to)
        {
            throw new ArgumentException("起始月份不能晚于结束月份。");
        }

        var archives = Directory
            .EnumerateFiles(_sourceRoot, "*.rar", SearchOption.AllDirectories)
            .Select(path => (Path: path, Match: ArchivePattern.Match(Path.GetFileName(path))))
            .Where(item => item.Match.Success)
            .Select(item => (
                item.Path,
                Month: int.Parse(item.Match.Groups[1].Value, CultureInfo.InvariantCulture)))
            .Where(item => item.Month >= from && item.Month <= to)
            .OrderBy(item => item.Month)
            .ThenBy(item => item.Path, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (archives.Length == 0)
        {
            Console.Error.WriteLine("未找到符合月份范围的金数源归档。");
            return 1;
        }

        Directory.CreateDirectory(_tempRoot);
        var catalog = await CoverageCatalogStore.LoadAsync(
            _lakeRoot,
            cancellationToken);
        var imported = catalog.Entries
            .Where(entry => string.Equals(
                entry.Source,
                "jinshuyuan",
                StringComparison.OrdinalIgnoreCase) &&
                string.Equals(entry.DataSet, "ticks", StringComparison.OrdinalIgnoreCase))
            .Select(entry => $"{entry.Exchange}|{entry.TradingDay}")
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var failures = 0;
        var daysImported = 0;
        foreach (var archive in archives)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Console.WriteLine(
                $"[{DateTime.Now:HH:mm:ss}] archive {Path.GetFileName(archive.Path)} " +
                $"month={archive.Month}");
            var members = await ListMembersAsync(archive.Path, cancellationToken);
            var dayFolders = members
                .GroupBy(member => member.Day)
                .OrderBy(group => group.Key, StringComparer.Ordinal)
                .ToArray();
            foreach (var dayGroup in dayFolders)
            {
                if (_maxDays > 0 && daysImported >= _maxDays)
                {
                    Console.WriteLine("Reached --max-days limit.");
                    return failures == 0 ? 0 : 1;
                }

                var dayText = dayGroup.Key;
                var tradingDay = DateOnly.ParseExact(
                    dayText,
                    "yyyyMMdd",
                    CultureInfo.InvariantCulture);
                var exchanges = dayGroup
                    .Select(member => member.Exchange)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToArray();
                if (exchanges.All(exchange => imported.Contains(
                    $"{exchange}|{tradingDay:yyyy-MM-dd}")))
                {
                    Console.WriteLine(
                        $"[{DateTime.Now:HH:mm:ss}] skip {tradingDay:yyyy-MM-dd} already imported");
                    continue;
                }

                var tempDir = Path.Combine(_tempRoot, $"jinshuyuan-{dayText}");
                try
                {
                    if (Directory.Exists(tempDir))
                    {
                        Directory.Delete(tempDir, recursive: true);
                    }

                    Directory.CreateDirectory(tempDir);
                    await ExtractDayAsync(
                        archive.Path,
                        dayText,
                        tempDir,
                        cancellationToken);
                    foreach (var exchangeGroup in EnumerateExtracted(
                        tempDir,
                        exchanges))
                    {
                        var exchange = exchangeGroup.Key;
                        if (imported.Contains($"{exchange}|{tradingDay:yyyy-MM-dd}"))
                        {
                            continue;
                        }

                        var candidateFiles = new List<(
                            string Path,
                            ResolvedContract Contract,
                            string SourceSymbol)>();
                        foreach (var file in exchangeGroup.Value
                            .OrderBy(path => path, StringComparer.OrdinalIgnoreCase))
                        {
                            var fileName = Path.GetFileNameWithoutExtension(file);
                            var separator = fileName.LastIndexOf('_');
                            if (separator <= 0 ||
                                !fileName[..separator].All(character =>
                                    char.IsAsciiLetterOrDigit(character)))
                            {
                                // 跳过“主力连续/次主力连续”等非具体合约文件。
                                continue;
                            }

                            var sourceSymbol = fileName[..separator];
                            if (!char.IsAsciiLetter(sourceSymbol[0]) ||
                                !sourceSymbol.Any(char.IsAsciiDigit))
                            {
                                continue;
                            }

                            var contract = HistoricalContractResolver.Resolve(
                                exchange,
                                sourceSymbol,
                                tradingDay);
                            candidateFiles.Add((file, contract, sourceSymbol));
                        }

                        var parsedFiles =
                            new IReadOnlyList<HistoricalTickRow>[candidateFiles.Count];
                        var parallelOptions = new ParallelOptions
                        {
                            CancellationToken = cancellationToken,
                            MaxDegreeOfParallelism = Math.Min(
                                Environment.ProcessorCount,
                                8)
                        };
                        Parallel.For(
                            0,
                            candidateFiles.Count,
                            parallelOptions,
                            index =>
                            {
                                var candidate = candidateFiles[index];
                                parsedFiles[index] = JinshuyuanCsvParser.ParseFile(
                                    candidate.Path,
                                    tradingDay,
                                    candidate.Contract,
                                    candidate.SourceSymbol);
                            });
                        var rows = new List<HistoricalTickRow>(
                            parsedFiles.Sum(parsed => parsed.Count));
                        foreach (var parsed in parsedFiles)
                        {
                            rows.AddRange(parsed);
                        }

                        if (rows.Count == 0)
                        {
                            continue;
                        }

                        var entry = await _store.WriteAsync(
                            "jinshuyuan",
                            exchange,
                            tradingDay,
                            rows,
                            cancellationToken);
                        await CoverageCatalogStore.UpsertAsync(
                            _lakeRoot,
                            [entry],
                            cancellationToken);
                        imported.Add($"{entry.Exchange}|{entry.TradingDay}");
                        Console.WriteLine(
                            $"[{DateTime.Now:HH:mm:ss}] {tradingDay:yyyy-MM-dd} {exchange} " +
                            $"files={exchangeGroup.Value.Count} rows={entry.RowCount} " +
                            $"bytes={entry.ByteCount}");
                    }

                    daysImported++;
                }
                catch (Exception exception) when (
                    exception is not OperationCanceledException)
                {
                    failures++;
                    Console.Error.WriteLine(
                        $"[{DateTime.Now:HH:mm:ss}] FAILED {tradingDay:yyyy-MM-dd}: " +
                        exception.Message);
                }
                finally
                {
                    try
                    {
                        if (Directory.Exists(tempDir))
                        {
                            Directory.Delete(tempDir, recursive: true);
                        }
                    }
                    catch (IOException)
                    {
                    }
                    catch (UnauthorizedAccessException)
                    {
                    }
                }
            }
        }

        Console.WriteLine(
            $"Import finished: archives={archives.Length} days={daysImported} failures={failures}");
        return failures == 0 ? 0 : 1;
    }

    private async Task<IReadOnlyList<(string Day, string Exchange)>> ListMembersAsync(
        string archive,
        CancellationToken cancellationToken)
    {
        var output = await Run7zAsync(
            archive,
            ["l", "-slt", "-p" + _password, archive],
            cancellationToken);
        var result = new List<(string Day, string Exchange)>();
        foreach (var rawLine in output.Split('\n'))
        {
            var line = rawLine.Trim();
            if (!line.StartsWith("Path = ", StringComparison.Ordinal))
            {
                continue;
            }

            var member = line[7..].Trim();
            var match = CsvDayPattern.Match(member);
            if (!match.Success)
            {
                continue;
            }

            var normalized = member.Replace('/', '\\');
            var separator = normalized.IndexOf('\\');
            if (separator <= 0)
            {
                continue;
            }

            var exchange = MapExchange(normalized[..separator]);
            if (exchange is null)
            {
                continue;
            }

            result.Add((match.Groups[1].Value, exchange));
        }

        return result
            .Distinct()
            .OrderBy(item => item.Day, StringComparer.Ordinal)
            .ThenBy(item => item.Exchange, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task ExtractDayAsync(
        string archive,
        string dayText,
        string outputDirectory,
        CancellationToken cancellationToken)
    {
        await Run7zAsync(
            archive,
            [
                "x",
                "-y",
                "-p" + _password,
                "-o" + outputDirectory,
                archive,
                $"-i!*_{dayText}.csv",
                "-r"
            ],
            cancellationToken);
    }

    private async Task<string> Run7zAsync(
        string archive,
        IReadOnlyList<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = _sevenZip,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("无法启动 7-Zip 进程。");
        var stdoutTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderrTask = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var stdout = await stdoutTask;
        var stderr = await stderrTask;
        if (process.ExitCode is not (0 or 1))
        {
            throw new IOException(
                $"7-Zip 失败（exit={process.ExitCode}）：{stderr.Trim()}");
        }

        return stdout;
    }

    private static IEnumerable<KeyValuePair<string, List<string>>> EnumerateExtracted(
        string tempDir,
        IReadOnlyCollection<string> expectedExchanges)
    {
        var expected = expectedExchanges.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var group in Directory
            .EnumerateFiles(tempDir, "*.csv", SearchOption.AllDirectories)
            .GroupBy(path =>
            {
                var relative = Path.GetRelativePath(tempDir, path);
                var separator = relative.IndexOfAny(
                    [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar]);
                var folder = separator > 0 ? relative[..separator] : string.Empty;
                return MapExchange(folder);
            })
            .Where(group => group.Key is not null && expected.Contains(group.Key)))
        {
            yield return new KeyValuePair<string, List<string>>(
                group.Key!,
                group.ToList());
        }
    }

    private static string? MapExchange(string folder) =>
        folder.Trim().ToLowerInvariant() switch
        {
            "dc" => "DCE",
            "sc" => "SHFE",
            "zc" => "CZCE",
            "ine" => "INE",
            "gfex" => "GFEX",
            _ => null
        };

    private static int ParseMonth(string value)
    {
        var parsed = DateTime.ParseExact(
            value,
            "yyyy-MM",
            CultureInfo.InvariantCulture);
        return parsed.Year * 100 + parsed.Month;
    }
}
