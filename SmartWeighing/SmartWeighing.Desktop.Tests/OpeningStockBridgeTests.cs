using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class OpeningStockBridgeTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public OpeningStockBridgeTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-opening-bridge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-weighpos.db");
    }

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_tempDir))
                Directory.Delete(_tempDir, recursive: true);
        }
        catch
        {
            // Ignore temp cleanup locks on Windows.
        }
    }

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    private static JsonObject SerializeToNode(object dto) =>
        JsonNode.Parse(JsonSerializer.Serialize(dto))!.AsObject();

    public void Dispatch_PostsOpeningStockAndHandlesRpcRetryIdempotently()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);

        var prodId = products.Save(new JsonObject
        {
            ["nameEn"] = "Yogurt",
            ["shortLabel"] = "YOGURT",
            ["category"] = "Dairy",
            ["sellMode"] = "weight",
            ["unit"] = "litre",
            ["purchaseCost"] = 45.0,
            ["sellingPrice"] = 70.0,
            ["isActive"] = true,
            ["batchTracking"] = true,
            ["expiryTracking"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        })["id"]!.GetValue<string>();

        using var doc1 = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            requestId = "rpc-call-1",
            openingStock = new
            {
                requestId = "open-bridge-1",
                productId = prodId,
                quantity = 2.5m,
                unitCost = 45.5m,
                reason = "Initial count",
                batchNumber = "LOT-9",
                expiryDate = "2020-01-10",
                sourceDocumentId = "SHEET-1",
            },
        }));

        var res1 = SerializeToNode(
            InventoryBridgeDispatcher.Dispatch("inventory.postOpeningStock", doc1.RootElement, products, purchases));

        AssertTrue(!res1["alreadyPosted"]!.GetValue<bool>(), "Initial post sets alreadyPosted=false");
        AssertEqual(2.5m, res1["productCurrentStock"]!.GetValue<decimal>(), "Product currentStock updated in result");
        AssertEqual(2.5m, res1["balance"]!["quantity"]!.GetValue<decimal>(), "Balance qty matches");
        AssertEqual(45.5m, res1["balance"]!["avgUnitCost"]!.GetValue<decimal>(), "Balance avg cost matches");
        AssertEqual(113.75m, res1["movement"]!["totalValue"]!.GetValue<decimal>(), "Movement total value exact");

        // Retry with DIFFERENT outer callDotnet RPC requestId, SAME openingStock.requestId
        using var docRetry = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            requestId = "rpc-call-2",
            openingStock = new
            {
                requestId = "open-bridge-1",
                productId = prodId,
                quantity = 2.5m,
                unitCost = 45.5m,
                reason = "Initial count",
                batchNumber = "LOT-9",
                expiryDate = "2020-01-10",
                sourceDocumentId = "SHEET-1",
            },
        }));

        var resRetry = SerializeToNode(
            InventoryBridgeDispatcher.Dispatch("inventory.postOpeningStock", docRetry.RootElement, products, purchases));

        AssertTrue(resRetry["alreadyPosted"]!.GetValue<bool>(), "Retry with different RPC ID is still idempotent");
        AssertEqual(res1["movement"]!["id"]!.GetValue<string>(), resRetry["movement"]!["id"]!.GetValue<string>(), "Original movement ID returned");
        AssertEqual(2.5m, resRetry["productCurrentStock"]!.GetValue<decimal>(), "Stock not double-credited");
        AssertEqual(2.5m, products.Get(prodId)!["currentStock"]!.GetValue<decimal>(), "ProductStore currentStock unchanged");
    }

    public void Dispatch_RejectsMismatchedRequestIdAndNonNumericFields_AndFiltersOpeningMovements()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);

        var prodId = products.Save(new JsonObject
        {
            ["nameEn"] = "Tomato",
            ["shortLabel"] = "TOMATO",
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 60.0,
            ["isActive"] = true,
            ["batchTracking"] = false,
            ["expiryTracking"] = false,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        })["id"]!.GetValue<string>();

        // Also record a confirmed purchase receipt so listOpeningMovements proves it excludes 'inbound' rows.
        var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));
        var receipt = purchases.SaveDraft(new PurchaseDraftInput(
            null, sup.Id, "INV-1", "2026-12-09", "2026-12-09", "", "", "exclusive", 0,
            [new PurchaseLineInput(prodId, 1_000_000, 1_000_000, 3_500, 0)]));
        purchases.Confirm(receipt.Id);

        using var validDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            requestId = "rpc-1",
            openingStock = new
            {
                requestId = "open-bridge-t1",
                productId = prodId,
                quantity = 4m,
                unitCost = 30m,
                reason = "Opening bin",
            },
        }));
        InventoryBridgeDispatcher.Dispatch("inventory.postOpeningStock", validDoc.RootElement, products, purchases);

        using var conflictDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
        {
            requestId = "rpc-2",
            openingStock = new
            {
                requestId = "open-bridge-t1",
                productId = prodId,
                quantity = 9m,
                unitCost = 30m,
                reason = "Opening bin",
            },
        }));
        var conflictHit = false;
        try
        {
            InventoryBridgeDispatcher.Dispatch("inventory.postOpeningStock", conflictDoc.RootElement, products, purchases);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("CONFLICT_REQUEST_ID:", StringComparison.Ordinal))
        {
            conflictHit = true;
        }
        AssertTrue(conflictHit, "Mismatched bridge retry raises CONFLICT_REQUEST_ID");

        using var badCostDoc = JsonDocument.Parse("""{"requestId":"rpc-3","openingStock":{"requestId":"open-bad","productId":"x","quantity":1,"unitCost":"abc","reason":"Test"}}""");
        var badCostHit = false;
        try
        {
            InventoryBridgeDispatcher.Dispatch("inventory.postOpeningStock", badCostDoc.RootElement, products, purchases);
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith("INVALID_COST:", StringComparison.Ordinal))
        {
            badCostHit = true;
        }
        AssertTrue(badCostHit, "Non-numeric unitCost rejected cleanly");

        using var listDoc = JsonDocument.Parse("{}");
        var listed = SerializeToNode(
            InventoryBridgeDispatcher.Dispatch("inventory.listOpeningMovements", listDoc.RootElement, products, purchases));
        var movements = listed["movements"]!.AsArray();
        AssertEqual(1, movements.Count, "Only opening movement returned (inbound excluded)");
        AssertEqual("opening", movements[0]!["movementType"]!.GetValue<string>(), "Movement type is opening");
        AssertEqual(4m, movements[0]!["quantity"]!.GetValue<decimal>(), "Opening qty matches");
        AssertEqual(5m, products.Get(prodId)!["currentStock"]!.GetValue<decimal>(), "Combined physical ledger stock equals 1 + 4");
    }
}
