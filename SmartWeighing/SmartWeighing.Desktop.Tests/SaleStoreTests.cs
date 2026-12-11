using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class SaleStoreTests : IDisposable
{
    private static readonly DateOnly FixedToday = new(2026, 12, 9);

    private readonly string _tempDir;
    private readonly string _dbPath;

    public SaleStoreTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), "smartweighing-sale-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-sales.db");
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

    private (SqliteDatabase Db, ProductStore Products, PurchaseStore Purchases, SaleStore Sales) CreateFixture()
    {
        var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db, todayProvider: () => FixedToday);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db, todayProvider: () => FixedToday);
        return (db, products, purchases, sales);
    }

    private static string CreateProduct(
        ProductStore products,
        string name,
        decimal sellingPrice,
        bool active = true,
        bool batchTracking = false,
        bool expiryTracking = false)
    {
        var saved = products.Save(new JsonObject
        {
            ["nameEn"] = name,
            ["shortLabel"] = name.ToUpperInvariant(),
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["pricingBaseQty"] = 1.0,
            ["sellingPrice"] = sellingPrice,
            ["isActive"] = active,
            ["batchTracking"] = batchTracking,
            ["expiryTracking"] = expiryTracking,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        return saved["id"]!.GetValue<string>();
    }

    private static void SeedStockLot(
        PurchaseStore purchases,
        string requestId,
        string productId,
        decimal qty,
        decimal unitCost,
        string batch = "",
        string expiry = "")
    {
        purchases.PostOpeningStock(new OpeningStockInput(
            RequestId: requestId,
            ProductId: productId,
            QuantityMicros: PurchaseStore.QtyToMicros(qty),
            UnitCostPaise: PurchaseStore.RupeesToPaise(unitCost),
            Reason: "Test stock",
            BatchNumber: batch,
            ExpiryDate: expiry));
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

    public void FinalizeSale_SelectsNonExpiredLotsByFefoDeductsLedgerAndProjectsProductsStock()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            var milkId = CreateProduct(products, "Fresh Milk", sellingPrice: 60.50m, batchTracking: true, expiryTracking: true);

            // Seed expired lot, today-valid lot (sellable!), later expiry lot, and latest expiry lot.
            SeedStockLot(purchases, "lot-exp", milkId, 5.0m, 40m, "B-EXP", "2026-12-08");
            SeedStockLot(purchases, "lot-soon", milkId, 1.0m, 42m, "B-SOON", "2026-12-09");
            SeedStockLot(purchases, "lot-later", milkId, 2.0m, 45m, "B-LATER", "2026-12-15");
            SeedStockLot(purchases, "lot-latest", milkId, 1.5m, 38m, "B-LATEST", "2026-12-25");

            var before = products.Get(milkId)!;
            AssertEqual(9.5m, before["currentStock"]!.GetValue<decimal>(), "Physical stock includes expired");
            AssertEqual(4.5m, before["sellableStock"]!.GetValue<decimal>(), "Sellable excludes expired");
            AssertEqual(5.0m, before["expiredStock"]!.GetValue<decimal>(), "Expired tracked separately");

            // Buy 2.500 kg -> must take 1.000 from B-SOON + 1.500 from B-LATER, skipping B-EXP and leaving B-LATEST untouched.
            var result = sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "sale-fefo-1",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 500, // 5.00%
                PaymentMethod: "cash",
                ReceivedPaise: 20_000L, // Rs 200.00
                Items: [new PosCheckoutLineInput(milkId, 2_500_000L)]));

            AssertTrue(!result.AlreadyCommitted, "First commit is not replay");
            AssertEqual("WP-0001", result.Sale.InvoiceNumber, "Invoice number allocated atomically");

            // 2.5 * 60.50 = 151.25 (15125 paise); 5% of 15125 = 756.25 -> 756 paise; grand = 14369 paise.
            AssertEqual(15_125L, result.Sale.SubtotalPaise, "Exact integer subtotal paise");
            AssertEqual(756L, result.Sale.DiscountPaise, "Exact integer discount paise");
            AssertEqual(0L, result.Sale.TaxTotalPaise, "No hard-coded tax");
            AssertEqual(14_369L, result.Sale.GrandTotalPaise, "Exact integer grand total paise");
            AssertEqual(20_000L - 14_369L, result.Sale.ChangePaise, "Exact integer change paise");

            AssertEqual(2, result.Sale.Allocations.Count, "FEFO split across B-SOON and B-LATER");
            AssertEqual("B-SOON", result.Sale.Allocations[0].BatchNumber, "Soonest non-expired picked first");
            AssertEqual(1_000_000L, result.Sale.Allocations[0].DeductedQtyMicros, "B-SOON exhausted cleanly");
            AssertEqual(4_200L, result.Sale.Allocations[0].UnitCostPaise, "Cost snapshot preserved for B-SOON");

            AssertEqual("B-LATER", result.Sale.Allocations[1].BatchNumber, "Next non-expired batch picked second");
            AssertEqual(1_500_000L, result.Sale.Allocations[1].DeductedQtyMicros, "Remainder drawn from B-LATER");
            AssertEqual(4_500L, result.Sale.Allocations[1].UnitCostPaise, "Cost snapshot preserved for B-LATER");

            // Check balances & product projections
            var balances = purchases.ListBalances(milkId).ToDictionary(b => b.BatchNumber, b => b.QuantityMicros);
            AssertEqual(5_000_000L, balances["B-EXP"], "Expired lot untouched");
            AssertEqual(0L, balances["B-SOON"], "Soonest lot reduced to zero");
            AssertEqual(500_000L, balances["B-LATER"], "Later lot reduced to 0.500 kg");
            AssertEqual(1_500_000L, balances["B-LATEST"], "Latest lot untouched");

            var after = products.Get(milkId)!;
            AssertEqual(7.0m, after["currentStock"]!.GetValue<decimal>(), "Physical stock updated cleanly");
            AssertEqual(2.0m, after["sellableStock"]!.GetValue<decimal>(), "Sellable stock reduced to 2.000 kg");
            AssertEqual(5.0m, after["expiredStock"]!.GetValue<decimal>(), "Expired stock still 5.000 kg");

            var saleMovs = purchases.ListMovements(milkId, result.Sale.Id);
            AssertEqual(2, saleMovs.Count, "Two append-only sale movements persisted");
            AssertTrue(saleMovs.All(m => m.MovementType == "sale" && m.SignedQtyMicros < 0), "Negative sale qty");
        }
    }

    public void FinalizeSale_RejectsExpiredOnlyStockAndCumulativeInsufficientCartWithoutPartialWrites()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            var tomatoId = CreateProduct(products, "Tomato", sellingPrice: 60m);
            var curdId = CreateProduct(products, "Curd", sellingPrice: 80m, expiryTracking: true);

            SeedStockLot(purchases, "tom-1", tomatoId, 2.0m, 40m);
            SeedStockLot(purchases, "curd-exp", curdId, 4.0m, 50m, "CURD-OLD", "2026-12-01");

            // Expired-only product must fail with INSUFFICIENT_STOCK
            var threwExpired = false;
            try
            {
                sales.FinalizeSale(new FinalizeSaleInput(
                    "sale-exp-only", "walk-in", "Walk-in", 0, "upi", 0,
                    [new PosCheckoutLineInput(curdId, 500_000L)]));
            }
            catch (InvalidOperationException ex)
            {
                threwExpired = ex.Message.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal) &&
                               ex.Message.Contains("expired", StringComparison.OrdinalIgnoreCase);
            }
            AssertTrue(threwExpired, "Expired-only stock cannot be sold");

            // Multi-line rollback check: Line 1 valid (Tomato 1.0kg), Line 2 invalid (Tomato +1.5kg = 2.5kg > 2.0kg)
            var threwCumulative = false;
            try
            {
                sales.FinalizeSale(new FinalizeSaleInput(
                    "sale-cumul-fail", "walk-in", "Walk-in", 0, "card", 0,
                    [
                        new PosCheckoutLineInput(tomatoId, 1_000_000L),
                        new PosCheckoutLineInput(tomatoId, 1_500_000L),
                    ]));
            }
            catch (InvalidOperationException ex)
            {
                threwCumulative = ex.Message.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal);
            }
            AssertTrue(threwCumulative, "Cumulative cart lines exceeding sellable stock rejected");

            // Add another line that passes for Tomato (1.0kg) then fails on Curd -> Tomato must stay 2.0kg
            var threwRollback = false;
            try
            {
                sales.FinalizeSale(new FinalizeSaleInput(
                    "sale-rollback-1", "walk-in", "Walk-in", 0, "cash", 10_000L,
                    [
                        new PosCheckoutLineInput(tomatoId, 1_000_000L),
                        new PosCheckoutLineInput(curdId, 500_000L),
                    ]));
            }
            catch (InvalidOperationException ex)
            {
                threwRollback = ex.Message.StartsWith("INSUFFICIENT_STOCK:", StringComparison.Ordinal);
            }
            AssertTrue(threwRollback, "Multi-product failure triggers rollback");

            AssertEqual(2.0m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Line 1 stock rolled back");
            AssertEqual(0, db.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sales;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }), "No sales committed on rollback");
            AssertEqual(0, db.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM stock_movements WHERE movement_type = 'sale';";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }), "No sale movements committed on rollback");
        }
    }

    public void FinalizeSale_RetriesIdempotentlyAndRejectsMismatchedKeyOrInvalidInputs()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            var tomatoId = CreateProduct(products, "Tomato", sellingPrice: 50m);
            var inactiveId = CreateProduct(products, "Seasonal Mango", sellingPrice: 120m, active: false);
            SeedStockLot(purchases, "tom-ok", tomatoId, 3.0m, 30m);
            SeedStockLot(purchases, "mango-inact", inactiveId, 2.0m, 70m);

            var payload = new FinalizeSaleInput(
                "idem-key-1", "c1", "Priya Sharma", 0, "upi", 0,
                [new PosCheckoutLineInput(tomatoId, 1_250_000L)]);

            var first = sales.FinalizeSale(payload);
            AssertTrue(!first.AlreadyCommitted, "First call commits");
            AssertEqual(1.75m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Stock deducted once");

            var retry = sales.FinalizeSale(payload);
            AssertTrue(retry.AlreadyCommitted, "Retry with matching key returns existing sale");
            AssertEqual(first.Sale.InvoiceNumber, retry.Sale.InvoiceNumber, "Same invoice number preserved on retry");
            AssertEqual(1.75m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Retry does not double-deduct");

            // Reusing same key for a different qty or payment fails cleanly
            var conflict = false;
            try
            {
                sales.FinalizeSale(payload with { Items = [new PosCheckoutLineInput(tomatoId, 500_000L)] });
            }
            catch (InvalidOperationException ex)
            {
                conflict = ex.Message.StartsWith("CONFLICT_REQUEST_ID:", StringComparison.Ordinal);
            }
            AssertTrue(conflict, "Mismatched idempotency key raises CONFLICT_REQUEST_ID");
            AssertEqual(1.75m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Conflict does not alter stock");

            // Invalid inputs
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput("k-empty", "walk-in", "W", 0, "cash", 0, [])), "EMPTY_CART:");
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput("k-qty", "walk-in", "W", 0, "cash", 0, [new PosCheckoutLineInput(tomatoId, 0)])), "INVALID_QUANTITY:");
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput("k-miss", "walk-in", "W", 0, "cash", 0, [new PosCheckoutLineInput("missing-p", 100_000L)])), "PRODUCT_NOT_FOUND:");
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput("k-inact", "walk-in", "W", 0, "upi", 0, [new PosCheckoutLineInput(inactiveId, 100_000L)])), "PRODUCT_INACTIVE:");
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput("k-cash", "walk-in", "W", 0, "cash", 100L, [new PosCheckoutLineInput(tomatoId, 1_000_000L)])), "PAYMENT_MISMATCH:");

            // Bridge dispatcher test
            using var bridgeDoc = JsonDocument.Parse(JsonSerializer.Serialize(new
            {
                requestId = "br-1",
                checkout = new
                {
                    idempotencyKey = "bridge-sale-1",
                    customerId = "walk-in",
                    customerName = "Walk-in customer",
                    discountPercent = 0,
                    paymentMethod = "cash",
                    receivedAmount = 50m,
                    items = new[] { new { productId = tomatoId, quantity = 0.5m } },
                },
            }));
            var dtoJson = JsonSerializer.Serialize(
                PosBridgeDispatcher.Dispatch("pos.checkout", bridgeDoc.RootElement, products, sales));
            using var outDoc = JsonDocument.Parse(dtoJson);
            AssertEqual("WP-0002", outDoc.RootElement.GetProperty("sale").GetProperty("invoiceNumber").GetString(), "Bridge returns WP-0002");
            AssertEqual(1.25m, outDoc.RootElement.GetProperty("updatedStocks")[0].GetProperty("sellableStock").GetDecimal(), "Updated stock returned by bridge");
        }
    }

    public void PostReturn_ResellableRestocksOriginalFefoLotsWithCostSnapshotAndAllowsResale()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            var tomatoId = CreateProduct(products, "Tomato", sellingPrice: 100m, batchTracking: true, expiryTracking: true);
            SeedStockLot(purchases, "lot-a", tomatoId, 1.0m, 20m, batch: "LOT-A", expiry: "2026-12-15");
            SeedStockLot(purchases, "lot-b", tomatoId, 1.0m, 40m, batch: "LOT-B", expiry: "2026-12-25");

            var sale = sales.FinalizeSale(new FinalizeSaleInput(
                "sale-ret-1", "walk-in", "Walk-in Customer", 0, "cash", 20000L,
                [new PosCheckoutLineInput(tomatoId, 1_500_000L)])).Sale;

            AssertEqual(0.5m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "0.5 kg left after sale");

            var ret = sales.PostReturn(new PostSaleReturnInput(
                IdempotencyKey: "ret-resell-1",
                SaleId: sale.Id,
                RefundMethod: "original",
                Lines:
                [
                    new SaleReturnLineInput(
                        sale.Lines[0].Id,
                        700_000L,
                        "resellable",
                        "Customer changed mind"),
                ]));

            AssertTrue(!ret.AlreadyCommitted, "First return commits");
            AssertEqual("RET-0001", ret.ReturnRecord.ReturnNumber, "First return number is RET-0001");
            AssertEqual("cash", ret.ReturnRecord.RefundMethod, "'original' resolves to invoice payment method");
            AssertEqual(2, ret.RestockedAllocations.Count, "0.7 kg restocked across LOT-B (0.5) and LOT-A (0.2)");
            AssertEqual(1.2m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Sellable stock rises back to 1.2 kg");

            // Verify lot-level cost snapshots and 'sale-return' movements in SQLite.
            db.Read(conn =>
            {
                using var balCmd = conn.CreateCommand();
                balCmd.CommandText =
                    "SELECT batch_number, quantity_micros, avg_unit_cost_paise FROM stock_balances WHERE product_id = $pid ORDER BY batch_number;";
                balCmd.Parameters.AddWithValue("$pid", tomatoId);
                using var r = balCmd.ExecuteReader();
                var rows = new List<(string Batch, long Qty, long Cost)>();
                while (r.Read()) rows.Add((r.GetString(0), r.GetInt64(1), r.GetInt64(2)));
                AssertEqual(2, rows.Count, "Both lot balances present");
                AssertEqual(200_000L, rows[0].Qty, "LOT-A restored 0.2 kg");
                AssertEqual(2000L, rows[0].Cost, "LOT-A preserved ₹20/kg cost");
                AssertEqual(1_000_000L, rows[1].Qty, "LOT-B restored 0.5 kg back to 1.0 kg");
                AssertEqual(4000L, rows[1].Cost, "LOT-B preserved ₹40/kg cost");

                using var movCmd = conn.CreateCommand();
                movCmd.CommandText =
                    "SELECT COUNT(*) FROM stock_movements WHERE movement_type = 'sale-return' AND source_type = 'pos_return' AND signed_qty_micros > 0;";
                AssertEqual(2, Convert.ToInt32(movCmd.ExecuteScalar()), "Two sale-return ledger movements written");
                return 0;
            });

            // Re-checkout 1.0 kg to confirm returned stock is sellable via FEFO again.
            var resale = sales.FinalizeSale(new FinalizeSaleInput(
                "resale-1", "walk-in", "Walk-in Customer", 0, "upi", 0,
                [new PosCheckoutLineInput(tomatoId, 1_000_000L)]));
            AssertEqual(0.2m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Returned stock re-sold via FEFO");
            AssertTrue(resale.Sale.Allocations.Any(a => a.BatchNumber == "LOT-A"), "FEFO re-picks restored earlier LOT-A first");
        }
    }

    public void PostReturn_DiscountedInvoiceComputesProportionalPaiseAndFinalPartialReconcilesExactGrandTotal()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            // Two differently priced items with a 15% discount to trigger rounding remainders.
            var p1 = CreateProduct(products, "Turmeric", sellingPrice: 33.33m);
            var p2 = CreateProduct(products, "Pepper", sellingPrice: 17.77m);
            SeedStockLot(purchases, "lot-1", p1, 5.0m, 20m);
            SeedStockLot(purchases, "lot-2", p2, 5.0m, 10m);

            var sale = sales.FinalizeSale(new FinalizeSaleInput(
                "disc-sale-1", "c1", "Asha Rao", 1500, "upi", 0,
                [
                    new PosCheckoutLineInput(p1, 3_000_000L),
                    new PosCheckoutLineInput(p2, 2_000_000L),
                ])).Sale;

            // Partial return of both lines (1 kg each), then final remaining return.
            var part1 = sales.PostReturn(new PostSaleReturnInput(
                "ret-part-1",
                sale.Id,
                "upi",
                [
                    new SaleReturnLineInput(sale.Lines[0].Id, 1_000_000L, "resellable", "Too much qty"),
                    new SaleReturnLineInput(sale.Lines[1].Id, 750_000L, "resellable", "Too much qty"),
                ]));

            var part2 = sales.PostReturn(new PostSaleReturnInput(
                "ret-part-2",
                sale.Id,
                "upi",
                [
                    new SaleReturnLineInput(sale.Lines[0].Id, 2_000_000L, "resellable", "Returned remainder"),
                    new SaleReturnLineInput(sale.Lines[1].Id, 1_250_000L, "resellable", "Returned remainder"),
                ]));

            var totalRefunded = checked(part1.ReturnRecord.TotalRefundPaise + part2.ReturnRecord.TotalRefundPaise);
            AssertEqual(sale.GrandTotalPaise, totalRefunded, "Cumulative partial returns reconcile exact integer-paise grand total");
            var finalContext = sales.GetSaleReturnContext(sale.Id)!;
            AssertEqual(0L, finalContext.RemainingRefundablePaise, "Zero refundable balance remains");
            AssertTrue(finalContext.LineStates.All(s => s.ReturnableQtyMicros == 0L), "Zero returnable qty remains");

            AssertThrowsCode(() => sales.PostReturn(new PostSaleReturnInput(
                "ret-over-1",
                sale.Id,
                "cash",
                [new SaleReturnLineInput(sale.Lines[0].Id, 1_000L, "resellable", "Extra")])),
                "OVER_RETURN:");
        }
    }

    public void PostReturn_SpoiledDamagedExpiredRecordWasteWithoutStockIncrease_AndBlocksResellableExpiredLot()
    {
        var (db, products, purchases, salesDay1) = CreateFixture();
        using (db)
        {
            var curdId = CreateProduct(products, "Fresh Curd", sellingPrice: 60m, batchTracking: true, expiryTracking: true);
            SeedStockLot(purchases, "curd-exp", curdId, 2.0m, 40m, batch: "CURD-1", expiry: "2026-12-10");

            var sale = salesDay1.FinalizeSale(new FinalizeSaleInput(
                "curd-sale", "walk-in", "Walk-in Customer", 0, "cash", 20000L,
                [new PosCheckoutLineInput(curdId, 2_000_000L)])).Sale;

            AssertEqual(0m, products.Get(curdId)!["currentStock"]!.GetValue<decimal>(), "All curd sold on Dec 09");

            // Record 0.5 kg spoiled + 0.5 kg damaged return on Dec 09 -> zero restocking!
            var wasteRet = salesDay1.PostReturn(new PostSaleReturnInput(
                "ret-waste-1",
                sale.Id,
                "cash",
                [
                    new SaleReturnLineInput(sale.Lines[0].Id, 500_000L, "spoiled", "Sour packet"),
                    new SaleReturnLineInput(sale.Lines[0].Id, 500_000L, "damaged", "Leaking pack"),
                ]));

            AssertEqual(0, wasteRet.RestockedAllocations.Count, "Spoiled/damaged returns must not restock");
            AssertEqual("waste", wasteRet.ReturnRecord.Lines[0].Disposition, "Spoiled line saved as waste disposition");
            AssertEqual("waste", wasteRet.ReturnRecord.Lines[1].Disposition, "Damaged line saved as waste disposition");
            AssertEqual(0m, products.Get(curdId)!["currentStock"]!.GetValue<decimal>(), "Sellable/total stock stays 0");
            AssertEqual(6000L, wasteRet.ReturnRecord.TotalRefundPaise, "Refund of ₹60 issued for 1.0 kg");

            // Advance clock to Dec 12 so CURD-1 (exp 2026-12-10) is expired.
            var salesAfterExpiry = new SaleStore(db, todayProvider: () => new DateOnly(2026, 12, 12));
            AssertThrowsCode(() => salesAfterExpiry.PostReturn(new PostSaleReturnInput(
                "ret-resell-expired",
                sale.Id,
                "cash",
                [new SaleReturnLineInput(sale.Lines[0].Id, 500_000L, "resellable", "Attempt restock")])),
                "INVALID_CONDITION:");

            // Returning the expired lot as condition='expired' succeeds with waste disposition and no stock addition.
            var expiredRet = salesAfterExpiry.PostReturn(new PostSaleReturnInput(
                "ret-exp-ok",
                sale.Id,
                "cash",
                [new SaleReturnLineInput(sale.Lines[0].Id, 1_000_000L, "expired", "Past expiry")]));
            AssertEqual("waste", expiredRet.ReturnRecord.Lines[0].Disposition, "Expired return saved as waste");
            AssertEqual(0, expiredRet.RestockedAllocations.Count, "Expired return never adds stock");
            AssertEqual(0m, products.Get(curdId)!["currentStock"]!.GetValue<decimal>(), "Product stock still 0");
            AssertEqual(0, db.Read(c =>
            {
                using var m = c.CreateCommand();
                m.CommandText = "SELECT COUNT(*) FROM stock_movements WHERE movement_type = 'sale-return';";
                return Convert.ToInt32(m.ExecuteScalar());
            }), "No sale-return ledger movements recorded for waste-only returns");
        }
    }

    public void PostReturn_EnforcesIdempotencyConflictRollbackAndValidation()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            var tomatoId = CreateProduct(products, "Tomato", sellingPrice: 50m);
            SeedStockLot(purchases, "lot-t", tomatoId, 3.0m, 25m);

            var sale = sales.FinalizeSale(new FinalizeSaleInput(
                "s-idem-1", "walk-in", "Walk-in Customer", 0, "upi", 0,
                [new PosCheckoutLineInput(tomatoId, 2_000_000L)])).Sale;

            var req = new PostSaleReturnInput(
                "ret-key-1",
                sale.Id,
                "upi",
                [new SaleReturnLineInput(sale.Lines[0].Id, 1_000_000L, "resellable", "Returned")]);

            var first = sales.PostReturn(req);
            var retry = sales.PostReturn(req);
            AssertTrue(retry.AlreadyCommitted, "Exact retry returns AlreadyCommitted=true");
            AssertEqual(first.ReturnRecord.ReturnNumber, retry.ReturnRecord.ReturnNumber, "Same return number preserved on retry");
            AssertEqual(2.0m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Retry does not double-restock");

            AssertThrowsCode(() => sales.PostReturn(req with { RefundMethod = "cash" }), "CONFLICT_REQUEST_ID:");
            AssertThrowsCode(() => sales.PostReturn(new PostSaleReturnInput(
                "ret-miss", "missing-sale", "cash",
                [new SaleReturnLineInput("x", 100_000L, "resellable", "reason")])),
                "SALE_NOT_FOUND");
            AssertThrowsCode(() => sales.PostReturn(new PostSaleReturnInput(
                "ret-empty", sale.Id, "cash", [])),
                "EMPTY_RETURN_LINES:");

            // SQLite TRIGGER rollback proof: inject a failing trigger on stock_movements BEFORE posting,
            // then prove returns, return_lines, and stock_balances stay clean after failure.
            db.Write((conn, tx) =>
            {
                using var trg = conn.CreateCommand();
                trg.Transaction = tx;
                trg.CommandText =
                    """
                    CREATE TRIGGER trg_fail_sale_return_test
                    BEFORE INSERT ON stock_movements
                    WHEN NEW.movement_type = 'sale-return'
                    BEGIN
                        SELECT RAISE(ABORT, 'SIMULATED_LEDGER_FAIL');
                    END;
                    """;
                trg.ExecuteNonQuery();
                return 0;
            });

            var failedMidTx = false;
            try
            {
                sales.PostReturn(new PostSaleReturnInput(
                    "ret-fail-tx",
                    sale.Id,
                    "upi",
                    [new SaleReturnLineInput(sale.Lines[0].Id, 500_000L, "resellable", "Rollback test")]));
            }
            catch (Exception ex)
            {
                failedMidTx = ex.Message.Contains("SIMULATED_LEDGER_FAIL", StringComparison.Ordinal);
            }
            AssertTrue(failedMidTx, "Injected ledger failure aborted return transaction");
            AssertEqual(1, db.Read(c =>
            {
                using var q = c.CreateCommand();
                q.CommandText = "SELECT COUNT(*) FROM returns;";
                return Convert.ToInt32(q.ExecuteScalar());
            }), "Aborted return did not leave orphan returns row");
            AssertEqual(2.0m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Stock unchanged after rollback");
        }
    }

    public void ListSalesAndGetContext_FilterBySearchDatePaymentAndReturnCompleteSnapshotWithoutStockMutation()
    {
        var (db, products, purchases, _) = CreateFixture();
        using (db)
        {
            var tomatoId = CreateProduct(products, "Tomato", sellingPrice: 80m, batchTracking: true, expiryTracking: true);
            SeedStockLot(purchases, "ord-lot-1", tomatoId, 5.0m, 40m, batch: "ORD-A", expiry: "2026-12-30");

            var salesDay1 = new SaleStore(db, todayProvider: () => new DateOnly(2026, 12, 8));
            var s1 = salesDay1.FinalizeSale(new FinalizeSaleInput(
                "ord-s1", "c1", "Ananya Rao", 0, "upi", 0,
                [new PosCheckoutLineInput(tomatoId, 1_000_000L)])).Sale;

            var salesDay2 = new SaleStore(db, todayProvider: () => new DateOnly(2026, 12, 9));
            var s2 = salesDay2.FinalizeSale(new FinalizeSaleInput(
                "ord-s2", "c2", "Bala Murugan", 1000, "cash", 20000L,
                [new PosCheckoutLineInput(tomatoId, 2_000_000L)])).Sale;

            salesDay2.PostReturn(new PostSaleReturnInput(
                "ord-ret-1",
                s2.Id,
                "cash",
                [new SaleReturnLineInput(s2.Lines[0].Id, 500_000L, "damaged", "Bruised")]));

            var movBefore = db.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM stock_movements;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            });
            var stockBefore = products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>();

            AssertEqual(1, salesDay2.ListSales(search: "Ananya").Count, "Search by customer name filters to WP-0001");
            AssertEqual(1, salesDay2.ListSales(businessDate: "2026-12-08").Count, "Date filter 2026-12-08 returns s1");
            AssertEqual(1, salesDay2.ListSales(paymentMethod: "CASH").Count, "Case-insensitive paymentMethod filter returns s2");
            AssertEqual(0, salesDay2.ListSales(businessDate: "2026-12-09", paymentMethod: "upi").Count, "Combined date + payment mismatch returns empty");

            var s2Summary = salesDay2.ListSales(search: s2.InvoiceNumber).Single();
            AssertEqual("completed", s2Summary.Status, "Summary exposes completed status");
            AssertEqual(1, s2Summary.ReturnCount, "Summary tracks linked return count");
            AssertTrue(s2Summary.TotalRefundedPaise > 0, "Summary tracks total refunded paise");

            var detail = salesDay2.GetSaleReturnContext(s2.InvoiceNumber)!;
            AssertEqual(s2.Id, detail.Sale.Id, "Context lookup by invoice returns committed sale");
            AssertEqual(20000L, detail.Sale.Payment.ReceivedPaise, "Payment tender received amount preserved");
            AssertTrue(detail.Sale.Payment.ChangePaise > 0, "Cash change amount preserved");
            AssertEqual(1, detail.Sale.Allocations.Count, "FEFO lot deduction preserved");
            AssertEqual(1, detail.Returns.Count, "Linked return preserved");

            // Repeated read calls never create sales or mutate stock.
            _ = salesDay2.ListSales();
            _ = salesDay2.GetSaleReturnContext(s1.Id);
            var movAfter = db.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM stock_movements;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            });
            AssertEqual(movBefore, movAfter, "Order queries/reprints never create stock_movements");
            AssertEqual(stockBefore, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Order queries never alter product stock");
        }
    }

    public void HeldBills_PersistAcrossReopenIdempotencyUpdateDiscardAndZeroStockMutation()
    {
        string holdId;
        var tomatoId = string.Empty;

        using (var db1 = new SqliteDatabase(_dbPath))
        {
            var products1 = new ProductStore(db1, todayProvider: () => FixedToday);
            var purchases1 = new PurchaseStore(db1);
            var sales1 = new SaleStore(db1, todayProvider: () => FixedToday);

            tomatoId = CreateProduct(products1, "Tomato", sellingPrice: 60m);
            SeedStockLot(purchases1, "hld-open-1", tomatoId, 5.0m, 30m);

            var holdReq = new HoldBillInput(
                IdempotencyKey: "hold-key-1",
                CustomerId: "c1",
                CustomerName: "Priya Sharma",
                DiscountPercentBps: 500,
                PaymentMethod: "upi",
                Note: "Counter queue 1",
                Lines: [new HeldBillLineInput(tomatoId, 2_000_000L)]);

            var created = sales1.HoldBill(holdReq);
            AssertTrue(!created.AlreadyCommitted, "First HoldBill creates new held cart");
            AssertEqual("HLD-0001", created.HeldBill.HoldNumber, "Hold number HLD-0001 generated");
            AssertEqual(1L, created.HeldBill.Version, "Initial version is 1");
            AssertEqual("held", created.HeldBill.Status, "Status is held");
            holdId = created.HeldBill.Id;

            // Duplicate idempotency retry returns exact held bill cleanly.
            var retry = sales1.HoldBill(holdReq);
            AssertTrue(retry.AlreadyCommitted, "Idempotent retry returns AlreadyCommitted=true");
            AssertEqual(holdId, retry.HeldBill.Id, "Same held bill ID on retry");
            AssertThrowsCode(() => sales1.HoldBill(holdReq with { Note = "Different note" }), "CONFLICT_REQUEST_ID:");

            // Hold never writes sales or stock_movements.
            AssertEqual(5.0m, products1.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Hold does not reserve or deduct stock");
            AssertEqual(0, db1.Read(c =>
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "SELECT COUNT(*) FROM sales;";
                return Convert.ToInt32(cmd.ExecuteScalar());
            }), "Hold writes 0 sales rows");
        }

        // Reopen database from disk to verify persistence across restarts, update, and discard.
        using (var db2 = new SqliteDatabase(_dbPath))
        {
            var products2 = new ProductStore(db2, todayProvider: () => FixedToday);
            var sales2 = new SaleStore(db2, todayProvider: () => FixedToday);

            var listed = sales2.ListHeldBills();
            AssertEqual(1, listed.Count, "Held bill survives DB reopen");
            AssertEqual("HLD-0001", listed[0].HoldNumber, "Recovered HLD-0001 after reopen");

            // Update existing held bill with matching ExpectedVersion.
            var updated = sales2.HoldBill(new HoldBillInput(
                IdempotencyKey: "hold-upd-1",
                CustomerId: "c1",
                CustomerName: "Priya Sharma",
                DiscountPercentBps: 1000,
                PaymentMethod: "cash",
                Note: "Updated qty",
                Lines: [new HeldBillLineInput(tomatoId, 3_000_000L, listed[0].Lines[0].Id)],
                Id: holdId,
                ExpectedVersion: 1));
            AssertEqual(2L, updated.HeldBill.Version, "Version increments to 2 on update");
            AssertEqual(3.0m, (decimal)updated.HeldBill.Lines[0].QuantityMicros / PurchaseStore.QtyMicrosPerUnit, "Updated line quantity persisted");

            // Stale version update rejected without mutating v2.
            AssertThrowsCode(() => sales2.HoldBill(new HoldBillInput(
                IdempotencyKey: "hold-stale-1",
                CustomerId: "c1",
                CustomerName: "Priya Sharma",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                Note: "Stale",
                Lines: [new HeldBillLineInput(tomatoId, 1_000_000L)],
                Id: holdId,
                ExpectedVersion: 1)), "CONFLICT_VERSION:");

            // Stale version discard rejected, matching version discards cleanly with zero stock change.
            AssertThrowsCode(() => sales2.DiscardHeldBill(holdId, expectedVersion: 1), "CONFLICT_VERSION:");
            var discarded = sales2.DiscardHeldBill(holdId, expectedVersion: 2);
            AssertEqual("discarded", discarded.Status, "Discard sets status=discarded");
            AssertEqual(0, sales2.ListHeldBills().Count, "Discarded bill leaves active held list");
            AssertEqual(5.0m, products2.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Discard leaves stock untouched");
        }
    }

    public void HeldBills_PreservesPriceSnapshotSupportsExplicitRepriceAndPreventsConcurrentOrDoubleCheckout()
    {
        var (db, products, purchases, sales) = CreateFixture();
        using (db)
        {
            var tomatoId = CreateProduct(products, "Tomato", sellingPrice: 60m);
            SeedStockLot(purchases, "snap-lot-1", tomatoId, 5.0m, 30m);

            var billA = sales.HoldBill(new HoldBillInput(
                IdempotencyKey: "snap-h1",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                Note: "Snapshot A",
                Lines: [new HeldBillLineInput(tomatoId, 2_000_000L)])).HeldBill;

            var billB = sales.HoldBill(new HoldBillInput(
                IdempotencyKey: "snap-h2",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "upi",
                Note: "Snapshot B (reprice later)",
                Lines: [new HeldBillLineInput(tomatoId, 1_000_000L)])).HeldBill;

            // Change Tomato catalogue sellingPrice from Rs 60 to Rs 85 after both bills are held.
            var existingProd = products.Get(tomatoId)!;
            existingProd["sellingPrice"] = 85m;
            existingProd["sellingPricePaise"] = 8500L;
            products.Save(existingProd);

            // Resume Bill A: status stays 'held', snapshot Rs 60 preserved while current price Rs 85 flagged.
            var resumedA = sales.GetHeldBill(billA.Id)!;
            AssertEqual("held", resumedA.Status, "GetHeldBill keeps status='held'");
            AssertTrue(resumedA.HasPriceChanges, "Flags HasPriceChanges=true when catalogue changed");
            AssertEqual(6000L, resumedA.Lines[0].UnitPricePaise, "Preserves original Rs 60 snapshot");
            AssertEqual(8500L, resumedA.Lines[0].CurrentUnitPricePaise, "Exposes current Rs 85 catalogue price");

            // Editing Bill A WITHOUT RepriceToCurrent preserves Rs 60 snapshot (never silently reprices!).
            var editedA = sales.HoldBill(new HoldBillInput(
                IdempotencyKey: "snap-h1-edit",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                Note: "Keep original rate",
                Lines: [new HeldBillLineInput(tomatoId, 2_000_000L, resumedA.Lines[0].Id)],
                Id: billA.Id,
                ExpectedVersion: 1,
                RepriceToCurrent: false)).HeldBill;
            AssertEqual(6000L, editedA.Lines[0].UnitPricePaise, "Non-reprice update keeps Rs 60 snapshot");

            // Checking out Bill A with ExpectedHeldBillVersion=2 honors Rs 60/kg -> Rs 120 grand total and completes Bill A atomically.
            var saleA = sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "sale-from-a",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                ReceivedPaise: 15000L,
                Items: [new PosCheckoutLineInput(tomatoId, 2_000_000L, editedA.Lines[0].Id)],
                HeldBillId: billA.Id,
                ExpectedHeldBillVersion: 2));
            AssertEqual(12000L, saleA.Sale.GrandTotalPaise, "Held snapshot Rs 60 honored at checkout without silent reprice");

            var completedA = sales.GetHeldBill(billA.Id)!;
            AssertEqual("completed", completedA.Status, "Bill A transitioned atomically to completed");
            AssertEqual(saleA.Sale.Id, completedA.ConvertedSaleId, "ConvertedSaleId linked to sale");

            // Double checkout from a second window (different idempotency key) must fail safely.
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "sale-from-a-second-window",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                ReceivedPaise: 15000L,
                Items: [new PosCheckoutLineInput(tomatoId, 2_000_000L, editedA.Lines[0].Id)],
                HeldBillId: billA.Id,
                ExpectedHeldBillVersion: 2)), "HELD_BILL_NOT_ACTIVE:");

            // Exact idempotency retry succeeds without double deduction.
            var retryA = sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "sale-from-a",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                ReceivedPaise: 15000L,
                Items: [new PosCheckoutLineInput(tomatoId, 2_000_000L, editedA.Lines[0].Id)],
                HeldBillId: billA.Id,
                ExpectedHeldBillVersion: 2));
            AssertTrue(retryA.AlreadyCommitted, "Exact retry returns AlreadyCommitted=true");
            AssertEqual(3.0m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Stock deducted once (5 - 2 = 3)");

            // Explicit reprice on Bill B updates snapshot to Rs 85 and rejects stale version checkout.
            var repricedB = sales.HoldBill(new HoldBillInput(
                IdempotencyKey: "snap-h2-reprice",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "upi",
                Note: "Explicitly repriced",
                Lines: [new HeldBillLineInput(tomatoId, 1_000_000L, billB.Lines[0].Id)],
                Id: billB.Id,
                ExpectedVersion: 1,
                RepriceToCurrent: true)).HeldBill;
            AssertEqual(8500L, repricedB.Lines[0].UnitPricePaise, "Explicit reprice records Rs 85 snapshot");
            AssertTrue(!repricedB.HasPriceChanges, "PriceChanged flag clears after reprice");
            AssertEqual(2L, repricedB.Version, "Version increments to 2 on reprice");

            // Stale window still holding v1 cannot check out Bill B.
            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "sale-b-stale-win",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "upi",
                ReceivedPaise: 0,
                Items: [new PosCheckoutLineInput(tomatoId, 1_000_000L, billB.Lines[0].Id)],
                HeldBillId: billB.Id,
                ExpectedHeldBillVersion: 1)), "CONFLICT_VERSION:");

            // Deplete stock so Bill C held for 4 kg becomes insufficient -> GetHeldBill warns and FinalizeSale rolls back keeping bill held.
            var billC = sales.HoldBill(new HoldBillInput(
                IdempotencyKey: "snap-h3",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "upi",
                Note: "4 kg bill",
                Lines: [new HeldBillLineInput(tomatoId, 3_500_000L)])).HeldBill; // 3.5 kg when only 3.0 kg available
            AssertTrue(billC.HasStockIssues && billC.Lines[0].StockInsufficient, "Held bill flags insufficient sellable stock");

            AssertThrowsCode(() => sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "sale-c-over",
                CustomerId: "walk-in",
                CustomerName: "Walk-in customer",
                DiscountPercentBps: 0,
                PaymentMethod: "upi",
                ReceivedPaise: 0,
                Items: [new PosCheckoutLineInput(tomatoId, 3_500_000L, billC.Lines[0].Id)],
                HeldBillId: billC.Id,
                ExpectedHeldBillVersion: 1)), "INSUFFICIENT_STOCK:");

            AssertEqual("held", sales.GetHeldBill(billC.Id)!.Status, "Failed checkout rolls back leaving Bill C 'held'");
            AssertEqual(3.0m, products.Get(tomatoId)!["sellableStock"]!.GetValue<decimal>(), "Stock unchanged after failed checkout");
        }
    }

    public void Shifts_TracksCashAndNonCashSalesRefundsMovementsReconciliationDiscrepanciesAndReopenPersistence()
    {
        string tomatoId;
        string shift1Id;

        using (var db1 = new SqliteDatabase(_dbPath))
        {
            var products1 = new ProductStore(db1, todayProvider: () => FixedToday);
            var purchases1 = new PurchaseStore(db1);
            var sales1 = new SaleStore(db1, todayProvider: () => FixedToday);

            tomatoId = CreateProduct(products1, "Tomato", sellingPrice: 100m);
            SeedStockLot(purchases1, "shf-open-stock", tomatoId, 10.0m, 40m);

            // Open Shift 1 with Rs 500.00 float.
            var openReq = new OpenShiftInput("shf-open-1", 50_000L, "Asha", "Morning float");
            var opened = sales1.OpenShift(openReq);
            AssertTrue(!opened.AlreadyCommitted, "First open commits SHF-0001");
            AssertEqual("SHF-0001", opened.Shift.ShiftNumber, "First shift number is SHF-0001");
            AssertEqual(50_000L, opened.Shift.ExpectedCashPaise, "Initial expected cash equals opening cash");
            shift1Id = opened.Shift.Id;

            // Duplicate idempotency retry succeeds without creating a second shift.
            var openRetry = sales1.OpenShift(openReq);
            AssertTrue(openRetry.AlreadyCommitted, "OpenShift retry is idempotent");
            AssertThrowsCode(() => sales1.OpenShift(openReq with { OpeningCashPaise = 60_000L }), "CONFLICT_REQUEST_ID:");

            // Conflicting second open shift rejected while SHF-0001 is open.
            AssertThrowsCode(() => sales1.OpenShift(new OpenShiftInput("shf-open-conflict", 10_000L)), "SHIFT_ALREADY_OPEN:");

            // Record cash sale (Rs 200), UPI sale (Rs 150), Card sale (Rs 100).
            var cashSale = sales1.FinalizeSale(new FinalizeSaleInput(
                "shf-s-cash", "walk-in", "Walk-in", 0, "cash", 50_000L,
                [new PosCheckoutLineInput(tomatoId, 2_000_000L)])).Sale;
            var upiSale = sales1.FinalizeSale(new FinalizeSaleInput(
                "shf-s-upi", "walk-in", "Walk-in", 0, "upi", 0,
                [new PosCheckoutLineInput(tomatoId, 1_500_000L)])).Sale;
            _ = sales1.FinalizeSale(new FinalizeSaleInput(
                "shf-s-card", "walk-in", "Walk-in", 0, "card", 0,
                [new PosCheckoutLineInput(tomatoId, 1_000_000L)])).Sale;

            // Cash refund Rs 50 + UPI refund Rs 50 -> only cash refund reduces expected drawer cash.
            sales1.PostReturn(new PostSaleReturnInput(
                "shf-ret-cash", cashSale.Id, "cash",
                [new SaleReturnLineInput(cashSale.Lines[0].Id, 500_000L, "resellable", "Cash return")]));
            sales1.PostReturn(new PostSaleReturnInput(
                "shf-ret-upi", upiSale.Id, "upi",
                [new SaleReturnLineInput(upiSale.Lines[0].Id, 500_000L, "damaged", "UPI return")]));

            // Cash-in +Rs 100, Cash-out -Rs 40 (with idempotency retry check).
            var cinReq = new CashMovementInput("cmov-in-1", shift1Id, "cash_in", 10_000L, "Extra change notes");
            var cin = sales1.RecordCashMovement(cinReq);
            AssertTrue(!cin.AlreadyCommitted, "Cash in records");
            AssertTrue(sales1.RecordCashMovement(cinReq).AlreadyCommitted, "Cash in retry idempotent");
            sales1.RecordCashMovement(new CashMovementInput("cmov-out-1", shift1Id, "cash_out", 4_000L, "Tea petty cash"));

            var liveShift = sales1.GetActiveShift()!;
            // Expected cash = 500 + 200 (cash sale) + 100 (cash in) - 50 (cash refund) - 40 (cash out) = Rs 710.00 (71000 paise).
            AssertEqual(20_000L, liveShift.CashSalesPaise, "Cash sales = Rs 200");
            AssertEqual(15_000L, liveShift.UpiSalesPaise, "UPI sales = Rs 150 tracked separately");
            AssertEqual(10_000L, liveShift.CardSalesPaise, "Card sales = Rs 100 tracked separately");
            AssertEqual(5_000L, liveShift.CashRefundsPaise, "Cash refund = Rs 50");
            AssertEqual(5_000L, liveShift.UpiRefundsPaise, "UPI refund = Rs 50 excluded from drawer");
            AssertEqual(10_000L, liveShift.CashInPaise, "Cash in = Rs 100");
            AssertEqual(4_000L, liveShift.CashOutPaise, "Cash out = Rs 40");
            AssertEqual(71_000L, liveShift.ExpectedCashPaise, "Expected cash excludes UPI/Card and reflects all cash movements");

            // Stale version close rejected without closing.
            AssertThrowsCode(() => sales1.CloseShift(new CloseShiftInput("shf-close-stale", shift1Id, 71_000L, ExpectedVersion: 1)), "CONFLICT_VERSION:");

            // Close with negative discrepancy (short Rs 15 -> counted Rs 695.00, discrepancy = -1500 paise).
            var closeReq = new CloseShiftInput("shf-close-1", shift1Id, 69_500L, ExpectedVersion: liveShift.Version, ClosingNote: "Short Rs 15");
            var closed = sales1.CloseShift(closeReq);
            AssertEqual("closed", closed.Shift.Status, "Shift 1 closed");
            AssertEqual(71_000L, closed.Shift.ExpectedCashPaise, "Preserved expected cash = Rs 710");
            AssertEqual(69_500L, closed.Shift.CountedCashPaise, "Preserved counted cash = Rs 695");
            AssertEqual(-1_500L, closed.Shift.DiscrepancyPaise, "Negative discrepancy = -Rs 15");

            // Close retry is idempotent; second close with new key fails SHIFT_ALREADY_CLOSED; movement on closed fails.
            AssertTrue(sales1.CloseShift(closeReq).AlreadyCommitted, "Exact close retry returns AlreadyCommitted");
            AssertThrowsCode(() => sales1.CloseShift(new CloseShiftInput("shf-close-2", shift1Id, 69_500L)), "SHIFT_ALREADY_CLOSED:");
            AssertThrowsCode(() => sales1.RecordCashMovement(new CashMovementInput("cmov-after-close", shift1Id, "cash_in", 1_000L, "Late")), "SHIFT_ALREADY_CLOSED:");
        }

        // Reopen database from disk -> verify SHF-0001 persisted, open SHF-0002 with positive discrepancy (+Rs 25).
        using (var db2 = new SqliteDatabase(_dbPath))
        {
            var sales2 = new SaleStore(db2, todayProvider: () => FixedToday);
            AssertTrue(sales2.GetActiveShift() is null, "No active shift after reopen");

            var shift2 = sales2.OpenShift(new OpenShiftInput("shf-open-2", 20_000L, "Bala", "Evening")).Shift;
            var closed2 = sales2.CloseShift(new CloseShiftInput("shf-close-s2", shift2.Id, 22_500L, ExpectedVersion: shift2.Version, ClosingNote: "Over Rs 25")).Shift;
            AssertEqual(2_500L, closed2.DiscrepancyPaise, "Positive discrepancy = +Rs 25");

            var history = sales2.ListShifts();
            AssertEqual(2, history.Count, "Both shifts persisted across DB reopen");
            AssertEqual("SHF-0002", history[0].ShiftNumber, "Newest closed shift first");
            AssertEqual("SHF-0001", history[1].ShiftNumber, "First shift history retained");
            AssertEqual(-1_500L, history[1].DiscrepancyPaise, "Preserved Shift 1 discrepancy after reopen");
        }
    }

    private static void AssertThrowsCode(Action act, string expectedPrefix)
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
