using System.IO;
using System.Text.Json.Nodes;
using SmartWeighing.Desktop.Data;

namespace SmartWeighing.Desktop.Tests;

public sealed class DashboardStoreTests : IDisposable
{
    private static readonly DateOnly FixedToday = new(2026, 12, 9);

    private readonly string _tempDir;
    private readonly string _dbPath;

    public DashboardStoreTests()
    {
        _tempDir = Path.Combine(
            Path.GetTempPath(),
            "smartweighing-dashboard-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tempDir);
        _dbPath = Path.Combine(_tempDir, "test-dashboard.db");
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

    private (SqliteDatabase Db, ProductStore Products, PurchaseStore Purchases, SaleStore Sales, DashboardStore Dashboard) CreateFixture()
    {
        var db = new SqliteDatabase(_dbPath);
        var products = new ProductStore(db, todayProvider: () => FixedToday);
        var purchases = new PurchaseStore(db);
        var sales = new SaleStore(db, todayProvider: () => FixedToday);
        var dashboard = new DashboardStore(db, products, todayProvider: () => FixedToday);
        return (db, products, purchases, sales, dashboard);
    }

    private static string CreateProduct(
        ProductStore products,
        string name,
        decimal sellingPrice,
        decimal? minStockAlert = null)
    {
        var json = new JsonObject
        {
            ["nameEn"] = name,
            ["shortLabel"] = name.ToUpperInvariant(),
            ["category"] = "Vegetables",
            ["sellMode"] = "weight",
            ["unit"] = "kg",
            ["pricingBaseQty"] = 1.0,
            ["sellingPrice"] = sellingPrice,
            ["isActive"] = true,
            ["batchTracking"] = false,
            ["expiryTracking"] = false,
            ["skuAuto"] = true,
            ["pluAuto"] = true,
        };
        if (minStockAlert is not null)
            json["minStockAlert"] = minStockAlert.Value;

        return products.Save(json)["id"]!.GetValue<string>();
    }

    private static void SeedStock(
        PurchaseStore purchases,
        string requestId,
        string productId,
        decimal quantity,
        decimal unitCost)
    {
        purchases.PostOpeningStock(new OpeningStockInput(
            RequestId: requestId,
            ProductId: productId,
            QuantityMicros: PurchaseStore.QtyToMicros(quantity),
            UnitCostPaise: PurchaseStore.RupeesToPaise(unitCost),
            Reason: "Dashboard test stock"));
    }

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

    public void GetSummary_AggregatesSalesReturnsItemsLowStockMarginAndRecentActivity()
    {
        var (db, products, purchases, sales, dashboard) = CreateFixture();
        using (db)
        {
            var milkId = CreateProduct(products, "Fresh Milk", 60m, minStockAlert: 5m);
            var curdId = CreateProduct(products, "Curd", 20m, minStockAlert: 5m);

            SeedStock(purchases, "dashboard-milk", milkId, 10m, 40m);
            SeedStock(purchases, "dashboard-curd", curdId, 2m, 10m);

            var sale = sales.FinalizeSale(new FinalizeSaleInput(
                IdempotencyKey: "dashboard-sale",
                CustomerId: "walk-in",
                CustomerName: "Private Customer",
                DiscountPercentBps: 0,
                PaymentMethod: "cash",
                ReceivedPaise: 30_000L,
                Items: [new PosCheckoutLineInput(milkId, PurchaseStore.QtyToMicros(4m))]));

            var summary = dashboard.GetSummary();

            AssertEqual("2026-12-09", summary.BusinessDate, "Uses business date");
            AssertEqual(1, summary.Sales.Count, "One completed sale counted");
            AssertEqual(24_000L, summary.Sales.GrossPaise, "Gross sales total");
            AssertEqual(0L, summary.Sales.RefundsPaise, "No refunds before return");
            AssertEqual(24_000L, summary.Sales.NetPaise, "Net sales today");
            AssertEqual(PurchaseStore.QtyToMicros(4m), summary.Items.SoldQuantityMicros, "Sold quantity");
            AssertEqual(0L, summary.Items.ReturnedQuantityMicros, "No returned quantity");
            AssertEqual(1, summary.Items.LineCount, "Sale line count");
            AssertEqual(1, summary.Items.ProductCount, "Distinct sold product count");
            AssertEqual(1, summary.LowStock.Count, "Curd is at or below minimum");
            AssertEqual(2, summary.LowStock.TrackedCount, "Both products have minimum alerts");
            AssertTrue(summary.GrossMargin.Available, "Historical margin is available");
            AssertEqual(24_000L, summary.GrossMargin.RevenuePaise, "Margin revenue is net sales");
            AssertEqual(16_000L, summary.GrossMargin.CostPaise, "Historical cost snapshot used");
            AssertEqual(8_000L, summary.GrossMargin.MarginPaise, "Gross margin amount");
            AssertEqual(3_333, summary.GrossMargin.MarginBps, "Gross margin basis points");
            AssertTrue(summary.RecentActivity.Any(a => a.Type == "sale" && a.Id == sale.Sale.Id),
                "Sale activity is returned");
            AssertTrue(summary.RecentActivity.All(a => !a.Detail.Contains("Private Customer", StringComparison.Ordinal)),
                "Recent activity does not expose customer names");

            var returned = sales.PostReturn(new PostSaleReturnInput(
                IdempotencyKey: "dashboard-return",
                SaleId: sale.Sale.Id,
                RefundMethod: "cash",
                Lines: [new SaleReturnLineInput(
                    SaleLineId: sale.Sale.Lines[0].Id,
                    QuantityMicros: PurchaseStore.QtyToMicros(1m),
                    Condition: "resellable",
                    Reason: "Customer changed mind")]));

            var afterReturn = dashboard.GetSummary();

            AssertEqual(24_000L, afterReturn.Sales.GrossPaise, "Gross sales unchanged by return");
            AssertEqual(6_000L, afterReturn.Sales.RefundsPaise, "Refund total today");
            AssertEqual(18_000L, afterReturn.Sales.NetPaise, "Net sales after refund");
            AssertEqual(PurchaseStore.QtyToMicros(4m), afterReturn.Items.SoldQuantityMicros,
                "Sold quantity unchanged");
            AssertEqual(PurchaseStore.QtyToMicros(1m), afterReturn.Items.ReturnedQuantityMicros,
                "Returned quantity counted");
            AssertEqual(PurchaseStore.QtyToMicros(3m), afterReturn.Items.NetQuantityMicros,
                "Net quantity after return");
            AssertTrue(afterReturn.GrossMargin.Available, "Margin remains available after return");
            AssertEqual(18_000L, afterReturn.GrossMargin.RevenuePaise, "Revenue net of refunds");
            AssertEqual(12_000L, afterReturn.GrossMargin.CostPaise, "Cost net of returned cost");
            AssertEqual(6_000L, afterReturn.GrossMargin.MarginPaise, "Margin net of return");
            AssertTrue(afterReturn.RecentActivity.Any(a =>
                    a.Type == "return" && a.Id == returned.ReturnRecord.Id),
                "Return activity is returned");
        }
    }

    public void GetSummary_EmptyBusinessDate_ReturnsZeroesAndUnavailableMargin()
    {
        var (db, _, _, _, dashboard) = CreateFixture();
        using (db)
        {
            var summary = dashboard.GetSummary(FixedToday.AddDays(-1));

            AssertEqual("2026-12-08", summary.BusinessDate, "Requested business date");
            AssertEqual(0, summary.Sales.Count, "No sales");
            AssertEqual(0L, summary.Sales.NetPaise, "No net sales");
            AssertEqual(0L, summary.Items.NetQuantityMicros, "No items sold");
            AssertTrue(!summary.GrossMargin.Available, "Margin unavailable without sales");
            AssertEqual("No completed sales today.", summary.GrossMargin.Reason, "Clear margin reason");
            AssertEqual(0, summary.RecentActivity.Count, "No activity in an empty database");
        }
    }
}
