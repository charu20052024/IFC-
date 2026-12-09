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
        string unit = "kg",
        bool expiryTracking = false)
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
            ["expiryTracking"] = expiryTracking,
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

    public void SharedDatabase_CreatesExpectedSchemaAndMigrations_IncludingStockTables()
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
            AssertTrue(tables.Contains("stock_movements"), "stock_movements exists");
            AssertTrue(tables.Contains("stock_balances"), "stock_balances exists");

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

    public void Confirm_UpdatesStatusRecordsMovementsAndComputesWeightedAverageBalances()
    {
        string draft1Id;
        string tomatoId;
        string milkId;

        using (var db1 = new SqliteDatabase(_dbPath))
        {
            var products = new ProductStore(db1);
            var purchases = new PurchaseStore(db1);

            tomatoId = SaveSampleProduct(products, "Tomato", "Vegetables", "kg")["id"]!.GetValue<string>();
            milkId = SaveSampleProduct(products, "Fresh Milk", "Dairy", "litre", expiryTracking: true)["id"]!.GetValue<string>();
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));

            var draft1 = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-101", "2026-12-08", "2026-12-08", "PO-1", "Morning lot", "exclusive", 0,
                [
                    new PurchaseLineInput(tomatoId, 2_000_000, 2_000_000, 6_000, 0, "B1", ""),
                    new PurchaseLineInput(milkId, 5_000_000, 5_000_000, 4_000, 50_000, "M1", "2026-12-20"),
                ]));
            draft1Id = draft1.Id;

            var confirmed1 = purchases.Confirm(draft1.Id);
            AssertEqual("received", confirmed1.Status, "Status changed to received");
            AssertTrue(!string.IsNullOrWhiteSpace(confirmed1.ConfirmedAt), "ConfirmedAt recorded");

            var movs = purchases.ListMovements(sourceDocumentId: draft1.Id);
            AssertEqual(2, movs.Count, "Two inbound movements recorded");
            AssertEqual("inbound", movs[0].MovementType, "Movement type is inbound");
            AssertEqual("purchase_receipt", movs[0].SourceType, "Source type recorded");
            AssertEqual(draft1.Items[0].Id, movs[0].SourceLineId, "Source line linked");
            AssertEqual(2_000_000L, movs[0].SignedQtyMicros, "Tomato positive quantity");
            AssertEqual(6_000L, movs[0].UnitCostPaise, "Tomato unit cost snapshot");
            AssertEqual(5_000_000L, movs[1].SignedQtyMicros, "Milk positive quantity");

            // Confirm second receipt for same Tomato batch B1 at ₹90.00/kg -> weighted avg = (2*60 + 1*90)/3 = ₹70.00
            var draft2 = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-102", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 1_000_000, 1_000_000, 9_000, 0, "B1", "")]));
            purchases.Confirm(draft2.Id);
        }

        using (var db2 = new SqliteDatabase(_dbPath))
        {
            _ = new ProductStore(db2);
            var purchases2 = new PurchaseStore(db2);

            var persisted = purchases2.Get(draft1Id);
            AssertEqual("received", persisted!.Status, "Received status persists after reopen");
            AssertTrue(persisted.ConfirmedAt is not null, "ConfirmedAt persists after reopen");

            var tomatoBal = purchases2.ListBalances(tomatoId);
            AssertEqual(1, tomatoBal.Count, "Single batch balance row for Tomato B1");
            AssertEqual(3_000_000L, tomatoBal[0].QuantityMicros, "Tomato total quantity updated");
            AssertEqual(7_000L, tomatoBal[0].AvgUnitCostPaise, "Weighted-average unit cost exact");

            var milkBal = purchases2.ListBalances(milkId);
            AssertEqual(1, milkBal.Count, "Single balance row for Milk");
            AssertEqual(5_000_000L, milkBal[0].QuantityMicros, "Milk quantity");
            AssertEqual("M1", milkBal[0].BatchNumber, "Milk batch");
            AssertEqual("2026-12-20", milkBal[0].ExpiryDate, "Milk expiry");
        }
    }

    public void Confirm_RejectsDuplicateOrCancelledConfirmationWithoutDoublePosting()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var tomatoId = SaveSampleProduct(products, "Tomato")["id"]!.GetValue<string>();
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));

            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-201", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 2_000_000, 2_000_000, 6_000, 0)]));

            purchases.Confirm(draft.Id);

            var dupEx = AssertThrowsInvalidOp(() => purchases.Confirm(draft.Id), "Duplicate confirmation");
            AssertTrue(dupEx.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Duplicate confirm error code");

            var editEx = AssertThrowsInvalidOp(() =>
                purchases.SaveDraft(new PurchaseDraftInput(
                    draft.Id, sup.Id, "INV-201-EDIT", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                    [new PurchaseLineInput(tomatoId, 2_000_000, 2_000_000, 6_000, 0)])),
                "Edit confirmed receipt");
            AssertTrue(editEx.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Edit after confirm blocked");

            var cancelEx = AssertThrowsInvalidOp(() => purchases.CancelDraft(draft.Id), "Cancel confirmed receipt");
            AssertTrue(cancelEx.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Cancel after confirm blocked");

            AssertEqual(1, purchases.ListMovements(tomatoId).Count, "No duplicate movement created");
            AssertEqual(2_000_000L, purchases.ListBalances(tomatoId)[0].QuantityMicros, "Stock balance unchanged");

            var cancelled = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-202", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 1_000_000, 1_000_000, 6_000, 0)]));
            purchases.CancelDraft(cancelled.Id);

            var cancelledConfirmEx = AssertThrowsInvalidOp(() => purchases.Confirm(cancelled.Id), "Confirm cancelled receipt");
            AssertTrue(cancelledConfirmEx.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Cancelled confirm rejected");

            var missingEx = AssertThrowsInvalidOp(() => purchases.Confirm("missing-id"), "Confirm missing receipt");
            AssertEqual("RECEIPT_NOT_FOUND", missingEx.Message, "Missing confirm rejected");
        }
    }

    public void Confirm_RejectsInvalidDraftsWithoutPartialUpdates()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var tomatoId = SaveSampleProduct(products, "Tomato")["id"]!.GetValue<string>();
            var milkId = SaveSampleProduct(products, "Fresh Milk", "Dairy", "litre", expiryTracking: true)["id"]!.GetValue<string>();
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));

            // 1. Missing supplier invoice number
            var noInvoice = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 2_000_000, 2_000_000, 6_000, 0)]));
            var invEx = AssertThrowsInvalidOp(() => purchases.Confirm(noInvoice.Id), "Blank invoice on confirm");
            AssertTrue(invEx.Message.StartsWith("INVALID_INVOICE_NO:", StringComparison.Ordinal), "Blank invoice rejected");

            // 2. Zero received quantity
            var zeroQty = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-ZERO", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 2_000_000, 0, 6_000, 0)]));
            var qtyEx = AssertThrowsInvalidOp(() => purchases.Confirm(zeroQty.Id), "Zero received qty on confirm");
            AssertTrue(qtyEx.Message.StartsWith("INVALID_QUANTITY:", StringComparison.Ordinal), "Zero qty rejected");

            // 3. Expiry-tracked product missing expiry date (multi-line: line 1 healthy, line 2 invalid)
            var missingExpiry = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-EXP", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [
                    new PurchaseLineInput(tomatoId, 2_000_000, 2_000_000, 6_000, 0),
                    new PurchaseLineInput(milkId, 1_000_000, 1_000_000, 4_000, 0, "M1", ""),
                ]));
            var expEx = AssertThrowsInvalidOp(() => purchases.Confirm(missingExpiry.Id), "Missing expiry on tracked product");
            AssertTrue(expEx.Message.StartsWith("INVALID_EXPIRY_DATE:", StringComparison.Ordinal), "Missing expiry rejected");

            // 4. Persisted discount exceeding subtotal rejected on confirmation
            var excessiveDiscount = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-DISC", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [new PurchaseLineInput(tomatoId, 1_000_000, 1_000_000, 6_000, 0)]));
            db.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText = "UPDATE purchases SET discount_paise = 50000 WHERE id = $id;";
                cmd.Parameters.AddWithValue("$id", excessiveDiscount.Id);
                cmd.ExecuteNonQuery();
            });
            var discEx = AssertThrowsInvalidOp(() => purchases.Confirm(excessiveDiscount.Id), "Discount exceeding subtotal");
            AssertTrue(discEx.Message.StartsWith("INVALID_DISCOUNT:", StringComparison.Ordinal), "Excessive discount rejected");

            AssertEqual("draft", purchases.Get(noInvoice.Id)!.Status, "No-invoice stays draft");
            AssertEqual("draft", purchases.Get(zeroQty.Id)!.Status, "Zero-qty stays draft");
            AssertEqual("draft", purchases.Get(missingExpiry.Id)!.Status, "Missing-expiry stays draft");
            AssertEqual("draft", purchases.Get(excessiveDiscount.Id)!.Status, "Excessive-discount stays draft");
            AssertEqual(0, purchases.ListMovements().Count, "No stock movements inserted");
            AssertEqual(0, purchases.ListBalances().Count, "No stock balances created");
        }
    }

    public void Confirm_RollsBackReceiptStatusAndEarlierMovements_WhenLaterSqlWriteFails()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var tomatoId = SaveSampleProduct(products, "Tomato")["id"]!.GetValue<string>();
            var onionId = SaveSampleProduct(products, "Onion")["id"]!.GetValue<string>();
            var sup = purchases.SaveSupplier(new SupplierInput(null, "GVF", "Green Valley Farms"));

            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, sup.Id, "INV-ROLLBACK", "2026-12-08", "2026-12-08", "", "", "exclusive", 0,
                [
                    new PurchaseLineInput(tomatoId, 2_000_000, 2_000_000, 6_000, 0),
                    new PurchaseLineInput(onionId, 3_000_000, 3_000_000, 4_000, 0),
                ]));

            // Inject a pre-existing movement with line 2's unique identity so line 1 succeeds inside
            // Confirm's SQLite transaction and line 2 fails on UNIQUE constraint -> full rollback expected.
            var conflictingLineId = draft.Items[1].Id;
            db.Write((conn, tx) =>
            {
                using var cmd = conn.CreateCommand();
                cmd.Transaction = tx;
                cmd.CommandText =
                    """
                    INSERT INTO stock_movements (
                      id, movement_type, product_id, product_name, sku, unit,
                      signed_qty_micros, batch_number, expiry_date, unit_cost_paise, total_value_paise,
                      source_type, source_document_id, source_line_id, reason, created_at
                    ) VALUES (
                      'mov-conflict', 'inbound', $pid, 'Onion', 'VEG002', 'kg',
                      1000000, '', '', 4000, 4000,
                      'purchase_receipt', 'other-doc', $lineId, 'Injected conflict', '2026-12-08T00:00:00Z'
                    );
                    """;
                cmd.Parameters.AddWithValue("$pid", onionId);
                cmd.Parameters.AddWithValue("$lineId", conflictingLineId);
                cmd.ExecuteNonQuery();
            });

            var sqliteFailed = false;
            try
            {
                purchases.Confirm(draft.Id);
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                sqliteFailed = true;
            }

            AssertTrue(sqliteFailed, "Expected SQLite constraint failure on second line");

            var after = purchases.Get(draft.Id)!;
            AssertEqual("draft", after.Status, "Receipt status rolled back to draft");
            AssertTrue(after.ConfirmedAt is null, "ConfirmedAt rolled back to null");
            AssertEqual(0, purchases.ListMovements(sourceDocumentId: draft.Id).Count, "Line 1 movement rolled back");
            AssertEqual(0, purchases.ListBalances(tomatoId).Count, "Line 1 stock balance rolled back");
        }
    }
}
