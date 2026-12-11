using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Server.Security;

internal static class ServerRequestHelpers
{
    internal static readonly JsonSerializerOptions CamelJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    internal static async Task<string> ReadBodyAsync(HttpRequest request)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[8192];
        var total = 0;
        while (true)
        {
            var read = await request.Body.ReadAsync(buffer).ConfigureAwait(false);
            if (read == 0) break;
            total += read;
            if (total > HostAndOriginMiddleware.MaxRequestBodyBytes)
                throw new PayloadTooLargeException();
            ms.Write(buffer, 0, read);
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    internal static async Task<JsonElement> ReadJsonObjectAsync(HttpRequest request)
    {
        var body = await ReadBodyAsync(request).ConfigureAwait(false);
        return ParseJsonObject(body);
    }

    internal static JsonElement ParseJsonObject(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
            throw new JsonException("Request body cannot be empty.");

        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("Expected a JSON object.");

        return doc.RootElement.Clone();
    }

    internal static AuthenticatedActor? TryValidateOptionalBearer(HttpRequest request, AuthSessionManager sessions)
    {
        var token = ExtractBearerToken(request.Headers.Authorization.ToString());
        return token is null ? null : sessions.ValidateToken(token)?.Actor;
    }

    internal static TerminalRecord? VerifyTerminalIfRequired(
        HttpRequest request,
        InitializedDatabaseContext ctx,
        ServerOptions options,
        TerminalAuthRateLimiter limiter)
    {
        if (!options.RequireTerminalEnrollment)
            return null;

        // Always read direct TCP peer IP; never trust X-Forwarded-For without explicit trusted-proxy setup.
        var sourceIp = request.HttpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        if (limiter.IsRateLimited(sourceIp))
        {
            ctx.Auth.AppendAuditEvent(new AuditEventInput(
                EventType: "terminal.rate_limited",
                Outcome: "denied",
                TargetType: "terminal",
                TargetId: request.Headers["X-Terminal-Id"].ToString().Trim(),
                DetailsJson: $"{{\"sourceIp\":\"{sourceIp}\"}}"));
            throw new InvalidOperationException("TOO_MANY_REQUESTS:Too many failed terminal authentication attempts from this source.");
        }

        var terminalIdHeader = request.Headers["X-Terminal-Id"].ToString().Trim();
        var terminalSecretHeader = request.Headers["X-Terminal-Secret"].ToString().Trim();
        var verify = ctx.Terminals.VerifyTerminalCredentials(terminalIdHeader, terminalSecretHeader);
        if (!verify.Succeeded || verify.Terminal is null)
        {
            limiter.RecordFailure(sourceIp);
            throw new InvalidOperationException($"{verify.Code}:{verify.Message}");
        }

        limiter.Reset(sourceIp);
        return verify.Terminal;
    }

    internal static (AuthenticatedActor Actor, string BearerToken) RequireAuthenticatedActor(
        HttpRequest request,
        InitializedDatabaseContext ctx,
        ServerOptions options,
        TerminalAuthRateLimiter limiter)
    {
        var verifiedTerminal = VerifyTerminalIfRequired(request, ctx, options, limiter);
        return RequireAuthenticatedActor(request, ctx.Sessions, verifiedTerminal?.Id);
    }

    internal static (AuthenticatedActor Actor, string BearerToken) RequireAuthenticatedActor(
        HttpRequest request,
        AuthSessionManager sessions,
        string? expectedTerminalId = null)
    {
        var token = ExtractBearerToken(request.Headers.Authorization.ToString());
        var target = request.Path.Value ?? "/";
        var action = $"{request.Method} {target}";

        if (string.IsNullOrEmpty(token))
        {
            sessions.RecordUnauthorizedAttempt(
                "http_api",
                action,
                target,
                "Missing or malformed Authorization Bearer token.");
            throw new InvalidOperationException("AUTH_REQUIRED:Authorization Bearer token is required.");
        }

        var snapshot = sessions.ValidateToken(token, expectedTerminalId);
        if (snapshot is null)
        {
            sessions.RecordUnauthorizedAttempt(
                "http_api",
                action,
                target,
                "Bearer token is invalid, expired, revoked, or bound to another terminal.");
            throw new InvalidOperationException("INVALID_TOKEN:Bearer token is invalid, expired, or revoked.");
        }

        return (snapshot.Actor, token);
    }

    internal static string? ExtractBearerToken(string? authorizationHeader)
    {
        if (string.IsNullOrWhiteSpace(authorizationHeader))
            return null;

        var trimmed = authorizationHeader.Trim();
        if (!trimmed.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
            return null;

        var token = trimmed[7..].Trim();
        return string.IsNullOrEmpty(token) || token.Contains(' ') ? null : token;
    }

    internal static IResult JsonOk(int statusCode, object payload) =>
        Results.Json(payload, CamelJsonOptions, statusCode: statusCode);

    internal static int MapDomainErrorStatus(string message)
    {
        if (message.StartsWith("AUTH_REQUIRED:", StringComparison.Ordinal) ||
            message.StartsWith("INVALID_TOKEN:", StringComparison.Ordinal) ||
            message.StartsWith("INVALID_CREDENTIALS:", StringComparison.Ordinal) ||
            message.StartsWith("INVALID_RECOVERY_KEY:", StringComparison.Ordinal) ||
            message.StartsWith("INVALID_TERMINAL_CREDENTIALS:", StringComparison.Ordinal))
        {
            return 401;
        }
        if (message.StartsWith("FORBIDDEN_PERMISSION:", StringComparison.Ordinal) ||
            message.StartsWith("OWNER_ROLE_REQUIRED:", StringComparison.Ordinal) ||
            message.StartsWith("USER_INACTIVE:", StringComparison.Ordinal) ||
            message.StartsWith("LAST_OWNER_PROTECTED:", StringComparison.Ordinal) ||
            message.StartsWith("TERMINAL_REVOKED:", StringComparison.Ordinal) ||
            message.StartsWith("TERMINAL_NOT_ENROLLED:", StringComparison.Ordinal))
        {
            return 403;
        }
        if (message.StartsWith("ACCOUNT_LOCKED:", StringComparison.Ordinal) ||
            message.StartsWith("TERMINAL_LOCKED:", StringComparison.Ordinal))
        {
            return 423;
        }
        if (message.StartsWith("TOO_MANY_REQUESTS:", StringComparison.Ordinal))
        {
            return 429;
        }
        if (message == "RECEIPT_NOT_FOUND" ||
            message == "SALE_NOT_FOUND" ||
            message == "HELD_BILL_NOT_FOUND" ||
            message == "SHIFT_NOT_FOUND" ||
            message.StartsWith("USER_NOT_FOUND:", StringComparison.Ordinal) ||
            message.StartsWith("TERMINAL_NOT_FOUND:", StringComparison.Ordinal))
        {
            return 404;
        }
        if (message.StartsWith("BOOTSTRAP_ALREADY_COMPLETED:", StringComparison.Ordinal) ||
            message.StartsWith("DUPLICATE_USERNAME:", StringComparison.Ordinal) ||
            message.StartsWith("DUPLICATE_TERMINAL:", StringComparison.Ordinal) ||
            message.StartsWith("DUPLICATE_SKU", StringComparison.Ordinal) ||
            message.StartsWith("DUPLICATE_PLU", StringComparison.Ordinal) ||
            message.StartsWith("DUPLICATE_BARCODE", StringComparison.Ordinal) ||
            message.StartsWith("DUPLICATE_CODE", StringComparison.Ordinal) ||
            message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal) ||
            message.StartsWith("CONFLICT_REQUEST_ID:", StringComparison.Ordinal) ||
            message.StartsWith("CONFLICT_VERSION:", StringComparison.Ordinal) ||
            message.StartsWith("HELD_BILL_NOT_ACTIVE:", StringComparison.Ordinal) ||
            message.StartsWith("SHIFT_ALREADY_OPEN:", StringComparison.Ordinal) ||
            message.StartsWith("SHIFT_ALREADY_CLOSED:", StringComparison.Ordinal) ||
            message.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal) ||
            message.StartsWith("PRODUCT_INACTIVE:", StringComparison.Ordinal) ||
            message.StartsWith("OVER_RETURN:", StringComparison.Ordinal) ||
            message == "DUPLICATE_SUPPLIER_CODE")
        {
            return 409;
        }
        return 400;
    }

    internal static decimal ReadDecimal(JsonNode? node, decimal fallback = 0m)
    {
        if (node is JsonValue v)
        {
            if (v.TryGetValue<decimal>(out var d)) return d;
            if (v.TryGetValue<double>(out var dbl)) return Convert.ToDecimal(dbl);
            if (v.TryGetValue<long>(out var l)) return l;
        }
        return fallback;
    }

    internal static decimal? ReadNullableDecimal(JsonNode? node)
    {
        if (node is null) return null;
        return node is JsonValue v &&
               (v.TryGetValue<decimal>(out _) || v.TryGetValue<double>(out _) || v.TryGetValue<long>(out _))
            ? ReadDecimal(node)
            : null;
    }

    internal static bool ReadBool(JsonNode? node, bool fallback = false)
    {
        if (node is JsonValue v && v.TryGetValue<bool>(out var b)) return b;
        return fallback;
    }
}
