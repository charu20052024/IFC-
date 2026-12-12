using System.Globalization;
using System.Numerics;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed record DashboardSalesSummary(
    int Count,
    long GrossPaise,
    long RefundsPaise,
    long NetPaise);

public sealed record DashboardItemsSummary(
    long SoldQuantityMicros,
    long ReturnedQuantityMicros,
    long NetQuantityMicros,
    int LineCount,
    int ProductCount);

public sealed record DashboardLowStockSummary(
    int Count,
    int TrackedCount);

public sealed record DashboardMarginSummary(
    bool Available,
    string? Reason,
    long RevenuePaise,
    long CostPaise,
    long MarginPaise,
    int MarginBps);

public sealed record DashboardActivityRecord(
    string Id,
    string Type,
    string Title,
    string Detail,
    long? AmountPaise,
    string OccurredAt);

public sealed record DashboardSummary(
    string BusinessDate,
    DashboardSalesSummary Sales,
    DashboardItemsSummary Items,
    DashboardLowStockSummary LowStock,
    DashboardMarginSummary GrossMargin,
    IReadOnlyList<DashboardActivityRecord> RecentActivity);

/// <summary>
/// Read-only aggregation over the existing sales, returns, purchases, stock
/// ledger, and catalogue projections for the dashboard. No new accounting
/// tables or costing rules are introduced; gross margin reuses the historical
/// cost snapshots written by the sale ledger.
/// </summary>
public sealed class DashboardStore
{
    private const int ActivityLimit = 8;
    private const int ActivityQueryLimit = 6;

    private readonly SqliteDatabase _db;
    private readonly ProductStore _products;
    private readonly Func<DateOnly> _todayProvider;

    public DashboardStore(
        SqliteDatabase db,
        ProductStore products,
        Func<DateOnly>? todayProvider = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _products = products ?? throw new ArgumentNullException(nameof(products));
        _todayProvider = todayProvider ?? (() => DateOnly.FromDateTime(DateTime.Now));
    }

    public DashboardSummary GetSummary(DateOnly? businessDate = null)
    {
        var date = businessDate ?? _todayProvider();
        var dateText = date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var (lowStockCount, lowStockTracked) = _products.CountLowStock();

        return _db.Read(conn =>
        {
            var (salesCount, grossPaise) = ReadSalesTotals(conn, dateText);
            var (returnCount, refundsPaise) = ReadRefundTotals(conn, dateText);
            var netPaise = Math.Max(0L, grossPaise - refundsPaise);

            var (soldQuantity, lineCount, productCount) = ReadSoldItems(conn, dateText);
            var returnedQuantity = ReadReturnedItems(conn, dateText);
            var netQuantity = Math.Max(0L, soldQuantity - returnedQuantity);

            var margin = ReadMargin(conn, dateText, salesCount, returnCount, netPaise);

            var activity = ReadRecentActivity(conn);

            return new DashboardSummary(
                dateText,
                new DashboardSalesSummary(salesCount, grossPaise, refundsPaise, netPaise),
                new DashboardItemsSummary(
                    soldQuantity,
                    returnedQuantity,
                    netQuantity,
                    lineCount,
                    productCount),
                new DashboardLowStockSummary(lowStockCount, lowStockTracked),
                margin,
                activity);
        });
    }

