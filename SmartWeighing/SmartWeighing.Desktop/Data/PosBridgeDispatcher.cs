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
        SaleStore sales)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(sales);

        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        return type switch
        {
            "pos.checkout" => Checkout(payload, products, sales),
            "pos.listSales" => ListSales(payload, sales),
            "pos.getSale" => GetSale(payload, sales),
            "pos.postReturn" => PostReturn(payload, products, sales),
            _ => throw new InvalidOperationException($"Unknown method {type}"),
        };
    }

    public static (FinalizeSaleResult Result, List<object> UpdatedStocks) ExecuteCheckout(
        JsonElement body,
        ProductStore products,
        SaleStore sales)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(sales);

        var inputEl = body.TryGetProperty("checkout", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : body;

        var parsed = ParseFinalizeSaleInput(inputEl);
        var result = sales.FinalizeSale(parsed);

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
        SaleStore sales)
    {
        if (!payload.TryGetProperty("checkout", out var checkoutEl) ||
            checkoutEl.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidOperationException("Missing checkout payload");
        }

        var (result, updatedStocks) = ExecuteCheckout(checkoutEl, products, sales);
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
        SaleStore sales)
    {
        var inputEl = payload.TryGetProperty("saleReturn", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing saleReturn payload");

        var parsed = ParsePostSaleReturnInput(inputEl);
        var result = sales.PostReturn(parsed);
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
                items.Add(new PosCheckoutLineInput(pid, PurchaseStore.QtyToMicros(qty)));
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

        return new FinalizeSaleInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            CustomerId: GetStringOrEmpty(el, "customerId"),
            CustomerName: GetStringOrEmpty(el, "customerName"),
            DiscountPercentBps: SaleStore.PercentToBps(discountPercent),
            PaymentMethod: GetStringOrEmpty(el, "paymentMethod"),
            ReceivedPaise: PurchaseStore.RupeesToPaise(receivedAmount),
            Items: items);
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
