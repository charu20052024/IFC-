using System.Text.Json;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class TerminalEndpoints
{
    internal static void MapTerminalEndpoints(this WebApplication app)
    {
        app.MapGet("/api/terminals", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "terminal.list");
            return ServerRequestHelpers.JsonOk(200, new
            {
                terminals = ctx.Terminals.ListTerminals().Select(ToSafeTerminalDto).ToList(),
            });
        });

        app.MapPost("/api/terminals", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "terminal.enroll");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var code = AuthBridgeMapper.GetString(root, "code");
            var name = root.TryGetProperty("name", out var nEl) && nEl.ValueKind == JsonValueKind.String
                ? nEl.GetString()
                : null;

            var enrolled = ctx.Terminals.EnrollTerminal(code, name, actor.UserId, actor.Username);
            return ServerRequestHelpers.JsonOk(201, new
            {
                terminal = ToSafeTerminalDto(enrolled.Terminal),
                secret = enrolled.Secret,
            });
        });

        app.MapPost("/api/terminals/{id}/active", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "terminal.setActive");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var isActive = root.TryGetProperty("isActive", out var actEl) && actEl.ValueKind == JsonValueKind.True;

            var updated = ctx.Terminals.SetTerminalActive(Uri.UnescapeDataString(id), isActive, actor.UserId, actor.Username);
            if (!isActive)
                ctx.Sessions.InvalidateTerminalSessions(updated.Id, "terminal_revoked");

            return ServerRequestHelpers.JsonOk(200, new { terminal = ToSafeTerminalDto(updated) });
        });

        app.MapPost("/api/terminals/{id}/rotate-secret", (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "terminal.rotateSecret");

            var rotated = ctx.Terminals.RotateTerminalSecret(Uri.UnescapeDataString(id), actor.UserId, actor.Username);
            ctx.Sessions.InvalidateTerminalSessions(rotated.Terminal.Id, "terminal_secret_rotated");

            return ServerRequestHelpers.JsonOk(200, new
            {
                terminal = ToSafeTerminalDto(rotated.Terminal),
                secret = rotated.Secret,
            });
        });
    }

    private static object ToSafeTerminalDto(TerminalRecord t) => new
    {
        id = t.Id,
        code = t.Code,
        name = t.Name,
        isActive = t.IsActive,
        hasSecret = t.HasSecret,
        failedAttempts = t.FailedAttempts,
        lockedUntilUtc = t.LockedUntilUtc,
        lastSeenAtUtc = t.LastSeenAtUtc,
        createdAt = t.CreatedAt,
        updatedAt = t.UpdatedAt,
    };
}
