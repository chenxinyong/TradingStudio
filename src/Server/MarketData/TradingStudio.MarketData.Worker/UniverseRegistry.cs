using System.Text.Json;
using TradingStudio.MarketData.Adapters.Ctp;

namespace TradingStudio.MarketData.Worker;

public enum UniverseChangeKind
{
    Added,
    Removed,
    MetadataChanged
}

public sealed record UniverseChange(
    UniverseChangeKind Kind,
    CtpInstrument Contract,
    string Detail);

public sealed record UniverseDiff(
    IReadOnlyList<UniverseChange> Changes,
    int Added,
    int Removed,
    int MetadataChanged)
{
    public bool IsEmpty => Changes.Count == 0;
}

/// <summary>
/// 合约宇宙的持久化与差异计算。文件只保存 CTP 元数据，不保存凭据。
/// </summary>
public sealed class UniverseRegistry
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true
    };

    public IReadOnlyList<CtpInstrument> Load(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path))
        {
            return [];
        }

        using var stream = File.OpenRead(path);
        var document = JsonSerializer.Deserialize<RegistryDocument>(
            stream,
            JsonOptions);
        return document?.Contracts
            .Select(contract => contract.ToInstrument())
            .ToArray() ?? [];
    }

    public void Save(
        string path,
        IReadOnlyList<CtpInstrument> contracts)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(contracts);
        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var payload = new RegistryDocument(
            DateTimeOffset.UtcNow,
            contracts
                .OrderBy(contract => contract.ExchangeId, StringComparer.OrdinalIgnoreCase)
                .ThenBy(contract => contract.InstrumentId, StringComparer.OrdinalIgnoreCase)
                .Select(ContractEntry.From)
                .ToArray());
        var temporaryPath = path + ".tmp";
        File.WriteAllText(
            temporaryPath,
            JsonSerializer.Serialize(payload, JsonOptions));
        File.Move(temporaryPath, path, overwrite: true);
    }

    public static UniverseDiff Diff(
        IReadOnlyCollection<CtpInstrument> previous,
        IReadOnlyCollection<CtpInstrument> current)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(current);
        var oldByKey = previous.ToDictionary(Key, StringComparer.OrdinalIgnoreCase);
        var newByKey = current.ToDictionary(Key, StringComparer.OrdinalIgnoreCase);
        var changes = new List<UniverseChange>();

        foreach (var pair in newByKey)
        {
            if (!oldByKey.TryGetValue(pair.Key, out var oldContract))
            {
                changes.Add(new(
                    UniverseChangeKind.Added,
                    pair.Value,
                    "新合约"));
                continue;
            }

            var details = new List<string>();
            if (oldContract.Expiry != pair.Value.Expiry)
            {
                details.Add(
                    $"到期日 {oldContract.Expiry:yyyyMMdd} -> " +
                    $"{pair.Value.Expiry:yyyyMMdd}");
            }

            if (oldContract.PriceTick != pair.Value.PriceTick)
            {
                details.Add(
                    $"最小变动 {oldContract.PriceTick} -> " +
                    $"{pair.Value.PriceTick}");
            }

            if (oldContract.VolumeMultiple != pair.Value.VolumeMultiple)
            {
                details.Add(
                    $"合约乘数 {oldContract.VolumeMultiple} -> " +
                    $"{pair.Value.VolumeMultiple}");
            }

            if (oldContract.IsTrading != pair.Value.IsTrading)
            {
                details.Add(
                    $"交易状态 {oldContract.IsTrading} -> " +
                    $"{pair.Value.IsTrading}");
            }

            if (details.Count > 0)
            {
                changes.Add(new(
                    UniverseChangeKind.MetadataChanged,
                    pair.Value,
                    string.Join("；", details)));
            }
        }

        foreach (var pair in oldByKey)
        {
            if (!newByKey.ContainsKey(pair.Key))
            {
                changes.Add(new(
                    UniverseChangeKind.Removed,
                    pair.Value,
                    "已退出当前活跃合约集合"));
            }
        }

        return new UniverseDiff(
            changes,
            changes.Count(change => change.Kind == UniverseChangeKind.Added),
            changes.Count(change => change.Kind == UniverseChangeKind.Removed),
            changes.Count(change =>
                change.Kind == UniverseChangeKind.MetadataChanged));
    }

    private static string Key(CtpInstrument contract) =>
        $"{contract.ExchangeId}|{contract.InstrumentId}";

    private sealed record RegistryDocument(
        DateTimeOffset CapturedAt,
        ContractEntry[] Contracts);

    private sealed record ContractEntry(
        string InstrumentId,
        string ExchangeId,
        bool IsTrading,
        string ProductClass,
        decimal PriceTick,
        int VolumeMultiple,
        DateOnly? Expiry)
    {
        public static ContractEntry From(CtpInstrument contract) =>
            new(
                contract.InstrumentId,
                contract.ExchangeId,
                contract.IsTrading,
                contract.ProductClass,
                contract.PriceTick,
                contract.VolumeMultiple,
                contract.Expiry);

        public CtpInstrument ToInstrument() =>
            new(
                InstrumentId,
                ExchangeId,
                IsTrading,
                ProductClass,
                PriceTick,
                VolumeMultiple,
                Expiry);
    }
}
