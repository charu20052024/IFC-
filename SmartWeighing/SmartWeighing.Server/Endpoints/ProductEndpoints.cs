using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class ProductEndpoints
{
    internal static void MapProductEndpoints(this WebApplication app)
    {
        app.MapGet("/api/products", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "product.list");

            var statusFilter = req.Query["status"].ToString();
            var all = ctx.Products.List();
            var filtered = new List<JsonObject>(all.Count);
            foreach (var obj in all)
            {
                var isActive = ServerRequestHelpers.ReadBool(obj["isActive"], fallback: true);
                if (string.Equals(statusFilter, "active", StringComparison.OrdinalIgnoreCase) && !isActive)
                    continue;
                if (string.Equals(statusFilter, "inactive", StringComparison.OrdinalIgnoreCase) && isActive)
                    continue;
                filtered.Add(obj);
            }

            return ServerRequestHelpers.JsonOk(200, new { products = filtered });
        });

        app.MapGet("/api/products/next-codes", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "product.nextCodes");
            var category = req.Query["category"].ToString();
            var (sku, plu) = ctx.Products.PeekNextCodes(string.IsNullOrWhiteSpace(category) ? null : category);
            return ServerRequestHelpers.JsonOk(200, new { sku, plu });
        });

        app.MapPost("/api/products/check-conflicts", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "product.checkConflicts");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);

            var sku = root.TryGetProperty("sku", out var skuEl) && skuEl.ValueKind == JsonValueKind.String
                ? skuEl.GetString()
                : null;
            var plu = root.TryGetProperty("plu", out var pluEl) && pluEl.ValueKind == JsonValueKind.String
                ? pluEl.GetString()
                : null;
            var excludeId = root.TryGetProperty("excludeId", out var exEl) && exEl.ValueKind == JsonValueKind.String
                ? exEl.GetString()
                : null;

            var barcodes = new List<string>();
            if (root.TryGetProperty("barcodeValues", out var arr) && arr.ValueKind == JsonValueKind.Array)
            {
                foreach (var b in arr.EnumerateArray())
                {
                    if (b.ValueKind == JsonValueKind.String && !string.IsNullOrEmpty(b.GetString()))
                        barcodes.Add(b.GetString()!);
                }
            }

            var conflicts = ctx.Products.CheckConflicts(sku, plu, barcodes, excludeId);
            return ServerRequestHelpers.JsonOk(200, new
            {
                sku = conflicts.Sku,
                plu = conflicts.Plu,
                barcodes = conflicts.Barcodes,
            });
        });

        app.MapPost("/api/products", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "product.save");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var productEl = root.TryGetProperty("product", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var product = JsonNode.Parse(productEl.GetRawText()) as JsonObject
                ?? throw new InvalidOperationException("Missing product payload");
            product.Remove("id");

            var saved = ctx.Products.Save(product);
            var pid = saved["id"]?.GetValue<string>() ?? string.Empty;
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "product.saved", "product", pid);
            return ServerRequestHelpers.JsonOk(201, new { product = saved });
        });

        app.MapPut("/api/products/{id}", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "product.save");
            var productId = Uri.UnescapeDataString(id).Trim();
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var productEl = root.TryGetProperty("product", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            long? expectedVersion = ParseOptionalExpectedVersion(root) ?? ParseOptionalExpectedVersion(productEl);

            var product = JsonNode.Parse(productEl.GetRawText()) as JsonObject
                ?? throw new InvalidOperationException("Missing product payload");

            var bodyId = product["id"]?.GetValue<string>()?.Trim();
            if (!string.IsNullOrEmpty(bodyId) && !string.Equals(bodyId, productId, StringComparison.Ordinal))
                throw new InvalidOperationException("INVALID_ID:Product ID in body does not match URL.");

            product["id"] = productId;
            var saved = ctx.Products.Save(
                product,
                expectedVersion: expectedVersion,
                requireVersionOnUpdate: opts.RequireVersionOnUpdates || opts.RequireTerminalEnrollment);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "product.saved", "product", productId);
            return ServerRequestHelpers.JsonOk(200, new { product = saved });
        });

        app.MapDelete("/api/products/{id}", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "product.delete");
            var productId = Uri.UnescapeDataString(id).Trim();
            var expectedVersion = ParseQueryExpectedVersion(req);
            if (!expectedVersion.HasValue)
            {
                var body = await ServerRequestHelpers.ReadBodyAsync(req);
                if (!string.IsNullOrWhiteSpace(body))
                    expectedVersion = ParseOptionalExpectedVersion(ServerRequestHelpers.ParseJsonObject(body));
            }

            var deleted = ctx.Products.Delete(
                productId,
                expectedVersion: expectedVersion,
                requireVersion: opts.RequireVersionOnUpdates || opts.RequireTerminalEnrollment);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "product.deleted", "product", productId);
            return ServerRequestHelpers.JsonOk(200, new { deleted });
        });
    }

    private static long? ParseQueryExpectedVersion(HttpRequest req)
    {
        var raw = req.Query["expectedVersion"].ToString();
        if (string.IsNullOrWhiteSpace(raw))
            return null;

        if (!long.TryParse(raw.Trim(), out var parsed) || parsed < 1)
            throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

        return parsed;
    }

    private static long? ParseOptionalExpectedVersion(JsonElement obj)
    {
        if (!obj.TryGetProperty("expectedVersion", out var vEl) ||
            vEl.ValueKind == JsonValueKind.Null ||
            vEl.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetInt64(out var parsed) || parsed < 1)
            throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

        return parsed;
    }
}
