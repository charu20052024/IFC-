using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Dispatches WebView2 bridge operations for opening-stock inventory actions
/// against the shared desktop SQLite stores.
/// </summary>
public static class InventoryBridgeDispatcher
{
    public static object Dispatch(
        string type,
        JsonElement payload,
        ProductStore products,
        PurchaseStore purchases)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(purchases);

        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        return type switch
        {
            "inventory.postOpeningStock" => PostOpeningStock(payload, products, purchases),
            "inventory.listOpeningMovements" => ListOpeningMovements(payload, purchases),
            _ => throw new InvalidOperationException($"Unknown method {type}"),
        };
    }

    private static object PostOpeningStock(
        JsonElement payload,
        ProductStore products,
        PurchaseStore purchases)
    {
        var inputEl = payload.TryGetProperty("openingStock", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing openingStock payload");

        var input = PurchaseBridgeMapper.ParseOpeningStockInput(inputEl);
        var result = purchases.PostOpeningStock(input);
        var updatedProduct = products.Get(result.Movement.ProductId);
        var productCurrentStock = updatedProduct?["currentStock"]?.GetValue<decimal>()
            ?? (decimal)result.Balance.QuantityMicros / PurchaseStore.QtyMicrosPerUnit;

        return PurchaseBridgeMapper.ToOpeningStockResultDto(result, productCurrentStock);
    }

    private static object ListOpeningMovements(JsonElement payload, PurchaseStore purchases)
    {
        string? productId = payload.TryGetProperty("productId", out var pid) &&
                            pid.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(pid.GetString())
            ? pid.GetString()!.Trim()
            : null;

        var limit = 50;
        if (payload.TryGetProperty("limit", out var lim) &&
            lim.ValueKind == JsonValueKind.Number &&
            lim.TryGetInt32(out var parsedLimit) &&
            parsedLimit > 0 &&
            parsedLimit <= 200)
        {
            limit = parsedLimit;
        }

        var movements = purchases.ListMovements(productId: productId)
            .Where(m => string.Equals(m.MovementType, "opening", StringComparison.Ordinal))
            .Reverse()
            .Take(limit)
            .Select(PurchaseBridgeMapper.ToStockMovementDto)
            .ToList();

        return new { movements };
    }
}
