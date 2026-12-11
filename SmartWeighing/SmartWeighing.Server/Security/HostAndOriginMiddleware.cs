using System.Text.Json;

namespace SmartWeighing.Server.Security;

/// <summary>
/// Enforces Host allowlist, optional Origin allowlist (allowing native WPF HttpClient
/// requests without an Origin header while blocking disallowed browser origins),
/// JSON content-type on mutations, 2 MB body cap, and consistent domain error responses.
/// </summary>
public sealed class HostAndOriginMiddleware
{
    public const int MaxRequestBodyBytes = 2 * 1024 * 1024;

    private readonly RequestDelegate _next;
    private readonly HashSet<string> _allowedHosts;
    private readonly HashSet<string> _allowedOrigins;

    public HostAndOriginMiddleware(RequestDelegate next, ServerOptions options)
    {
        _next = next ?? throw new ArgumentNullException(nameof(next));
        ArgumentNullException.ThrowIfNull(options);
        _allowedHosts = options.BuildAllowedHostSet();
        _allowedOrigins = options.BuildAllowedOriginSet();
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var host = context.Request.Headers.Host.ToString().Trim();
        if (string.IsNullOrEmpty(host) || !_allowedHosts.Contains(host))
        {
            await WriteErrorAsync(context, 403, "FORBIDDEN_HOST:Request host is not permitted.");
            return;
        }

        var hasOrigin = context.Request.Headers.TryGetValue("Origin", out var originValues) &&
                        !string.IsNullOrEmpty(originValues.ToString());
        var normalizedOrigin = hasOrigin ? ServerOptions.NormalizeOrigin(originValues.ToString()) : null;

        if (hasOrigin)
        {
            if (normalizedOrigin is null || !_allowedOrigins.Contains(normalizedOrigin))
            {
                await WriteErrorAsync(context, 403, "FORBIDDEN_ORIGIN:Origin is not allowed to access the server API.");
                return;
            }

            context.Response.Headers["Access-Control-Allow-Origin"] = normalizedOrigin;
            context.Response.Headers["Vary"] = "Origin";
            context.Response.Headers["Access-Control-Allow-Methods"] = "GET, POST, PUT, DELETE, OPTIONS";
            context.Response.Headers["Access-Control-Allow-Headers"] = "Content-Type, Authorization";
        }

        if (HttpMethods.IsOptions(context.Request.Method))
        {
            if (normalizedOrigin is null)
            {
                await WriteErrorAsync(context, 403, "FORBIDDEN_ORIGIN:Origin header is required for preflight requests.");
                return;
            }

            context.Response.Headers["Access-Control-Max-Age"] = "600";
            context.Response.StatusCode = 204;
            return;
        }

        if ((HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method)) &&
            !IsJsonContentType(context.Request.ContentType))
        {
            await WriteErrorAsync(context, 415, "UNSUPPORTED_MEDIA_TYPE:Content-Type must be application/json.");
            return;
        }

        if (context.Request.ContentLength is > MaxRequestBodyBytes)
        {
            await WriteErrorAsync(context, 413, "PAYLOAD_TOO_LARGE:Request body exceeds size limit.");
            return;
        }

        try
        {
            await _next(context);
        }
        catch (PayloadTooLargeException)
        {
            if (!context.Response.HasStarted)
                await WriteErrorAsync(context, 413, "PAYLOAD_TOO_LARGE:Request body exceeds size limit.");
        }
        catch (OverflowException)
        {
            if (!context.Response.HasStarted)
                await WriteErrorAsync(context, 400, "INVALID_NUMERIC_RANGE:Quantity or unit cost exceeds allowed numeric range.");
        }
        catch (InvalidOperationException ex)
        {
            if (!context.Response.HasStarted)
                await WriteErrorAsync(context, ServerRequestHelpers.MapDomainErrorStatus(ex.Message), ex.Message);
        }
        catch (JsonException ex)
        {
            if (!context.Response.HasStarted)
                await WriteErrorAsync(context, 400, $"INVALID_JSON:{ex.Message}");
        }
        catch (Exception)
        {
            if (!context.Response.HasStarted)
                await WriteErrorAsync(context, 500, "INTERNAL_ERROR:Unexpected server API failure.");
        }
    }

    private static bool IsJsonContentType(string? contentType)
    {
        if (string.IsNullOrWhiteSpace(contentType)) return false;
        var mediaType = contentType.Split(';', 2)[0].Trim();
        return string.Equals(mediaType, "application/json", StringComparison.OrdinalIgnoreCase);
    }

    private static Task WriteErrorAsync(HttpContext context, int statusCode, string error)
    {
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        return context.Response.WriteAsync(
            JsonSerializer.Serialize(new { ok = false, error }, ServerRequestHelpers.CamelJsonOptions));
    }
}

internal sealed class PayloadTooLargeException : Exception;
