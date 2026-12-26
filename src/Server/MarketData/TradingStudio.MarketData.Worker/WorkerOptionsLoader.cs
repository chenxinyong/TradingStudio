using System.Text.Json;
using TradingStudio.MarketData.Adapters.Ctp;

namespace TradingStudio.MarketData.Worker;

public static class WorkerOptionsLoader
{
    public static CtpSettings CreateCtpSettings(
        WorkerOptions options,
        bool loadLocalConfiguration = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        var local = loadLocalConfiguration
            ? ReadLocalConfiguration()
            : [];
        var broker = First(
            options.BrokerId,
            Environment.GetEnvironmentVariable("SIMNOW_BROKER_ID"),
            local.GetValueOrDefault("broker"));
        var user = First(
            options.UserId,
            Environment.GetEnvironmentVariable("SIMNOW_USER_ID"),
            local.GetValueOrDefault("user"));
        var password = First(
            options.Password,
            Environment.GetEnvironmentVariable("SIMNOW_PASSWORD"),
            local.GetValueOrDefault("password"));
        var mdFronts = ResolveMdFronts(options, loadLocalConfiguration);
        var tdFront = First(
            options.TdFront,
            Environment.GetEnvironmentVariable("SIMNOW_TD_FRONT"),
            local.GetValueOrDefault("tdFront"));
        var settings = new CtpSettings
        {
            BrokerId = Required("BrokerId", broker),
            UserId = Required("UserId", user),
            Password = Required("Password", password),
            MarketDataFrontAddress = Required(
                "MdFront",
                mdFronts.FirstOrDefault()),
            TradingFrontAddress = Required("TdFront", tdFront),
            AppId = First(
                options.AppId,
                Environment.GetEnvironmentVariable("SIMNOW_APP_ID"),
                local.GetValueOrDefault("appId")),
            AuthCode = First(
                options.AuthCode,
                Environment.GetEnvironmentVariable("SIMNOW_AUTH_CODE"),
                local.GetValueOrDefault("authCode"))
        };
        settings.Validate();
        return settings;
    }

