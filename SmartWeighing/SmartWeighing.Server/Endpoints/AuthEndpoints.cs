using System.Text.Json;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class AuthEndpoints
{
    internal static void MapAuthEndpoints(this WebApplication app)
    {
        app.MapGet("/api/health", (InitializedDatabaseContext ctx) =>
            ServerRequestHelpers.JsonOk(200, new
            {
                ok = true,
                mode = "standalone-server",
                authRequired = true,
                needsBootstrap = ctx.Auth.NeedsOwnerBootstrap(),
            }));

        app.MapGet("/api/auth/status", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var rawToken = ServerRequestHelpers.ExtractBearerToken(req.Headers.Authorization.ToString());
            AuthenticatedActor? optionalActor = null;
            if (!string.IsNullOrEmpty(rawToken))
            {
                var verifiedTerminal = ServerRequestHelpers.VerifyTerminalIfRequired(req, ctx, opts, limiter);
                optionalActor = ctx.Sessions.ValidateToken(rawToken, verifiedTerminal?.Id)?.Actor;
            }
            return ServerRequestHelpers.JsonOk(200, new
            {
                needsBootstrap = ctx.Auth.NeedsOwnerBootstrap(),
                authenticated = optionalActor is not null,
                hasPin = optionalActor?.HasPin ?? false,
                pinLoginAvailable = ctx.Auth.HasAnyPinConfigured(),
                user = optionalActor is null ? null : AuthBridgeMapper.ToSafeActorDto(optionalActor),
                permissions = optionalActor?.Permissions ?? Array.Empty<string>(),
            });
        });

        app.MapPost("/api/auth/bootstrap-owner", async (HttpRequest req, InitializedDatabaseContext ctx) =>
        {
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var input = AuthBridgeMapper.ParseBootstrapOwnerInput(root);
            var result = ctx.Sessions.BootstrapOwnerAndCreateSession(input, clientKind: "http-api");
            return ServerRequestHelpers.JsonOk(201, new
            {
                authenticated = true,
                accessToken = result.AccessToken,
                expiresAtUtc = result.ExpiresAtUtc.ToString("O"),
                user = AuthBridgeMapper.ToSafeActorDto(result.Actor),
                permissions = result.Actor.Permissions,
                recoveryKey = result.RecoveryKey,
            });
        });

        app.MapPost("/api/auth/login", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var terminal = ServerRequestHelpers.VerifyTerminalIfRequired(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var username = AuthBridgeMapper.GetString(root, "username");
            var password = AuthBridgeMapper.GetString(root, "password");
            var result = ctx.Sessions.CreateSessionWithPassword(username, password, clientKind: "http-api", terminalId: terminal?.Id);
            if (!result.Succeeded || result.Actor is null || string.IsNullOrEmpty(result.AccessToken))
                throw new InvalidOperationException($"{result.Code}:{result.Message}");

            return ServerRequestHelpers.JsonOk(200, new
            {
                authenticated = true,
                accessToken = result.AccessToken,
                expiresAtUtc = result.ExpiresAtUtc?.ToString("O"),
                user = AuthBridgeMapper.ToSafeActorDto(result.Actor),
                permissions = result.Actor.Permissions,
            });
        });

        app.MapPost("/api/auth/verify-pin", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var terminal = ServerRequestHelpers.VerifyTerminalIfRequired(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var username = AuthBridgeMapper.GetString(root, "username");
            var pin = AuthBridgeMapper.GetString(root, "pin");
            var result = ctx.Sessions.CreateSessionWithPin(username, pin, clientKind: "http-api", terminalId: terminal?.Id);
            if (!result.Succeeded || result.Actor is null || string.IsNullOrEmpty(result.AccessToken))
                throw new InvalidOperationException($"{result.Code}:{result.Message}");

            return ServerRequestHelpers.JsonOk(200, new
            {
                authenticated = true,
                accessToken = result.AccessToken,
                expiresAtUtc = result.ExpiresAtUtc?.ToString("O"),
                user = AuthBridgeMapper.ToSafeActorDto(result.Actor),
                permissions = result.Actor.Permissions,
            });
        });

        app.MapPost("/api/auth/reset-owner-password", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            ServerRequestHelpers.VerifyTerminalIfRequired(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var username = AuthBridgeMapper.GetString(root, "username");
            var recoveryKey = AuthBridgeMapper.GetString(root, "recoveryKey");
            var newPassword = AuthBridgeMapper.GetString(root, "newPassword");
            var reset = ctx.Sessions.ResetOwnerPasswordWithRecoveryKeyAndInvalidate(username, recoveryKey, newPassword);
            if (!reset.Succeeded)
                throw new InvalidOperationException($"{reset.Code}:{reset.Message}");

            return ServerRequestHelpers.JsonOk(200, new
            {
                ok = true,
                code = reset.Code,
                message = reset.Message,
                newRecoveryKey = reset.NewRecoveryKey,
            });
        });

        app.MapPost("/api/auth/logout", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (_, bearerToken) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            var revoked = ctx.Sessions.RevokeToken(bearerToken, "http_logout");
            return ServerRequestHelpers.JsonOk(200, new { ok = true, authenticated = false, loggedOut = revoked });
        });

        app.MapGet("/api/auth/roles", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "auth.listRoles");
            return ServerRequestHelpers.JsonOk(200, new
            {
                roles = ctx.Auth.ListRoles().Select(AuthBridgeMapper.ToRoleDto).ToList(),
            });
        });

        app.MapGet("/api/auth/users", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "auth.listUsers");
            return ServerRequestHelpers.JsonOk(200, new
            {
                users = ctx.Auth.ListUsers().Select(AuthBridgeMapper.ToSafeUserDto).ToList(),
            });
        });

        app.MapPost("/api/auth/users", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var userEl = root.TryGetProperty("user", out var u) && u.ValueKind == JsonValueKind.Object ? u : root;
            var input = AuthBridgeMapper.ParseCreateUserInput(userEl);
            var created = ctx.Sessions.CreateUserAuthorized(actor, input);
            return ServerRequestHelpers.JsonOk(201, new { user = AuthBridgeMapper.ToSafeUserDto(created) });
        });

        app.MapPost("/api/auth/users/{id}/active", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var isActive = root.TryGetProperty("isActive", out var actEl) && actEl.ValueKind == JsonValueKind.True;
            var updated = ctx.Sessions.SetUserActiveAuthorized(actor, Uri.UnescapeDataString(id), isActive);
            return ServerRequestHelpers.JsonOk(200, new { user = AuthBridgeMapper.ToSafeUserDto(updated) });
        });

        app.MapPut("/api/auth/users/{id}/roles", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var roleCodes = AuthBridgeMapper.ParseRoleCodes(root);
            var updated = ctx.Sessions.SetUserRolesAuthorized(actor, Uri.UnescapeDataString(id), roleCodes);
            return ServerRequestHelpers.JsonOk(200, new { user = AuthBridgeMapper.ToSafeUserDto(updated) });
        });

        app.MapPost("/api/auth/users/{id}/reset-password", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var newPassword = AuthBridgeMapper.GetString(root, "newPassword");
            var updated = ctx.Sessions.ResetPasswordAuthorized(actor, Uri.UnescapeDataString(id), newPassword);
            return ServerRequestHelpers.JsonOk(200, new { user = AuthBridgeMapper.ToSafeUserDto(updated) });
        });

        app.MapGet("/api/auth/audit-events", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "auth.listAuditEvents");
            var limit = 100;
            if (int.TryParse(req.Query["limit"].ToString(), out var parsedLim) && parsedLim is > 0 and <= 1000)
                limit = parsedLim;
            var eventType = req.Query["eventType"].ToString();
            if (string.IsNullOrWhiteSpace(eventType)) eventType = null;

            return ServerRequestHelpers.JsonOk(200, new
            {
                events = ctx.Auth.ListAuditEvents(limit, eventType).Select(AuthBridgeMapper.ToAuditEventDto).ToList(),
            });
        });
    }
}
