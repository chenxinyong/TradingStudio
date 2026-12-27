namespace TradingStudio.Client.Cli;

internal sealed class ParsedCli
{
    public ParsedCli(
        string? command,
        IReadOnlyList<string> positionals,
        IReadOnlyDictionary<string, List<string>> options,
        IReadOnlySet<string> usedCanonicalOptions)
    {
        Command = command;
        Positionals = positionals;
        Options = options;
        UsedCanonicalOptions = usedCanonicalOptions;
    }

    public string? Command { get; }

    public IReadOnlyList<string> Positionals { get; }

    public IReadOnlyDictionary<string, List<string>> Options { get; }

    public IReadOnlySet<string> UsedCanonicalOptions { get; }

    public bool HasFlag(string name) => Options.ContainsKey(name);

    public string? GetOption(string name)
    {
        if (!Options.TryGetValue(name, out var values) || values.Count == 0)
        {
            return null;
        }

        return values[^1];
    }

    public IReadOnlyList<string> GetOptions(string name) =>
        Options.TryGetValue(name, out var values) ? values : [];
}

internal static class CliParser
{
    private sealed record OptionSpec(
        string Canonical,
        string[] Aliases,
        bool TakesValue,
        bool AllowMultiple = false);

    private static readonly OptionSpec[] Specs =
    [
        new("help", ["--help", "-h"], false),
        new("version", ["--version"], false),
        new("url", ["--url", "--base-url"], true),
        new("api-key", ["--api-key"], true),
        new("output", ["--output", "-o"], true),
        new("file", ["--file", "-f"], true),
        new("timeout", ["--timeout"], true),
        new("verbose", ["--verbose"], false),
        new("no-color", ["--no-color"], false),
        new("json", ["--json"], false),
        new("allow-empty", ["--allow-empty"], false),
        new("date", ["--date", "--trading-day"], true),
        new("from", ["--from"], true),
        new("to", ["--to"], true),
        new("source", ["--source"], true),
        new("exchange", ["--exchange"], true),
        new("symbol", ["--symbol"], true),
        new("product", ["--product"], true),
        new("instrument-id", ["--instrument-id"], true),
        new("instrument-ids", ["--instrument-ids"], true),
        new("exclude-flags", ["--exclude-flags"], true),
        new("depth", ["--depth"], true),
        new("limit", ["--limit"], true),
        new("cursor", ["--cursor"], true),
        new("order", ["--order"], true),
        new("all", ["--all"], false),
        new("max-rows", ["--max-rows"], true),
        new("columns", ["--columns"], true),
        new("resolution", ["--resolution", "-r"], true),
        new("query", ["--query"], true, AllowMultiple: true)
    ];

    private static readonly Dictionary<string, OptionSpec> AliasMap = BuildAliasMap();

    private static Dictionary<string, OptionSpec> BuildAliasMap()
    {
        var map = new Dictionary<string, OptionSpec>(StringComparer.Ordinal);
        foreach (var spec in Specs)
        {
            foreach (var alias in spec.Aliases)
            {
                map[alias] = spec;
            }
        }

        return map;
    }

    public static ParsedCli Parse(string[] args)
    {
        var positionals = new List<string>();
        var options = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        var used = new HashSet<string>(StringComparer.Ordinal);
        var index = 0;
        while (index < args.Length)
        {
            var token = args[index];
            index++;
            if (token == "--")
            {
                while (index < args.Length)
                {
                    positionals.Add(args[index]);
                    index++;
                }

                break;
            }

            if (token.StartsWith('-') && token.Length > 1)
            {
                var name = token;
                string? inlineValue = null;
                var equalsIndex = token.IndexOf('=');
                if (equalsIndex > 0)
                {
                    name = token[..equalsIndex];
                    inlineValue = token[(equalsIndex + 1)..];
                }

                if (!AliasMap.TryGetValue(name, out var spec))
                {
                    throw new CliUsageException($"未知选项: {name}");
                }

                string value;
                if (spec.TakesValue)
                {
                    if (inlineValue is not null)
                    {
                        value = inlineValue;
                    }
                    else
                    {
                        if (index >= args.Length)
                        {
                            throw new CliUsageException($"选项 {name} 需要一个值。");
                        }

                        value = args[index];
                        index++;
                    }
                }
                else
                {
                    if (inlineValue is not null)
                    {
                        throw new CliUsageException($"选项 {name} 不需要值。");
                    }

                    value = "true";
                }

                if (!options.TryGetValue(spec.Canonical, out var values))
                {
                    values = [];
                    options[spec.Canonical] = values;
                }

                if (!spec.AllowMultiple && values.Count > 0)
                {
                    values.Clear();
                }

                values.Add(value);
                used.Add(spec.Canonical);
                continue;
            }

            positionals.Add(token);
        }

        string? command = positionals.Count > 0 ? positionals[0] : null;
        var commandPositionals = positionals.Count > 1
            ? positionals.Skip(1).ToArray()
            : [];
        return new ParsedCli(command, commandPositionals, options, used);
    }
}
