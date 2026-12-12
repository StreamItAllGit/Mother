// @module: Mother.Server.Middleware.LoopbackCsrfGuardMiddleware
// @purpose: Rejects cross-site and DNS-rebinding browser requests that try to mutate Mother state (POST/PUT/PATCH/DELETE) by validating Origin and Sec-Fetch-Site headers.
// @depends-on: System, System.Net, System.Threading.Tasks, Microsoft.AspNetCore.Builder, Microsoft.AspNetCore.Http
// @exports: LoopbackCsrfGuardMiddleware

using System;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Mother.Server.Middleware;

/// <summary>
/// Any web page the user visits can fire requests at 127.0.0.1; browsers always attach Origin to
/// cross-origin mutating requests, so Origin must name a trusted local host. CLI clients send none.
/// </summary>
public static class LoopbackCsrfGuardMiddleware
{
    public const string ErrorCode = "CSRF_ORIGIN_REJECTED";

    public static IApplicationBuilder UseLoopbackCsrfGuard(this IApplicationBuilder app) =>
        app.Use(async (ctx, next) =>
        {
            if (IsMutating(ctx.Request.Method) && !IsTrustedRequest(ctx.Request.Headers, out string reason))
            {
                ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
                await ctx.Response.WriteAsJsonAsync(new { errorCode = ErrorCode, errorMessage = reason });
                return;
            }
            await next();
        });

    public static bool IsMutating(string method) =>
        HttpMethods.IsPost(method) || HttpMethods.IsPut(method) ||
        HttpMethods.IsPatch(method) || HttpMethods.IsDelete(method);

    public static bool IsTrustedRequest(IHeaderDictionary headers, out string reason)
    {
        string origin = headers.Origin.ToString();
        if (!string.IsNullOrEmpty(origin))
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out Uri? originUri) ||
                (originUri.Scheme != Uri.UriSchemeHttp && originUri.Scheme != Uri.UriSchemeHttps))
            {
                reason = $"Origin '{origin}' is not an http(s) origin.";
                return false;
            }
            if (!IsTrustedLocalHost(originUri.Host))
            {
                reason = $"Origin '{origin}' is not a trusted local host.";
                return false;
            }
            reason = string.Empty;
            return true;
        }

        string fetchSite = headers["Sec-Fetch-Site"].ToString();
        if (fetchSite.Equals("cross-site", StringComparison.OrdinalIgnoreCase))
        {
            reason = "Cross-site browser requests cannot change Mother state.";
            return false;
        }

        reason = string.Empty;
        return true;
    }

    /// <summary>Public DNS suffixes are rejected, which also defeats DNS-rebinding pages.</summary>
    public static bool IsTrustedLocalHost(string host)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            return false;
        }

        string h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (IPAddress.TryParse(h.Trim('[', ']'), out IPAddress? ip))
        {
            return Endpoints.TailscaleAndQrEndpoints.IsLoopbackOrTailscale(ip);
        }

        return h == "localhost" ||
               h.EndsWith(".localhost", StringComparison.Ordinal) ||
               h.EndsWith(".ts.net", StringComparison.Ordinal) ||
               !h.Contains('.');
    }
}
