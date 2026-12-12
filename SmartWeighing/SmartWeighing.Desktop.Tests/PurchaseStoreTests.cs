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
        bool expiryTracking = false,
        bool batchTracking = false)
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
            ["batchTracking"] = batchTracking,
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

    public void PostOpeningStock_PostsMovementUpdatesBalanceAndProjectsProductCurrentStock()
    {
        string tomatoId;
        string zeroCostId;

        using (var db1 = new SqliteDatabase(_dbPath))
        {
            var products = new ProductStore(db1);
            var purchases = new PurchaseStore(db1);

            tomatoId = SaveSampleProduct(products, "Tomato", "Vegetables", "kg")["id"]!.GetValue<string>();
            zeroCostId = SaveSampleProduct(products, "Coriander", "Herbs", "kg")["id"]!.GetValue<string>();

            var res = purchases.PostOpeningStock(new OpeningStockInput(
                RequestId: "open-req-1",
                ProductId: tomatoId,
                QuantityMicros: 2_500_000,
                UnitCostPaise: 6_000,
                Reason: "Initial store count"));

            AssertTrue(!res.AlreadyPosted, "First post is not marked as already posted");
            AssertEqual("opening", res.Movement.MovementType, "Movement type is opening");
            AssertEqual("opening_stock", res.Movement.SourceType, "Source type is opening_stock");
            AssertEqual("open-req-1", res.Movement.SourceLineId, "RequestId recorded in source_line_id");
            AssertEqual(2_500_000L, res.Movement.SignedQtyMicros, "Positive opening qty recorded");
            AssertEqual(6_000L, res.Movement.UnitCostPaise, "Unit cost paise recorded");
            AssertEqual(15_000L, res.Movement.TotalValuePaise, "Total value paise computed exactly");
            AssertEqual("Initial store count", res.Movement.Reason, "Reason recorded");
            AssertEqual(2_500_000L, res.Balance.QuantityMicros, "Balance qty updated");
            AssertEqual(6_000L, res.Balance.AvgUnitCostPaise, "Balance avg cost updated");

            var zeroRes = purchases.PostOpeningStock(new OpeningStockInput(
                RequestId: "open-req-zero",
                ProductId: zeroCostId,
                QuantityMicros: 1_000_000,
                UnitCostPaise: 0,
                Reason: "Free sample stock"));
            AssertEqual(0L, zeroRes.Movement.UnitCostPaise, "Zero unit cost allowed");
            AssertEqual(0L, zeroRes.Balance.AvgUnitCostPaise, "Zero avg unit cost allowed");
        }

        using (var db2 = new SqliteDatabase(_dbPath))
        {
            var products2 = new ProductStore(db2);
            var purchases2 = new PurchaseStore(db2);

            var tomato = products2.Get(tomatoId)!;
            AssertEqual(2.5m, tomato["currentStock"]!.GetValue<decimal>(), "Product currentStock projects opening ledger stock");

            var listed = products2.List().First(p => p["id"]!.GetValue<string>() == tomatoId);
            AssertEqual(2.5m, listed["currentStock"]!.GetValue<decimal>(), "List() also projects opening ledger stock");

            var movs = purchases2.ListMovements(tomatoId);
            AssertEqual(1, movs.Count, "Single opening movement persisted across reopen");
        }
    }

    public void PostOpeningStock_EnforcesBatchAndExpiryTrackingRules_AndAllowsExpiredDates()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var batchTrackedId = SaveSampleProduct(products, "Spice Mix", "Spices", "kg", expiryTracking: false, batchTracking: true)["id"]!.GetValue<string>();
            var plainId = SaveSampleProduct(products, "Onion", "Vegetables", "kg", expiryTracking: false, batchTracking: false)["id"]!.GetValue<string>();
            var expiryTrackedId = SaveSampleProduct(products, "Yogurt", "Dairy", "litre", expiryTracking: true, batchTracking: true)["id"]!.GetValue<string>();

            var missingBatch = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput(
                    "req-batch-missing", batchTrackedId, 1_000_000, 5_000, "Count", BatchNumber: "   ")),
                "Missing batch on batch-tracked product");
            AssertTrue(missingBatch.Message.StartsWith("INVALID_BATCH_NUMBER:", StringComparison.Ordinal), "Missing batch error code");

            var okBatch = purchases.PostOpeningStock(new OpeningStockInput(
                "req-batch-ok", batchTrackedId, 1_000_000, 5_000, "Count", BatchNumber: "  LOT-01  "));
            AssertEqual("LOT-01", okBatch.Movement.BatchNumber, "Batch number trimmed and persisted");

            var normalizedPlain = purchases.PostOpeningStock(new OpeningStockInput(
                "req-plain-norm", plainId, 3_000_000, 2_000, "Count", BatchNumber: "IGNORED-BATCH", ExpiryDate: ""));
            AssertEqual(string.Empty, normalizedPlain.Movement.BatchNumber, "Non-batch-tracked product normalizes batch_number to empty");
            AssertEqual(string.Empty, normalizedPlain.Balance.BatchNumber, "Balance batch_number normalized to empty");

            var badPlainDate = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput(
                    "req-plain-bad-date", plainId, 1_000_000, 2_000, "Count", ExpiryDate: "2026-02-30")),
                "Malformed optional expiry date");
            AssertTrue(badPlainDate.Message.StartsWith("INVALID_EXPIRY_DATE:", StringComparison.Ordinal), "Malformed optional expiry rejected");

            var missingExpiry = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput(
                    "req-exp-missing", expiryTrackedId, 2_000_000, 4_000, "Count", BatchNumber: "Y1", ExpiryDate: "")),
                "Missing expiry on expiry-tracked product");
            AssertTrue(missingExpiry.Message.StartsWith("INVALID_EXPIRY_DATE:", StringComparison.Ordinal), "Missing expiry error code");

            var expiredPhysical = purchases.PostOpeningStock(new OpeningStockInput(
                "req-exp-past", expiryTrackedId, 2_000_000, 4_000, "Physical expired shelf count", BatchNumber: "Y1", ExpiryDate: "2020-01-15"));
            AssertEqual("2020-01-15", expiredPhysical.Movement.ExpiryDate, "Expired date allowed for physical opening stock");

            var yogurt = products.Get(expiryTrackedId)!;
            AssertEqual(2m, yogurt["currentStock"]!.GetValue<decimal>(), "currentStock includes expired physical stock");
        }
    }

    public void PostOpeningStock_AccumulatesMultipleEntriesOnSameLot_WithWeightedAverageCost()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var tomatoId = SaveSampleProduct(products, "Tomato", "Vegetables", "kg", batchTracking: true)["id"]!.GetValue<string>();

            purchases.PostOpeningStock(new OpeningStockInput(
                "req-lot-1", tomatoId, 2_000_000, 6_000, "Shelf A count", BatchNumber: "B1"));

            var second = purchases.PostOpeningStock(new OpeningStockInput(
                "req-lot-2", tomatoId, 1_000_000, 9_000, "Backroom B1 count", BatchNumber: "B1"));

            AssertEqual(3_000_000L, second.Balance.QuantityMicros, "Accumulated qty on same lot");
            AssertEqual(7_000L, second.Balance.AvgUnitCostPaise, "Weighted average (2*6000 + 1*9000)/3 = 7000");

            // Add 1 kg at 0 paise -> (3*7000 + 1*0)/4 = 5250 paise
            var third = purchases.PostOpeningStock(new OpeningStockInput(
                "req-lot-3", tomatoId, 1_000_000, 0, "Zero-cost bonus lot", BatchNumber: "B1"));

            AssertEqual(4_000_000L, third.Balance.QuantityMicros, "Accumulated qty after zero-cost entry");
            AssertEqual(5_250L, third.Balance.AvgUnitCostPaise, "Weighted average blends zero cost correctly");
            AssertEqual(3, purchases.ListMovements(tomatoId).Count, "Three distinct opening movements recorded");
            AssertEqual(4m, products.Get(tomatoId)!["currentStock"]!.GetValue<decimal>(), "Projected total physical stock matches");
        }
    }

    public void PostOpeningStock_RetriesWithSameRequestId_ReturnIdempotentlyWithoutDoubleCrediting()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var spiceId = SaveSampleProduct(products, "Spice Mix", "Spices", "kg", batchTracking: true)["id"]!.GetValue<string>();

            var first = purchases.PostOpeningStock(new OpeningStockInput(
                "req-idemp-1", spiceId, 5_000_000, 4_000, "Go-live count", BatchNumber: "LOT-01"));
            AssertTrue(!first.AlreadyPosted, "Initial call sets AlreadyPosted=false");

            var retry = purchases.PostOpeningStock(new OpeningStockInput(
                "  req-idemp-1  ", spiceId, 5_000_000, 4_000, "  Go-live count  ", BatchNumber: "  LOT-01  "));

            AssertTrue(retry.AlreadyPosted, "Retry sets AlreadyPosted=true");
            AssertEqual(first.Movement.Id, retry.Movement.Id, "Retry returns original movement ID");
            AssertEqual(first.Movement.CreatedAt, retry.Movement.CreatedAt, "Retry returns original timestamp");
            AssertEqual(5_000_000L, retry.Balance.QuantityMicros, "Stock balance not credited twice");
            AssertEqual(4_000L, retry.Balance.AvgUnitCostPaise, "Average cost unchanged on retry");
            AssertEqual(1, purchases.ListMovements(spiceId).Count, "Only one opening movement exists");
            AssertEqual(5m, products.Get(spiceId)!["currentStock"]!.GetValue<decimal>(), "Product currentStock unchanged on retry");
        }
    }

    public void PostOpeningStock_RejectsMismatchedRequestIdReuseWithoutAlteringStock()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var yogurtId = SaveSampleProduct(products, "Yogurt", "Dairy", "litre", expiryTracking: true, batchTracking: true)["id"]!.GetValue<string>();
            var tomatoId = SaveSampleProduct(products, "Tomato", "Vegetables", "kg")["id"]!.GetValue<string>();

            var original = purchases.PostOpeningStock(new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_000, "Initial count",
                BatchNumber: "LOT-1", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-1"));

            void AssertConflict(string label, OpeningStockInput mismatched)
            {
                var ex = AssertThrowsInvalidOp(() => purchases.PostOpeningStock(mismatched), label);
                AssertTrue(ex.Message.StartsWith("CONFLICT_REQUEST_ID:", StringComparison.Ordinal), $"{label} error code");
            }

            AssertConflict("Different existing product", new OpeningStockInput(
                "req-conflict-1", tomatoId, 5_000_000, 4_000, "Initial count", SourceDocumentId: "doc-1"));
            AssertConflict("Different missing product", new OpeningStockInput(
                "req-conflict-1", "missing-prod", 5_000_000, 4_000, "Initial count", SourceDocumentId: "doc-1"));
            AssertConflict("Different quantity", new OpeningStockInput(
                "req-conflict-1", yogurtId, 6_000_000, 4_000, "Initial count",
                BatchNumber: "LOT-1", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-1"));
            AssertConflict("Different unit cost", new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_500, "Initial count",
                BatchNumber: "LOT-1", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-1"));
            AssertConflict("Different batch number", new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_000, "Initial count",
                BatchNumber: "LOT-2", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-1"));
            AssertConflict("Blank batch number mismatch", new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_000, "Initial count",
                BatchNumber: "", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-1"));
            AssertConflict("Different expiry date", new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_000, "Initial count",
                BatchNumber: "LOT-1", ExpiryDate: "2027-02-01", SourceDocumentId: "doc-1"));
            AssertConflict("Different reason", new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_000, "Corrected reason",
                BatchNumber: "LOT-1", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-1"));
            AssertConflict("Different source document", new OpeningStockInput(
                "req-conflict-1", yogurtId, 5_000_000, 4_000, "Initial count",
                BatchNumber: "LOT-1", ExpiryDate: "2027-01-15", SourceDocumentId: "doc-2"));

            var yogurtMovs = purchases.ListMovements(yogurtId);
            AssertEqual(1, yogurtMovs.Count, "Original opening movement preserved");
            AssertEqual(original.Movement.Id, yogurtMovs[0].Id, "Original movement ID unchanged");

            var yogurtBal = purchases.ListBalances(yogurtId);
            AssertEqual(1, yogurtBal.Count, "Single balance row for Yogurt");
            AssertEqual(5_000_000L, yogurtBal[0].QuantityMicros, "Yogurt balance quantity unchanged");
            AssertEqual(4_000L, yogurtBal[0].AvgUnitCostPaise, "Yogurt weighted cost unchanged");

            AssertEqual(0, purchases.ListMovements(tomatoId).Count, "Tomato has no movements");
            AssertEqual(0, purchases.ListBalances(tomatoId).Count, "Tomato has no balances");
            AssertEqual(5m, products.Get(yogurtId)!["currentStock"]!.GetValue<decimal>(), "Yogurt currentStock unchanged");
            AssertEqual(0m, products.Get(tomatoId)!["currentStock"]!.GetValue<decimal>(), "Tomato currentStock remains 0");
        }
    }

    public void PostOpeningStock_RejectsInvalidInputsAndRollsBackTransaction()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var tomatoId = SaveSampleProduct(products, "Tomato", "Vegetables", "kg")["id"]!.GetValue<string>();

            var noReq = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput("  ", tomatoId, 1_000_000, 1_000, "Count")),
                "Blank request ID");
            AssertTrue(noReq.Message.StartsWith("INVALID_REQUEST_ID:", StringComparison.Ordinal), "Blank request ID rejected");

            var noProd = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput("req-bad-prod", "missing-prod", 1_000_000, 1_000, "Count")),
                "Missing product");
            AssertTrue(noProd.Message.StartsWith("PRODUCT_NOT_FOUND:", StringComparison.Ordinal), "Missing product rejected");

            var badQty = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput("req-zero-qty", tomatoId, 0, 1_000, "Count")),
                "Zero quantity");
            AssertTrue(badQty.Message.StartsWith("INVALID_QUANTITY:", StringComparison.Ordinal), "Zero quantity rejected");

            var negCost = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput("req-neg-cost", tomatoId, 1_000_000, -1, "Count")),
                "Negative unit cost");
            AssertTrue(negCost.Message.StartsWith("INVALID_COST:", StringComparison.Ordinal), "Negative cost rejected");

            var noReason = AssertThrowsInvalidOp(() =>
                purchases.PostOpeningStock(new OpeningStockInput("req-no-reason", tomatoId, 1_000_000, 1_000, "  ")),
                "Blank reason");
            AssertTrue(noReason.Message.StartsWith("INVALID_REASON:", StringComparison.Ordinal), "Blank reason rejected");

            // Force SQLite error during stock_balances write after stock_movements insert to prove atomic rollback.
            db.Write((conn, tx) =>
            {
                using var trig = conn.CreateCommand();
                trig.Transaction = tx;
                trig.CommandText =
                    """
                    CREATE TRIGGER trg_fail_balance_insert
                    BEFORE INSERT ON stock_balances
                    BEGIN
                      SELECT RAISE(ABORT, 'simulated balance write failure');
                    END;
                    """;
                trig.ExecuteNonQuery();
            });

            var sqlFailed = false;
            try
            {
                purchases.PostOpeningStock(new OpeningStockInput(
                    "req-sql-rollback", tomatoId, 2_000_000, 5_000, "Trigger rollback check"));
            }
            catch (Microsoft.Data.Sqlite.SqliteException)
            {
                sqlFailed = true;
            }

            AssertTrue(sqlFailed, "Expected SQLite failure from stock_balances trigger");
            AssertEqual(0, purchases.ListMovements(tomatoId).Count, "Opening movement rolled back when balance insert failed");
            AssertEqual(0, purchases.ListBalances(tomatoId).Count, "No stock balance row created");
            AssertEqual(0m, products.Get(tomatoId)!["currentStock"]!.GetValue<decimal>(), "Product currentStock remains 0");
        }
    }

    public void PostStockAdjustment_WritesOffExpiredLotViaWastageAndAppliesCountVarianceWithRollbackAndIdempotency()
    {
        var fixedToday = new DateOnly(2026, 12, 9);
        using var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db, todayProvider: () => fixedToday);
        var purchases = new PurchaseStore(db);

        var curd = products.Save(new JsonObject
        {
            ["nameEn"] = "Curd",
            ["shortLabel"] = "CURD",
            ["category"] = "Dairy",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["sellingPrice"] = 80.0,
            ["batchTracking"] = true,
            ["expiryTracking"] = true,
            ["isActive"] = true,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        var curdId = curd["id"]!.GetValue<string>();

        // Seed 3.000 kg expired lot + 2.000 kg fresh lot
        purchases.PostOpeningStock(new OpeningStockInput("open-exp", curdId, 3_000_000, 4_000, "Expired", "LOT-EXP", "2026-12-01"));
        purchases.PostOpeningStock(new OpeningStockInput("open-ok", curdId, 2_000_000, 4_500, "Fresh", "LOT-OK", "2026-12-20"));

        AssertEqual(5.0m, products.Get(curdId)!["currentStock"]!.GetValue<decimal>(), "Initial physical 5.0");
        AssertEqual(2.0m, products.Get(curdId)!["sellableStock"]!.GetValue<decimal>(), "Initial sellable 2.0");
        AssertEqual(3.0m, products.Get(curdId)!["expiredStock"]!.GetValue<decimal>(), "Initial expired 3.0");

        // 1. Write off 1.500 kg of expired lot via 'wastage' -> preserves LOT-OK sellable 2.0, drops expired to 1.5
        var wast1 = purchases.PostStockAdjustment(new StockAdjustmentInput(
            RequestId: "wast-1",
            MovementType: "wastage",
            ProductId: curdId,
            SignedQtyMicros: -1_500_000,
            UnitCostPaise: 0,
            Reason: "Spoiled expired tubs",
            BatchNumber: "LOT-EXP",
            ExpiryDate: "2026-12-01",
            SourceDocumentId: "WST-001"));
        AssertTrue(!wast1.AlreadyPosted, "First wastage commits");
        AssertEqual("wastage", wast1.Movement.MovementType, "Movement type is wastage");
        AssertEqual(-1_500_000L, wast1.Movement.SignedQtyMicros, "Signed qty negative");
        AssertEqual(4_000L, wast1.Movement.UnitCostPaise, "Deduction uses lot avg unit cost");
        AssertEqual(-6_000L, wast1.Movement.TotalValuePaise, "Deduction value is -60.00");
        AssertEqual(1_500_000L, wast1.Balance.QuantityMicros, "LOT-EXP reduced to 1.5");
        AssertEqual(3.5m, products.Get(curdId)!["currentStock"]!.GetValue<decimal>(), "Physical drops to 3.5");
        AssertEqual(2.0m, products.Get(curdId)!["sellableStock"]!.GetValue<decimal>(), "Sellable remains 2.0");
        AssertEqual(1.5m, products.Get(curdId)!["expiredStock"]!.GetValue<decimal>(), "Expired drops to 1.5");

        // 2. Idempotent retry returns same movement without double-deducting
        var wastRetry = purchases.PostStockAdjustment(new StockAdjustmentInput(
            RequestId: "wast-1",
            MovementType: "wastage",
            ProductId: curdId,
            SignedQtyMicros: -1_500_000,
            UnitCostPaise: 0,
            Reason: "Spoiled expired tubs",
            BatchNumber: "LOT-EXP",
            ExpiryDate: "2026-12-01",
            SourceDocumentId: "WST-001"));
        AssertTrue(wastRetry.AlreadyPosted, "Retry marks AlreadyPosted");
        AssertEqual(1.5m, products.Get(curdId)!["expiredStock"]!.GetValue<decimal>(), "Retry does not double-deduct");

        // 3. Positive 'adjustment' increases LOT-OK weighted-average cost & quantity
        var adjPos = purchases.PostStockAdjustment(new StockAdjustmentInput(
            RequestId: "adj-pos-1",
            MovementType: "adjustment",
            ProductId: curdId,
            SignedQtyMicros: 1_000_000,
            UnitCostPaise: 4_800,
            Reason: "Found extra crate during count",
            BatchNumber: "LOT-OK",
            ExpiryDate: "2026-12-20"));
        AssertTrue(!adjPos.AlreadyPosted, "Positive adjustment commits");
        AssertEqual(3_000_000L, adjPos.Balance.QuantityMicros, "LOT-OK rises to 3.0");
        AssertEqual(4_600L, adjPos.Balance.AvgUnitCostPaise, "Weighted avg updates to (2*4500+1*4800)/3 = 4600");
        AssertEqual(3.0m, products.Get(curdId)!["sellableStock"]!.GetValue<decimal>(), "Sellable rises to 3.0");

        // 4. Rejections: positive wastage, zero quantity, invalid movementType, deduction below zero, missing batch/reason, conflict key
        AssertThrowsPrefix(() => purchases.PostStockAdjustment(new StockAdjustmentInput(
            "bad-pos-wast", "wastage", curdId, 500_000, 0, "Invalid positive wastage", "LOT-OK", "2026-12-20")),
            "INVALID_QUANTITY:");
        AssertThrowsPrefix(() => purchases.PostStockAdjustment(new StockAdjustmentInput(
            "bad-zero", "adjustment", curdId, 0, 0, "Zero qty", "LOT-OK", "2026-12-20")),
            "INVALID_QUANTITY:");
        AssertThrowsPrefix(() => purchases.PostStockAdjustment(new StockAdjustmentInput(
            "bad-type", "inbound", curdId, 500_000, 0, "Disallowed movement type", "LOT-OK", "2026-12-20")),
            "INVALID_MOVEMENT_TYPE:");
        AssertThrowsPrefix(() => purchases.PostStockAdjustment(new StockAdjustmentInput(
            "bad-neg-stock", "wastage", curdId, -2_000_000, 0, "Exceeds 1.5 remaining", "LOT-EXP", "2026-12-01")),
            "INSUFFICIENT_STOCK:");
        AssertThrowsPrefix(() => purchases.PostStockAdjustment(new StockAdjustmentInput(
            "wast-1", "wastage", curdId, -500_000, 0, "Spoiled expired tubs", "LOT-EXP", "2026-12-01", "WST-001")),
            "CONFLICT_REQUEST_ID:");
        AssertThrowsPrefix(() => purchases.PostStockAdjustment(new StockAdjustmentInput(
            "bad-reason", "adjustment", curdId, -100_000, 0, "   ", "LOT-OK", "2026-12-20")),
            "INVALID_REASON:");

        // 5. SQLite trigger rollback on negative update leaves stock_movements and balance untouched
        db.Write((conn, tx) =>
        {
            using var trig = conn.CreateCommand();
            trig.Transaction = tx;
            trig.CommandText =
                """
                CREATE TRIGGER trg_fail_mov_insert
                BEFORE INSERT ON stock_movements
                BEGIN
                  SELECT RAISE(ABORT, 'simulated movement insert failure');
                END;
                """;
            trig.ExecuteNonQuery();
        });
        var rolledBack = false;
        try
        {
            purchases.PostStockAdjustment(new StockAdjustmentInput(
                "adj-trig-fail", "adjustment", curdId, -500_000, 0, "Rollback test", "LOT-OK", "2026-12-20"));
        }
        catch (Microsoft.Data.Sqlite.SqliteException)
        {
            rolledBack = true;
        }
        AssertTrue(rolledBack, "Trigger failure raised SqliteException");
        AssertEqual(3.0m, products.Get(curdId)!["sellableStock"]!.GetValue<decimal>(), "Stock balance rolled back to 3.0 on SQL failure");
    }

    public void PostPurchaseReturn_PartialAndFull_ReturnOriginalLotsWithPaiseValuationAndIdempotency()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var tomatoId = SaveSampleProduct(products, "Tomato", "Vegetables", "kg", batchTracking: true)["id"]!.GetValue<string>();
            var supplier = purchases.SaveSupplier(new SupplierInput(null, "PR-FARM", "Return Farm"));
            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, supplier.Id, "SUP-PR-1", "2026-12-12", "2026-12-12",
                "", "Partial return test", "exclusive", 0,
                [
                    new PurchaseLineInput(
                        tomatoId, 2_000_000, 2_000_000,
                        PurchaseStore.RupeesToPaise(60m), 0,
                        "LOT-PR-1", "")
                ]));
            var received = purchases.Confirm(draft.Id);
            var lineId = received.Items[0].Id;

            var partial = purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-1", received.Id, "Damaged on arrival",
                [new PurchaseReturnLineInput(lineId, 500_000)]));

            AssertTrue(!partial.AlreadyCommitted, "Initial purchase return is committed");
            AssertEqual("PR-0001", partial.ReturnRecord.ReturnNumber, "Purchase return number");
            AssertEqual(500_000L, partial.ReturnRecord.TotalQuantityMicros, "Partial return quantity");
            AssertEqual(3_000L, partial.ReturnRecord.TotalValuePaise, "Partial return value in paise");
            AssertEqual(1, partial.ReturnRecord.MovementIds.Count, "One lot reversal movement");
            AssertEqual(1_500_000L, purchases.ListBalances(tomatoId)[0].QuantityMicros, "Partial return deducts original lot");

            var retry = purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "  purchase-return-1  ", received.ReceiptNumber, "  Damaged on arrival  ",
                [new PurchaseReturnLineInput(lineId, 500_000)]));
            AssertTrue(retry.AlreadyCommitted, "Matching retry is already committed");
            AssertEqual(partial.ReturnRecord.Id, retry.ReturnRecord.Id, "Retry preserves return ID");
            AssertEqual(1_500_000L, purchases.ListBalances(tomatoId)[0].QuantityMicros, "Retry does not deduct twice");

            var full = purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-2", received.Id, "Remaining goods rejected",
                [new PurchaseReturnLineInput(lineId, 1_500_000)]));
            AssertEqual(1_500_000L, full.ReturnRecord.TotalQuantityMicros, "Full remainder return quantity");
            AssertEqual(9_000L, full.ReturnRecord.TotalValuePaise, "Full remainder value in paise");
            AssertEqual(0L, purchases.ListBalances(tomatoId)[0].QuantityMicros, "Full return clears lot");

            var context = purchases.GetPurchaseReturnContext(received.Id)!;
            AssertEqual(2_000_000L, context.TotalReturnedQuantityMicros, "Context records total cumulative returned quantity");
            AssertEqual(12_000L, context.TotalReturnedValuePaise, "Context records total cumulative paise value");
            AssertEqual(0L, context.LineStates[0].ReturnableQtyMicros, "No quantity remains returnable");
        }
    }

    public void PostPurchaseReturn_RejectsOverReturnAndMismatchedIdempotencyWithoutStockMutation()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var onionId = SaveSampleProduct(products, "Onion", "Vegetables", "kg")["id"]!.GetValue<string>();
            var supplier = purchases.SaveSupplier(new SupplierInput(null, "PR-ONION", "Onion Supplier"));
            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, supplier.Id, "SUP-PR-2", "2026-12-12", "2026-12-12",
                "", "Over return test", "exclusive", 0,
                [new PurchaseLineInput(onionId, 1_000_000, 1_000_000, 5_000, 0)]));
            var received = purchases.Confirm(draft.Id);
            var lineId = received.Items[0].Id;

            var over = AssertThrowsInvalidOp(() => purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-over", received.Id, "Too much",
                [new PurchaseReturnLineInput(lineId, 1_000_001)])), "Over received quantity");
            AssertTrue(over.Message.StartsWith("OVER_RETURN:", StringComparison.Ordinal), "Over return rejected");
            AssertEqual(1_000_000L, purchases.ListBalances(onionId)[0].QuantityMicros, "Over return leaves stock intact");

            purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-conflict", received.Id, "Original reason",
                [new PurchaseReturnLineInput(lineId, 100_000)]));
            var conflict = AssertThrowsInvalidOp(() => purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-conflict", received.Id, "Different reason",
                [new PurchaseReturnLineInput(lineId, 100_000)])), "Mismatched idempotency reuse");
            AssertTrue(conflict.Message.StartsWith("CONFLICT_REQUEST_ID:", StringComparison.Ordinal), "Mismatch conflict rejected");
            AssertEqual(900_000L, purchases.ListBalances(onionId)[0].QuantityMicros, "Conflict leaves original return stock change only");
        }
    }

    public void PostPurchaseReturn_RejectsDraftAndInsufficientLotWithoutPartialWrites()
    {
        var (db, products, purchases) = OpenStores();
        using (db)
        {
            var milkId = SaveSampleProduct(products, "Milk", "Dairy", "litre", expiryTracking: true, batchTracking: true)["id"]!.GetValue<string>();
            var supplier = purchases.SaveSupplier(new SupplierInput(null, "PR-MILK", "Milk Supplier"));
            var draft = purchases.SaveDraft(new PurchaseDraftInput(
                null, supplier.Id, "SUP-PR-3", "2026-12-12", "2026-12-12",
                "", "Draft return test", "exclusive", 0,
                [new PurchaseLineInput(milkId, 2_000_000, 2_000_000, 4_000, 0, "LOT-MILK", "2027-01-31")]));

            var draftError = AssertThrowsInvalidOp(() => purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-draft", draft.Id, "Should fail",
                [new PurchaseReturnLineInput(draft.Items[0].Id, 100_000)])), "Draft receipt return");
            AssertTrue(draftError.Message.StartsWith("INVALID_STATUS:", StringComparison.Ordinal), "Draft receipt rejected");

            var received = purchases.Confirm(draft.Id);
            purchases.PostStockAdjustment(new StockAdjustmentInput(
                "return-insufficient-adjustment", "wastage", milkId, -500_000, 4_000,
                "Expired milk removed", "LOT-MILK", "2027-01-31"));

            var insufficient = AssertThrowsInvalidOp(() => purchases.PostPurchaseReturn(new PostPurchaseReturnInput(
                "purchase-return-insufficient", received.Id, "Exceeded remaining lot",
                [new PurchaseReturnLineInput(received.Items[0].Id, 1_600_000)])), "Insufficient lot");
            AssertTrue(insufficient.Message.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal), "Insufficient lot rejected");
            AssertEqual(1_500_000L, purchases.ListBalances(milkId)[0].QuantityMicros, "Failed return leaves adjusted lot unchanged");
        }
    }

    private static void AssertThrowsPrefix(Action act, string expectedPrefix)
    {
        try
        {
            act();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith(expectedPrefix, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException($"Expected InvalidOperationException starting with '{expectedPrefix}'.");
    }
}
