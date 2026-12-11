using System.Globalization;
using System.Text.Json;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class InventoryEndpoints
{
    internal static void MapInventoryEndpoints(this WebApplication app)
    {
        app.MapGet("/api/inventory/opening-movements", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "inventory.listOpeningMovements");

            var productId = OptQuery(req, "productId");
            var limit = ParseLimit(req, 50, 200);
            var movements = ctx.Purchases.ListMovements(productId: productId)
                .Where(m => string.Equals(m.MovementType, "opening", StringComparison.Ordinal))
                .Reverse()
                .Take(limit)
                .Select(PurchaseBridgeMapper.ToStockMovementDto)
                .ToList();

            return ServerRequestHelpers.JsonOk(200, new { movements });
        });

        app.MapPost("/api/inventory/opening-stock", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "inventory.postOpeningStock");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("openingStock", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var input = PurchaseBridgeMapper.ParseOpeningStockInput(inputEl);
            var result = ctx.Purchases.PostOpeningStock(input, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "inventory.postOpeningStock", "stock_movement", result.Movement.Id);
            var (curr, sell, exp) = ReadProductStocks(ctx, result.Movement.ProductId, (decimal)result.Balance.QuantityMicros / PurchaseStore.QtyMicrosPerUnit);

            return ServerRequestHelpers.JsonOk(
                result.AlreadyPosted ? 200 : 201,
                PurchaseBridgeMapper.ToOpeningStockResultDto(result, curr, sell, exp));
        });

        app.MapGet("/api/inventory/balances", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "inventory.listBalances");

            var productId = OptQuery(req, "productId");
            var includeZero = string.Equals(req.Query["includeZero"].ToString(), "true", StringComparison.OrdinalIgnoreCase);
            var today = DateOnly.FromDateTime(DateTime.Now);

            var balances = ctx.Purchases.ListBalances(productId: productId)
                .Where(b => includeZero || b.QuantityMicros > 0)
                .Select(b => new
                {
                    productId = b.ProductId,
                    batchNumber = b.BatchNumber,
                    expiryDate = b.ExpiryDate,
                    quantity = (decimal)b.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
                    avgUnitCost = (decimal)b.AvgUnitCostPaise / 100m,
                    isExpired = !string.IsNullOrWhiteSpace(b.ExpiryDate) &&
                                (!DateOnly.TryParseExact(
                                     b.ExpiryDate.Trim(),
                                     "yyyy-MM-dd",
                                     CultureInfo.InvariantCulture,
                                     DateTimeStyles.None,
                                     out var exp) ||
                                 exp < today),
                    updatedAt = b.UpdatedAt,
                })
                .ToList();

            return ServerRequestHelpers.JsonOk(200, new { balances });
        });

        app.MapGet("/api/inventory/movements", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "inventory.listMovements");

            var productId = OptQuery(req, "productId");
            var limit = ParseLimit(req, 50, 200);
            var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var rawType = req.Query["type"].ToString();
            if (!string.IsNullOrWhiteSpace(rawType))
            {
                foreach (var part in rawType.Split(',', StringSplitOptions.RemoveEmptyEntries))
                {
                    var trimmed = part.Trim();
                    if (!string.IsNullOrEmpty(trimmed)) types.Add(trimmed);
                }
            }

            var movQuery = ctx.Purchases.ListMovements(productId: productId).AsEnumerable();
            if (types.Count > 0)
                movQuery = movQuery.Where(m => types.Contains(m.MovementType));

            var movements = movQuery
                .Reverse()
                .Take(limit)
                .Select(PurchaseBridgeMapper.ToStockMovementDto)
                .ToList();

            return ServerRequestHelpers.JsonOk(200, new { movements });
        });

        app.MapPost("/api/inventory/adjustments", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "inventory.postAdjustment");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("adjustment", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var input = PurchaseBridgeMapper.ParseStockAdjustmentInput(inputEl);
            var result = ctx.Purchases.PostStockAdjustment(input, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "inventory.postAdjustment", "stock_movement", result.Movement.Id);
            var (curr, sell, exp) = ReadProductStocks(ctx, result.Movement.ProductId, 0m);

            return ServerRequestHelpers.JsonOk(
                result.AlreadyPosted ? 200 : 201,
                PurchaseBridgeMapper.ToStockAdjustmentResultDto(result, curr, sell, exp));
        });
    }

    private static (decimal Current, decimal Sellable, decimal Expired) ReadProductStocks(
        InitializedDatabaseContext ctx,
        string productId,
        decimal fallbackCurrent)
    {
        var prod = ctx.Products.Get(productId);
        if (prod is not null)
        {
            var curr = ServerRequestHelpers.ReadDecimal(prod["currentStock"], fallbackCurrent);
            var sell = ServerRequestHelpers.ReadDecimal(prod["sellableStock"], curr);
            var exp = ServerRequestHelpers.ReadDecimal(prod["expiredStock"], 0m);
            return (curr, sell, exp);
        }

        var totalMicros = ctx.Purchases.ListBalances(productId).Sum(b => b.QuantityMicros);
        var computed = (decimal)totalMicros / PurchaseStore.QtyMicrosPerUnit;
        return (computed, computed, 0m);
    }

    private static string? OptQuery(HttpRequest req, string key)
    {
        var val = req.Query[key].ToString().Trim();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    private static int ParseLimit(HttpRequest req, int defaultLimit, int maxLimit) =>
        int.TryParse(req.Query["limit"].ToString(), out var parsed) && parsed > 0 && parsed <= maxLimit
            ? parsed
            : defaultLimit;
}
