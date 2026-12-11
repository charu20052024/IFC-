using System.Text.Json;
using SmartWeighing.Desktop.Data;
using SmartWeighing.Server.Security;

namespace SmartWeighing.Server.Endpoints;

internal static class PosEndpoints
{
    internal static void MapPosEndpoints(this WebApplication app)
    {
        app.MapPost("/api/pos/checkout", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.checkout");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var (result, updatedStocks) = PosBridgeDispatcher.ExecuteCheckout(
                root,
                ctx.Products,
                ctx.Sales,
                actor,
                ctx.Sessions);

            return ServerRequestHelpers.JsonOk(
                result.AlreadyCommitted ? 200 : 201,
                PosBridgeDispatcher.ToCheckoutDto(result, updatedStocks));
        });

        app.MapGet("/api/pos/sales", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.listSales");

            var sales = ctx.Sales.ListSales(
                    search: OptQuery(req, "search"),
                    limit: ParseLimit(req, 50, 200),
                    businessDate: OptQuery(req, "businessDate"),
                    paymentMethod: OptQuery(req, "paymentMethod"))
                .Select(PosBridgeDispatcher.ToSaleSummaryDto)
                .ToList();

            return ServerRequestHelpers.JsonOk(200, new { sales });
        });

        app.MapGet("/api/pos/sales/{id}", (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.getSale");

            var context = ctx.Sales.GetSaleReturnContext(Uri.UnescapeDataString(id));
            if (context is null)
                return ServerRequestHelpers.JsonOk(404, new { ok = false, error = "SALE_NOT_FOUND" });

            return ServerRequestHelpers.JsonOk(200, new { context = PosBridgeDispatcher.ToReturnContextDto(context) });
        });

        app.MapPost("/api/pos/returns", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.postReturn");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("saleReturn", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var parsed = PosBridgeDispatcher.ParsePostSaleReturnInput(inputEl);
            var result = ctx.Sales.PostReturn(parsed, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "pos.postReturn", "sale_return", result.ReturnRecord.Id);
            var freshContext = ctx.Sales.GetSaleReturnContext(result.ReturnRecord.SaleId)!;

            var affectedIds = result.ReturnRecord.Lines
                .Where(l => l.Condition == "resellable")
                .Select(l => l.ProductId)
                .Distinct(StringComparer.Ordinal)
                .ToList();

            var updatedStocks = new List<object>(affectedIds.Count);
            foreach (var pid in affectedIds)
            {
                var prod = ctx.Products.Get(pid);
                updatedStocks.Add(new
                {
                    productId = pid,
                    currentStock = ServerRequestHelpers.ReadDecimal(prod?["currentStock"]),
                    sellableStock = ServerRequestHelpers.ReadDecimal(prod?["sellableStock"]),
                    expiredStock = ServerRequestHelpers.ReadDecimal(prod?["expiredStock"]),
                });
            }

            return ServerRequestHelpers.JsonOk(
                result.AlreadyCommitted ? 200 : 201,
                PosBridgeDispatcher.ToPostReturnDto(result, freshContext, updatedStocks));
        });

        app.MapGet("/api/pos/held-bills", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.listHeldBills");

            var heldBills = ctx.Sales.ListHeldBills(OptQuery(req, "search"), ParseLimit(req, 50, 200))
                .Select(PosBridgeDispatcher.ToHeldBillDto)
                .ToList();
            return ServerRequestHelpers.JsonOk(200, new { heldBills });
        });

        app.MapGet("/api/pos/held-bills/{id}", (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.getHeldBill");

            var bill = ctx.Sales.GetHeldBill(Uri.UnescapeDataString(id));
            if (bill is null)
                return ServerRequestHelpers.JsonOk(404, new { ok = false, error = "HELD_BILL_NOT_FOUND" });

            return ServerRequestHelpers.JsonOk(200, new { heldBill = PosBridgeDispatcher.ToHeldBillDto(bill) });
        });

        app.MapPost("/api/pos/held-bills", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
            await SaveHeldBillAsync(req, null, ctx, opts, limiter));

        app.MapPut("/api/pos/held-bills/{id}", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
            await SaveHeldBillAsync(req, Uri.UnescapeDataString(id), ctx, opts, limiter));

        app.MapPost("/api/pos/held-bills/{id}/discard", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.discardHeldBill");

            var body = await ServerRequestHelpers.ReadBodyAsync(req);
            long? expectedVersion = null;
            if (!string.IsNullOrWhiteSpace(body))
            {
                var root = ServerRequestHelpers.ParseJsonObject(body);
                if (root.TryGetProperty("expectedVersion", out var vEl) &&
                    vEl.ValueKind != JsonValueKind.Null &&
                    vEl.ValueKind != JsonValueKind.Undefined)
                {
                    if (vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetInt64(out var parsedVer) || parsedVer < 1)
                        throw new InvalidOperationException("CONFLICT_VERSION:Expected version must be a positive integer");
                    expectedVersion = parsedVer;
                }
            }

            var discarded = ctx.Sales.DiscardHeldBill(Uri.UnescapeDataString(id), expectedVersion, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "pos.discardHeldBill", "held_bill", discarded.Id);
            return ServerRequestHelpers.JsonOk(200, new { heldBill = PosBridgeDispatcher.ToHeldBillDto(discarded) });
        });

        app.MapGet("/api/pos/shifts", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.listShifts");

            var requestedTerminalId = OptQuery(req, "terminalId");
            if (!string.IsNullOrWhiteSpace(actor.TerminalId))
            {
                if (!string.IsNullOrWhiteSpace(requestedTerminalId) &&
                    !string.Equals(requestedTerminalId, actor.TerminalId, StringComparison.Ordinal))
                {
                    throw new InvalidOperationException("FORBIDDEN_PERMISSION:Shift belongs to another terminal.");
                }

                requestedTerminalId = actor.TerminalId;
            }

            var shifts = ctx.Sales.ListShifts(ParseLimit(req, 50, 200), requestedTerminalId)
                .Select(PosBridgeDispatcher.ToShiftDto)
                .ToList();
            return ServerRequestHelpers.JsonOk(200, new { shifts });
        });

        app.MapGet("/api/pos/shifts/active", (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.getActiveShift");

            var active = ctx.Sales.GetActiveShift(actor.TerminalId);
            return ServerRequestHelpers.JsonOk(200, new
            {
                shift = active is null ? null : PosBridgeDispatcher.ToShiftDto(active),
            });
        });

        app.MapGet("/api/pos/shifts/{id}", (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.getShift");

            var shift = ctx.Sales.GetShift(Uri.UnescapeDataString(id));
            if (shift is null)
                return ServerRequestHelpers.JsonOk(404, new { ok = false, error = "SHIFT_NOT_FOUND" });

            EnsureShiftTerminalReadAccess(actor, shift);
            return ServerRequestHelpers.JsonOk(200, new { shift = PosBridgeDispatcher.ToShiftDto(shift) });
        });

        app.MapPost("/api/pos/shifts/open", async (HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.openShift");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("shift", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var parsed = PosBridgeDispatcher.ParseOpenShiftInput(inputEl);
            var result = ctx.Sales.OpenShift(parsed, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "pos.openShift", "shift", result.Shift.Id);
            return ServerRequestHelpers.JsonOk(
                result.AlreadyCommitted ? 200 : 201,
                PosBridgeDispatcher.ToShiftResultDto(result));
        });

        app.MapPost("/api/pos/shifts/{id}/cash-movements", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.recordCashMovement");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("movement", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var parsed = PosBridgeDispatcher.ParseCashMovementInput(inputEl, Uri.UnescapeDataString(id));
            var result = ctx.Sales.RecordCashMovement(parsed, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "pos.recordCashMovement", "cash_movement", result.Movement.Id);
            return ServerRequestHelpers.JsonOk(
                result.AlreadyCommitted ? 200 : 201,
                PosBridgeDispatcher.ToCashMovementResultDto(result));
        });

        app.MapPost("/api/pos/shifts/{id}/close", async (string id, HttpRequest req, InitializedDatabaseContext ctx, ServerOptions opts, TerminalAuthRateLimiter limiter) =>
        {
            var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
            AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.closeShift");

            var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
            var inputEl = root.TryGetProperty("close", out var nested) && nested.ValueKind == JsonValueKind.Object
                ? nested
                : root;

            var parsed = PosBridgeDispatcher.ParseCloseShiftInput(inputEl, Uri.UnescapeDataString(id));
            var result = ctx.Sales.CloseShift(parsed, actor);
            ctx.Sessions.RecordSensitiveOperationSuccess(actor, "pos.closeShift", "shift", result.Shift.Id);
            return ServerRequestHelpers.JsonOk(200, PosBridgeDispatcher.ToShiftResultDto(result));
        });
    }

    private static async Task<IResult> SaveHeldBillAsync(
        HttpRequest req,
        string? routeIdOverride,
        InitializedDatabaseContext ctx,
        ServerOptions opts,
        TerminalAuthRateLimiter limiter)
    {
        var (actor, _) = ServerRequestHelpers.RequireAuthenticatedActor(req, ctx, opts, limiter);
        AuthBridgeMapper.AuthorizeOperation(ctx.Sessions, actor, "pos.holdBill");

        var root = await ServerRequestHelpers.ReadJsonObjectAsync(req);
        var inputEl = root.TryGetProperty("heldBill", out var nested) && nested.ValueKind == JsonValueKind.Object
            ? nested
            : root;

        var parsed = PosBridgeDispatcher.ParseHoldBillInput(inputEl, routeIdOverride);
        PosBridgeDispatcher.AuthorizeHoldBill(ctx.Sessions, actor, parsed);
        var result = ctx.Sales.HoldBill(parsed, actor);
        var status = result.AlreadyCommitted || routeIdOverride is not null ? 200 : 201;
        return ServerRequestHelpers.JsonOk(status, PosBridgeDispatcher.ToHoldBillResultDto(result));
    }

    private static string? OptQuery(HttpRequest req, string key)
    {
        var val = req.Query[key].ToString();
        return string.IsNullOrEmpty(val) ? null : val;
    }

    private static void EnsureShiftTerminalReadAccess(AuthenticatedActor actor, ShiftRecord shift)
    {
        if (!string.IsNullOrWhiteSpace(actor.TerminalId) &&
            !string.Equals(shift.TerminalId, actor.TerminalId.Trim(), StringComparison.Ordinal))
        {
            throw new InvalidOperationException("FORBIDDEN_PERMISSION:Shift belongs to another terminal.");
        }
    }

    private static int ParseLimit(HttpRequest req, int defaultLimit, int maxLimit) =>
        int.TryParse(req.Query["limit"].ToString(), out var parsed) && parsed > 0 && parsed <= maxLimit
            ? parsed
            : defaultLimit;
}