    private static (int Count, long GrossPaise) ReadSalesTotals(SqliteConnection conn, string dateText)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT COUNT(*), COALESCE(SUM(grand_total_paise), 0)
            FROM sales
            WHERE status = 'completed' AND business_date = $date;
            """;
        cmd.Parameters.AddWithValue("$date", dateText);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0), reader.GetInt64(1));
    }

    private static (int Count, long RefundsPaise) ReadRefundTotals(SqliteConnection conn, string dateText)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT COUNT(*), COALESCE(SUM(total_refund_paise), 0)
            FROM returns
            WHERE business_date = $date;
            """;
        cmd.Parameters.AddWithValue("$date", dateText);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt32(0), reader.GetInt64(1));
    }

    private static (long SoldQuantityMicros, int LineCount, int ProductCount) ReadSoldItems(
        SqliteConnection conn,
        string dateText)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT
              COALESCE(SUM(sl.quantity_micros), 0),
              COUNT(sl.id),
              COUNT(DISTINCT sl.product_id)
            FROM sale_lines sl
            JOIN sales s ON s.id = sl.sale_id
            WHERE s.status = 'completed' AND s.business_date = $date;
            """;
        cmd.Parameters.AddWithValue("$date", dateText);
        using var reader = cmd.ExecuteReader();
        reader.Read();
        return (reader.GetInt64(0), reader.GetInt32(1), reader.GetInt32(2));
    }

    private static long ReadReturnedItems(SqliteConnection conn, string dateText)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT COALESCE(SUM(rl.quantity_micros), 0)
            FROM return_lines rl
            JOIN returns r ON r.id = rl.return_id
            WHERE r.business_date = $date;
            """;
        cmd.Parameters.AddWithValue("$date", dateText);
        return Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static DashboardMarginSummary ReadMargin(
        SqliteConnection conn,
        string dateText,
        int salesCount,
        int returnCount,
        long netRevenuePaise)
    {
        if (salesCount == 0)
        {
            return new DashboardMarginSummary(
                Available: false,
                Reason: "No completed sales today.",
                RevenuePaise: netRevenuePaise,
                CostPaise: 0,
                MarginPaise: 0,
                MarginBps: 0);
        }

        long soldCostPaise;
        long soldCostQuantityMicros;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT
                  COALESCE(SUM(-m.total_value_paise), 0),
                  COALESCE(SUM(-m.signed_qty_micros), 0)
                FROM stock_movements m
                JOIN sales s ON s.id = m.source_document_id
                WHERE m.movement_type = 'sale'
                  AND m.source_type = 'pos_sale'
                  AND s.status = 'completed'
                  AND s.business_date = $date;
                """;
            cmd.Parameters.AddWithValue("$date", dateText);
            using var reader = cmd.ExecuteReader();
            reader.Read();
            soldCostPaise = reader.GetInt64(0);
            soldCostQuantityMicros = reader.GetInt64(1);
        }

        long soldQuantityMicros;
        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT COALESCE(SUM(sl.quantity_micros), 0)
                FROM sale_lines sl
                JOIN sales s ON s.id = sl.sale_id
                WHERE s.status = 'completed' AND s.business_date = $date;
                """;
            cmd.Parameters.AddWithValue("$date", dateText);
            soldQuantityMicros = Convert.ToInt64(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        if (soldCostQuantityMicros != soldQuantityMicros)
        {
            return new DashboardMarginSummary(
                Available: false,
                Reason: "Historical cost data is incomplete for today's sales.",
                RevenuePaise: netRevenuePaise,
                CostPaise: 0,
                MarginPaise: 0,
                MarginBps: 0);
        }

        long returnedCostPaise;
        try
        {
            returnedCostPaise = ReadReturnedCost(conn, dateText);
        }
        catch (InvalidOperationException)
        {
            return new DashboardMarginSummary(
                Available: false,
                Reason: "Historical cost data is incomplete for today's returns.",
                RevenuePaise: netRevenuePaise,
                CostPaise: 0,
                MarginPaise: 0,
                MarginBps: 0);
        }

        var costPaise = soldCostPaise - returnedCostPaise;
        var marginPaise = netRevenuePaise - costPaise;
        var marginBps = netRevenuePaise == 0
            ? 0
            : (int)Math.Round(
                (decimal)marginPaise * 10_000m / netRevenuePaise,
                MidpointRounding.AwayFromZero);

        return new DashboardMarginSummary(
            Available: true,
            Reason: returnCount == 0 ? null : "Net of refunds recorded today.",
            RevenuePaise: netRevenuePaise,
            CostPaise: costPaise,
            MarginPaise: marginPaise,
            MarginBps: marginBps);
    }

    private static long ReadReturnedCost(SqliteConnection conn, string dateText)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText =
            """
            SELECT
              sl.id,
              COALESCE(SUM(rl.quantity_micros), 0) AS returned_qty,
              (
                SELECT COALESCE(SUM(-m.signed_qty_micros), 0)
                FROM stock_movements m
                WHERE m.movement_type = 'sale'
                  AND m.source_type = 'pos_sale'
                  AND m.source_line_id LIKE sl.id || '#%'
              ) AS sold_qty,
              (
                SELECT COALESCE(SUM(-m.total_value_paise), 0)
                FROM stock_movements m
                WHERE m.movement_type = 'sale'
                  AND m.source_type = 'pos_sale'
                  AND m.source_line_id LIKE sl.id || '#%'
              ) AS sold_cost
            FROM return_lines rl
            JOIN returns r ON r.id = rl.return_id
            JOIN sale_lines sl ON sl.id = rl.sale_line_id
            WHERE r.business_date = $date
            GROUP BY sl.id;
            """;
        cmd.Parameters.AddWithValue("$date", dateText);

        long returnedCostPaise = 0;
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var returnedQuantityMicros = reader.GetInt64(1);
            var soldQuantityMicros = reader.GetInt64(2);
            var soldCostPaise = reader.GetInt64(3);
            if (soldQuantityMicros <= 0 ||
                returnedQuantityMicros <= 0 ||
                returnedQuantityMicros > soldQuantityMicros)
            {
                throw new InvalidOperationException("SALE_COST_SNAPSHOT_MISSING");
            }

            returnedCostPaise = checked(returnedCostPaise + PurchaseStore.RoundDivHalfAwayFromZero(
                (BigInteger)returnedQuantityMicros * soldCostPaise,
                soldQuantityMicros));
        }

        return returnedCostPaise;
    }

    private static IReadOnlyList<DashboardActivityRecord> ReadRecentActivity(SqliteConnection conn)
    {
        var activity = new List<DashboardActivityRecord>();

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT id, invoice_number, payment_method, grand_total_paise, created_at
                FROM sales
                WHERE status = 'completed'
                ORDER BY created_at DESC, rowid DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", ActivityQueryLimit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var method = reader.GetString(2);
                activity.Add(new DashboardActivityRecord(
                    reader.GetString(0),
                    "sale",
                    $"Sale {reader.GetString(1)}",
                    $"{FormatMethod(method)} payment",
                    reader.GetInt64(3),
                    reader.GetString(4)));
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT r.id, r.return_number, r.refund_method, r.total_refund_paise,
                       r.created_at, s.invoice_number
                FROM returns r
                JOIN sales s ON s.id = r.sale_id
                ORDER BY r.created_at DESC, r.rowid DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", ActivityQueryLimit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                activity.Add(new DashboardActivityRecord(
                    reader.GetString(0),
                    "return",
                    $"Return {reader.GetString(1)}",
                    $"{FormatMethod(reader.GetString(2))} refund for {reader.GetString(5)}",
                    -reader.GetInt64(3),
                    reader.GetString(4)));
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT p.id, p.receipt_number, s.name, p.grand_total_paise,
                       COALESCE(NULLIF(p.confirmed_at, ''), p.created_at)
                FROM purchases p
                JOIN suppliers s ON s.id = p.supplier_id
                WHERE p.status = 'received'
                ORDER BY COALESCE(NULLIF(p.confirmed_at, ''), p.created_at) DESC, p.rowid DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", ActivityQueryLimit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                activity.Add(new DashboardActivityRecord(
                    reader.GetString(0),
                    "purchase",
                    $"Purchase {reader.GetString(1)}",
                    $"Received from {reader.GetString(2)}",
                    reader.GetInt64(3),
                    reader.GetString(4)));
            }
        }

        using (var cmd = conn.CreateCommand())
        {
            cmd.CommandText =
                """
                SELECT source_document_id, movement_type, COUNT(*), MIN(product_name),
                       MIN(reason), MAX(created_at), COALESCE(SUM(total_value_paise), 0)
                FROM stock_movements
                WHERE movement_type IN ('wastage', 'adjustment')
                GROUP BY source_document_id, movement_type
                ORDER BY MAX(created_at) DESC, MAX(rowid) DESC
                LIMIT $limit;
                """;
            cmd.Parameters.AddWithValue("$limit", ActivityQueryLimit);
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var movementType = reader.GetString(1);
                var lineCount = reader.GetInt32(2);
                var productName = reader.GetString(3);
                var reason = reader.GetString(4);
                var detail = lineCount == 1
                    ? productName
                    : $"{productName} + {lineCount - 1} more";
                if (!string.IsNullOrWhiteSpace(reason))
                    detail = $"{detail} · {reason}";

                activity.Add(new DashboardActivityRecord(
                    reader.GetString(0),
                    "inventory",
                    movementType == "wastage" ? "Wastage" : "Stock adjustment",
                    detail,
                    reader.GetInt64(6),
                    reader.GetString(5)));
            }
        }

        return activity
            .OrderByDescending(item => item.OccurredAt, StringComparer.Ordinal)
            .ThenBy(item => item.Id, StringComparer.Ordinal)
            .Take(ActivityLimit)
            .ToList();
    }

    private static string FormatMethod(string method) =>
        method switch
        {
            "cash" => "Cash",
            "upi" => "UPI",
            "card" => "Card",
            _ => method,
        };
}
