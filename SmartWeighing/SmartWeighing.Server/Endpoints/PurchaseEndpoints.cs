using System.Text.Json;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class PurchaseEndpoints
{
    internal static void MapPurchaseEndpoints(this WebApplication app)
    {
        app.MapGet("/api/suppliers", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "supplier.list");
            return ServerRequestHelpers.JsonOk(200, new
            {
                suppliers = ctx.Purchases.ListSuppliers()
                    .Select(PurchaseBridgeMapper.ToSupplierDto)
                    .ToList(),
            });
        });

        app.MapPost("/api/suppliers", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "supplier.save");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var input = PurchaseBridgeMapper.ParseSupplierInput(root);
            var saved = ctx.Purchases.SaveSupplier(input);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "supplier.saved", "supplier", saved.Id);
            return ServerRequestHelpers.JsonOk(200, new { supplier = PurchaseBridgeMapper.ToSupplierDto(saved) });
        });

        app.MapGet("/api/purchases", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.list");
            var filter = new PurchaseFilter(
                Search: OptQuery(req, "search"),
                Status: OptQuery(req, "status"),
                SupplierId: OptQuery(req, "supplierId"),
                DateFrom: OptQuery(req, "dateFrom"),
                DateTo: OptQuery(req, "dateTo"));

            var receipts = ctx.Purchases.List(filter)
                .Select(PurchaseBridgeMapper.ToReceiptDto)
                .ToList();
            return ServerRequestHelpers.JsonOk(200, new { receipts });
        });

        app.MapGet("/api/purchases/{id}", (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.get");
            var rec = ctx.Purchases.Get(Uri.UnescapeDataString(id));
            if (rec is null)
                return ServerRequestHelpers.JsonOk(404, new { ok = false, error = "RECEIPT_NOT_FOUND" });

            return ServerRequestHelpers.JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(rec) });
        });

        app.MapPost("/api/purchases/drafts", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.saveDraft");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var parsed = PurchaseBridgeMapper.ParseDraftInput(root);
            var saved = ctx.Purchases.SaveDraft(parsed with { Id = null }, actor);
            return ServerRequestHelpers.JsonOk(201, new { receipt = PurchaseBridgeMapper.ToReceiptDto(saved) });
        });

        app.MapPut("/api/purchases/drafts/{id}", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.saveDraft");
            var draftId = Uri.UnescapeDataString(id);
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var parsed = PurchaseBridgeMapper.ParseDraftInput(root);
            if (!string.IsNullOrWhiteSpace(parsed.Id) &&
                !string.Equals(parsed.Id.Trim(), draftId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("INVALID_ID:Draft ID in body does not match URL.");
            }

            var saved = ctx.Purchases.SaveDraft(
                parsed with { Id = draftId },
                actor,
                requireVersionOnUpdate: opts.RequireVersionOnUpdates || opts.RequireTerminalEnrollment);
            return ServerRequestHelpers.JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(saved) });
        });

        app.MapPost("/api/purchases/drafts/{id}/cancel", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.cancelDraft");

            var expectedVersion = await ReadOptionalExpectedVersionAsync(req);
            var cancelled = ctx.Purchases.CancelDraft(
                Uri.UnescapeDataString(id),
                actor,
                expectedVersion: expectedVersion,
                requireVersion: opts.RequireVersionOnUpdates || opts.RequireTerminalEnrollment);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "purchase.cancelled", "purchase", cancelled.Id);
            return ServerRequestHelpers.JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(cancelled) });
        });

        app.MapPost("/api/purchases/{id}/confirm", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.confirm");

            var expectedVersion = await ReadOptionalExpectedVersionAsync(req);

            var confirmed = ctx.Purchases.Confirm(
                Uri.UnescapeDataString(id),
                actor,
                expectedVersion: expectedVersion,
                requireVersion: opts.RequireVersionOnUpdates || opts.RequireTerminalEnrollment);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "purchase.confirmed", "purchase", confirmed.Id);
            return ServerRequestHelpers.JsonOk(200, new { receipt = PurchaseBridgeMapper.ToReceiptDto(confirmed) });
        });

        app.MapGet("/api/purchases/{id}/return-context", (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.getReturnContext");
            var context = ctx.Purchases.GetPurchaseReturnContext(Uri.UnescapeDataString(id));
            if (context is null)
                return ServerRequestHelpers.JsonOk(404, new { ok = false, error = "RECEIPT_NOT_FOUND" });
            return ServerRequestHelpers.JsonOk(200, new
            {
                context = PurchaseBridgeMapper.ToPurchaseReturnContextDto(context),
            });
        });

        app.MapPost("/api/purchases/returns", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "purchase.postReturn");
            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("purchaseReturn", out var nested) &&
                           nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;
            var input = PurchaseBridgeMapper.ParsePostPurchaseReturnInput(inputEl);
            var result = ctx.Purchases.PostPurchaseReturn(input, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "purchase.postReturn", "purchase_return", result.ReturnRecord.Id);
            var freshContext = ctx.Purchases.GetPurchaseReturnContext(result.ReturnRecord.PurchaseId)!;
            return ServerRequestHelpers.JsonOk(
                result.AlreadyCommitted ? 200 : 201,
                new
                {
                    result = new
                    {
                        returnRecord = PurchaseBridgeMapper.ToPurchaseReturnDto(result.ReturnRecord),
                        alreadyCommitted = result.AlreadyCommitted,
                        context = PurchaseBridgeMapper.ToPurchaseReturnContextDto(freshContext),
                    },
                });
        });
    }

    private static async Task<long?> ReadOptionalExpectedVersionAsync(HttpRequest req)
    {
        var qRaw = req.Query["expectedVersion"].ToString();
        if (!string.IsNullOrWhiteSpace(qRaw))
        {
            if (!long.TryParse(qRaw.Trim(), out var qParsed) || qParsed < 1)
                throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");
            return qParsed;
        }

        var body = await ServerRequestHelpers.ReadBodyAsync(req);
        if (string.IsNullOrWhiteSpace(body))
            return null;

        var root = ServerRequestHelpers.ParseJsonObject(body);
        if (!root.TryGetProperty("expectedVersion", out var vEl) ||
            vEl.ValueKind == JsonValueKind.Null ||
            vEl.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }

        if (vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetInt64(out var parsedVer) || parsedVer < 1)
            throw new InvalidOperationException("INVALID_VERSION:expectedVersion must be a positive integer.");

        return parsedVer;
    }

    private static string? OptQuery(HttpRequest req, string key)
    {
        var val = req.Query[key].ToString();
        return string.IsNullOrEmpty(val) ? null : val;
    }
}
