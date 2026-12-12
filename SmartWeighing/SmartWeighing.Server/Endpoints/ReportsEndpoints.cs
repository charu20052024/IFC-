using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class ReportsEndpoints
{
    internal static void MapReportsEndpoints(this WebApplication app)
    {
        app.MapGet("/api/reports", (
            HttpRequest req,
            InitializedDatabaseContext ctx,
            ServerOptions opts,
            TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            var query = ReportsBridgeDispatcher.ParseQuery(
                req.Query.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.ToString(),
                    StringComparer.OrdinalIgnoreCase));
            var scope = AuthBridgeMapper.AuthorizeReports(ctx.Sessions, actor, query.Type);

            return ServerRequestHelpers.JsonOk(
                200,
                ReportsBridgeDispatcher.ToDto(ctx.Reports.GetReport(query, scope)));
        });
    }
}
