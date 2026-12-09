using CTP;
using System.Globalization;

namespace TradingStudio.MarketData.Adapters.Ctp;

public sealed class FtdcTdSession : IDisposable
{
    private readonly CtpSettings _settings;
    private readonly FtdcTdAdapter _adapter;
    private readonly TaskCompletionSource<CtpLoginResult> _login =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private TaskCompletionSource<IReadOnlyList<CtpInstrument>>? _instrumentQuery;
    private List<CtpInstrument>? _instruments;
    private int _instrumentQueryRequestId;
    private ThostFtdcRspUserLoginField? _loginResponse;
    private int _requestId;
    private int _connectStarted;
    private int _disposed;

    public FtdcTdSession(CtpSettings settings, string flowPath)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _settings.Validate();

        _adapter = new FtdcTdAdapter(flowPath);
        _adapter.SubscribePrivateTopic(EnumTeResumeType.THOST_TERT_QUICK);
        _adapter.SubscribePublicTopic(EnumTeResumeType.THOST_TERT_QUICK);
        _adapter.OnFrontEvent += OnFrontEvent;
        _adapter.OnRspEvent += OnResponse;
    }

    public async ValueTask<CtpLoginResult> ConnectAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(
            Volatile.Read(ref _disposed) != 0,
            this);
        if (Interlocked.Exchange(ref _connectStarted, 1) != 0)
        {
            throw new InvalidOperationException("TD 会话已经启动。");
        }

        _adapter.RegisterFront(_settings.TradingFrontAddress);
        _adapter.Init();
        return await _login.Task.WaitAsync(cancellationToken);
    }

    public async ValueTask<IReadOnlyList<CtpInstrument>> QueryFuturesAsync(
        CancellationToken cancellationToken,
        string? instrumentId = null,
        string? exchangeId = null)
    {
        if (!_login.Task.IsCompletedSuccessfully)
        {
            throw new InvalidOperationException("TD 会话尚未登录，无法查询。");
        }

        var query = new TaskCompletionSource<IReadOnlyList<CtpInstrument>>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        if (Interlocked.CompareExchange(ref _instrumentQuery, query, null) is not null)
        {
            throw new InvalidOperationException("已有合约查询正在进行。");
        }

        _instruments = [];
        var requestId = NextRequestId();
        Volatile.Write(ref _instrumentQueryRequestId, requestId);
        var result = _adapter.ReqQryInstrument(
            new ThostFtdcQryInstrumentField
            {
                InstrumentID = instrumentId ?? string.Empty,
                ExchangeID = exchangeId ?? string.Empty
            },
            requestId);
        if (result != 0)
        {
            Interlocked.Exchange(ref _instrumentQuery, null);
            Interlocked.Exchange(ref _instrumentQueryRequestId, 0);
            throw new InvalidOperationException($"合约查询请求返回错误码 {result}。");
        }

        try
        {
            return await query.Task.WaitAsync(cancellationToken);
        }
        catch
        {
            Interlocked.Exchange(ref _instrumentQuery, null);
            Interlocked.Exchange(ref _instrumentQueryRequestId, 0);
            throw;
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _adapter.OnFrontEvent -= OnFrontEvent;
        _adapter.OnRspEvent -= OnResponse;
        _adapter.Dispose();
    }

    private void OnFrontEvent(object? sender, OnFrontEventArgs arguments)
    {
        try
        {
            HandleFrontEvent(arguments);
        }
        catch (Exception exception)
        {
            FailPendingOperations(exception);
        }
    }

    private void HandleFrontEvent(OnFrontEventArgs arguments)
    {
        if (arguments.EventType == EnumOnFrontType.OnFrontConnected)
        {
            var result = !string.IsNullOrWhiteSpace(_settings.AppId)
                ? _adapter.ReqAuthenticate(new ThostFtdcReqAuthenticateField
                {
                    BrokerID = _settings.BrokerId,
                    UserID = _settings.UserId,
                    AppID = _settings.AppId,
                    AuthCode = _settings.AuthCode
                }, NextRequestId())
                : RequestLogin();
            if (result != 0)
            {
                _login.TrySetException(new InvalidOperationException(
                    $"TD 认证/登录请求返回错误码 {result}。"));
            }

            return;
        }

        if (arguments.EventType == EnumOnFrontType.OnFrontDisconnected)
        {
            FailPendingOperations(new IOException(
                $"CTP 交易前置已断开：原因={arguments.Reason}。" +
                $"前置={_settings.TradingFrontAddress}（" +
                $"{CtpFrontEnvironment.Describe(_settings.TradingFrontAddress)}）。"));
        }
    }

    private void OnResponse(object? sender, OnRspEventArgs arguments)
    {
        try
        {
            HandleResponse(arguments);
        }
        catch (Exception exception)
        {
            FailPendingOperations(exception);
        }
    }

    private void HandleResponse(OnRspEventArgs arguments)
    {
        switch (arguments.EventType)
        {
            case EnumOnRspType.OnRspAuthenticate:
                if (!CompleteFailureIfNeeded(
                    arguments.RspInfo,
                    "TD 认证",
                    _login))
                {
                    var result = RequestLogin();
                    if (result != 0)
                    {
                        _login.TrySetException(new InvalidOperationException(
                            $"TD 登录请求返回错误码 {result}。"));
                    }
                }
                break;

            case EnumOnRspType.OnRspUserLogin:
                if (!CompleteFailureIfNeeded(arguments.RspInfo, "TD 登录", _login))
                {
                    _loginResponse = arguments.Param == IntPtr.Zero
                        ? null
                        : Conv.P2S<ThostFtdcRspUserLoginField>(arguments.Param);
                    var result = _adapter.ReqSettlementInfoConfirm(
                        new ThostFtdcSettlementInfoConfirmField
                        {
                            BrokerID = _settings.BrokerId,
                            InvestorID = _settings.UserId
                        },
                        NextRequestId());
                    if (result != 0)
                    {
                        _login.TrySetException(new InvalidOperationException(
                            $"TD 结算确认请求返回错误码 {result}。"));
                    }
                }
                break;

            case EnumOnRspType.OnRspSettlementInfoConfirm:
                if (!CompleteFailureIfNeeded(
                    arguments.RspInfo,
                    "TD 结算确认",
                    _login))
                {
                    _login.TrySetResult(new CtpLoginResult(
                        _loginResponse?.TradingDay ?? _adapter.GetTradingDay(),
                        _loginResponse?.FrontID ?? 0,
                        _loginResponse?.SessionID ?? 0,
                        _loginResponse?.MaxOrderRef,
                        true));
                }
                break;

            case EnumOnRspType.OnRspQryInstrument:
                CompleteInstrumentResponse(arguments);
                break;
        }
    }

    private int RequestLogin() =>
        _adapter.ReqUserLogin(new ThostFtdcReqUserLoginField
        {
            BrokerID = _settings.BrokerId,
            UserID = _settings.UserId,
            Password = _settings.Password
        }, NextRequestId());

    private void CompleteInstrumentResponse(OnRspEventArgs arguments)
    {
        var query = Volatile.Read(ref _instrumentQuery);
        if (query is null ||
            arguments.RequestID != Volatile.Read(ref _instrumentQueryRequestId))
        {
            return;
        }

        if (!arguments.RspInfo.IsSuccess())
        {
            query.TrySetException(new InvalidOperationException(
                $"合约查询失败：{arguments.RspInfo.GetMessage()}"));
            Interlocked.Exchange(ref _instrumentQuery, null);
            Interlocked.Exchange(ref _instrumentQueryRequestId, 0);
            return;
        }

        if (arguments.Param != IntPtr.Zero)
        {
            var instrument = Conv.P2S<ThostFtdcInstrumentField>(arguments.Param);
            if (instrument.ProductClass == EnumProductClassType.Futures)
            {
                _instruments?.Add(new CtpInstrument(
                    instrument.InstrumentID,
                    instrument.ExchangeID,
                    instrument.IsTrading != 0,
                    instrument.ProductClass.ToString(),
                    Convert.ToDecimal(instrument.PriceTick, CultureInfo.InvariantCulture),
                    instrument.VolumeMultiple,
                    ParseDate(instrument.ExpireDate)));
            }
        }

        if (arguments.IsLast)
        {
            query.TrySetResult(_instruments?.ToArray() ?? []);
            _instruments = null;
            Interlocked.Exchange(ref _instrumentQuery, null);
            Interlocked.Exchange(ref _instrumentQueryRequestId, 0);
        }
    }

    private static bool CompleteFailureIfNeeded(
        ThostFtdcRspInfoField? response,
        string operation,
        TaskCompletionSource<CtpLoginResult> completion)
    {
        if (response.IsSuccess())
        {
            return false;
        }

        completion.TrySetException(new InvalidOperationException(
            $"{operation}失败：{response.GetMessage()}"));
        return true;
    }

    private static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(
            value,
            "yyyyMMdd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out var date)
            ? date
            : null;

    private int NextRequestId() => Interlocked.Increment(ref _requestId);

    private void FailPendingOperations(Exception exception)
    {
        _login.TrySetException(exception);
        Volatile.Read(ref _instrumentQuery)?.TrySetException(exception);
    }
}
