using System.Globalization;
using Microsoft.Data.Sqlite;

namespace SmartWeighing.Desktop.Data;

public sealed record ReportsQuery(
    string Type,
    string? DateFrom,
    string? DateTo,
    string? Search,
    string? PaymentMethod,
    string? Status,
    string? Source,
    string? Category,
    bool IncludeZeroStock);

public sealed record ReportsScope(
    bool ReadAll,
    bool ReadStock,
    bool ReadOwn,
    string ActorUserId);

public sealed record ReportColumn(
    string Key,
    string Label,
    string Kind);

public sealed record ReportMetric(
    string Key,
    string Label,
    string Kind,
    long? Value,
    string? Text);

public sealed record ReportResult(
    string Type,
    string Title,
    string Subtitle,
    string? DateFrom,
    string? DateTo,
    IReadOnlyList<ReportColumn> Columns,
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    IReadOnlyList<ReportMetric> Metrics,
    bool Truncated,
    string GeneratedAt,
    string? Note);

/// <summary>
/// Read-only reporting over the existing sales, purchases, stock ledger,
/// returns, shifts, and catalogue projections. Money remains integer paise;
/// quantities remain integer micros. Stock value uses the recorded lot cost
/// already persisted in stock_balances.avg_unit_cost_paise.
/// </summary>
public sealed class ReportsStore
{
    public const int MaxRows = 2000;

    public static readonly string[] Types =
    [
        "sales",
        "purchases",
        "stock",
        "shifts",
        "returns",
        "discounts",
        "expiry",
    ];

    private static readonly string[] PaymentMethods = ["cash", "upi", "card"];
    private static readonly string[] PurchaseStatuses = ["draft", "received", "cancelled", "all"];
    private static readonly string[] ShiftStatuses = ["open", "closed", "all"];
    private static readonly string[] DiscountSources = ["all", "sales", "purchases"];
    private static readonly string[] ExpirySources = ["all", "wastage", "return", "expired"];

    private readonly SqliteDatabase _db;
    private readonly Func<DateOnly> _todayProvider;

    public ReportsStore(SqliteDatabase db, Func<DateOnly>? todayProvider = null)
    {
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _todayProvider = todayProvider ?? (() => DateOnly.FromDateTime(DateTime.Now));
    }

    public ReportResult GetReport(ReportsQuery query, ReportsScope scope)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(scope);

        var type = (query.Type ?? string.Empty).Trim().ToLowerInvariant();
        if (!Types.Contains(type, StringComparer.Ordinal))
            throw new InvalidOperationException($"INVALID_REPORT_TYPE:Unknown report type '{type}'.");

        EnforceScope(type, scope);

        var today = _todayProvider();
        var search = NormalizeSearch(query.Search);
        var paymentMethod = NormalizeChoice(query.PaymentMethod, PaymentMethods, "INVALID_PAYMENT_METHOD");
        var category = (query.Category ?? string.Empty).Trim().ToLowerInvariant();
        var status = type switch
        {
            "purchases" or "discounts" => NormalizeChoice(query.Status, PurchaseStatuses, "INVALID_STATUS"),
            "shifts" => NormalizeChoice(query.Status, ShiftStatuses, "INVALID_STATUS"),
            _ => NormalizeChoice(query.Status, null, null),
        };
        var source = type switch
        {
            "discounts" => NormalizeChoice(query.Source, DiscountSources, "INVALID_SOURCE"),
            "expiry" => NormalizeChoice(query.Source, ExpirySources, "INVALID_SOURCE"),
            _ => NormalizeChoice(query.Source, null, null),
        };

        var usesDateRange = type != "stock";
        var (from, to) = ResolveDateRange(query, today, usesDateRange);

