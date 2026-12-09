using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace TradingStudio.MarketData.Api.Security;

public sealed class ApiKeyAuthenticationHandler : AuthenticationHandler<AuthenticationSchemeOptions>
{
    private readonly ApiKeyOptions _options;

    public ApiKeyAuthenticationHandler(
        IOptionsMonitor<AuthenticationSchemeOptions> options,
        ILoggerFactory logger,
        UrlEncoder encoder,
        IOptions<ApiKeyOptions> apiKeyOptions)
        : base(options, logger, encoder)
    {
        _options = apiKeyOptions.Value;
    }

    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!_options.Enabled)
        {
            return Task.FromResult(AuthenticateResult.Success(
                CreateTicket("anonymous", ApiKeyPolicies.AllScopes)));
        }

        var supplied = ReadApiKey();
        if (string.IsNullOrWhiteSpace(supplied))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var actualHash = SHA256.HashData(
            Encoding.UTF8.GetBytes(supplied));
        foreach (var entry in _options.Keys)
        {
            if (!Matches(actualHash, entry.Hash))
            {
                continue;
            }

            return Task.FromResult(AuthenticateResult.Success(
                CreateTicket(entry.Name, entry.Scopes)));
        }

        return Task.FromResult(AuthenticateResult.Fail("无效的 API Key。"));
    }

    protected override async Task HandleChallengeAsync(
        AuthenticationProperties properties)
    {
        Response.Headers.WWWAuthenticate = "ApiKey";
        await base.HandleChallengeAsync(properties);
    }

    private AuthenticationTicket CreateTicket(
        string name,
        IEnumerable<string> scopes)
    {
        var claims = new List<Claim>
        {
            new(ClaimTypes.NameIdentifier, name),
            new(ClaimTypes.Name, name)
        };
        foreach (var scope in scopes.Distinct(StringComparer.Ordinal))
        {
            claims.Add(new Claim("scope", scope));
        }

        var identity = new ClaimsIdentity(
            claims,
            ApiKeyAuthenticationDefaults.Scheme);
        return new AuthenticationTicket(
            new ClaimsPrincipal(identity),
            ApiKeyAuthenticationDefaults.Scheme);
    }

    private string? ReadApiKey()
    {
        if (Request.Headers.TryGetValue(
            _options.HeaderName,
            out var headerValue) &&
            !string.IsNullOrWhiteSpace(headerValue))
        {
            return headerValue.ToString();
        }

        var authorization = Request.Headers.Authorization.ToString();
        const string apiKeyPrefix = "ApiKey ";
        if (authorization.StartsWith(
            apiKeyPrefix,
            StringComparison.OrdinalIgnoreCase))
        {
            return authorization[apiKeyPrefix.Length..].Trim();
        }

        // SignalR .NET 客户端默认用 Authorization: Bearer 发送 access token；
        // 这里只把该值当 API Key 处理，不引入 JWT 语义。
        const string bearerPrefix = "Bearer ";
        if (authorization.StartsWith(
            bearerPrefix,
            StringComparison.OrdinalIgnoreCase))
        {
            return authorization[bearerPrefix.Length..].Trim();
        }

        // SignalR 的浏览器 WebSocket 无法设置自定义 Header，标准做法是把
        // access token 放在查询字符串中；仅对 Hub 路径接受该位置。
        if (Request.Path.StartsWithSegments("/hub/marketdata") &&
            Request.Query.TryGetValue("access_token", out var token) &&
            !string.IsNullOrWhiteSpace(token))
        {
            return token.ToString();
        }

        return null;
    }

    private static bool Matches(byte[] actual, string configured)
    {
        if (string.IsNullOrWhiteSpace(configured))
        {
            return false;
        }

        var value = configured.StartsWith(
            "sha256:",
            StringComparison.OrdinalIgnoreCase)
            ? configured["sha256:".Length..]
            : configured;
        byte[] expected;
        try
        {
            expected = Convert.FromHexString(value);
        }
        catch (FormatException)
        {
            return false;
        }

        return expected.Length == actual.Length &&
            CryptographicOperations.FixedTimeEquals(actual, expected);
    }
}
