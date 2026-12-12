using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Shared JSON-to-domain input parsing and DTO projection helpers used by
/// both the WebView2 message bridge and the local HTTP API.
/// </summary>
public static class PurchaseBridgeMapper
{
    public static SupplierInput ParseSupplierInput(JsonElement el) =>
        new(
            Id: GetOptionalString(el, "id"),
            Code: GetStringOrEmpty(el, "code"),
            Name: GetStringOrEmpty(el, "name"),
            Gstin: GetOptionalString(el, "gstin"),
            Phone: GetOptionalString(el, "phone"),
            City: GetOptionalString(el, "city"),
            IsActive: !el.TryGetProperty("isActive", out var active) ||
                      active.ValueKind != JsonValueKind.False,
            IdempotencyKey: GetOptionalString(el, "idempotencyKey"));

    public static PurchaseFilter ParsePurchaseFilter(JsonElement el) =>
        new(
            Search: GetOptionalString(el, "search"),
            Status: GetOptionalString(el, "status"),
            SupplierId: GetOptionalString(el, "supplierId"),
            DateFrom: GetOptionalString(el, "dateFrom"),
            DateTo: GetOptionalString(el, "dateTo"));

    public static PurchaseDraftInput ParseDraftInput(JsonElement el)
    {
        var items = new List<PurchaseLineInput>();
        if (el.TryGetProperty("items", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object) continue;
                items.Add(new PurchaseLineInput(
                    ProductId: GetStringOrEmpty(item, "productId"),
                    OrderedQtyMicros: PurchaseStore.QtyToMicros(GetDecimal(item, "orderedQty")),
                    ReceivedQtyMicros: PurchaseStore.QtyToMicros(GetDecimal(item, "receivedQty")),
                    UnitCostPaise: PurchaseStore.RupeesToPaise(GetDecimal(item, "unitCost")),
                    TaxRateScaled: PurchaseStore.TaxPercentToScaled(GetDecimal(item, "taxRate")),
                    BatchNumber: GetStringOrEmpty(item, "batchNumber"),
                    ExpiryDate: GetStringOrEmpty(item, "expiryDate")));
            }
        }

        long? expectedVersion = null;
        if (el.TryGetProperty("expectedVersion", out var vEl) &&
            vEl.ValueKind != JsonValueKind.Null &&
            vEl.ValueKind != JsonValueKind.Undefined)
        {
            if (vEl.ValueKind != JsonValueKind.Number || !vEl.TryGetInt64(out var parsedVer) || parsedVer < 1)
                throw new InvalidOperationException("INVALID_VERSION:Expected draft version must be a positive integer.");
            expectedVersion = parsedVer;
        }

