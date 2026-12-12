using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class DashboardEndpoints
{
    internal static void MapDashboardEndpoints(this WebApplication app)
    {
        app.MapGet("/api/dashboard", (
            HttpRequest req,
            InitializedDatabaseContext ctx,
            ServerOptions opts,
            TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "dashboard.get");

            return ServerRequestHelpers.JsonOk(
                200,
                DashboardBridgeDispatcher.ToDto(ctx.Dashboard.GetSummary()));
        });
    }
}
