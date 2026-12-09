using System.IO;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class ProductStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public ProductStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-product-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-products.db");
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

    public void Save_StripsCurrentStockFromStoredJsonAndDefaultsDerivedStockToZero()
    {
        using var db = new SqliteDatabase(_dbPath);
        // Deliberately construct ProductStore before PurchaseStore to verify table readiness.
        var products = new ProductStore(db);

        var saved = products.Save(new JsonObject
        {
            ["nameEn"] = "Tomato",
            ["shortLabel"] = "TOMATO",
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["purchaseCost"] = 45.0,
            ["sellingPrice"] = 60.0,
            ["reorderThreshold"] = 20,
            ["openingStock"] = 100,
            ["currentStock"] = 85,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });

        var id = saved["id"]!.GetValue<string>();
        AssertEqual(0m, saved["currentStock"]!.GetValue<decimal>(), "Save returns zero ledger stock");
        AssertEqual(100, saved["openingStock"]!.GetValue<int>(), "Unrelated openingStock preserved");
        AssertEqual(20, saved["reorderThreshold"]!.GetValue<int>(), "Unrelated reorderThreshold preserved");

        var rawDataJson = db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT data FROM products WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", id);
            return (cmd.ExecuteScalar() as string)!;
        });

        var storedObj = JsonNode.Parse(rawDataJson)!.AsObject();
        AssertTrue(!storedObj.ContainsKey("currentStock"), "products.data does not persist competing currentStock");
        AssertEqual(45.0, storedObj["purchaseCost"]!.GetValue<double>(), "Stored purchaseCost preserved");
        AssertEqual(100, storedObj["openingStock"]!.GetValue<int>(), "Stored openingStock preserved");

        var fetched = products.Get(id)!;
        AssertEqual(0m, fetched["currentStock"]!.GetValue<decimal>(), "Get returns 0 without ledger movements");

        var listed = products.List();
        AssertEqual(1, listed.Count, "List returns one product");
        AssertEqual(0m, listed[0]["currentStock"]!.GetValue<decimal>(), "List returns 0 without ledger movements");
    }

    public void ListAndGet_DeriveCurrentStockFromStockBalancesAcrossBatchesAndEdits()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);

        var created = products.Save(new JsonObject
        {
            ["nameEn"] = "Onion",
            ["shortLabel"] = "ONION",
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 50.0,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var productId = created["id"]!.GetValue<string>();
        var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));

        var draft1 = purchases.SaveDraft(new PurchaseDraftInput(
            null, sup.Id, "INV-S1", "2026-12-09", "2026-12-09", "", "", "exclusive", 0,
            [new PurchaseLineInput(productId, 2_500_000, 2_500_000, 3_000, 0, "B1", "")]));
        purchases.Confirm(draft1.Id);

        var draft2 = purchases.SaveDraft(new PurchaseDraftInput(
            null, sup.Id, "INV-S2", "2026-12-09", "2026-12-09", "", "", "exclusive", 0,
            [new PurchaseLineInput(productId, 1_250_000, 1_250_000, 3_200, 0, "B2", "")]));
        purchases.Confirm(draft2.Id);

        var fetched = products.Get(productId)!;
        AssertEqual(3.75m, fetched["currentStock"]!.GetValue<decimal>(), "Get sums stock_balances across batches");

        var listed = products.List();
        AssertEqual(3.75m, listed[0]["currentStock"]!.GetValue<decimal>(), "List sums stock_balances across batches");

        // Editing the product with a stale currentStock in payload must not overwrite ledger stock or persist currentStock.
        fetched["sellingPrice"] = 55.0;
        fetched["currentStock"] = 999;
        var updated = products.Save(fetched);

        AssertEqual(3.75m, updated["currentStock"]!.GetValue<decimal>(), "Save preserves ledger-derived stock");
        AssertEqual(3.75m, products.Get(productId)!["currentStock"]!.GetValue<decimal>(), "Get still projects 3.75");

        var rawAfterEdit = db.Read(conn =>
        {
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT data FROM products WHERE id = $id;";
            cmd.Parameters.AddWithValue("$id", productId);
            return (cmd.ExecuteScalar() as string)!;
        });
        AssertTrue(!JsonNode.Parse(rawAfterEdit)!.AsObject().ContainsKey("currentStock"), "Edit strips currentStock from products.data");
    }

    public void ListAndGet_OverrideLegacyJsonCurrentStockWithLedgerBalance()
    {
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);

        // Simulate a legacy DB row that still has currentStock: 85 inside products.data.
        const string legacyId = "p-legacy-85";
        var legacyJson = new JsonObject
        {
            ["id"] = legacyId,
            ["internalId"] = "INT-9001",
            ["nameEn"] = "Legacy Tomato",
            ["shortLabel"] = "LEGTOM",
            ["sku"] = "VEG099",
            ["plu"] = "1099",
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 60.0,
            ["isActive"] = true,
            ["currentStock"] = 85,
        }.ToJsonString();

        db.Write((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                INSERT INTO products
                  (id, internal_id, sku, plu, name_en, category, sell_mode, is_active, selling_price, data, created_at, updated_at)
                VALUES
                  ($id, 'INT-9001', 'VEG099', '1099', 'Legacy Tomato', 'Vegetables', 'weight', 1, 60.0, $data, '2026-12-08T00:00:00Z', '2026-12-08T00:00:00Z');
                """;
            cmd.Parameters.AddWithValue("$id", legacyId);
            cmd.Parameters.AddWithValue("$data", legacyJson);
            cmd.ExecuteNonQuery();
        });

        AssertEqual(0m, products.Get(legacyId)!["currentStock"]!.GetValue<decimal>(), "Legacy static JSON stock overridden to 0");
        AssertEqual(0m, products.List()[0]["currentStock"]!.GetValue<decimal>(), "List overrides legacy static JSON stock to 0");

        var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));
        var draft = purchases.SaveDraft(new PurchaseDraftInput(
            null, sup.Id, "INV-LEG", "2026-12-09", "2026-12-09", "", "", "exclusive", 0,
            [new PurchaseLineInput(legacyId, 4_000_000, 4_000_000, 4_500, 0)]));
        purchases.Confirm(draft.Id);

        AssertEqual(4m, products.Get(legacyId)!["currentStock"]!.GetValue<decimal>(), "Legacy product reflects confirmed receipt stock");
    }

    public void ListAndGet_DistinguishSellableAndExpiredStockWhilePreservingPhysicalTotal()
    {
        var fixedToday = new DateOnly(2026, 12, 9);
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db, todayProvider: () => fixedToday);
        var purchases = new PurchaseStore(db);

        var created = products.Save(new JsonObject
        {
            ["nameEn"] = "Curd",
            ["shortLabel"] = "CURD",
            ["category"] = "Dairy",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 80.0,
            ["expiryTracking"] = true,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var id = created["id"]!.GetValue<string>();

        purchases.PostOpeningStock(new OpeningStockInput("exp-lot", id, 2_000_000, 4_000, "Expired count", "B-OLD", "2026-12-01"));
        purchases.PostOpeningStock(new OpeningStockInput("ok-lot", id, 1_500_000, 4_200, "Fresh count", "B-NEW", "2026-12-15"));

        var fetched = products.Get(id)!;
        AssertEqual(3.5m, fetched["currentStock"]!.GetValue<decimal>(), "currentStock stays physical on-hand total");
        AssertEqual(1.5m, fetched["sellableStock"]!.GetValue<decimal>(), "sellableStock excludes expired stock");
        AssertEqual(2.0m, fetched["expiredStock"]!.GetValue<decimal>(), "expiredStock isolates expired lot");

        var listed = products.List();
        AssertEqual(3.5m, listed[0]["currentStock"]!.GetValue<decimal>(), "List physical stock matches");
        AssertEqual(1.5m, listed[0]["sellableStock"]!.GetValue<decimal>(), "List sellable stock matches");
        AssertEqual(2.0m, listed[0]["expiredStock"]!.GetValue<decimal>(), "List expired stock matches");
    }
}
