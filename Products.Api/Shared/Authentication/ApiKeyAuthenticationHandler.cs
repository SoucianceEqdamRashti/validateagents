using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Products.Api.Authentication;

internal sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<ApiKeyOptions> options, ILoggerFactory logger, UrlEncoder encoder)
    : AuthenticationHandler<ApiKeyOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!Request.Headers.TryGetValue(ApiKeyAuthentication.HeaderName, out var values) ||
            values is not [var key] || !ApiKeyAuthentication.IsLowerHex(key))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        Span<byte> keyBytes = stackalloc byte[ApiKeyAuthentication.HexLength];
        Encoding.ASCII.GetBytes(key, keyBytes);
        Span<byte> keyHash = stackalloc byte[SHA256.HashSizeInBytes];
        SHA256.HashData(keyBytes, keyHash);
        CryptographicOperations.ZeroMemory(keyBytes);

        var matched = false;
        foreach (var configuredHash in Options.KeyHashes)
        {
            matched |= CryptographicOperations.FixedTimeEquals(keyHash, configuredHash);
        }

        if (!matched)
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var principal = new ClaimsPrincipal(new ClaimsIdentity(Scheme.Name));
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(principal, Scheme.Name)));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties)
    {
        Response.StatusCode = StatusCodes.Status401Unauthorized;
        Response.Headers.WWWAuthenticate = Scheme.Name;
        // An explicit empty body keeps StatusCodePages from adding Problem Details.
        Response.ContentLength = 0;
        return Task.CompletedTask;
    }
}
