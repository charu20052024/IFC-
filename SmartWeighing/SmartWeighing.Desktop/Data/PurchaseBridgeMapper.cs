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
                      active.ValueKind != JsonValueKind.False);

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
            Items: items);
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
        };
    }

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
}
