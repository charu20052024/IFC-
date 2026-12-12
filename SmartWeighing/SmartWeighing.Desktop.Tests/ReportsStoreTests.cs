using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class ReportsStoreTests : IDisposable
{
    private static readonly DateOnly FixedToday = new(2026, 12, 9);

    private readonly string _tempDir;
    private readonly string _dbPath;

    public ReportsStoreTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "smartweighing-reports-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-reports.db");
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

    private InitializedDatabaseContext CreateContext() =>
        DatabaseInitializer.Initialize(new DatabaseOptions(_dbPath), () => FixedToday);

    private static string CreateProduct(
        ProductStore products,
        string name,
        decimal sellingPrice,
        string category = "Dairy",
        bool batchTracking = false,
        bool expiryTracking = false)
    {
        var saved = products.Save(new JsonObject
        {
            ["nameEn"] = name,
            ["shortLabel"] = name.ToUpperInvariant(),
            ["category"] = category,
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["pricingBaseQty"] = 1.0,
            ["sellingPrice"] = sellingPrice,
            ["isActive"] = true,
            ["batchTracking"] = batchTracking,
            ["expiryTracking"] = expiryTracking,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        });
        return saved["id"]!.GetValue<string>();
    }

    private static void SeedLot(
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
            Reason: "Reports test stock",
            BatchNumber: batch,
            ExpiryDate: expiry));
    }

    private static AuthenticatedActor CreateActor(InitializedDatabaseContext ctx)
    {
        var bootstrap = ctx.Auth.BootstrapOwner(
            new BootstrapOwnerInput("owner", "Owner", "StrongPass123!"));
        return new AuthenticatedActor(
            bootstrap.User.Id,
            bootstrap.User.Username,
            bootstrap.User.DisplayName,
            bootstrap.User.Roles,
            ctx.Auth.GetUserPermissions(bootstrap.User.Id));
    }

    private static ReportsScope AllScope(AuthenticatedActor actor) =>
        new(true, true, true, actor.UserId);

    private static ReportsQuery Query(
        string type,
        string? from = "2026-12-01",
        string? to = "2026-12-09",
        string? search = null,
        string? paymentMethod = null,
        string? status = null,
        string? source = null,
        string? category = null,
        bool includeZeroStock = false) =>
        new(type, from, to, search, paymentMethod, status, source, category, includeZeroStock);

    private static long Metric(ReportResult result, string key)
    {
        var metric = result.Metrics.Single(m => m.Key == key);
        return metric.Value ?? throw new InvalidOperationException(
            $"Assertion failed: metric '{key}' has no numeric value.");
    }

    private static long RowLong(ReportResult result, int rowIndex, string key) =>
        Convert.ToInt64(result.Rows[rowIndex][key]);

    private static string RowText(ReportResult result, int rowIndex, string key) =>
        Convert.ToString(result.Rows[rowIndex][key]) ?? string.Empty;

    private static void AssertTrue(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException($"Assertion failed: {message}");
    }

    private static void AssertEqual<T>(T expected, T actual, string message)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException(
                $"Assertion failed ({message}): expected '{expected}', got '{actual}'");
    }

    private static void AssertThrowsCode(Action action, string code)
    {
        try
        {
            action();
        }
        catch (InvalidOperationException ex) when (ex.Message.StartsWith(code, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException($"Assertion failed: expected error code '{code}'.");
    }

    public void GetReport_SalesPurchasesReturnsShiftsAndDiscounts_ApplyFiltersAndTotals()
    {
        using var ctx = CreateContext();
        var owner = CreateActor(ctx);

        var milkId = CreateProduct(ctx.Products, "Milk", 100m, batchTracking: true, expiryTracking: true);
        SeedLot(ctx.Purchases, "sales-lot", milkId, 5m, 60m, "SALE", "2026-12-20");

        var supplier = ctx.Purchases.SaveSupplier(new SupplierInput(null, "SUP1", "Green Supplier"));
        var draft = ctx.Purchases.SaveDraft(new PurchaseDraftInput(
            Id: null,
            SupplierId: supplier.Id,
            SupplierInvoiceNo: "INV-P-1",
            InvoiceDate: "2026-12-08",
            ReceivedDate: "2026-12-08",
            PurchaseOrderRef: "",
            Notes: "",
            TaxMode: "exclusive",
            DiscountPaise: 1_000,
            Items:
            [
                new PurchaseLineInput(
                    milkId,
                    PurchaseStore.QtyToMicros(3m),
                    PurchaseStore.QtyToMicros(3m),
                    PurchaseStore.RupeesToPaise(50m),
                    0,
                    "PUR",
                    "2026-12-25"),
            ]));
        ctx.Purchases.Confirm(draft.Id, owner);

        var shift = ctx.Sales.OpenShift(
            new OpenShiftInput("reports-shift-open", 50_000L, "Owner", "Morning"),
            owner).Shift;

        var sale = ctx.Sales.FinalizeSale(new FinalizeSaleInput(
            IdempotencyKey: "reports-sale",
            CustomerId: "walk-in",
            CustomerName: "Walk-in",
            DiscountPercentBps: 1000,
            PaymentMethod: "cash",
            ReceivedPaise: 20_000L,
            Items: [new PosCheckoutLineInput(milkId, PurchaseStore.QtyToMicros(2m))]), owner).Sale;

        var returned = ctx.Sales.PostReturn(new PostSaleReturnInput(
            IdempotencyKey: "reports-return",
            SaleId: sale.Id,
            RefundMethod: "cash",
            Lines:
            [
                new SaleReturnLineInput(
                    sale.Lines[0].Id,
                    PurchaseStore.QtyToMicros(0.5m),
                    "resellable",
                    "Customer changed mind"),
            ]), owner);

        ctx.Sales.CloseShift(new CloseShiftInput(
            "reports-shift-close",
            shift.Id,
            63_500L,
            ExpectedVersion: shift.Version,
            ClosingNote: "Balanced"), owner);

        var sales = ctx.Reports.GetReport(
            Query("sales", search: sale.InvoiceNumber), AllScope(owner));
        AssertEqual(1, sales.Rows.Count, "One sale row");
        AssertEqual(1, Metric(sales, "sales"), "One completed sale");
        AssertEqual(18_000L, Metric(sales, "gross"), "Sale gross");
        AssertEqual(2_000L, Metric(sales, "discount"), "Sale discount");
        AssertEqual(4_500L, Metric(sales, "refunds"), "Refund against filtered invoice");
        AssertEqual(13_500L, Metric(sales, "net"), "Net after refunds");
        AssertEqual(18_000L, RowLong(sales, 0, "totalPaise"), "Row total");
        AssertEqual(4_500L, RowLong(sales, 0, "refundsPaise"), "Row refunds");
        AssertEqual(13_500L, RowLong(sales, 0, "netPaise"), "Row net");

        var upiSales = ctx.Reports.GetReport(
            Query("sales", paymentMethod: "upi"), AllScope(owner));
        AssertEqual(0, upiSales.Rows.Count, "Payment filter excludes cash sale");

        var purchases = ctx.Reports.GetReport(
            Query("purchases", search: "green supplier"), AllScope(owner));
        AssertEqual(1, purchases.Rows.Count, "One received purchase");
        AssertEqual(14_000L, Metric(purchases, "total"), "Purchase total after discount");
        AssertEqual("received", RowText(purchases, 0, "status"), "Default received status");

        var draftReport = ctx.Reports.GetReport(
            Query("purchases", status: "draft"), AllScope(owner));
        AssertEqual(0, draftReport.Rows.Count, "Draft filter excludes received receipt");

        var returns = ctx.Reports.GetReport(
            Query("returns", search: returned.ReturnRecord.ReturnNumber), AllScope(owner));
        AssertEqual(1, returns.Rows.Count, "One return line");
        AssertEqual(1, Metric(returns, "returns"), "Distinct return count");
        AssertEqual(1, Metric(returns, "lines"), "Return line count");
        AssertEqual(4_500L, Metric(returns, "refund"), "Return refund total");

        var shifts = ctx.Reports.GetReport(Query("shifts", status: "closed"), AllScope(owner));
        AssertEqual(1, shifts.Rows.Count, "One closed shift");
        AssertEqual(18_000L, Metric(shifts, "cashSales"), "Shift cash sales");
        AssertEqual(4_500L, Metric(shifts, "refunds"), "Shift refunds");
        AssertEqual(0L, Metric(shifts, "variance"), "Shift variance");

        var discounts = ctx.Reports.GetReport(Query("discounts"), AllScope(owner));
        AssertEqual(2, discounts.Rows.Count, "Sale and purchase discount rows");
        AssertEqual(3_000L, Metric(discounts, "discount"), "Combined discounts");
        AssertEqual(2_000L, Metric(discounts, "salesDiscount"), "Sales discount");
        AssertEqual(1_000L, Metric(discounts, "purchaseDiscount"), "Purchase discount");
        AssertTrue(
            discounts.Rows.Any(r => Convert.ToString(r["source"]) == "Purchase"),
            "Purchase discount included for full scope");

        var ownDiscounts = ctx.Reports.GetReport(
            Query("discounts"), new ReportsScope(false, false, true, owner.UserId));
        AssertEqual(1, ownDiscounts.Rows.Count, "Own discount scope never exposes purchase discounts");
        AssertEqual(2_000L, Metric(ownDiscounts, "discount"), "Own sales discount only");

        var ownShifts = ctx.Reports.GetReport(
            Query("shifts"), new ReportsScope(false, false, true, owner.UserId));
        AssertEqual(1, ownShifts.Rows.Count, "Own shift scope includes actor shift");

        var emptyRange = ctx.Reports.GetReport(
            Query("sales", from: "2026-12-10", to: "2026-12-10"), AllScope(owner));
        AssertEqual(0, emptyRange.Rows.Count, "Empty business date");
    }

    public void GetReport_StockAndExpiry_ComposeOnHandWastageAndReturnWaste()
    {
        using var ctx = CreateContext();
        var owner = CreateActor(ctx);

        var milkId = CreateProduct(
            ctx.Products, "Milk", 100m, batchTracking: true, expiryTracking: true);
        var emptyId = CreateProduct(
            ctx.Products, "Empty Product", 10m, category: "Dairy");

        SeedLot(ctx.Purchases, "stock-expired", milkId, 2m, 40m, "EXP", "2026-12-05");
        SeedLot(ctx.Purchases, "stock-fresh", milkId, 3m, 50m, "FRESH", "2026-12-20");

        ctx.Purchases.PostStockAdjustment(new StockAdjustmentInput(
            RequestId: "reports-wastage",
            MovementType: "wastage",
            ProductId: milkId,
            SignedQtyMicros: -PurchaseStore.QtyToMicros(0.5m),
            UnitCostPaise: PurchaseStore.RupeesToPaise(40m),
            Reason: "Spoiled",
            BatchNumber: "EXP",
            ExpiryDate: "2026-12-05"), owner);

        var sale = ctx.Sales.FinalizeSale(new FinalizeSaleInput(
            "reports-stock-sale", "walk-in", "Walk-in", 0, "cash", 20_000L,
            [new PosCheckoutLineInput(milkId, PurchaseStore.QtyToMicros(1m))]), owner).Sale;

        ctx.Sales.PostReturn(new PostSaleReturnInput(
            "reports-stock-return", sale.Id, "cash",
            [new SaleReturnLineInput(
                sale.Lines[0].Id,
                PurchaseStore.QtyToMicros(0.5m),
                "spoiled",
                "Sour")]), owner);

        var stock = ctx.Reports.GetReport(
            Query("stock", from: null, to: null, category: "dairy"), AllScope(owner));
        AssertEqual(2, stock.Rows.Count, "Two non-zero lots");
        AssertEqual(1, Metric(stock, "products"), "One product with stock");
        AssertEqual(2, Metric(stock, "lots"), "Two stock lots");
        AssertEqual(1, Metric(stock, "expiredLots"), "One expired lot on hand");
        AssertEqual(16_000L, Metric(stock, "value"), "Recorded stock value");

        var withZero = ctx.Reports.GetReport(
            Query("stock", from: null, to: null, category: "dairy", includeZeroStock: true),
            AllScope(owner));
        AssertEqual(3, withZero.Rows.Count, "Zero-stock lot included on request");
        AssertTrue(
            withZero.Rows.Any(r => Convert.ToString(r["product"]) == "Empty Product"),
            "Zero-stock product included");

        var expiry = ctx.Reports.GetReport(
            Query("expiry", from: "2026-01-01", to: "2026-12-31", category: "dairy"),
            AllScope(owner));
        AssertEqual(3, expiry.Rows.Count, "Current expired, wastage, and return waste");
        AssertEqual(2_000L, Metric(expiry, "wastage"), "Wastage cost");
        AssertEqual(5_000L, Metric(expiry, "returnWaste"), "Return refund value");
        AssertEqual(6_000L, Metric(expiry, "expired"), "Expired on-hand value");
        AssertEqual(1, Metric(expiry, "expiredLots"), "Expired lot count");
        var wastageRow = expiry.Rows.Single(r => Convert.ToString(r["kind"]) == "Wastage");
        AssertEqual(2_000L, Convert.ToInt64(wastageRow["valuePaise"]), "Wastage row value");

        var wastageOnly = ctx.Reports.GetReport(
            Query("expiry", from: "2026-01-01", to: "2026-12-31", source: "wastage"),
            AllScope(owner));
        AssertEqual(1, wastageOnly.Rows.Count, "Source filter limits expiry rows");
        AssertEqual("Wastage", RowText(wastageOnly, 0, "kind"), "Wastage row kind");

        var returnOnly = ctx.Reports.GetReport(
            Query("expiry", from: "2026-01-01", to: "2026-12-31", source: "return"),
            AllScope(owner));
        AssertEqual(1, returnOnly.Rows.Count, "Return-waste rows are separable");
        AssertEqual(5_000L, RowLong(returnOnly, 0, "valuePaise"), "Return waste value");
    }

    public void GetReport_ValidatesDatesPaymentAndPermissions_AndDefaultsCurrentMonth()
    {
        using var ctx = CreateContext();
        var owner = CreateActor(ctx);

        var defaults = ctx.Reports.GetReport(
            Query("sales", from: null, to: null), AllScope(owner));
        AssertEqual("2026-12-01", defaults.DateFrom, "Default month start");
        AssertEqual("2026-12-09", defaults.DateTo, "Default today");

        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("sales", from: "2026-12-09", to: "2026-12-01"), AllScope(owner)),
            "INVALID_DATE_RANGE:");
        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("sales", from: "09-12-2026", to: "2026-12-09"), AllScope(owner)),
            "INVALID_DATE_RANGE:");
        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("sales", from: "2026-12-01", to: null), AllScope(owner)),
            "INVALID_DATE_RANGE:");
        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("sales", paymentMethod: "cheque"), AllScope(owner)),
            "INVALID_PAYMENT_METHOD:");
        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("unknown"), AllScope(owner)),
            "INVALID_REPORT_TYPE:");

        var ownScope = new ReportsScope(false, false, true, owner.UserId);
        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("purchases"), ownScope),
            "FORBIDDEN_PERMISSION:");
        AssertThrowsCode(
            () => ctx.Reports.GetReport(Query("stock", from: null, to: null), ownScope),
            "FORBIDDEN_PERMISSION:");

        var stockActor = new AuthenticatedActor(
            owner.UserId,
            "stock-reader",
            "Stock Reader",
            ["stock"],
            ["reports.read_stock"]);
        var stockScope = AuthBridgeMapper.AuthorizeReports(ctx.Sessions, stockActor, "stock");
        AssertTrue(stockScope.ReadStock, "Stock permission maps to stock scope");
        AssertTrue(!stockScope.ReadAll && !stockScope.ReadOwn, "Stock-only actor stays least privilege");
        AssertThrowsCode(
            () => AuthBridgeMapper.AuthorizeReports(ctx.Sessions, stockActor, "sales"),
            "FORBIDDEN_PERMISSION:");

        var ownActor = new AuthenticatedActor(
            owner.UserId,
            "own-reader",
            "Own Reader",
            ["cashier"],
            ["reports.read_own"]);
        var ownSalesScope = AuthBridgeMapper.AuthorizeReports(ctx.Sessions, ownActor, "sales");
        AssertTrue(ownSalesScope.ReadOwn, "Own permission maps to own scope");
        AssertThrowsCode(
            () => AuthBridgeMapper.AuthorizeReports(ctx.Sessions, ownActor, "purchases"),
            "FORBIDDEN_PERMISSION:");

        using var json = JsonDocument.Parse(
            """{"type":"sales","dateFrom":"2026-12-01","dateTo":"2026-12-09","includeZeroStock":true}""");
        var parsed = ReportsBridgeDispatcher.ParseQuery(json.RootElement);
        AssertEqual("sales", parsed.Type, "JSON bridge type parsed");
        AssertEqual(true, parsed.IncludeZeroStock, "JSON bridge boolean parsed");

        var fromQuery = ReportsBridgeDispatcher.ParseQuery(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
            {
                ["type"] = "stock",
                ["category"] = "Dairy",
                ["includeZeroStock"] = "true",
            });
        AssertEqual("stock", fromQuery.Type, "HTTP query type parsed");
        AssertEqual("Dairy", fromQuery.Category, "HTTP query category parsed");
        AssertEqual(true, fromQuery.IncludeZeroStock, "HTTP query boolean parsed");
    }

    public void GetReport_TruncatesRowsAt2000_ButKeepsWholeFilteredTotals()
    {
        using var ctx = CreateContext();
        var owner = CreateActor(ctx);

        ctx.Database.Write((conn, tx) =>
        {
            using var cmd = conn.CreateCommand();
            cmd.Transaction = tx;
            cmd.CommandText =
                """
                WITH RECURSIVE n(x) AS (
                    SELECT 1
                    UNION ALL
                    SELECT x + 1 FROM n WHERE x < 2001
                )
                INSERT INTO sales (
                    id, invoice_number, idempotency_key, customer_id, customer_name,
                    discount_percent_bps, subtotal_paise, discount_paise, tax_total_paise,
                    grand_total_paise, payment_method, received_paise, change_paise,
                    status, business_date, created_at
                )
                SELECT printf('bulk-sale-%05d', x),
                       printf('BULK-%05d', x),
                       printf('bulk-key-%05d', x),
                       'walk-in', 'Bulk',
                       0, 100, 0, 0, 100, 'cash', 100, 0,
                       'completed', '2026-12-09', '2026-12-09T10:00:00.0000000+00:00'
                FROM n;
                """;
            cmd.ExecuteNonQuery();
        });

        var result = ctx.Reports.GetReport(Query("sales"), AllScope(owner));

        AssertEqual(2_000, result.Rows.Count, "Rows capped at 2000");
        AssertTrue(result.Truncated, "Truncation flag set");
        AssertEqual(2_001, Metric(result, "sales"), "Totals include the full filtered set");
        AssertEqual(200_100L, Metric(result, "gross"), "Whole-set gross retained");
    }
}
