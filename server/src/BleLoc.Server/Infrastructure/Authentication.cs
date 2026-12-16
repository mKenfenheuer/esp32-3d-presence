// SPDX-License-Identifier: Apache-2.0
using System.Net;
using System.Security.Claims;
using System.Text.Encodings.Web;
using BleLoc.Server.Services;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace BleLoc.Server.Infrastructure;

public static class AuthSchemes
{
    public const string Smart = "Smart";
    public const string ApiKey = "ApiKey";
    public const string Ingress = "Ingress";
    public const string Cookie = "Identity.Application";
}

/// <summary>Bearer API key (header or access_token query) for /api/v1.</summary>
public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    ApiKeyService keys) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var plain = ExtractKey(Request);
        if (plain is null) return AuthenticateResult.NoResult();
        var key = await keys.ValidateAsync(plain, Context.RequestAborted);
        if (key is null) return AuthenticateResult.Fail("Invalid API key");
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, key.Name), new Claim("api_key_id", key.Id.ToString())], AuthSchemes.ApiKey);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AuthSchemes.ApiKey));
    }

    public static string? ExtractKey(HttpRequest request)
    {
        var header = request.Headers.Authorization.ToString();
        if (header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return header["Bearer ".Length..].Trim();
        var query = request.Query["access_token"].ToString();
        return string.IsNullOrEmpty(query) ? null : query;
    }
}

/// <summary>
/// Home Assistant ingress: the Supervisor proxy has already authenticated the user. Requests
/// from the proxy address that carry X-Ingress-Path are trusted.
/// </summary>
public sealed class IngressAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IOptions<BleLocOptions> settings) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!IsIngressRequest(Context, settings.Value)) return Task.FromResult(AuthenticateResult.NoResult());
        var name = Request.Headers["X-Remote-User-Display-Name"].ToString();
        var identity = new ClaimsIdentity([new Claim(ClaimTypes.Name, string.IsNullOrEmpty(name) ? "Home Assistant" : name)], AuthSchemes.Ingress);
        return Task.FromResult(AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), AuthSchemes.Ingress)));
    }

    public static bool IsIngressRequest(HttpContext context, BleLocOptions options)
    {
        if (!context.Request.Headers.ContainsKey("X-Ingress-Path")) return false;
        var remote = context.Connection.RemoteIpAddress;
        if (remote is null || !IPAddress.TryParse(options.IngressProxy, out var proxy)) return false;
        if (remote.IsIPv4MappedToIPv6) remote = remote.MapToIPv4();
        return remote.Equals(proxy);
    }
}

/// <summary>Sets PathBase from X-Ingress-Path so links and SignalR work behind the ingress proxy.</summary>
public sealed class IngressPathBaseMiddleware(RequestDelegate next, IOptions<BleLocOptions> options)
{
    public Task InvokeAsync(HttpContext context)
    {
        if (IngressAuthenticationHandler.IsIngressRequest(context, options.Value))
        {
            var path = context.Request.Headers["X-Ingress-Path"].ToString().TrimEnd('/');
            if (path.StartsWith('/')) context.Request.PathBase = new PathString(path);
        }
        return next(context);
    }
}
