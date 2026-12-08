using System.IO;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class PurchaseStoreTests : IDisposable
{
    private readonly string _tempDir;
    private readonly string _dbPath;

    public PurchaseStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-tests-" + Guid.NewGuid().ToString("N"));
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

    private (SqliteDatabase Db, ProductStore Products, PurchaseStore Purchases) OpenStores()
    {
        var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db);
        var purchases = new PurchaseStore(db);
        return (db, products, purchases);
    }

    private static JsonObject SaveSampleProduct(
        ProductStore products,
        string name,
        string category = "Vegetables",
        string unit = "kg")
    {
        var draft = new JsonObject
        {
            ["nameEn"] = name,
            ["shortLabel"] = name.ToUpperInvariant(),
            ["category"] = category,
            ["sellMode"] = "weight",
            ["unit"] = unit,
            ["sellingPrice"] = 60.0,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        };
        return products.Save(draft);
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

    private static InvalidOperationException AssertThrowsInvalidOp(Action action, string message)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex)
        {
            return ex;
        }
        throw new InvalidOperationException($"Expected InvalidOperationException ({message})");
    }

    public void SharedDatabase_CreatesExpectedSchemaAndMigrations_WithoutStockTables()
    {
        var (db, products, _) = OpenStores();
        using (db)
        {
            var prod = SaveSampleProduct(products, "Tomato");
            AssertTrue(products.Get(prod["id"]!.GetValue<string>()) is not null, "Product saved in shared DB");

            var tables = db.Read(conn =>
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT name FROM sqlite_master WHERE type = 'table';";
                using var r = cmd.ExecuteReader();
                while (r.Read()) set.Add(r.GetString(0));
                return set;
            });

            AssertTrue(tables.Contains("schema_migrations"), "schema_migrations exists");
            AssertTrue(tables.Contains("products"), "products exists");
            AssertTrue(tables.Contains("suppliers"), "suppliers exists");
            AssertTrue(tables.Contains("purchases"), "purchases exists");
            AssertTrue(tables.Contains("purchase_lines"), "purchase_lines exists");
            AssertTrue(!tables.Contains("stock_movements"), "stock_movements absent");
            AssertTrue(!tables.Contains("stock_balances"), "stock_balances absent");

            var fkEnabled = db.Read(conn =>
            {
                using var cmd = conn.CreateCommand();
                cmd.CommandText = "PRAGMA foreign_keys;";
                return Convert.ToInt64(cmd.ExecuteScalar());
            });
            AssertEqual(1L, fkEnabled, "PRAGMA foreign_keys enabled");
        }
    }

    public void SaveSupplier_PersistsAndEnforcesUniqueCode()
    {
        var (db, _, purchases) = OpenStores();
        using (db)
        {
            var created = purchases.SaveSupplier(new SupplierInput(
                Id: null,
                Code: "GVF",
                Name: "Green Valley Farms",
                Gstin: "33AABCG1234F1Z5",
                Phone: "+91 98430 11223",
                City: "Erode"));

            AssertTrue(created.Id.StartsWith("sup-", StringComparison.Ordinal), "Supplier ID prefix");
            AssertEqual("GVF", created.Code, "Supplier code");

            var fetched = purchases.GetSupplier(created.Id);
            AssertTrue(fetched is not null, "Supplier fetched");
            AssertEqual("Green Valley Farms", fetched!.Name, "Supplier name");

            var dupEx = AssertThrowsInvalidOp(() =>
                purchases.SaveSupplier(new SupplierInput(null, "gvf", "Duplicate")),
                "Duplicate supplier code");
            AssertEqual("DUPLICATE_SUPPLIER_CODE", dupEx.Message, "Duplicate error code");
        }
    }

    public void SaveDraft_PersistsExactIntegerPaiseAndReconcilesAcrossReopen()
    {
        string draftId;
        using (var db1 = new SqliteDatabase(_dbPath))
        {
            var products = new ProductStore(db1);
            var purchases = new PurchaseStore(db1);

            var p1 = SaveSampleProduct(products, "Tomato", "Vegetables", "kg");
            var p2 = SaveSampleProduct(products, "Onion", "Vegetables", "kg");
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));

            var saved = purchases.SaveDraft(new PurchaseDraftInput(
                Id: null,
                SupplierId: sup.Id,
                SupplierInvoiceNo: "INV-001",
                InvoiceDate: "2026-12-08",
                ReceivedDate: "2026-12-08",
                PurchaseOrderRef: "PO-10",
                Notes: "Morning batch",
                TaxMode: "exclusive",
                DiscountPaise: PurchaseStore.RupeesToPaise(1.00m),
                Items:
                [
                    new PurchaseLineInput(
                        p1["id"]!.GetValue<string>(),
                        PurchaseStore.QtyToMicros(1.250m),
                        PurchaseStore.QtyToMicros(1.250m),
                        PurchaseStore.RupeesToPaise(60.00m),
                        PurchaseStore.TaxPercentToScaled(5m),
                        "B-01",
                        "2026-12-20"),
                    new PurchaseLineInput(
                        p2["id"]!.GetValue<string>(),
                        PurchaseStore.QtyToMicros(0.333m),
                        PurchaseStore.QtyToMicros(0.333m),
                        PurchaseStore.RupeesToPaise(10.01m),
                        PurchaseStore.TaxPercentToScaled(18m)),
                ]));

            draftId = saved.Id;
            AssertEqual("GRN-0001", saved.ReceiptNumber, "Receipt number");
            AssertEqual("draft", saved.Status, "Draft status");
            AssertEqual(2, saved.Items.Count, "Line count");

            var lineSum = saved.Items.Sum(l => l.LineTotalPaise);
            var lineTaxSum = saved.Items.Sum(l => l.TaxAmountPaise);
            AssertEqual(saved.GrandTotalPaise, lineSum, "Grand total reconciles with line totals");
            AssertEqual(saved.TaxTotalPaise, lineTaxSum, "Tax total reconciles with line tax");
            AssertEqual(saved.SubtotalPaise - saved.DiscountPaise + saved.TaxTotalPaise, saved.GrandTotalPaise, "Exclusive grand total");
        }

        using (var db2 = new SqliteDatabase(_dbPath))
        {
            var products2 = new ProductStore(db2);
            var purchases2 = new PurchaseStore(db2);

            var reloaded = purchases2.Get(draftId);
            AssertTrue(reloaded is not null, "Draft reloads after reopen");
            AssertEqual("GRN-0001", reloaded!.ReceiptNumber, "Reloaded receipt number");
            AssertEqual("Tomato", reloaded.Items[0].ProductName, "Snapshot product name");
            AssertEqual("kg", reloaded.Items[0].Unit, "Snapshot unit");
            AssertEqual(1_250_000L, reloaded.Items[0].ReceivedQtyMicros, "Micro-unit precision");
            AssertEqual(6_000L, reloaded.Items[0].UnitCostPaise, "Integer paise unit cost");
            AssertEqual(1, purchases2.List(new PurchaseFilter(Status: "draft")).Count, "Filter draft list");
            AssertEqual(2, products2.List().Count, "ProductStore intact");
        }
    }

    public void SaveDraft_UpdatesExistingDraftAndSupportsInclusiveTax()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var p1 = SaveSampleProduct(products, "Milk", "Dairy", "litre");
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GDR", "Green Dairy"));

            var created = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(p1["id"]!.GetValue<string>(), 5_000_000, 0, 5000, 50_000)]));

            var updated = purchases.SaveDraft(new PurchaseDraftInput(
                created.Id, sup.Id, "INV-77", "2026-12-08", "2026-12-08", "PO-2", "Updated", "inclusive", 500,
                [new PurchaseLineInput(p1["id"]!.GetValue<string>(), 5_000_000, 5_000_000, 5000, 50_000)]));

            AssertEqual(created.Id, updated.Id, "Same ID on update");
            AssertEqual(created.ReceiptNumber, updated.ReceiptNumber, "Same receipt number on update");
            AssertEqual(created.CreatedAt, updated.CreatedAt, "CreatedAt preserved");
            AssertEqual(25_000L, updated.SubtotalPaise, "Subtotal paise");
            AssertEqual(500L, updated.DiscountPaise, "Discount paise");
            AssertEqual(24_500L, updated.GrandTotalPaise, "Inclusive grand total");
            AssertEqual(updated.GrandTotalPaise, updated.Items.Sum(i => i.LineTotalPaise), "Inclusive reconciliation");
        }
    }

    public void SaveDraft_RejectsInvalidInputsAndRollsBackTransaction()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var p1 = SaveSampleProduct(products, "Rice", "Groceries", "kg");
            var sup = purchases.SaveSupplier(new SupplierInput(null, "RGR", "Royal Grains"));

            AssertThrowsInvalidOp(() =>
                purchases.SaveDraft(new PurchaseDraftInput(
                    null, "missing-sup", "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                    [new PurchaseLineInput(p1["id"]!.GetValue<string>(), 1_000_000, 1_000_000, 1000, 0)])),
                "Unknown supplier");

            AssertThrowsInvalidOp(() =>
                purchases.SaveDraft(new PurchaseDraftInput(
                    null, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                    [new PurchaseLineInput("missing-prod", 1_000_000, 1_000_000, 1000, 0)])),
                "Unknown product");

            AssertThrowsInvalidOp(() =>
                purchases.SaveDraft(new PurchaseDraftInput(
                    null, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", -10,
                    [new PurchaseLineInput(p1["id"]!.GetValue<string>(), 1_000_000, 1_000_000, 1000, 0)])),
                "Negative discount");

            AssertEqual(0, purchases.List().Count, "No partial receipts persisted");
        }
    }

    public void CancelDraft_MarksCancelledAndBlocksFurtherEdits()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var p1 = SaveSampleProduct(products, "Apple", "Fruits", "kg");
            var sup = purchases.SaveSupplier(new SupplierInput(null, "HSO", "Hillside Orchards"));

            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(p1["id"]!.GetValue<string>(), 2_000_000, 2_000_000, 12000, 0)]));

            var cancelled = purchases.CancelDraft(draft.Id);
            AssertEqual("cancelled", cancelled.Status, "Cancelled status");
            AssertTrue(cancelled.CancelledAt is not null, "CancelledAt recorded");

            var editEx = AssertThrowsInvalidOp(() =>
                purchases.SaveDraft(new PurchaseDraftInput(
                    draft.Id, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                    [new PurchaseLineInput(p1["id"]!.GetValue<string>(), 2_000_000, 2_000_000, 12000, 0)])),
                "Edit cancelled draft");
            AssertTrue(editEx.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Edit rejected");

            var recancelEx = AssertThrowsInvalidOp(() =>
                purchases.CancelDraft(draft.Id),
                "Re-cancel draft");
            AssertTrue(recancelEx.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Re-cancel rejected");

            var missingEx = AssertThrowsInvalidOp(() =>
                purchases.CancelDraft("missing-id"),
                "Cancel missing draft");
            AssertEqual("RECEIPT_NOT_FOUND", missingEx.Message, "Missing receipt error");
        }
    }
}
