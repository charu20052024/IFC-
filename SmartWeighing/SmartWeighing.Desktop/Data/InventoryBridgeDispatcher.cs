using System.Globalization;
using System.Text.Json;

namespace SmartWeighing.Desktop.Data;

/// <summary>
/// Dispatches WebView2 bridge operations for opening-stock, wastage, stock adjustments,
/// and lot balance queries against the shared desktop SQLite stores.
/// </summary>
public static class InventoryBridgeDispatcher
{
    public static object Dispatch(
        string type,
        JsonElement payload,
        ProductStore products,
        PurchaseStore purchases,
        AuthenticatedActor? actor = null)
    {
        ArgumentNullException.ThrowIfNull(products);
        ArgumentNullException.ThrowIfNull(purchases);

        if (payload.ValueKind != JsonValueKind.Object)
            throw new InvalidOperationException("Message payload must be a JSON object.");

        return type switch
        {
            "inventory.postOpeningStock" => PostOpeningStock(payload, products, purchases, actor),
            "inventory.listOpeningMovements" => ListOpeningMovements(payload, purchases),
            "inventory.postAdjustment" => PostStockAdjustment(payload, products, purchases, actor),
            "inventory.listMovements" => ListMovements(payload, purchases),
            "inventory.listBalances" => ListBalances(payload, purchases),
            _ => throw new InvalidOperationException($"Unknown method {type}"),
        };
    }

    private static object PostOpeningStock(
        JsonElement payload,
        ProductStore products,
        PurchaseStore purchases,
        AuthenticatedActor? actor)
    {
        var inputEl = payload.TryGetProperty("openingStock", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing openingStock payload");

        var input = PurchaseBridgeMapper.ParseOpeningStockInput(inputEl);
        var result = purchases.PostOpeningStock(input, actor);
        var updatedProduct = products.Get(result.Movement.ProductId);
        var productCurrentStock = updatedProduct?["currentStock"]?.GetValue<decimal>()
            ?? (decimal)result.Balance.QuantityMicros / PurchaseStore.QtyMicrosPerUnit;
        var productSellableStock = updatedProduct?["sellableStock"]?.GetValue<decimal>() ?? productCurrentStock;
        var productExpiredStock = updatedProduct?["expiredStock"]?.GetValue<decimal>() ?? 0m;

        return PurchaseBridgeMapper.ToOpeningStockResultDto(
            result,
            productCurrentStock,
            productSellableStock,
            productExpiredStock);
    }

    private static object PostStockAdjustment(
        JsonElement payload,
        ProductStore products,
        PurchaseStore purchases,
        AuthenticatedActor? actor)
    {
        var inputEl = payload.TryGetProperty("adjustment", out var nested) &&
                      nested.ValueKind == JsonValueKind.Object
            ? nested
            : throw new InvalidOperationException("Missing adjustment payload");

        var input = PurchaseBridgeMapper.ParseStockAdjustmentInput(inputEl);
        var result = purchases.PostStockAdjustment(input, actor);
        var updatedProduct = products.Get(result.Movement.ProductId);
        var productCurrentStock = updatedProduct?["currentStock"]?.GetValue<decimal>() ?? 0m;
        var productSellableStock = updatedProduct?["sellableStock"]?.GetValue<decimal>() ?? productCurrentStock;
        var productExpiredStock = updatedProduct?["expiredStock"]?.GetValue<decimal>() ?? 0m;

        return PurchaseBridgeMapper.ToStockAdjustmentResultDto(
            result,
            productCurrentStock,
            productSellableStock,
            productExpiredStock);
    }

    private static object ListOpeningMovements(JsonElement payload, PurchaseStore purchases)
    {
        string? productId = payload.TryGetProperty("productId", out var pid) &&
                            pid.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(pid.GetString())
            ? pid.GetString()!.Trim()
            : null;

        var limit = ReadLimit(payload);
        var movements = purchases.ListMovements(productId: productId)
            .Where(m => string.Equals(m.MovementType, "opening", StringComparison.Ordinal))
            .Reverse()
            .Take(limit)
            .Select(PurchaseBridgeMapper.ToStockMovementDto)
            .ToList();

        return new { movements };
    }

    private static object ListMovements(JsonElement payload, PurchaseStore purchases)
    {
        string? productId = payload.TryGetProperty("productId", out var pid) &&
                            pid.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(pid.GetString())
            ? pid.GetString()!.Trim()
            : null;

        var types = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (payload.TryGetProperty("movementTypes", out var arr) && arr.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in arr.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String && !string.IsNullOrWhiteSpace(item.GetString()))
                    types.Add(item.GetString()!.Trim());
            }
        }

        var limit = ReadLimit(payload);
        var query = purchases.ListMovements(productId: productId).AsEnumerable();
        if (types.Count > 0)
            query = query.Where(m => types.Contains(m.MovementType));

        var movements = query
            .Reverse()
            .Take(limit)
            .Select(PurchaseBridgeMapper.ToStockMovementDto)
            .ToList();

        return new { movements };
    }

    private static object ListBalances(JsonElement payload, PurchaseStore purchases)
    {
        string? productId = payload.TryGetProperty("productId", out var pid) &&
                            pid.ValueKind == JsonValueKind.String &&
                            !string.IsNullOrWhiteSpace(pid.GetString())
            ? pid.GetString()!.Trim()
            : null;

        var includeZero = payload.TryGetProperty("includeZero", out var iz) &&
                          iz.ValueKind == JsonValueKind.True;

        var today = DateOnly.FromDateTime(DateTime.Now);
        var balances = purchases.ListBalances(productId: productId)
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

        return new { balances };
    }

    private static int ReadLimit(JsonElement payload)
    {
        var limit = 50;
        if (payload.TryGetProperty("limit", out var lim) &&
            lim.ValueKind == JsonValueKind.Number &&
            lim.TryGetInt32(out var parsedLimit) &&
            parsedLimit is > 0 and <= 200)
        {
            limit = parsedLimit;
        }
        return limit;
    }
}