        return new PurchaseDraftInput(
            Id: GetOptionalString(el, "id"),
            SupplierId: GetStringOrEmpty(el, "supplierId"),
            SupplierInvoiceNo: GetStringOrEmpty(el, "supplierInvoiceNo"),
            InvoiceDate: GetStringOrEmpty(el, "invoiceDate"),
            ReceivedDate: GetStringOrEmpty(el, "receivedDate"),
            PurchaseOrderRef: GetStringOrEmpty(el, "purchaseOrderRef"),
            Notes: GetStringOrEmpty(el, "notes"),
            TaxMode: GetStringOrEmpty(el, "taxMode"),
            DiscountPaise: PurchaseStore.RupeesToPaise(GetDecimal(el, "discount")),
            Items: items,
            IdempotencyKey: GetOptionalString(el, "idempotencyKey"),
            ExpectedVersion: expectedVersion);
    }

    public static object ToSupplierDto(SupplierRecord s) => new
    {
        id = s.Id,
        code = s.Code,
        name = s.Name,
        gstin = s.Gstin,
        phone = s.Phone,
        city = s.City,
        isActive = s.IsActive,
    };

    public static object ToReceiptDto(PurchaseReceiptRecord r)
    {
        long totalOrderedMicros = 0;
        long totalReceivedMicros = 0;
        var items = new List<object>(r.Items.Count);
        foreach (var line in r.Items)
        {
            totalOrderedMicros += line.OrderedQtyMicros;
            totalReceivedMicros += line.ReceivedQtyMicros;
            items.Add(new
            {
                id = line.Id,
                productId = line.ProductId,
                productName = line.ProductName,
                sku = line.Sku,
                unit = line.Unit,
                orderedQty = (decimal)line.OrderedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
                receivedQty = (decimal)line.ReceivedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
                unitCost = (decimal)line.UnitCostPaise / 100m,
                taxRate = (decimal)line.TaxRateScaled / 10_000m,
                batchNumber = line.BatchNumber,
                expiryDate = line.ExpiryDate,
                lineTotal = (decimal)line.LineTotalPaise / 100m,
                taxAmount = (decimal)line.TaxAmountPaise / 100m,
            });
        }

        return new
        {
            id = r.Id,
            receiptNumber = r.ReceiptNumber,
            supplierId = r.SupplierId,
            supplierName = r.SupplierName,
            supplierInvoiceNo = r.SupplierInvoiceNo,
            invoiceDate = r.InvoiceDate,
            receivedDate = r.ReceivedDate,
            purchaseOrderRef = r.PurchaseOrderRef,
            notes = r.Notes,
            taxMode = r.TaxMode,
            discount = (decimal)r.DiscountPaise / 100m,
            status = r.Status,
            items,
            totalItems = r.Items.Count,
            totalOrderedQty = (decimal)totalOrderedMicros / PurchaseStore.QtyMicrosPerUnit,
            totalReceivedQty = (decimal)totalReceivedMicros / PurchaseStore.QtyMicrosPerUnit,
            subtotal = (decimal)r.SubtotalPaise / 100m,
            taxTotal = (decimal)r.TaxTotalPaise / 100m,
            grandTotal = (decimal)r.GrandTotalPaise / 100m,
            createdAt = r.CreatedAt,
            updatedAt = r.UpdatedAt,
            cancelledAt = r.CancelledAt,
            confirmedAt = r.ConfirmedAt,
            version = r.Version,
        };
    }

    public static OpeningStockInput ParseOpeningStockInput(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Opening stock payload must be a JSON object.");

        if (!el.TryGetProperty("quantity", out var qtyProp) || qtyProp.ValueKind != JsonValueKind.Number)
            throw new InvalidOperationException("INVALID_QUANTITY:Opening quantity must be a valid number");

        if (!el.TryGetProperty("unitCost", out var costProp) || costProp.ValueKind != JsonValueKind.Number)
            throw new InvalidOperationException("INVALID_COST:Opening unit cost must be a valid number");

        return new OpeningStockInput(
            RequestId: GetStringOrEmpty(el, "requestId"),
            ProductId: GetStringOrEmpty(el, "productId"),
            QuantityMicros: PurchaseStore.QtyToMicros(qtyProp.GetDecimal()),
            UnitCostPaise: PurchaseStore.RupeesToPaise(costProp.GetDecimal()),
            Reason: GetStringOrEmpty(el, "reason"),
            BatchNumber: GetStringOrEmpty(el, "batchNumber"),
            ExpiryDate: GetStringOrEmpty(el, "expiryDate"),
            SourceDocumentId: GetOptionalString(el, "sourceDocumentId"));
    }

    public static StockAdjustmentInput ParseStockAdjustmentInput(JsonElement el)
    {
        if (el.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Stock adjustment payload must be a JSON object.");

        if (!el.TryGetProperty("quantity", out var qtyProp) || qtyProp.ValueKind != JsonValueKind.Number)
            throw new InvalidOperationException("INVALID_QUANTITY:Adjustment quantity must be a valid number");

        long unitCostPaise = 0;
        if (el.TryGetProperty("unitCost", out var costProp) &&
            costProp.ValueKind != JsonValueKind.Null &&
            costProp.ValueKind != JsonValueKind.Undefined)
        {
            if (costProp.ValueKind != JsonValueKind.Number)
                throw new InvalidOperationException("INVALID_COST:Unit cost must be a valid number");
            unitCostPaise = PurchaseStore.RupeesToPaise(costProp.GetDecimal());
        }

        return new StockAdjustmentInput(
            RequestId: GetStringOrEmpty(el, "requestId"),
            MovementType: GetStringOrEmpty(el, "movementType"),
            ProductId: GetStringOrEmpty(el, "productId"),
            SignedQtyMicros: PurchaseStore.QtyToMicros(qtyProp.GetDecimal()),
            UnitCostPaise: unitCostPaise,
            Reason: GetStringOrEmpty(el, "reason"),
            BatchNumber: GetStringOrEmpty(el, "batchNumber"),
            ExpiryDate: GetStringOrEmpty(el, "expiryDate"),
            SourceDocumentId: GetOptionalString(el, "sourceDocumentId"));
    }

    public static object ToStockMovementDto(StockMovementRecord m) => new
    {
        id = m.Id,
        movementType = m.MovementType,
        productId = m.ProductId,
        productName = m.ProductName,
        sku = m.Sku,
        unit = m.Unit,
        quantity = (decimal)m.SignedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
        batchNumber = m.BatchNumber,
        expiryDate = m.ExpiryDate,
        unitCost = (decimal)m.UnitCostPaise / 100m,
        totalValue = (decimal)m.TotalValuePaise / 100m,
        sourceType = m.SourceType,
        sourceDocumentId = m.SourceDocumentId,
        sourceLineId = m.SourceLineId,
        reason = m.Reason,
        createdAt = m.CreatedAt,
    };

    public static object ToStockBalanceDto(StockBalanceRecord b) => new
    {
        productId = b.ProductId,
        batchNumber = b.BatchNumber,
        expiryDate = b.ExpiryDate,
        quantity = (decimal)b.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
        avgUnitCost = (decimal)b.AvgUnitCostPaise / 100m,
        updatedAt = b.UpdatedAt,
    };

    public static object ToOpeningStockResultDto(
        OpeningStockResult res,
        decimal productCurrentStock,
        decimal? productSellableStock = null,
        decimal? productExpiredStock = null) => new
    {
        movement = ToStockMovementDto(res.Movement),
        balance = ToStockBalanceDto(res.Balance),
        alreadyPosted = res.AlreadyPosted,
        productCurrentStock,
        productSellableStock = productSellableStock ?? productCurrentStock,
        productExpiredStock = productExpiredStock ?? 0m,
    };

    public static object ToStockAdjustmentResultDto(
        StockAdjustmentResult res,
        decimal productCurrentStock,
        decimal productSellableStock,
        decimal productExpiredStock) => new
    {
        movement = ToStockMovementDto(res.Movement),
        balance = ToStockBalanceDto(res.Balance),
        alreadyPosted = res.AlreadyPosted,
        productCurrentStock,
        productSellableStock,
        productExpiredStock,
    };

    public static PostPurchaseReturnInput ParsePostPurchaseReturnInput(JsonElement el)
    {
        var lines = new List<PurchaseReturnLineInput>();
        if (el.TryGetProperty("lines", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            var lineNo = 0;
            foreach (var item in arr.EnumerateArray())
            {
                lineNo++;
                if (item.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException($"INVALID_LINE:Line {lineNo} must be an object");

                var lineId = GetStringOrEmpty(item, "receiptItemId");
                if (string.IsNullOrWhiteSpace(lineId))
                    lineId = GetStringOrEmpty(item, "purchaseLineId");
                var quantity = GetRequiredFiniteDecimal(item, "quantity", "INVALID_QUANTITY", $"Line {lineNo}: quantity");
                lines.Add(new PurchaseReturnLineInput(lineId, PurchaseStore.QtyToMicros(quantity)));
            }
        }

        return new PostPurchaseReturnInput(
            IdempotencyKey: GetStringOrEmpty(el, "idempotencyKey"),
            ReceiptId: GetStringOrEmpty(el, "receiptId"),
            Reason: GetStringOrEmpty(el, "reason"),
            Lines: lines);
    }

    public static object ToPurchaseReturnLineDto(PurchaseReturnLineRecord l) => new
    {
        id = l.Id,
        receiptItemId = l.PurchaseLineId,
        purchaseLineId = l.PurchaseLineId,
        productId = l.ProductId,
        productName = l.ProductName,
        sku = l.Sku,
        unit = l.Unit,
        quantity = (decimal)l.QuantityMicros / PurchaseStore.QtyMicrosPerUnit,
        unitCost = (decimal)l.UnitCostPaise / 100m,
        lineValue = (decimal)l.LineValuePaise / 100m,
        batchNumber = l.BatchNumber,
        expiryDate = l.ExpiryDate,
    };

    public static object ToPurchaseReturnDto(PurchaseReturnRecord r) => new
    {
        id = r.Id,
        returnNumber = r.ReturnNumber,
        date = r.CreatedAt,
        receiptId = r.PurchaseId,
        purchaseId = r.PurchaseId,
        receiptNumber = r.ReceiptNumber,
        supplierId = r.SupplierId,
        supplierName = r.SupplierName,
        idempotencyKey = r.IdempotencyKey,
        reason = r.Reason,
        totalQuantity = (decimal)r.TotalQuantityMicros / PurchaseStore.QtyMicrosPerUnit,
        totalValue = (decimal)r.TotalValuePaise / 100m,
        lines = r.Lines.Select(ToPurchaseReturnLineDto).ToList(),
        movementIds = r.MovementIds,
    };

    public static object ToPurchaseReturnContextDto(PurchaseReturnContextRecord c) => new
    {
        receipt = ToReceiptDto(c.Receipt),
        lineStates = c.LineStates.Select(s => new
        {
            item = ToReceiptLineObject(s.Line),
            line = ToReceiptLineObject(s.Line),
            returnedQty = (decimal)s.ReturnedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            onHandQty = (decimal)s.OnHandQtyMicros / PurchaseStore.QtyMicrosPerUnit,
            returnableQty = (decimal)s.ReturnableQtyMicros / PurchaseStore.QtyMicrosPerUnit,
        }).ToList(),
        returns = c.Returns.Select(ToPurchaseReturnDto).ToList(),
        totalReturnedQuantity = (decimal)c.TotalReturnedQuantityMicros / PurchaseStore.QtyMicrosPerUnit,
        totalReturnedValue = (decimal)c.TotalReturnedValuePaise / 100m,
    };

    private static object ToReceiptLineObject(PurchaseLineRecord line) => new
    {
        id = line.Id,
        productId = line.ProductId,
        productName = line.ProductName,
        sku = line.Sku,
        unit = line.Unit,
        orderedQty = (decimal)line.OrderedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
        receivedQty = (decimal)line.ReceivedQtyMicros / PurchaseStore.QtyMicrosPerUnit,
        unitCost = (decimal)line.UnitCostPaise / 100m,
        taxRate = (decimal)line.TaxRateScaled / 10_000m,
        batchNumber = line.BatchNumber,
        expiryDate = line.ExpiryDate,
        lineTotal = (decimal)line.LineTotalPaise / 100m,
        taxAmount = (decimal)line.TaxAmountPaise / 100m,
    };

    private static string GetStringOrEmpty(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString() ?? string.Empty
            : string.Empty;

    private static string? GetOptionalString(JsonElement el, string name) =>
        el.TryGetProperty(name, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static decimal GetDecimal(JsonElement el, string name)
    {
        if (!el.TryGetProperty(name, out var prop) || prop.ValueKind != JsonValueKind.Number)
            return 0m;
        return prop.GetDecimal();
    }

    private static decimal GetRequiredFiniteDecimal(
        JsonElement el,
        string name,
        string prefix,
        string label)
    {
        if (!el.TryGetProperty(name, out var prop) ||
            prop.ValueKind != JsonValueKind.Number)
        {
            throw new InvalidOperationException($"{prefix}:{label} must be a valid number");
        }

        var value = prop.GetDecimal();
        return value;
    }
}
