using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Shared POS checkout JSON parser, WebView2 dispatcher, and DTO mapper used by
/// both MainWindow.xaml.cs and LocalPurchaseApiServer.cs.
/// </summary>
public static class PosBridgeDispatcher
{
    public static object Dispatch(
        string type,
        JsonElement payload,
        ProductStore products,
        SaleStore sales,
        AuthenticatedActor? actor = null,
        AuthSessionManager? sessions = null)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(sales);

        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        return type switch
        {
            "pos.checkout" => Checkout(payload, products, sales, actor, sessions),
            "pos.listSales" => ListSales(payload, sales),
            "pos.getSale" => GetSale(payload, sales),
            "pos.postReturn" => PostReturn(payload, products, sales, actor),
            "pos.holdBill" => HoldBill(payload, sales, actor, sessions),
            "pos.listHeldBills" => ListHeldBills(payload, sales),
            "pos.getHeldBill" => GetHeldBill(payload, sales),
            "pos.discardHeldBill" => DiscardHeldBill(payload, sales, actor),
            "pos.getActiveShift" => GetActiveShift(sales, actor?.TerminalId),
            "pos.listShifts" => ListShifts(payload, sales),
            "pos.getShift" => GetShift(payload, sales),
            "pos.openShift" => OpenShift(payload, sales, actor),
            "pos.recordCashMovement" => RecordCashMovement(payload, sales, actor),
            "pos.closeShift" => CloseShift(payload, sales, actor),
            _ => throw new InvalidOperationException($"Unknown method {type}"),
        };
    }

    public static void AuthorizeCheckout(AuthSessionManager sessions, AuthenticatedActor actor, FinalizeSaleInput parsed)
    {
        sessions.EnsurePermission(actor, "pos.sell", "sale", parsed.IdempotencyKey, "pos.checkout");
        if (parsed.DiscountPercentBps > 0)
        {
            sessions.EnsurePermission(actor, "pos.discount_override", "sale", parsed.IdempotencyKey, "pos.checkout_discount");
        }
    }

    public static void AuthorizeHoldBill(AuthSessionManager sessions, AuthenticatedActor actor, HoldBillInput parsed)
    {
        sessions.EnsurePermission(actor, "pos.sell", "held_bill", parsed.Id ?? parsed.IdempotencyKey, "pos.holdBill");
        if (parsed.RepriceToCurrent)
        {
            sessions.EnsurePermission(actor, "pos.held_reprice", "held_bill", parsed.Id ?? parsed.IdempotencyKey, "pos.held_reprice");
        }
        if (parsed.DiscountPercentBps > 0)
        {
            sessions.EnsurePermission(actor, "pos.discount_override", "held_bill", parsed.Id ?? parsed.IdempotencyKey, "pos.holdBill_discount");
        }
    }

    public static (FinalizeSaleResult Result, List<object> UpdatedStocks) ExecuteCheckout(
        JsonElement body,
        ProductStore products,
        SaleStore sales,
        AuthenticatedActor? actor = null,
        AuthSessionManager? sessions = null)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(sales);

        var inputEl = body.TryGetProperty("checkout", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : body;

        var parsed = ParseFinalizeSaleInput(inputEl);
        if (sessions is not null && actor is not null)
        {
            AuthorizeCheckout(sessions, actor, parsed);
        }

        var result = sales.FinalizeSale(parsed, actor);

        var affectedIds = result.Sale.Lines
            .Select(l => l.ProductId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var updatedStocks = new List<object>(affectedIds.Count);
        foreach (var pid in affectedIds)
        {
            var prod = products.Get(pid);
            updatedStocks.Add(new
            {
                productId = pid,
                currentStock = prod?["currentStock"]?.GetValue<decimal>() ?? 0m,
                sellableStock = prod?["sellableStock"]?.GetValue<decimal>() ?? 0m,
                expiredStock = prod?["expiredStock"]?.GetValue<decimal>() ?? 0m,
            });
        }

        return (result, updatedStocks);
    }

    public static object ToCheckoutDto(FinalizeSaleResult result, IReadOnlyList<object> updatedStocks) => new
    {
        alreadyCommitted = result.AlreadyCommitted,
        sale = ToSaleDto(result.Sale),
        updatedStocks,
    };

    private static object Checkout(
        JsonElement payload,
        ProductStore products,
        SaleStore sales,
        AuthenticatedActor? actor,
        AuthSessionManager? sessions)
    {
        if (!payload.TryGetProperty("checkout", out var checkoutEl) ||
            checkoutEl.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Missing checkout payload");
        }

        var (result, updatedStocks) = ExecuteCheckout(checkoutEl, products, sales, actor, sessions);
        return ToCheckoutDto(result, updatedStocks);
    }

    private static object ListSales(JsonElement payload, SaleStore sales)
    {
        var search = payload.TryGetProperty("search", out var s) && s.ValueKind == JsonValueKind.String
            ? s.GetString()
            : null;
        var businessDate = payload.TryGetProperty("businessDate", out var bd) && bd.ValueKind == JsonValueKind.String
            ? bd.GetString()
            : null;
        var paymentMethod = payload.TryGetProperty("paymentMethod", out var pm) && pm.ValueKind == JsonValueKind.String
            ? pm.GetString()
            : null;
        var limit = 50;
        if (payload.TryGetProperty("limit", out var lim) &&
            lim.ValueKind == JsonValueKind.Number &&
            lim.TryGetInt32(out var parsedLimit) &&
            parsedLimit is > 0 and <= 200)
        {
            limit = parsedLimit;
        }

        var list = sales.ListSales(search, limit, businessDate, paymentMethod)
            .Select(ToSaleSummaryDto)
            .ToList();
        return new { sales = list };
    }

    private static object GetSale(JsonElement payload, SaleStore sales)
    {
        var id = GetStringOrEmpty(payload, "id");
        if (string.IsNullOrWhiteSpace(id))
            id = GetStringOrEmpty(payload, "invoiceNumber");

        var context = sales.GetSaleReturnContext(id)
            ?? throw new InvalidOperationException("SALE_NOT_FOUND");
        return new { context = ToReturnContextDto(context) };
    }

    private static object PostReturn(
        JsonElement payload,
        ProductStore products,
        SaleStore sales,
        AuthenticatedActor? actor)
    {
        var inputEl = payload.TryGetProperty("saleReturn", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing saleReturn payload");

        var parsed = ParsePostSaleReturnInput(inputEl);
        var result = sales.PostReturn(parsed, actor);
        var freshContext = sales.GetSaleReturnContext(result.ReturnRecord.SaleId)!;

        var affectedIds = result.ReturnRecord.Lines
            .Where(l => l.Condition == "resellable")
            .Select(l => l.ProductId)
            .Distinct(StringComparer.Ordinal)
            .ToList();

        var updatedStocks = new List<object>(affectedIds.Count);
        foreach (var pid in affectedIds)
        {
            var prod = products.Get(pid);
            updatedStocks.Add(new
            {
                productId = pid,
                currentStock = prod?["currentStock"]?.GetValue<decimal>() ?? 0m,
                sellableStock = prod?["sellableStock"]?.GetValue<decimal>() ?? 0m,
                expiredStock = prod?["expiredStock"]?.GetValue<decimal>() ?? 0m,
            });
        }

        return ToPostReturnDto(result, freshContext, updatedStocks);
    }

    public static PostSaleReturnInput ParsePostSaleReturnInput(JsonElement el)
    {
        var lines = new List<SaleReturnLineInput>();
        if (el.TryGetProperty("lines", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var lineNo = 0;
            foreach (var item in arr.EnumerateArray())
            {
                lineNo += 1;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException($"INVALID_LINE:Line {lineNo} must be an object");

                var saleLineId = GetStringOrEmpty(item, "saleLineId");
                var qty = GetRequiredFiniteDecimal(item, "quantity", "INVALID_QUANTITY", $"Line {lineNo}: quantity");
                var condition = GetStringOrEmpty(item, "condition");
                var reason = GetStringOrEmpty(item, "reason");
                lines.Add(new SaleReturnLineInput(
                    saleLineId,
                    PurchaseStore.QtyToMicros(qty),
                    condition,
                    reason));
            }
        }

        return new PostSaleReturnInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            SaleId: GetStringOrEmpty(el, "saleId"),
            RefundMethod: GetStringOrEmpty(el, "refundMethod"),
            Lines: lines);
    }

    public static FinalizeSaleInput ParseFinalizeSaleInput(JsonElement el)
    {
        var items = new List<PosCheckoutLineInput>();
        if (el.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var lineNo = 0;
            foreach (var item in arr.EnumerateArray())
            {
                lineNo += 1;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException($"INVALID_LINE:Line {lineNo} must be an object");

                var pid = GetStringOrEmpty(item, "productId");
                var qty = GetRequiredFiniteDecimal(item, "quantity", "INVALID_QUANTITY", $"Line {lineNo}: quantity");
                var srcCartLineId = GetStringOrEmpty(item, "sourceCartLineId");
                items.Add(new PosCheckoutLineInput(
                    pid,
                    PurchaseStore.QtyToMicros(qty),
                    string.IsNullOrWhiteSpace(srcCartLineId) ? null : srcCartLineId.Trim()));
            }
        }

        var discountPercent = el.TryGetProperty("discountPercent", out var discEl) &&
                              discEl.ValueKind != JsonValueKind.Null &&
                              discEl.ValueKind != JsonValueKind.Undefined
            ? GetFiniteDecimal(discEl, "INVALID_DISCOUNT", "Discount percentage")
            : 0m;

        var receivedAmount = el.TryGetProperty("receivedAmount", out var recvEl) &&
                             recvEl.ValueKind != JsonValueKind.Null &&
                             recvEl.ValueKind != JsonValueKind.Undefined
            ? GetFiniteDecimal(recvEl, "PAYMENT_MISMATCH", "Received amount")
            : 0m;

        var heldBillId = GetStringOrEmpty(el, "heldBillId");
        var expectedHeldBillVersion = ReadOptionalPositiveLong(el, "expectedHeldBillVersion", "CONFLICT_VERSION", "Expected held bill version");

        return new FinalizeSaleInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            CustomerId: GetStringOrEmpty(el, "customerId"),
            CustomerName: GetStringOrEmpty(el, "customerName"),
            DiscountPercentBps: SaleStore.PercentToBps(discountPercent),
            PaymentMethod: GetStringOrEmpty(el, "paymentMethod"),
            ReceivedPaise: PurchaseStore.RupeesToPaise(receivedAmount),
            Items: items,
            HeldBillId: string.IsNullOrWhiteSpace(heldBillId) ? null : heldBillId.Trim(),
            ExpectedHeldBillVersion: expectedHeldBillVersion);
    }

    private static object HoldBill(
        JsonElement payload,
        SaleStore sales,
        AuthenticatedActor? actor,
        AuthSessionManager? sessions)
    {
        var inputEl = payload.TryGetProperty("heldBill", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing heldBill payload");

        var parsed = ParseHoldBillInput(inputEl);
        if (sessions is not null && actor is not null)
        {
            AuthorizeHoldBill(sessions, actor, parsed);
        }

        var result = sales.HoldBill(parsed, actor);
        return ToHoldBillResultDto(result);
    }

    private static object ListHeldBills(JsonElement payload, SaleStore sales)
    {
        var search = payload.TryGetProperty("search", out var s) && s.ValueKind == JsonValueKind.String
            ? s.GetString()
            : null;
        var limit = 50;
        if (payload.TryGetProperty("limit", out var lim) &&
            lim.ValueKind == JsonValueKind.Number &&
            lim.TryGetInt32(out var parsedLimit) &&
            parsedLimit is > 0 and <= 200)
        {
            limit = parsedLimit;
        }

        var list = sales.ListHeldBills(search, limit)
            .Select(ToHeldBillDto)
            .ToList();
        return new { heldBills = list };
    }

    private static object GetHeldBill(JsonElement payload, SaleStore sales)
    {
        var id = GetStringOrEmpty(payload, "id");
        if (string.IsNullOrWhiteSpace(id))
            id = GetStringOrEmpty(payload, "holdNumber");

        var bill = sales.GetHeldBill(id)
            ?? throw new InvalidOperationException("HELD_BILL_NOT_FOUND");
        return new { heldBill = ToHeldBillDto(bill) };
    }

    private static object DiscardHeldBill(JsonElement payload, SaleStore sales, AuthenticatedActor? actor)
    {
        var id = GetStringOrEmpty(payload, "id");
        var expectedVersion = ReadOptionalPositiveLong(payload, "expectedVersion", "CONFLICT_VERSION", "Expected version");
        var bill = sales.DiscardHeldBill(id, expectedVersion, actor);
        return new { heldBill = ToHeldBillDto(bill) };
    }

    public static HoldBillInput ParseHoldBillInput(JsonElement el, string? routeIdOverride = null)
    {
        var lines = new List<HeldBillLineInput>();
        if (el.TryGetProperty("lines", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var lineNo = 0;
            foreach (var item in arr.EnumerateArray())
            {
                lineNo += 1;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException($"INVALID_LINE:Line {lineNo} must be an object");

                var pid = GetStringOrEmpty(item, "productId");
                var qty = GetRequiredFiniteDecimal(item, "quantity", "INVALID_QUANTITY", $"Line {lineNo}: quantity");
                var srcId = GetStringOrEmpty(item, "sourceCartLineId");
                lines.Add(new HeldBillLineInput(
                    pid,
                    PurchaseStore.QtyToMicros(qty),
                    string.IsNullOrWhiteSpace(srcId) ? null : srcId.Trim()));
            }
        }

        var discountPercent = el.TryGetProperty("discountPercent", out var discEl) &&
                              discEl.ValueKind != JsonValueKind.Null &&
                              discEl.ValueKind != JsonValueKind.Undefined
            ? GetFiniteDecimal(discEl, "INVALID_DISCOUNT", "Discount percentage")
            : 0m;

        var id = !string.IsNullOrWhiteSpace(routeIdOverride)
            ? routeIdOverride.Trim()
            : GetStringOrEmpty(el, "id");
        var expectedVersion = ReadOptionalPositiveLong(el, "expectedVersion", "CONFLICT_VERSION", "Expected version");
        var repriceToCurrent = el.TryGetProperty("repriceToCurrent", out var rEl) &&
                               rEl.ValueKind == JsonValueKind.True;

        return new HoldBillInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            CustomerId: GetStringOrEmpty(el, "customerId"),
            CustomerName: GetStringOrEmpty(el, "customerName"),
            DiscountPercentBps: SaleStore.PercentToBps(discountPercent),
            PaymentMethod: GetStringOrEmpty(el, "paymentMethod"),
            Note: GetStringOrEmpty(el, "note"),
            Lines: lines,
            Id: string.IsNullOrWhiteSpace(id) ? null : id.Trim(),
            ExpectedVersion: expectedVersion,
            RepriceToCurrent: repriceToCurrent);
    }

    public static object ToHoldBillResultDto(HoldBillResult result) => new
    {
        alreadyCommitted = result.AlreadyCommitted,
        heldBill = ToHeldBillDto(result.HeldBill),
    };

    public static object ToHeldBillDto(HeldBillRecord b) => new
    {
        id = b.Id,
        holdNumber = b.HoldNumber,
        idempotencyKey = b.IdempotencyKey,
        customerId = b.CustomerId,
        customerName = b.CustomerName,
        discountPercent = (decimal)b.DiscountPercentBps / 100m,
        paymentMethod = b.PaymentMethod,
        note = b.Note,
        status = b.Status,
        version = b.Version,
        convertedSaleId = b.ConvertedSaleId,
        subtotal = (decimal)b.SubtotalPaise / 100m,
        discount = (decimal)b.DiscountPaise / 100m,
        taxTotal = (decimal)b.TaxTotalPaise / 100m,
        grandTotal = (decimal)b.GrandTotalPaise / 100m,
        hasPriceChanges = b.HasPriceChanges,
        hasStockIssues = b.HasStockIssues,
        hasInactiveProducts = b.HasInactiveProducts,
        businessDate = b.BusinessDate,
        createdAt = b.CreatedAt,
        updatedAt = b.UpdatedAt,
        lines = b.Lines.Select(l => new
        {
            id = l.Id,
            lineIndex = l.LineIndex,
            productId = l.ProductId,
            productName = l.ProductName,
            sku = l.Sku,
            unit = l.Unit,
            sellMode = l.SellMode,
            quantity = (decimal)l.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
            unitPrice = (decimal)l.UnitPricePaise / 100m,
            pricingBaseQty = (decimal)l.PricingBaseQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            lineTotal = (decimal)l.LineTotalPaise / 100m,
            productExists = l.ProductExists,
            productActive = l.ProductActive,
            currentUnitPrice = (decimal)l.CurrentUnitPricePaise / 100m,
            currentPricingBaseQty = (decimal)l.CurrentPricingBaseQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            priceChanged = l.PriceChanged,
            currentSellableStock = (decimal)l.CurrentSellableMicros / PurchaseStore.QtyMicrosPerUnit,
            stockInsufficient = l.StockInsufficient,
        }).ToList(),
    };

    private static long? ReadOptionalPositiveLong(
        JsonElement el,
        string prop,
        string errorCode,
        string label)
    {
        if (!el.TryGetProperty(prop, out var v) ||
            v.ValueKind == JsonValueKind.Null ||
            v.ValueKind == JsonValueKind.Undefined)
        {
            return null;
        }
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetInt64(out var val) || val < 1)
            throw new InvalidOperationException($"{errorCode}:{label} must be a positive integer");
        return val;
    }

    public static object ToSaleDto(SaleRecord s) => new
    {
        id = s.Id,
        invoiceNumber = s.InvoiceNumber,
        idempotencyKey = s.IdempotencyKey,
        customerId = s.CustomerId,
        customerName = s.CustomerName,
        discountPercent = (decimal)s.DiscountPercentBps / 100m,
        subtotal = (decimal)s.SubtotalPaise / 100m,
        discount = (decimal)s.DiscountPaise / 100m,
        taxTotal = (decimal)s.TaxTotalPaise / 100m,
        grandTotal = (decimal)s.GrandTotalPaise / 100m,
        paymentMethod = s.PaymentMethod,
        receivedAmount = (decimal)s.ReceivedPaise / 100m,
        changeAmount = (decimal)s.ChangePaise / 100m,
        status = s.Status,
        businessDate = s.BusinessDate,
        createdAt = s.CreatedAt,
        payment = new
        {
            id = s.Payment.Id,
            method = s.Payment.Method,
            amount = (decimal)s.Payment.AmountPaise / 100m,
            receivedAmount = (decimal)s.Payment.ReceivedPaise / 100m,
            changeAmount = (decimal)s.Payment.ChangePaise / 100m,
            status = s.Payment.Status,
            createdAt = s.Payment.CreatedAt,
        },
        lines = s.Lines.Select(l => new
        {
            id = l.Id,
            lineIndex = l.LineIndex,
            productId = l.ProductId,
            productName = l.ProductName,
            sku = l.Sku,
            unit = l.Unit,
            quantity = (decimal)l.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
            unitPrice = (decimal)l.UnitPricePaise / 100m,
            pricingBaseQty = (decimal)l.PricingBaseQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            lineTotal = (decimal)l.LineTotalPaise / 100m,
        }).ToList(),
        allocations = s.Allocations.Select(a => new
        {
            id = a.Id,
            saleLineId = a.SaleLineId,
            productId = a.ProductId,
            batchNumber = a.BatchNumber,
            expiryDate = a.ExpiryDate,
            deductedQty = (decimal)a.DeductedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            unitCost = (decimal)a.UnitCostPaise / 100m,
            totalCostValue = (decimal)a.TotalCostValuePaise / 100m,
        }).ToList(),
    };

    public static object ToSaleSummaryDto(SaleSummaryRecord s) => new
    {
        id = s.Id,
        invoiceNumber = s.InvoiceNumber,
        customerId = s.CustomerId,
        customerName = s.CustomerName,
        subtotal = (decimal)s.SubtotalPaise / 100m,
        discount = (decimal)s.DiscountPaise / 100m,
        taxTotal = (decimal)s.TaxTotalPaise / 100m,
        grandTotal = (decimal)s.GrandTotalPaise / 100m,
        paymentMethod = s.PaymentMethod,
        status = s.Status,
        businessDate = s.BusinessDate,
        createdAt = s.CreatedAt,
        lineCount = s.LineCount,
        returnCount = s.ReturnCount,
        totalRefunded = (decimal)s.TotalRefundedPaise / 100m,
        netCollected = (decimal)Math.Max(0L, s.GrandTotalPaise - s.TotalRefundedPaise) / 100m,
    };

    public static object ToSaleReturnDto(SaleReturnRecord r) => new
    {
        id = r.Id,
        returnNumber = r.ReturnNumber,
        saleId = r.SaleId,
        invoiceNumber = r.InvoiceNumber,
        customerName = r.CustomerName,
        idempotencyKey = r.IdempotencyKey,
        refundMethod = r.RefundMethod,
        totalRefund = (decimal)r.TotalRefundPaise / 100m,
        businessDate = r.BusinessDate,
        createdAt = r.CreatedAt,
        lines = r.Lines.Select(l => new
        {
            id = l.Id,
            lineIndex = l.LineIndex,
            saleLineId = l.SaleLineId,
            productId = l.ProductId,
            productName = l.ProductName,
            sku = l.Sku,
            unit = l.Unit,
            quantity = (decimal)l.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
            unitPrice = (decimal)l.UnitPricePaise / 100m,
            refundAmount = (decimal)l.RefundPaise / 100m,
            condition = l.Condition,
            disposition = l.Disposition,
            reason = l.Reason,
        }).ToList(),
    };

    public static object ToReturnContextDto(SaleReturnContextRecord ctx) => new
    {
        sale = ToSaleDto(ctx.Sale),
        lineStates = ctx.LineStates.Select(ls => new
        {
            saleLineId = ls.Line.Id,
            productId = ls.Line.ProductId,
            productName = ls.Line.ProductName,
            sku = ls.Line.Sku,
            unit = ls.Line.Unit,
            soldQty = (decimal)ls.Line.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
            unitPrice = (decimal)ls.Line.UnitPricePaise / 100m,
            pricingBaseQty = (decimal)ls.Line.PricingBaseQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            grossLineTotal = (decimal)ls.Line.LineTotalPaise / 100m,
            netPaidLineTotal = (decimal)ls.NetPaidLinePaise / 100m,
            returnedQty = (decimal)ls.ReturnedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            returnableQty = (decimal)ls.ReturnableQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            refundedAmount = (decimal)ls.RefundedPaise / 100m,
            remainingRefundable = (decimal)ls.RemainingRefundablePaise / 100m,
        }).ToList(),
        returns = ctx.Returns.Select(ToSaleReturnDto).ToList(),
        totalRefunded = (decimal)ctx.TotalRefundedPaise / 100m,
        remainingRefundable = (decimal)ctx.RemainingRefundablePaise / 100m,
    };

    public static object ToPostReturnDto(
        PostSaleReturnResult result,
        SaleReturnContextRecord context,
        IReadOnlyList<object> updatedStocks) => new
    {
        alreadyCommitted = result.AlreadyCommitted,
        returnRecord = ToSaleReturnDto(result.ReturnRecord),
        restockedAllocations = result.RestockedAllocations.Select(a => new
        {
            id = a.Id,
            returnLineId = a.SaleLineId,
            productId = a.ProductId,
            batchNumber = a.BatchNumber,
            expiryDate = a.ExpiryDate,
            restockedQty = (decimal)a.DeductedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            unitCost = (decimal)a.UnitCostPaise / 100m,
            totalCostValue = (decimal)a.TotalCostValuePaise / 100m,
        }).ToList(),
        context = ToReturnContextDto(context),
        updatedStocks,
    };

    private static object GetActiveShift(SaleStore sales, string? terminalId = null)
    {
        var active = sales.GetActiveShift(terminalId);
        return new { shift = active is null ? null : ToShiftDto(active) };
    }

    private static object ListShifts(JsonElement payload, SaleStore sales)
    {
        var limit = 50;
        if (payload.TryGetProperty("limit", out var lim) &&
            lim.ValueKind == JsonValueKind.Number &&
            lim.TryGetInt32(out var parsedLimit) &&
            parsedLimit is > 0 and <= 200)
        {
            limit = parsedLimit;
        }

        var shifts = sales.ListShifts(limit)
            .Select(ToShiftDto)
            .ToList();
        return new { shifts };
    }

    private static object GetShift(JsonElement payload, SaleStore sales)
    {
        var id = GetStringOrEmpty(payload, "id");
        if (string.IsNullOrWhiteSpace(id))
            id = GetStringOrEmpty(payload, "shiftNumber");

        var shift = sales.GetShift(id)
            ?? throw new InvalidOperationException("SHIFT_NOT_FOUND");
        return new { shift = ToShiftDto(shift) };
    }

    private static object OpenShift(JsonElement payload, SaleStore sales, AuthenticatedActor? actor)
    {
        var inputEl = payload.TryGetProperty("shift", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing shift payload");

        var parsed = ParseOpenShiftInput(inputEl);
        var result = sales.OpenShift(parsed, actor);
        return ToShiftResultDto(result);
    }

    private static object RecordCashMovement(JsonElement payload, SaleStore sales, AuthenticatedActor? actor)
    {
        var inputEl = payload.TryGetProperty("movement", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing cash movement payload");

        var parsed = ParseCashMovementInput(inputEl);
        var result = sales.RecordCashMovement(parsed, actor);
        return ToCashMovementResultDto(result);
    }

    private static object CloseShift(JsonElement payload, SaleStore sales, AuthenticatedActor? actor)
    {
        var inputEl = payload.TryGetProperty("close", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing close shift payload");

        var parsed = ParseCloseShiftInput(inputEl);
        var result = sales.CloseShift(parsed, actor);
        return ToShiftResultDto(result);
    }

    public static OpenShiftInput ParseOpenShiftInput(JsonElement el)
    {
        var openingCash = GetRequiredFiniteDecimal(el, "openingCash", "INVALID_CASH_AMOUNT", "Opening cash");
        var openedBy = GetStringOrEmpty(el, "openedBy");
        var openingNote = GetStringOrEmpty(el, "openingNote");
        return new OpenShiftInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            OpeningCashPaise: PurchaseStore.RupeesToPaise(openingCash),
            OpenedBy: string.IsNullOrWhiteSpace(openedBy) ? "Counter 01" : openedBy.Trim(),
            OpeningNote: openingNote);
    }

    public static CashMovementInput ParseCashMovementInput(JsonElement el, string? shiftIdOverride = null)
    {
        var amount = GetRequiredFiniteDecimal(el, "amount", "INVALID_CASH_AMOUNT", "Amount");
        var sid = !string.IsNullOrWhiteSpace(shiftIdOverride)
            ? shiftIdOverride.Trim()
            : GetStringOrEmpty(el, "shiftId");

        return new CashMovementInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            ShiftId: sid,
            MovementType: GetStringOrEmpty(el, "movementType"),
            AmountPaise: PurchaseStore.RupeesToPaise(amount),
            Reason: GetStringOrEmpty(el, "reason"));
    }

    public static CloseShiftInput ParseCloseShiftInput(JsonElement el, string? shiftIdOverride = null)
    {
        var counted = GetRequiredFiniteDecimal(el, "countedCash", "INVALID_CASH_AMOUNT", "Counted cash");
        var sid = !string.IsNullOrWhiteSpace(shiftIdOverride)
            ? shiftIdOverride.Trim()
            : GetStringOrEmpty(el, "shiftId");
        var expectedVersion = ReadOptionalPositiveLong(el, "expectedVersion", "CONFLICT_VERSION", "Expected version");

        return new CloseShiftInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            ShiftId: sid,
            CountedCashPaise: PurchaseStore.RupeesToPaise(counted),
            ExpectedVersion: expectedVersion,
            ClosingNote: GetStringOrEmpty(el, "closingNote"));
    }

    public static object ToShiftResultDto(ShiftResult result) => new
    {
        alreadyCommitted = result.AlreadyCommitted,
        shift = ToShiftDto(result.Shift),
    };

    public static object ToCashMovementResultDto(CashMovementResult result) => new
    {
        alreadyCommitted = result.AlreadyCommitted,
        movement = ToCashMovementDto(result.Movement),
        shift = ToShiftDto(result.Shift),
    };

    public static object ToCashMovementDto(CashMovementRecord m) => new
    {
        id = m.Id,
        shiftId = m.ShiftId,
        idempotencyKey = m.IdempotencyKey,
        movementType = m.MovementType,
        amount = (decimal)m.AmountPaise / 100m,
        reason = m.Reason,
        createdAt = m.CreatedAt,
    };

    public static object ToShiftDto(ShiftRecord s) => new
    {
        id = s.Id,
        shiftNumber = s.ShiftNumber,
        openIdempotencyKey = s.OpenIdempotencyKey,
        closeIdempotencyKey = s.CloseIdempotencyKey,
        openedBy = s.OpenedBy,
        openingCash = (decimal)s.OpeningCashPaise / 100m,
        openingNote = s.OpeningNote,
        status = s.Status,
        version = s.Version,
        cashSales = (decimal)s.CashSalesPaise / 100m,
        upiSales = (decimal)s.UpiSalesPaise / 100m,
        cardSales = (decimal)s.CardSalesPaise / 100m,
        cashRefunds = (decimal)s.CashRefundsPaise / 100m,
        upiRefunds = (decimal)s.UpiRefundsPaise / 100m,
        cardRefunds = (decimal)s.CardRefundsPaise / 100m,
        cashIn = (decimal)s.CashInPaise / 100m,
        cashOut = (decimal)s.CashOutPaise / 100m,
        expectedCash = (decimal)s.ExpectedCashPaise / 100m,
        countedCash = s.CountedCashPaise.HasValue ? (decimal?)((decimal)s.CountedCashPaise.Value / 100m) : null,
        discrepancy = s.DiscrepancyPaise.HasValue ? (decimal?)((decimal)s.DiscrepancyPaise.Value / 100m) : null,
        closingNote = s.ClosingNote,
        businessDate = s.BusinessDate,
        openedAt = s.OpenedAt,
        closedAt = s.ClosedAt,
        terminalId = s.TerminalId,
        cashMovements = s.CashMovements.Select(ToCashMovementDto).ToList(),
    };

    private static string GetStringOrEmpty(JsonElement el, string prop)
    {
        if (!el.TryGetProperty(prop, out var v)) return string.Empty;
        return v.ValueKind == JsonValueKind.String ? (v.GetString() ?? string.Empty) : string.Empty;
    }

    private static decimal GetRequiredFiniteDecimal(
        JsonElement el,
        string prop,
        string errorCode,
        string fieldLabel)
    {
        if (!el.TryGetProperty(prop, out var v))
            throw new InvalidOperationException($"{errorCode}:{fieldLabel} is required");
        return GetFiniteDecimal(v, errorCode, fieldLabel);
    }

    private static decimal GetFiniteDecimal(JsonElement v, string errorCode, string fieldLabel)
    {
        if (v.ValueKind != JsonValueKind.Number || !v.TryGetDecimal(out var dec))
            throw new InvalidOperationException($"{errorCode}:{fieldLabel} must be a valid finite number");
        return dec;
    }
}