        return _db.Read(conn => type switch
        {
            "sales" => ReadSales(conn, from, to, search, paymentMethod, scope),
            "purchases" => ReadPurchases(conn, from, to, search, status ?? "received", scope),
            "stock" => ReadStock(conn, today, search, category, query.IncludeZeroStock, scope),
            "shifts" => ReadShifts(conn, from, to, search, status, scope),
            "returns" => ReadReturns(conn, from, to, search, paymentMethod, scope),
            "discounts" => ReadDiscounts(conn, from, to, search, status, source, scope),
            "expiry" => ReadExpiry(conn, from, to, today, search, category, source, scope),
            _ => throw new InvalidOperationException($"INVALID_REPORT_TYPE:Unknown report type '{type}'."),
        });
    }

    private static void EnforceScope(string type, ReportsScope scope)
    {
        if (scope.ReadAll) return;

        if (type is "stock" or "expiry")
        {
            if (scope.ReadStock) return;
            Deny(type);
        }

        if (type is "sales" or "shifts" or "returns" or "discounts")
        {
            if (scope.ReadOwn) return;
            Deny(type);
        }

        Deny(type);
    }

    private static void Deny(string type) =>
        throw new InvalidOperationException(
            $"FORBIDDEN_PERMISSION:Reports '{type}' is not permitted for this user.");

    private static (string From, string To) ResolveDateRange(
        ReportsQuery query,
        DateOnly today,
        bool required)
    {
        var rawFrom = (query.DateFrom ?? string.Empty).Trim();
        var rawTo = (query.DateTo ?? string.Empty).Trim();

        if (!required && rawFrom.Length == 0 && rawTo.Length == 0)
            return (string.Empty, string.Empty);

        if (rawFrom.Length == 0 && rawTo.Length == 0)
        {
            var first = new DateOnly(today.Year, today.Month, 1);
            return (FormatDate(first), FormatDate(today));
        }

        if (rawFrom.Length == 0 || rawTo.Length == 0)
            throw new InvalidOperationException("INVALID_DATE_RANGE:Both dateFrom and dateTo are required.");

        if (!DateOnly.TryParseExact(rawFrom, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var from) ||
            !DateOnly.TryParseExact(rawTo, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var to))
            throw new InvalidOperationException("INVALID_DATE_RANGE:Dates must use yyyy-MM-dd.");

        if (from > to)
            throw new InvalidOperationException("INVALID_DATE_RANGE:dateFrom must be on or before dateTo.");

        return (FormatDate(from), FormatDate(to));
    }

    private static string FormatDate(DateOnly value) =>
        value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string NormalizeSearch(string? value)
    {
        var search = (value ?? string.Empty).Trim();
        if (search.Length > 120) search = search[..120];
        return search.ToLowerInvariant();
    }

    private static string? NormalizeChoice(
        string? value,
        IReadOnlyList<string>? allowed,
        string? errorCode)
    {
        var normalized = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (normalized.Length == 0 || normalized == "all") return normalized.Length == 0 ? null : normalized;
        if (allowed is null) return normalized;
        if (allowed.Contains(normalized, StringComparer.Ordinal)) return normalized;
        throw new InvalidOperationException($"{errorCode ?? "INVALID_FILTER"}:Unsupported filter value '{normalized}'.");
    }

    private static ReportResult CreateResult(
        string type,
        string title,
        string subtitle,
        string? from,
        string? to,
        List<ReportColumn> columns,
        List<Dictionary<string, object?>> rows,
        List<ReportMetric> metrics,
        string? note)
    {
        var truncated = rows.Count > MaxRows;
        if (truncated) rows.RemoveRange(MaxRows, rows.Count - MaxRows);

        return new ReportResult(
            type,
            title,
            subtitle,
            string.IsNullOrEmpty(from) ? null : from,
            string.IsNullOrEmpty(to) ? null : to,
            columns,
            rows,
            metrics,
            truncated,
            DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
            note);
    }

    private static Dictionary<string, object?> Row(params (string Key, object? Value)[] values)
    {
        var row = new Dictionary<string, object?>(values.Length, StringComparer.Ordinal);
        foreach (var (key, value) in values) row[key] = value;
        return row;
    }

    private static ReportMetric Metric(string key, string label, string kind, long? value, string? text = null) =>
        new(key, label, kind, value, text);

    private static long Long(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? 0L : Convert.ToInt64(reader.GetValue(index), CultureInfo.InvariantCulture);

    private static long? NullableLong(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? null : Convert.ToInt64(reader.GetValue(index), CultureInfo.InvariantCulture);

    private static string Text(SqliteDataReader reader, int index) =>
        reader.IsDBNull(index) ? string.Empty : Convert.ToString(reader.GetValue(index), CultureInfo.InvariantCulture) ?? string.Empty;

    private static void AddCommonParameters(
        SqliteCommand cmd,
        string from,
        string to,
        string search,
        bool includeActor,
        string actorUserId)
    {
        cmd.Parameters.AddWithValue("$from", from);
        cmd.Parameters.AddWithValue("$to", to);
        cmd.Parameters.AddWithValue("$search", search);
        cmd.Parameters.AddWithValue("$pattern", $"%{search}%");
        cmd.Parameters.AddWithValue("$rowLimit", MaxRows + 1);
        if (includeActor) cmd.Parameters.AddWithValue("$actor", actorUserId);
    }

    private static ReportResult ReadSales(
        SqliteConnection conn,
        string from,
        string to,
        string search,
        string? paymentMethod,
        ReportsScope scope)
    {
        const string where =
            """
            WHERE s.status = 'completed'
              AND s.business_date BETWEEN $from AND $to
              AND ($search = '' OR lower(s.invoice_number) LIKE $pattern
                   OR lower(s.customer_name) LIKE $pattern)
              AND ($payment = '' OR s.payment_method = $payment)
              AND ($actor = '' OR s.actor_user_id = $actor)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            SELECT COUNT(*),
                   COALESCE(SUM(s.grand_total_paise), 0),
                   COALESCE(SUM(s.discount_paise), 0),
                   COALESCE(SUM(s.tax_total_paise), 0),
                   COALESCE(SUM(COALESCE(r.refund_paise, 0)), 0),
                   COALESCE(SUM(s.grand_total_paise - COALESCE(r.refund_paise, 0)), 0)
            FROM sales s
            LEFT JOIN (
                SELECT sale_id, SUM(total_refund_paise) AS refund_paise
                FROM returns GROUP BY sale_id
            ) r ON r.sale_id = s.id
            {where};
            """;
        AddCommonParameters(totalsCmd, from, to, search, true, scope.ReadAll ? string.Empty : scope.ActorUserId);
        totalsCmd.Parameters.AddWithValue("$payment", paymentMethod ?? string.Empty);

        int count;
        long gross;
        long discount;
        long tax;
        long refunds;
        long net;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            count = (int)Long(reader, 0);
            gross = Long(reader, 1);
            discount = Long(reader, 2);
            tax = Long(reader, 3);
            refunds = Long(reader, 4);
            net = Long(reader, 5);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            SELECT s.business_date, s.invoice_number, s.customer_name,
                   COALESCE(l.item_count, 0), s.subtotal_paise, s.discount_paise,
                   s.tax_total_paise, s.grand_total_paise,
                   COALESCE(r.refund_paise, 0),
                   s.grand_total_paise - COALESCE(r.refund_paise, 0),
                   s.payment_method, COALESCE(s.actor_name, '')
            FROM sales s
            LEFT JOIN (
                SELECT sale_id, COUNT(*) AS item_count
                FROM sale_lines GROUP BY sale_id
            ) l ON l.sale_id = s.id
            LEFT JOIN (
                SELECT sale_id, SUM(total_refund_paise) AS refund_paise
                FROM returns GROUP BY sale_id
            ) r ON r.sale_id = s.id
            {where}
            ORDER BY s.business_date DESC, s.created_at DESC, s.rowid DESC
            LIMIT $rowLimit;
            """;
        AddCommonParameters(rowsCmd, from, to, search, true, scope.ReadAll ? string.Empty : scope.ActorUserId);
        rowsCmd.Parameters.AddWithValue("$payment", paymentMethod ?? string.Empty);

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("date", Text(reader, 0)),
                    ("invoice", Text(reader, 1)),
                    ("customer", Text(reader, 2)),
                    ("items", Long(reader, 3)),
                    ("subtotalPaise", Long(reader, 4)),
                    ("discountPaise", Long(reader, 5)),
                    ("taxPaise", Long(reader, 6)),
                    ("totalPaise", Long(reader, 7)),
                    ("refundsPaise", Long(reader, 8)),
                    ("netPaise", Long(reader, 9)),
                    ("paymentMethod", Text(reader, 10)),
                    ("operator", Text(reader, 11))));
            }
        }

        return CreateResult(
            "sales",
            "Sales",
            "Completed invoices in the selected business dates",
            from,
            to,
            [
                new("date", "Date", "date"),
                new("invoice", "Invoice", "text"),
                new("customer", "Customer", "text"),
                new("items", "Items", "count"),
                new("subtotalPaise", "Subtotal", "money"),
                new("discountPaise", "Discount", "money"),
                new("taxPaise", "Tax", "money"),
                new("totalPaise", "Total", "money"),
                new("refundsPaise", "Refunds", "money"),
                new("netPaise", "Net", "money"),
                new("paymentMethod", "Payment", "text"),
                new("operator", "Operator", "text"),
            ],
            rows,
            [
                Metric("sales", "Sales", "count", count),
                Metric("gross", "Gross", "money", gross),
                Metric("discount", "Discounts", "money", discount),
                Metric("tax", "Tax", "money", tax),
                Metric("refunds", "Refunds", "money", refunds),
                Metric("net", "Net", "money", net),
            ],
            "Refunds are returns recorded against the filtered invoices, regardless of the return date.");
    }

    private static ReportResult ReadPurchases(
        SqliteConnection conn,
        string from,
        string to,
        string search,
        string status,
        ReportsScope scope)
    {
        var statusFilter = status == "all" ? string.Empty : status;
        const string where =
            """
            WHERE p.received_date BETWEEN $from AND $to
              AND ($status = '' OR p.status = $status)
              AND ($search = '' OR lower(p.receipt_number) LIKE $pattern
                   OR lower(p.supplier_invoice_no) LIKE $pattern
                   OR lower(su.name) LIKE $pattern)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            SELECT COUNT(*), COALESCE(SUM(p.subtotal_paise), 0),
                   COALESCE(SUM(p.discount_paise), 0),
                   COALESCE(SUM(p.tax_total_paise), 0),
                   COALESCE(SUM(p.grand_total_paise), 0)
            FROM purchases p
            JOIN suppliers su ON su.id = p.supplier_id
            {where};
            """;
        AddCommonParameters(totalsCmd, from, to, search, false, scope.ActorUserId);
        totalsCmd.Parameters.AddWithValue("$status", statusFilter);

        int count;
        long subtotal;
        long discount;
        long tax;
        long total;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            count = (int)Long(reader, 0);
            subtotal = Long(reader, 1);
            discount = Long(reader, 2);
            tax = Long(reader, 3);
            total = Long(reader, 4);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            SELECT p.received_date, p.receipt_number, su.name, p.supplier_invoice_no,
                   p.status, COALESCE(l.line_count, 0), p.subtotal_paise,
                   p.discount_paise, p.tax_total_paise, p.grand_total_paise,
                   p.tax_mode, COALESCE(p.actor_name, '')
            FROM purchases p
            JOIN suppliers su ON su.id = p.supplier_id
            LEFT JOIN (
                SELECT purchase_id, COUNT(*) AS line_count
                FROM purchase_lines GROUP BY purchase_id
            ) l ON l.purchase_id = p.id
            {where}
            ORDER BY p.received_date DESC, p.created_at DESC, p.rowid DESC
            LIMIT $rowLimit;
            """;
        AddCommonParameters(rowsCmd, from, to, search, false, scope.ActorUserId);
        rowsCmd.Parameters.AddWithValue("$status", statusFilter);

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("date", Text(reader, 0)),
                    ("receipt", Text(reader, 1)),
                    ("supplier", Text(reader, 2)),
                    ("invoice", Text(reader, 3)),
                    ("status", Text(reader, 4)),
                    ("lines", Long(reader, 5)),
                    ("subtotalPaise", Long(reader, 6)),
                    ("discountPaise", Long(reader, 7)),
                    ("taxPaise", Long(reader, 8)),
                    ("totalPaise", Long(reader, 9)),
                    ("taxMode", Text(reader, 10)),
                    ("operator", Text(reader, 11))));
            }
        }

        return CreateResult(
            "purchases",
            "Purchases",
            "Supplier receipts by received date",
            from,
            to,
            [
                new("date", "Received", "date"),
                new("receipt", "Receipt", "text"),
                new("supplier", "Supplier", "text"),
                new("invoice", "Supplier invoice", "text"),
                new("status", "Status", "text"),
                new("lines", "Lines", "count"),
                new("subtotalPaise", "Subtotal", "money"),
                new("discountPaise", "Discount", "money"),
                new("taxPaise", "Tax", "money"),
                new("totalPaise", "Total", "money"),
                new("taxMode", "Tax mode", "text"),
                new("operator", "Operator", "text"),
            ],
            rows,
            [
                Metric("receipts", "Receipts", "count", count),
                Metric("subtotal", "Subtotal", "money", subtotal),
                Metric("discount", "Discounts", "money", discount),
                Metric("tax", "Tax", "money", tax),
                Metric("total", "Total", "money", total),
            ],
            status == "received"
                ? "Received receipts are included by default. Select another status or All to widen the report."
                : null);
    }

    private static ReportResult ReadStock(
        SqliteConnection conn,
        DateOnly today,
        string search,
        string category,
        bool includeZeroStock,
        ReportsScope scope)
    {
        var todayText = FormatDate(today);
        const string filter =
            """
            WHERE ($includeZero = 1 OR sb.quantity_micros > 0)
              AND ($search = '' OR lower(p.name_en) LIKE $pattern
                   OR lower(p.sku) LIKE $pattern
                   OR lower(p.plu) LIKE $pattern)
              AND ($category = '' OR lower(p.category) LIKE $categoryPattern)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            SELECT COUNT(sb.product_id), COUNT(DISTINCT p.id),
                   COALESCE(SUM(CASE WHEN sb.expiry_date <> '' AND sb.expiry_date < $today
                                     AND sb.quantity_micros > 0 THEN 1 ELSE 0 END), 0),
                   COALESCE(SUM((sb.quantity_micros * sb.avg_unit_cost_paise + 500000) / 1000000), 0)
            FROM products p
            LEFT JOIN stock_balances sb ON sb.product_id = p.id
            {filter};
            """;
        AddCommonParameters(totalsCmd, string.Empty, string.Empty, search, false, scope.ActorUserId);
        totalsCmd.Parameters.AddWithValue("$includeZero", includeZeroStock ? 1 : 0);
        totalsCmd.Parameters.AddWithValue("$category", category);
        totalsCmd.Parameters.AddWithValue("$categoryPattern", $"%{category}%");
        totalsCmd.Parameters.AddWithValue("$today", todayText);

        int lots;
        int products;
        int expiredLots;
        long value;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            lots = (int)Long(reader, 0);
            products = (int)Long(reader, 1);
            expiredLots = (int)Long(reader, 2);
            value = Long(reader, 3);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            SELECT p.name_en, p.sku, p.category, p.sell_mode,
                   COALESCE(sb.batch_number, ''), COALESCE(sb.expiry_date, ''),
                   COALESCE(sb.quantity_micros, 0),
                   COALESCE(sb.avg_unit_cost_paise, 0),
                   COALESCE((sb.quantity_micros * sb.avg_unit_cost_paise + 500000) / 1000000, 0)
            FROM products p
            LEFT JOIN stock_balances sb ON sb.product_id = p.id
            {filter}
            ORDER BY lower(p.name_en), COALESCE(sb.expiry_date, ''), COALESCE(sb.batch_number, '')
            LIMIT $rowLimit;
            """;
        AddCommonParameters(rowsCmd, string.Empty, string.Empty, search, false, scope.ActorUserId);
        rowsCmd.Parameters.AddWithValue("$includeZero", includeZeroStock ? 1 : 0);
        rowsCmd.Parameters.AddWithValue("$category", category);
        rowsCmd.Parameters.AddWithValue("$categoryPattern", $"%{category}%");

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("product", Text(reader, 0)),
                    ("sku", Text(reader, 1)),
                    ("category", Text(reader, 2)),
                    ("sellMode", Text(reader, 3)),
                    ("batch", Text(reader, 4)),
                    ("expiry", Text(reader, 5)),
                    ("quantityMicros", Long(reader, 6)),
                    ("unitCostPaise", Long(reader, 7)),
                    ("valuePaise", Long(reader, 8))));
            }
        }

        return CreateResult(
            "stock",
            "Stock valuation",
            "Current lot balances and recorded cost value",
            null,
            null,
            [
                new("product", "Product", "text"),
                new("sku", "SKU", "text"),
                new("category", "Category", "text"),
                new("sellMode", "Sell mode", "text"),
                new("batch", "Batch", "text"),
                new("expiry", "Expiry", "date"),
                new("quantityMicros", "On hand", "quantity"),
                new("unitCostPaise", "Unit cost", "money"),
                new("valuePaise", "Value", "money"),
            ],
            rows,
            [
                Metric("products", "Products", "count", products),
                Metric("lots", "Lots", "count", lots),
                Metric("expiredLots", "Expired lots", "count", expiredLots),
                Metric("value", "Recorded value", "money", value),
            ],
            "Stock value uses each lot's stored average unit cost from the stock ledger; no tax basis is added or inferred.");
    }

    private static ReportResult ReadShifts(
        SqliteConnection conn,
        string from,
        string to,
        string search,
        string? status,
        ReportsScope scope)
    {
        var statusFilter = string.IsNullOrEmpty(status) || status == "all" ? string.Empty : status;
        const string where =
            """
            WHERE sh.business_date BETWEEN $from AND $to
              AND ($status = '' OR sh.status = $status)
              AND ($search = '' OR lower(sh.shift_number) LIKE $pattern
                   OR lower(sh.opened_by) LIKE $pattern)
              AND ($actor = '' OR sh.opened_by_user_id = $actor)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            SELECT COUNT(*),
                   COALESCE(SUM(sh.cash_sales_paise), 0),
                   COALESCE(SUM(sh.cash_refunds_paise + sh.upi_refunds_paise + sh.card_refunds_paise), 0),
                   COALESCE(SUM(COALESCE(sh.discrepancy_paise, 0)), 0)
            FROM shifts sh
            {where};
            """;
        AddCommonParameters(totalsCmd, from, to, search, true, scope.ReadAll ? string.Empty : scope.ActorUserId);
        totalsCmd.Parameters.AddWithValue("$status", statusFilter);

        int count;
        long cashSales;
        long refunds;
        long variance;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            count = (int)Long(reader, 0);
            cashSales = Long(reader, 1);
            refunds = Long(reader, 2);
            variance = Long(reader, 3);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            SELECT sh.business_date, sh.shift_number, sh.opened_by, sh.status,
                   sh.opened_at, sh.closed_at, sh.opening_cash_paise,
                   sh.cash_sales_paise, sh.upi_sales_paise, sh.card_sales_paise,
                   sh.cash_refunds_paise + sh.upi_refunds_paise + sh.card_refunds_paise,
                   sh.cash_in_paise, sh.cash_out_paise, sh.expected_cash_paise,
                   sh.counted_cash_paise, sh.discrepancy_paise
            FROM shifts sh
            {where}
            ORDER BY sh.business_date DESC, sh.opened_at DESC, sh.rowid DESC
            LIMIT $rowLimit;
            """;
        AddCommonParameters(rowsCmd, from, to, search, true, scope.ReadAll ? string.Empty : scope.ActorUserId);
        rowsCmd.Parameters.AddWithValue("$status", statusFilter);

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("date", Text(reader, 0)),
                    ("shift", Text(reader, 1)),
                    ("openedBy", Text(reader, 2)),
                    ("status", Text(reader, 3)),
                    ("openedAt", Text(reader, 4)),
                    ("closedAt", Text(reader, 5)),
                    ("openingCashPaise", Long(reader, 6)),
                    ("cashSalesPaise", Long(reader, 7)),
                    ("upiSalesPaise", Long(reader, 8)),
                    ("cardSalesPaise", Long(reader, 9)),
                    ("refundsPaise", Long(reader, 10)),
                    ("cashInPaise", Long(reader, 11)),
                    ("cashOutPaise", Long(reader, 12)),
                    ("expectedCashPaise", Long(reader, 13)),
                    ("countedCashPaise", NullableLong(reader, 14)),
                    ("variancePaise", NullableLong(reader, 15))));
            }
        }

        return CreateResult(
            "shifts",
            "Shifts",
            "Shift cash activity and close variance",
            from,
            to,
            [
                new("date", "Business date", "date"),
                new("shift", "Shift", "text"),
                new("openedBy", "Opened by", "text"),
                new("status", "Status", "text"),
                new("openedAt", "Opened", "text"),
                new("closedAt", "Closed", "text"),
                new("openingCashPaise", "Opening cash", "money"),
                new("cashSalesPaise", "Cash sales", "money"),
                new("upiSalesPaise", "UPI sales", "money"),
                new("cardSalesPaise", "Card sales", "money"),
                new("refundsPaise", "Refunds", "money"),
                new("cashInPaise", "Cash in", "money"),
                new("cashOutPaise", "Cash out", "money"),
                new("expectedCashPaise", "Expected", "money"),
                new("countedCashPaise", "Counted", "money"),
                new("variancePaise", "Variance", "money"),
            ],
            rows,
            [
                Metric("shifts", "Shifts", "count", count),
                Metric("cashSales", "Cash sales", "money", cashSales),
                Metric("refunds", "Refunds", "money", refunds),
                Metric("variance", "Variance", "money", variance),
            ],
            "Only closed shifts have a counted cash and variance value.");
    }

    private static ReportResult ReadReturns(
        SqliteConnection conn,
        string from,
        string to,
        string search,
        string? refundMethod,
        ReportsScope scope)
    {
        const string where =
            """
            WHERE r.business_date BETWEEN $from AND $to
              AND ($refundMethod = '' OR r.refund_method = $refundMethod)
              AND ($search = '' OR lower(r.return_number) LIKE $pattern
                   OR lower(s.invoice_number) LIKE $pattern
                   OR lower(s.customer_name) LIKE $pattern
                   OR lower(rl.product_name) LIKE $pattern
                   OR lower(rl.sku) LIKE $pattern)
              AND ($actor = '' OR r.actor_user_id = $actor)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            SELECT COUNT(DISTINCT r.id), COUNT(*),
                   COALESCE(SUM(rl.refund_paise), 0)
            FROM returns r
            JOIN sales s ON s.id = r.sale_id
            JOIN return_lines rl ON rl.return_id = r.id
            {where};
            """;
        AddCommonParameters(totalsCmd, from, to, search, true, scope.ReadAll ? string.Empty : scope.ActorUserId);
        totalsCmd.Parameters.AddWithValue("$refundMethod", refundMethod ?? string.Empty);

        int returnCount;
        int lineCount;
        long refund;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            returnCount = (int)Long(reader, 0);
            lineCount = (int)Long(reader, 1);
            refund = Long(reader, 2);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            SELECT r.business_date, r.return_number, s.invoice_number,
                   s.customer_name, rl.product_name, rl.sku, rl.quantity_micros,
                   rl.unit, rl.refund_paise, rl.condition, rl.disposition,
                   rl.reason, r.refund_method, COALESCE(r.actor_name, '')
            FROM returns r
            JOIN sales s ON s.id = r.sale_id
            JOIN return_lines rl ON rl.return_id = r.id
            {where}
            ORDER BY r.business_date DESC, r.created_at DESC, r.rowid DESC,
                     rl.line_index ASC
            LIMIT $rowLimit;
            """;
        AddCommonParameters(rowsCmd, from, to, search, true, scope.ReadAll ? string.Empty : scope.ActorUserId);
        rowsCmd.Parameters.AddWithValue("$refundMethod", refundMethod ?? string.Empty);

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("date", Text(reader, 0)),
                    ("returnNumber", Text(reader, 1)),
                    ("invoice", Text(reader, 2)),
                    ("customer", Text(reader, 3)),
                    ("product", Text(reader, 4)),
                    ("sku", Text(reader, 5)),
                    ("quantityMicros", Long(reader, 6)),
                    ("unit", Text(reader, 7)),
                    ("refundPaise", Long(reader, 8)),
                    ("condition", Text(reader, 9)),
                    ("disposition", Text(reader, 10)),
                    ("reason", Text(reader, 11)),
                    ("refundMethod", Text(reader, 12)),
                    ("operator", Text(reader, 13))));
            }
        }

        return CreateResult(
            "returns",
            "Returns",
            "Returned lines, refund value, condition, and disposition",
            from,
            to,
            [
                new("date", "Date", "date"),
                new("returnNumber", "Return", "text"),
                new("invoice", "Invoice", "text"),
                new("customer", "Customer", "text"),
                new("product", "Product", "text"),
                new("sku", "SKU", "text"),
                new("quantityMicros", "Qty", "quantity"),
                new("unit", "Unit", "text"),
                new("refundPaise", "Refund", "money"),
                new("condition", "Condition", "text"),
                new("disposition", "Disposition", "text"),
                new("reason", "Reason", "text"),
                new("refundMethod", "Refund method", "text"),
                new("operator", "Operator", "text"),
            ],
            rows,
            [
                Metric("returns", "Returns", "count", returnCount),
                Metric("lines", "Lines", "count", lineCount),
                Metric("refund", "Refund value", "money", refund),
            ],
            "Counts use distinct return documents; refund totals are the sum of returned lines.");
    }

    private static ReportResult ReadDiscounts(
        SqliteConnection conn,
        string from,
        string to,
        string search,
        string? status,
        string? requestedSource,
        ReportsScope scope)
    {
        var source = scope.ReadAll
            ? (requestedSource is "sales" or "purchases" ? requestedSource : "all")
            : "sales";
        var purchaseStatus = string.IsNullOrEmpty(status) || status == "all" ? "received" : status;
        var purchaseSourceFilter = source == "sales" ? "AND 1 = 0" : string.Empty;
        var salesSourceFilter = source == "purchases" ? "AND 1 = 0" : string.Empty;
        var actor = scope.ReadAll ? string.Empty : scope.ActorUserId;

        var cte =
            $"""
            SELECT s.business_date AS occurred_date, 'sale' AS source,
                   'Sale' AS source_label, s.invoice_number AS document,
                   s.customer_name AS party, s.subtotal_paise AS base_paise,
                   s.discount_paise, s.discount_percent_bps AS discount_bps,
                   s.grand_total_paise AS total_paise,
                   COALESCE(s.actor_name, '') AS operator
            FROM sales s
            WHERE s.status = 'completed'
              AND s.business_date BETWEEN $from AND $to
              AND s.discount_paise > 0
              AND ($actor = '' OR s.actor_user_id = $actor)
              {salesSourceFilter}
            UNION ALL
            SELECT p.received_date, 'purchase', 'Purchase', p.receipt_number,
                   su.name, p.subtotal_paise, p.discount_paise,
                   CASE WHEN p.subtotal_paise > 0
                        THEN (p.discount_paise * 10000 + p.subtotal_paise / 2) / p.subtotal_paise
                        ELSE 0 END,
                   p.grand_total_paise, COALESCE(p.actor_name, '')
            FROM purchases p
            JOIN suppliers su ON su.id = p.supplier_id
            WHERE p.status = $purchaseStatus
              AND p.received_date BETWEEN $from AND $to
              AND p.discount_paise > 0
              {purchaseSourceFilter}
            """;

        const string outerFilter =
            """
            WHERE ($search = '' OR lower(document) LIKE $pattern
                   OR lower(party) LIKE $pattern)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            WITH discounts AS ({cte})
            SELECT COUNT(*), COALESCE(SUM(discount_paise), 0),
                   COALESCE(SUM(CASE WHEN source = 'sale' THEN discount_paise ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN source = 'purchase' THEN discount_paise ELSE 0 END), 0)
            FROM discounts
            {outerFilter};
            """;
        AddDiscountParameters(totalsCmd, from, to, search, actor, purchaseStatus);

        int count;
        long discount;
        long salesDiscount;
        long purchaseDiscount;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            count = (int)Long(reader, 0);
            discount = Long(reader, 1);
            salesDiscount = Long(reader, 2);
            purchaseDiscount = Long(reader, 3);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            WITH discounts AS ({cte})
            SELECT occurred_date, source_label, document, party, base_paise,
                   discount_paise, discount_bps, total_paise, operator
            FROM discounts
            {outerFilter}
            ORDER BY occurred_date DESC, source_label, document
            LIMIT $rowLimit;
            """;
        AddDiscountParameters(rowsCmd, from, to, search, actor, purchaseStatus);

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("date", Text(reader, 0)),
                    ("source", Text(reader, 1)),
                    ("document", Text(reader, 2)),
                    ("party", Text(reader, 3)),
                    ("basePaise", Long(reader, 4)),
                    ("discountPaise", Long(reader, 5)),
                    ("discountBps", Long(reader, 6)),
                    ("totalPaise", Long(reader, 7)),
                    ("operator", Text(reader, 8))));
            }
        }

        return CreateResult(
            "discounts",
            "Discounts",
            "Sales and received-purchase discounts",
            from,
            to,
            [
                new("date", "Date", "date"),
                new("source", "Source", "text"),
                new("document", "Document", "text"),
                new("party", "Customer / supplier", "text"),
                new("basePaise", "Subtotal", "money"),
                new("discountPaise", "Discount", "money"),
                new("discountBps", "Discount %", "bps"),
                new("totalPaise", "Total", "money"),
                new("operator", "Operator", "text"),
            ],
            rows,
            [
                Metric("rows", "Discounts", "count", count),
                Metric("discount", "Total discount", "money", discount),
                Metric("salesDiscount", "Sales", "money", salesDiscount),
                Metric("purchaseDiscount", "Purchases", "money", purchaseDiscount),
            ],
            scope.ReadAll
                ? "Purchase discounts include received receipts only."
                : "Own-activity users see their own sales discounts; purchase discounts require full report access.");
    }

    private static void AddDiscountParameters(
        SqliteCommand cmd,
        string from,
        string to,
        string search,
        string actor,
        string purchaseStatus)
    {
        AddCommonParameters(cmd, from, to, search, true, actor);
        cmd.Parameters.AddWithValue("$purchaseStatus", purchaseStatus);
    }

    private static ReportResult ReadExpiry(
        SqliteConnection conn,
        string from,
        string to,
        DateOnly today,
        string search,
        string category,
        string? requestedSource,
        ReportsScope scope)
    {
        var source = requestedSource is "wastage" or "return" or "expired"
            ? requestedSource
            : "all";
        var todayText = FormatDate(today);

        var cte =
            """
            SELECT substr(m.created_at, 1, 10) AS occurred_date,
                   'Wastage' AS kind, 'wastage' AS kind_key,
                   m.product_name, m.sku, COALESCE(p.category, '') AS category,
                   m.batch_number AS batch, m.expiry_date AS expiry,
                   -m.signed_qty_micros AS quantity_micros, m.unit,
                   m.unit_cost_paise,
                   CASE WHEN m.total_value_paise < 0 THEN -m.total_value_paise
                        ELSE m.total_value_paise END AS value_paise,
                   m.reason, COALESCE(m.actor_name, '') AS operator
            FROM stock_movements m
            LEFT JOIN products p ON p.id = m.product_id
            WHERE m.movement_type = 'wastage'
              AND substr(m.created_at, 1, 10) BETWEEN $from AND $to
            UNION ALL
            SELECT r.business_date, 'Return waste', 'return',
                   rl.product_name, rl.sku, COALESCE(p.category, ''),
                   '', '', rl.quantity_micros, rl.unit,
                   rl.unit_price_paise, rl.refund_paise,
                   rl.condition || ': ' || rl.reason, COALESCE(r.actor_name, '')
            FROM returns r
            JOIN return_lines rl ON rl.return_id = r.id
            LEFT JOIN products p ON p.id = rl.product_id
            WHERE rl.disposition = 'waste'
              AND rl.condition <> 'resellable'
              AND r.business_date BETWEEN $from AND $to
            UNION ALL
            SELECT $today, 'Expired on hand', 'expired',
                   p.name_en, p.sku, p.category,
                   sb.batch_number, sb.expiry_date,
                   sb.quantity_micros, '', sb.avg_unit_cost_paise,
                   (sb.quantity_micros * sb.avg_unit_cost_paise + 500000) / 1000000,
                   'Expired and still on hand', ''
            FROM stock_balances sb
            JOIN products p ON p.id = sb.product_id
            WHERE sb.quantity_micros > 0
              AND sb.expiry_date <> ''
              AND sb.expiry_date < $today
            """;

        const string outerFilter =
            """
            WHERE ($source = 'all' OR kind_key = $source)
              AND ($search = '' OR lower(product_name) LIKE $pattern
                   OR lower(sku) LIKE $pattern
                   OR lower(reason) LIKE $pattern)
              AND ($category = '' OR lower(category) LIKE $categoryPattern)
            """;

        using var totalsCmd = conn.CreateCommand();
        totalsCmd.CommandText =
            $"""
            WITH waste AS ({cte})
            SELECT COUNT(*),
                   COALESCE(SUM(CASE WHEN kind_key = 'wastage' THEN value_paise ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN kind_key = 'return' THEN value_paise ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN kind_key = 'expired' THEN value_paise ELSE 0 END), 0),
                   COALESCE(SUM(CASE WHEN kind_key = 'expired' THEN 1 ELSE 0 END), 0)
            FROM waste
            {outerFilter};
            """;
        AddExpiryParameters(totalsCmd, from, to, todayText, search, category, source);

        int rowsCount;
        long wastageValue;
        long returnValue;
        long expiredValue;
        int expiredLots;
        using (var reader = totalsCmd.ExecuteReader())
        {
            reader.Read();
            rowsCount = (int)Long(reader, 0);
            wastageValue = Long(reader, 1);
            returnValue = Long(reader, 2);
            expiredValue = Long(reader, 3);
            expiredLots = (int)Long(reader, 4);
        }

        using var rowsCmd = conn.CreateCommand();
        rowsCmd.CommandText =
            $"""
            WITH waste AS ({cte})
            SELECT occurred_date, kind, product_name, sku, category, batch, expiry,
                   quantity_micros, unit, unit_cost_paise, value_paise, reason, operator
            FROM waste
            {outerFilter}
            ORDER BY occurred_date DESC, kind_key, product_name, sku
            LIMIT $rowLimit;
            """;
        AddExpiryParameters(rowsCmd, from, to, todayText, search, category, source);

        var rows = new List<Dictionary<string, object?>>();
        using (var reader = rowsCmd.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Row(
                    ("date", Text(reader, 0)),
                    ("kind", Text(reader, 1)),
                    ("product", Text(reader, 2)),
                    ("sku", Text(reader, 3)),
                    ("category", Text(reader, 4)),
                    ("batch", Text(reader, 5)),
                    ("expiry", Text(reader, 6)),
                    ("quantityMicros", Long(reader, 7)),
                    ("unit", Text(reader, 8)),
                    ("unitCostPaise", Long(reader, 9)),
                    ("valuePaise", Long(reader, 10)),
                    ("reason", Text(reader, 11)),
                    ("operator", Text(reader, 12))));
            }
        }

        return CreateResult(
            "expiry",
            "Expiry & wastage",
            "Recorded write-offs, non-resellable returns, and expired stock on hand",
            from,
            to,
            [
                new("date", "Date", "date"),
                new("kind", "Kind", "text"),
                new("product", "Product", "text"),
                new("sku", "SKU", "text"),
                new("category", "Category", "text"),
                new("batch", "Batch", "text"),
                new("expiry", "Expiry", "date"),
                new("quantityMicros", "Qty", "quantity"),
                new("unit", "Unit", "text"),
                new("unitCostPaise", "Unit cost / price", "money"),
                new("valuePaise", "Value", "money"),
                new("reason", "Reason", "text"),
                new("operator", "Operator", "text"),
            ],
            rows,
            [
                Metric("rows", "Rows", "count", rowsCount),
                Metric("wastage", "Wastage cost", "money", wastageValue),
                Metric("returnWaste", "Return refunds", "money", returnValue),
                Metric("expired", "Expired on hand", "money", expiredValue),
                Metric("expiredLots", "Expired lots", "count", expiredLots),
            ],
            "Wastage rows use ledger cost; return-waste rows show refund value; expired-on-hand rows use stored lot cost. Wastage dates use UTC ledger timestamps.");
    }

    private static void AddExpiryParameters(
        SqliteCommand cmd,
        string from,
        string to,
        string today,
        string search,
        string category,
        string source)
    {
        AddCommonParameters(cmd, from, to, search, false, string.Empty);
        cmd.Parameters.AddWithValue("$today", today);
        cmd.Parameters.AddWithValue("$source", source);
        cmd.Parameters.AddWithValue("$category", category);
        cmd.Parameters.AddWithValue("$categoryPattern", $"%{category}%");
    }
}
