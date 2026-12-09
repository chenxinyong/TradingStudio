using System.Text.Json;
using TradingStudio.MarketData.Adapters.Ctp;

namespace SimNowSmoke;

internal static class SimNowSettingsSource
{
    public static CtpSettings Load(string[] arguments)
    {
        var values = ParseArguments(arguments);
        var file = ReadLocalConfiguration(values.GetValueOrDefault("config"));

        string Required(string commandLineKey, string environmentKey, string fileKey)
        {
            var value = values.GetValueOrDefault(commandLineKey)
                ?? Environment.GetEnvironmentVariable(environmentKey)
                ?? file.GetValueOrDefault(fileKey);
            return string.IsNullOrWhiteSpace(value)
                ? throw new InvalidOperationException(
                    $"Missing {commandLineKey}. Use a command-line option, {environmentKey}, or a local config file.")
                : value;
        }

        return new CtpSettings
        {
            BrokerId = Required("broker", "SIMNOW_BROKER_ID", "broker"),
            UserId = Required("user", "SIMNOW_USER_ID", "user"),
            Password = Required("password", "SIMNOW_PASSWORD", "password"),
            MarketDataFrontAddress = Required("md-front", "SIMNOW_MD_FRONT", "mdFront"),
            TradingFrontAddress = Required("td-front", "SIMNOW_TD_FRONT", "tdFront"),
            AppId = values.GetValueOrDefault("appid")
                ?? Environment.GetEnvironmentVariable("SIMNOW_APP_ID")
                ?? file.GetValueOrDefault("appId"),
            AuthCode = values.GetValueOrDefault("authcode")
                ?? Environment.GetEnvironmentVariable("SIMNOW_AUTH_CODE")
                ?? file.GetValueOrDefault("authCode")
        };
    }

    private static Dictionary<string, string> ParseArguments(string[] arguments)
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < arguments.Length; index++)
        {
            var argument = arguments[index];
            if (!argument.StartsWith("--", StringComparison.Ordinal) ||
                index + 1 >= arguments.Length)
            {
                throw new ArgumentException($"Invalid argument: {argument}");
            }

            values[argument[2..]] = arguments[++index];
        }

        return values;
    }

    private static Dictionary<string, string> ReadLocalConfiguration(string? path)
    {
        path ??= Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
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
}