    public static IReadOnlyList<string> ResolveMdFronts(
        WorkerOptions options,
        bool loadLocalConfiguration = true)
    {
        ArgumentNullException.ThrowIfNull(options);
        var local = loadLocalConfiguration
            ? ReadLocalConfiguration()
            : [];
        var fronts = options.MdFronts
            .Select(front => front.Trim())
            .Where(front => front.Length > 0)
            .ToList();
        // 显式传入的 MdFront 优先于环境变量和本地配置，避免本机多前置配置
        // 覆盖调用方明确指定的单个前置。
        if (fronts.Count == 0 && !string.IsNullOrWhiteSpace(options.MdFront))
        {
            fronts.Add(options.MdFront.Trim());
        }

        if (fronts.Count == 0)
        {
            fronts.AddRange(ParseFrontList(
                Environment.GetEnvironmentVariable("SIMNOW_MD_FRONTS")));
        }

        if (fronts.Count == 0)
        {
            fronts.AddRange(ParseFrontList(
                local.GetValueOrDefault("mdFronts")));
        }

        if (fronts.Count == 0)
        {
            var single = First(
                Environment.GetEnvironmentVariable("SIMNOW_MD_FRONT"),
                local.GetValueOrDefault("mdFront"));
            if (!string.IsNullOrWhiteSpace(single))
            {
                fronts.Add(single.Trim());
            }
        }

        return fronts
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IEnumerable<string> ParseFrontList(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return [];
        }

        var trimmed = value.Trim();
        if (trimmed.StartsWith('['))
        {
            try
            {
                var parsed = JsonSerializer.Deserialize<string[]>(trimmed);
                if (parsed is not null)
                {
                    return parsed;
                }
            }
            catch (JsonException)
            {
                // 回退到分隔符解析，兼容简单字符串配置。
            }
        }

        return trimmed.Split(
            [';', ','],
            StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
    }

    public static string[] NormalizeInstruments(WorkerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        return options.Instruments
            .Select(instrument => instrument.Trim())
            .Where(instrument => instrument.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public static IReadOnlyList<string> GetInstrumentQueryCandidates(
        string instrument)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(instrument);
        var trimmed = instrument.Trim();
        var normalized = trimmed.ToUpperInvariant();
        var productLength = normalized.TakeWhile(char.IsLetter).Count();
        var suffix = normalized[productLength..];

        // CTP 的 InstrumentID 区分大小写：SHFE 常见 rb2701/au2702，
        // DCE/CZCE 常见大写。两种形式都尝试，不能只查大写。
        var candidates = new List<string>
        {
            trimmed,
            normalized,
            normalized.ToLowerInvariant()
        };
        if (suffix.Length == 4 &&
            suffix.All(char.IsDigit))
        {
            AddCaseVariants(
                normalized[..productLength] + suffix[1..]);
        }
        else if (suffix.Length == 3 &&
                 suffix.All(char.IsDigit))
        {
            AddCaseVariants(
                normalized[..productLength] + "2" + suffix);
        }

        return candidates.Distinct(StringComparer.Ordinal).ToArray();

        void AddCaseVariants(string value)
        {
            candidates.Add(value);
            candidates.Add(value.ToLowerInvariant());
        }
    }

    public static string? ResolveContractCachePath(WorkerOptions options)
    {
        var local = ReadLocalConfiguration();
        return First(
            options.ContractCachePath,
            Environment.GetEnvironmentVariable("SIMNOW_CONTRACTS_PATH"),
            local.GetValueOrDefault("contracts"));
    }

    public static string ResolvePath(string contentRoot, string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(contentRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.IsPathRooted(path)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(contentRoot, path));
    }

    public static IReadOnlyList<CtpInstrument> LoadCachedContracts(
        string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        var root = document.RootElement;
        var contracts = root.TryGetProperty("contracts", out var property)
            ? property
            : root;
        var result = new List<CtpInstrument>();
        foreach (var contract in contracts.EnumerateArray())
        {
            var instrumentId = ReadString(contract, "InstrumentID");
            var exchange = ReadString(contract, "ExchangeID");
            if (string.IsNullOrWhiteSpace(instrumentId) ||
                string.IsNullOrWhiteSpace(exchange))
            {
                continue;
            }

            result.Add(new CtpInstrument(
                instrumentId,
                exchange,
                ReadBoolean(contract, "IsTrading"),
                "Futures",
                ReadDecimal(contract, "PriceTick", 1m),
                ReadInt(contract, "VolumeMultiple", 1),
                ReadDate(contract, "ExpireDate")));
        }

        return result;
    }

    private static string ReadString(
        JsonElement element,
        string propertyName) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? string.Empty
            : string.Empty;

    private static bool ReadBoolean(JsonElement element, string propertyName) =>
        element.TryGetProperty(propertyName, out var value) &&
        (value.ValueKind == JsonValueKind.True ||
         (value.ValueKind == JsonValueKind.Number && value.GetInt32() != 0));

    private static decimal ReadDecimal(
        JsonElement element,
        string propertyName,
        decimal fallback) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number
            ? value.GetDecimal()
            : fallback;

    private static int ReadInt(
        JsonElement element,
        string propertyName,
        int fallback) =>
        element.TryGetProperty(propertyName, out var value) &&
        value.ValueKind == JsonValueKind.Number
            ? value.GetInt32()
            : fallback;

    private static DateOnly? ReadDate(
        JsonElement element,
        string propertyName) =>
        DateOnly.TryParseExact(
            ReadString(element, propertyName),
            "yyyyMMdd",
            out var date)
            ? date
            : null;

    private static Dictionary<string, string> ReadLocalConfiguration()
    {
        var path = Path.Combine(
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData),
            "FtdcNet.CTP",
            "collector.json");
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = File.OpenRead(path);
        using var document = JsonDocument.Parse(stream);
        return document.RootElement.EnumerateObject().ToDictionary(
            property => property.Name,
            property => property.Value.ValueKind == JsonValueKind.String
                ? property.Value.GetString() ?? string.Empty
                : property.Value.ToString(),
            StringComparer.OrdinalIgnoreCase);
    }

    private static string Required(string name, string? value) =>
        !string.IsNullOrWhiteSpace(value)
            ? value
            : throw new InvalidOperationException(
                $"缺少必需的 CTP 配置：{name}。");

    private static string? First(params string?[] values) =>
        values.FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));
}
