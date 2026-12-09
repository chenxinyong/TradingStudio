namespace TradingStudio.MarketData.Abstractions;

public readonly record struct MarketDataEnvelope
{
    public MarketDataEnvelope(MarketEventHeader header, TradeEvent trade)
        : this(header, trade, null, null, null)
    {
        if (header.Kind != MarketEventKind.Trade)
        {
            throw new ArgumentException("The header kind must identify a trade event.", nameof(header));
        }
    }

    public MarketDataEnvelope(MarketEventHeader header, QuoteEvent quote)
        : this(header, null, quote, null, null)
    {
        if (header.Kind != MarketEventKind.Quote)
        {
            throw new ArgumentException("The header kind must identify a quote event.", nameof(header));
        }
    }

    public MarketDataEnvelope(MarketEventHeader header, DepthEvent depth)
        : this(header, null, null, depth, null)
    {
        if (header.Kind != MarketEventKind.Depth)
        {
            throw new ArgumentException("The header kind must identify a depth event.", nameof(header));
        }
    }

    public MarketDataEnvelope(MarketEventHeader header, InstrumentStateEvent state)
        : this(header, null, null, null, state)
    {
        if (header.Kind != MarketEventKind.InstrumentState)
        {
            throw new ArgumentException("The header kind must identify an instrument-state event.", nameof(header));
        }
    }

    private MarketDataEnvelope(
        MarketEventHeader header,
        TradeEvent? trade,
        QuoteEvent? quote,
        DepthEvent? depth,
        InstrumentStateEvent? state)
    {
        Header = header;
        Trade = trade;
        Quote = quote;
        Depth = depth;
        State = state;
    }

    // init 访问器用于 System.Text.Json 反序列化（SignalR 客户端）；
    // 服务端仍通过带校验的构造函数创建事件，保证事件类型一致。
    public MarketEventHeader Header { get; init; }

    public TradeEvent? Trade { get; init; }

    public QuoteEvent? Quote { get; init; }

    public DepthEvent? Depth { get; init; }

    public InstrumentStateEvent? State { get; init; }
}
